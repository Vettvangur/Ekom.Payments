using Ekom.Models.Payments;
using Ekom.Payments.Providers;
using Ekom.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Ekom.Payments.Teya.Hosted.Checkout;

enum CheckoutResult { Paid, Pending, Failed, Expired, Invalid }

/// <summary>Validates Teya responses against the original Ekom payment attempt.</summary>
public sealed class TeyaPaymentService(IOrderPayments payments, IUmbracoService umbraco,
    TeyaApiClient api, IMemoryCache cache, ILogger<TeyaPaymentService> logger)
{
    internal static bool IsHostedCheckout(OrderPayment? payment)
        => payment != null && !string.IsNullOrWhiteSpace(payment.ProviderType)
            && PaymentRowGuard.BelongsTo(payment, Payment._ppNodeName)
            && Guid.TryParse(payment.ProviderReference, out var session) && session != Guid.Empty;

    internal async Task<CheckoutResult> LookupAsync(OrderPayment payment, CancellationToken ct)
    {
        if (!IsHostedCheckout(payment)) return CheckoutResult.Invalid;
        var options = payment.GetProviderData<TeyaHostedCheckoutSettings>()
            ?? throw new InvalidDataException("Missing Teya settings.");
        if (cache.TryGetValue((Payment._ppNodeName, payment.PaymentId), out (string Id, string Secret) credentials))
        {
            (options.ClientId, options.ClientSecret) = credentials;
        }
        else
        {
            var settings = payment.GetPaymentSettings() ?? throw new InvalidDataException("Missing payment settings.");
            // A node may have been moved from staging to production since checkout.
            // Never send the replacement credentials to the previous environment.
            var current = new TeyaHostedCheckoutSettings();
            umbraco.PopulatePaymentProviderProperties(settings, Payment._ppNodeName, current,
                TeyaHostedCheckoutSettings.Properties);
            if (current.TestMode != options.TestMode || !Guid.TryParse(current.StoreId, out var store)
                || store.ToString() != options.StoreId || string.IsNullOrWhiteSpace(current.ClientId)
                || string.IsNullOrWhiteSpace(current.ClientSecret))
                return Invalid(payment);
            (options.ClientId, options.ClientSecret) = (current.ClientId, current.ClientSecret);
        }

        var response = await api.LookupAsync(options, Guid.Parse(payment.ProviderReference!), ct);
        if (response.Type != "SALE" || !Matches(payment, response)) return Invalid(payment);
        switch (response.SessionStatus, response.PaymentStatus)
        {
            case ("COMPLETED", "SUCCESS"):
                return await CaptureAsync(payment, response, ct);
            case ("COMPLETED", "FAILED"):
            case ("EXPIRED", null or "NONE" or "FAILED"):
                var expired = response.SessionStatus == "EXPIRED";
                await payments.RecordAsync(new PaymentTransaction
                {
                    PaymentId = payment.PaymentId,
                    Type = expired ? PaymentTransactionType.Cancelled : PaymentTransactionType.Failed,
                    IdempotencyKey = $"{payment.PaymentId:N}:Teya:{response.SessionStatus}",
                    Message = expired ? "Teya checkout session expired." : "Teya payment failed."
                }, ct);
                return expired ? CheckoutResult.Expired : CheckoutResult.Failed;
            case ("ACTIVE" or "PROCESSING", _):
                return CheckoutResult.Pending;
            default:
                return Invalid(payment);
        }
    }

    internal Task<CheckoutResult> WebhookAsync(OrderPayment payment, WebhookNotification notification, CancellationToken ct)
    {
        if (notification.Event != "payment.succeeded.v1" ||
            notification.Data is not { Status: "SUCCESS", Type: null or "SALE" } data || !Matches(payment, data))
            return Task.FromResult(Invalid(payment));
        return CaptureAsync(payment, data, ct);
    }

    static bool Matches(OrderPayment payment, PaymentResponse response)
        => IsHostedCheckout(payment) && response.SessionId == Guid.Parse(payment.ProviderReference!)
            && response.MerchantReference == payment.PaymentId.ToString()
            && payment.Currency != null && response.Amount != null && response.Amount.Currency == payment.Currency
            && response.Amount.Value > 0 && response.Amount.Value == payment.Amount * Amount.Scale(payment.Currency)
            && (response.StoreId == null || response.StoreId == payment.GetProviderData<TeyaHostedCheckoutSettings>()?.StoreId);

    async Task<CheckoutResult> CaptureAsync(OrderPayment payment, PaymentResponse response, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(response.TransactionId)) return Invalid(payment);
        var method = response.PaymentMethod;
        var last4 = method?.Last4;
        var result = await payments.RecordAsync(new PaymentTransaction
        {
            PaymentId = payment.PaymentId,
            Type = PaymentTransactionType.Captured,
            Amount = payment.Amount,
            TransactionId = response.TransactionId,
            AuthorizationCode = response.AuthorisationCode,
            CardBrand = method?.Brand,
            MaskedCardNumber = last4 is { Length: 4 } && last4.All(char.IsAsciiDigit) ? "****" + last4 : null,
            PaymentMethod = method?.Type,
            IdempotencyKey = LegacyPaymentBridge.CaptureKey(payment.PaymentId),
            Details =
            [
                new PaymentDetail("sessionId", "Teya session", payment.ProviderReference, true),
                new PaymentDetail("merchantReference", "Merchant reference", response.MerchantReference)
            ],
            RawData = JsonSerializer.Serialize(new
            {
                response.SessionId, response.MerchantReference, response.TransactionId, response.Amount, Status = "SUCCESS"
            }, TeyaJson.Options)
        }, ct);
        logger.LogInformation(PaymentLog.Template + " Teya sale verified. First delivery {Recorded}",
            payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId, result.Recorded);
        return CheckoutResult.Paid;
    }

    CheckoutResult Invalid(OrderPayment payment)
    {
        logger.LogWarning(PaymentLog.Template + " Teya response did not match the requested sale.",
            payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId);
        return CheckoutResult.Invalid;
    }
}
