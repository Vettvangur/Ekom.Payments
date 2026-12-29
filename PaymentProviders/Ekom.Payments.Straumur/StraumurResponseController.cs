using Ekom.Models.Payments;
using Ekom.Payments.Helpers;
using Ekom.Payments.Providers;
using Ekom.Services;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System.Data.Common;
using System.Globalization;

namespace Ekom.Payments.Straumur;

/// <summary>
/// Receives a callback from Straumur when customer completes payment.
/// Changes order status and optionally runs a custom callback provided by the application consuming this library.
/// </summary>
[Route("ekom/payments/[controller]")]
[ApiController]
public class StraumurResponseController : ControllerBase
{
    readonly ILogger _logger;
    readonly PaymentsConfiguration _settings;
    readonly IOrderPayments _payments;
    readonly IOrderService _legacyOrders;
    readonly IMailService _mailSvc;
    readonly IConfiguration? _configuration;
    readonly IDatabaseFactory? _databaseFactory;

    /// <summary>
    /// ctor
    /// </summary>
    public StraumurResponseController(
        ILogger<StraumurResponseController> logger,
        PaymentsConfiguration settings,
        IOrderPayments payments,
        IOrderService legacyOrders,
        IMailService mailSvc,
        IConfiguration? configuration = null,
        IDatabaseFactory? databaseFactory = null)
    {
        _logger = logger;
        _settings = settings;
        _payments = payments;
        _legacyOrders = legacyOrders;
        _mailSvc = mailSvc;
        _configuration = configuration;
        _databaseFactory = databaseFactory;
    }

    /// <summary>
    /// Receives Straumur's webhook for a payment event (authorization, capture, refund, ...).
    /// Verifies it and records the event on the Ekom order; Ekom updates the payment status and completes the checkout.
    /// </summary>
    [ApiExplorerSettings(IgnoreApi = true)]
    [HttpGet, HttpPost]
    [Route("")]
    public async Task<IActionResult> Post([FromBody]Response straumurResp)
    {
        if (straumurResp == null || !ModelState.IsValid)
        {
            _logger.LogDebug("Straumur Payment Response - Invalid model state");

            return BadRequest();
        }

        OrderPayment? payment = null;
        var orderHint = StraumurMerchantReference.ReadOrderHint(straumurResp.MerchantReference);

        try
        {
            if (!TryGetPaymentId(straumurResp.MerchantReference, out var paymentId))
                return await ReceiveUnmatchedAsync(straumurResp, null);

            _logger.LogInformation("Straumur Payment Response - Start. PaymentId: {PaymentId}", paymentId);
            payment = await _payments.GetAsync(paymentId);
            if (payment == null)
            {
                // Importing a paid legacy row can complete an order. Verify its ownership and signature first.
                var legacy = await _legacyOrders.GetByPaymentIdAsync(paymentId);
                if (legacy == null || legacy.UniqueId != paymentId)
                    return await ReceiveUnmatchedAsync(straumurResp, paymentId);

                if (!PaymentRowGuard.TryGetProvider(legacy, out var provider))
                {
                    _logger.LogError("Straumur Payment Response - Invalid legacy provider data. PaymentId: {PaymentId}", paymentId);
                    return StatusCode(503);
                }
                if (provider != null && !string.Equals(provider, Payment._ppNodeName, StringComparison.OrdinalIgnoreCase))
                    return await ReceiveUnmatchedAsync(straumurResp, paymentId);

                var stored = JsonConvert.DeserializeObject<StraumurSettings>(legacy.EkomPaymentProviderData!);
                if (stored == null || string.IsNullOrWhiteSpace(stored.HmacKey))
                {
                    _logger.LogError("Straumur Payment Response - Missing legacy HMAC key. PaymentId: {PaymentId}", paymentId);
                    return StatusCode(503);
                }
                if (!HasValidSignature(stored, straumurResp, provider != null, () => legacy.EkomPaymentSettings))
                {
                    _logger.LogWarning("Straumur Payment Response - Invalid legacy signature. PaymentId: {PaymentId}", paymentId);
                    return StatusCode(403);
                }

                payment = await LegacyPaymentBridge.GetOrImportAsync(_payments, _legacyOrders, paymentId);
                if (payment == null)
                    return StatusCode(503);
            }

            if (!PaymentRowGuard.BelongsTo(payment, Payment._ppNodeName))
                return await ReceiveUnmatchedAsync(straumurResp, paymentId);

            using var scope = PaymentLog.BeginScope(_logger, payment);

            var straumurSettings = payment.GetProviderData<StraumurSettings>();

            // A webhook that cannot be verified says nothing about the payment: it is logged, never recorded.
            if (straumurSettings == null || string.IsNullOrWhiteSpace(straumurSettings.HmacKey))
            {
                _logger.LogError(
                    "Straumur Payment Response - No Straumur HMAC key, unable to verify. " + PaymentLog.Template,
                    payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId);

                return StatusCode(503);
            }

            if (!HasValidSignature(straumurSettings, straumurResp, payment.BelongsTo(Payment._ppNodeName), payment.GetPaymentSettings))
            {
                _logger.LogError(
                    "Straumur Payment Response - Failed signature verification. " + PaymentLog.Template,
                    payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId);

                return StatusCode(403);
            }

            var eventType = straumurResp.AdditionalData?.EventType ?? PaymentEvent.Authorization;
            var transaction = ToTransaction(payment, straumurSettings, straumurResp, eventType);

            if (transaction == null)
            {
                _logger.LogInformation(
                    "Straumur Payment Response - {StraumurEvent} needs no record. " + PaymentLog.Template,
                    eventType, payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId);

                return Ok();
            }

            // Older requests may have stored a fractional ISK total. The signed amount
            // also matters when a delayed capture is smaller than the authorization.
            if (transaction.Type != PaymentTransactionType.Failed
                && eventType is PaymentEvent.Authorization or PaymentEvent.Capture)
            {
                if (!string.Equals(straumurResp.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase)
                    || !int.TryParse(straumurResp.Amount, NumberStyles.None, CultureInfo.InvariantCulture, out var minorUnits)
                    || minorUnits <= 0)
                {
                    _logger.LogWarning(
                        "Straumur Payment Response - Invalid amount or currency for {StraumurEvent}. " + PaymentLog.Template,
                        eventType, payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId);
                    return BadRequest();
                }

                transaction = transaction with { Amount = StraumurAmount.FromMinorUnits(minorUnits) };
            }

            var result = await _payments.RecordAsync(transaction);

            _logger.LogInformation(
                "Straumur Payment Response - {StraumurEvent} recorded as {PaymentEvent}. " + PaymentLog.Template + " FirstDelivery: {Recorded}",
                eventType, transaction.Type, payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId, result.Recorded);

            return transaction.Type == PaymentTransactionType.Failed ? Ok("Payment not Valid") : Ok();
        }
        catch (Exception ex)
        {
            var orderNumber = payment != null ? payment.OrderNumber : orderHint.OrderNumber;
            var orderId = payment != null ? payment.OrderUniqueId : orderHint.OrderId;
            var orderSource = payment != null ? "Stored payment" : "Unverified merchant reference";
            var orderLabel = !string.IsNullOrWhiteSpace(orderNumber) ? orderNumber : orderId?.ToString() ?? "unknown";
            var paymentLabel = TryGetPaymentId(straumurResp.MerchantReference, out var failedPaymentId) ? failedPaymentId.ToString() : "unknown";
            var hintLabel = payment == null && orderLabel != "unknown" ? " (unverified reference)" : string.Empty;

            _logger.LogError(ex,
                "Straumur Payment Response - Failed. OrderNumber: {OrderNumber} OrderId: {OrderUniqueId} PaymentReference: {PaymentReference} OrderContextSource: {OrderContextSource}",
                orderNumber, orderId, straumurResp.MerchantReference, orderSource);

            if (_settings.SendEmailAlerts)
            {
                var details = $"Order number: {orderNumber ?? "unknown"}\nOrder ID: {orderId?.ToString() ?? "unknown"}\nOrder context: {orderSource}";
                if (orderLabel == "unknown")
                    details += "\nThis older reference contains no order details. Search the payment request logs using the payment reference below.";

                await _mailSvc.SendAsync(new System.Net.Mail.MailMessage
                {
                    Subject = $"Straumur Payment Response - Failed. Order {orderLabel}{hintLabel}, payment {paymentLabel}",
                    Body = "<p>Straumur Payment Response - Failed</p><pre>" +
                        System.Net.WebUtility.HtmlEncode(details + "\n" + HttpContext.Request.GetDisplayUrl() + "\n" + ex + "\n" + Sanitized(straumurResp)) + "</pre>",
                    IsBodyHtml = true,
                });
            }

            if (ex is DbException or TimeoutException)
                return StatusCode(503);

            throw;
        }
    }

    async Task<IActionResult> ReceiveUnmatchedAsync(Response response, Guid? paymentId)
    {
        // No checkout can identify a shop here. Never try arbitrary provider keys or use an order hint.
        var key = _configuration?[$"Ekom:Payments:{Payment._ppNodeName}:hmacKey"];
        if (string.IsNullOrWhiteSpace(key))
        {
            _logger.LogError("Straumur Payment Response - Missing webhook key for unmatched payment. PaymentId: {PaymentId}", paymentId);
            return StatusCode(503);
        }

        if (!MatchesSignature(response, key))
        {
            _logger.LogWarning("Straumur Payment Response - Invalid signature for unmatched payment. PaymentId: {PaymentId}", paymentId);
            return StatusCode(403);
        }

        if (string.IsNullOrWhiteSpace(response.PayfacReference))
            return BadRequest();

        try
        {
            if (_databaseFactory == null)
                throw new InvalidOperationException("Straumur webhook storage is unavailable.");

            await UnmatchedWebhook.SaveAsync(_databaseFactory, paymentId, response);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Straumur Payment Response - Unable to save unmatched webhook. PaymentId: {PaymentId} PayfacReference: {PayfacReference}",
                paymentId, response.PayfacReference);
            return StatusCode(503);
        }

        _logger.LogWarning(
            "Straumur Payment Response - Unmatched webhook saved for review. PaymentId: {PaymentId} PayfacReference: {PayfacReference} Event: {StraumurEvent}",
            paymentId, response.PayfacReference, response.AdditionalData?.EventType);
        return Ok();
    }

    // A later event (e.g. a refund) can be signed after the webhook key has rotated.
    // Only use the current key for the same provider and configuration as checkout.
    bool HasValidSignature(StraumurSettings stored, Response response, bool stamped, Func<PaymentSettings?> getSettings)
    {
        if (MatchesSignature(response, stored.HmacKey))
            return true;

        if (_configuration == null || !stamped)
            return false;

        var settings = getSettings();
        if (settings == null)
            return false;

        var alias = string.IsNullOrEmpty(settings.ConfigurationKey) ? Payment._ppNodeName : settings.ConfigurationKey;
        var section = _configuration.GetSection($"Ekom:Payments:{alias}");
        var terminal = section["terminalIdentifier"];
        if (!string.IsNullOrEmpty(terminal) && !string.Equals(terminal, stored.TerminalIdentifier, StringComparison.Ordinal))
            return false;

        var key = section["hmacKey"];
        return !string.Equals(key, stored.HmacKey, StringComparison.OrdinalIgnoreCase) && MatchesSignature(response, key);
    }

    static bool MatchesSignature(Response response, string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length % 2 != 0 || !key.All(Uri.IsHexDigit))
            return false;

        var expected = StraumurResponseHelper.GetHmacSignature(key, response);
        return PaymentRowGuard.SignatureEquals(response.HmacSignature, expected, ignoreCase: false);
    }

    /// <summary>
    /// Translates a verified Straumur event into what is recorded on the order. Null when nothing is recorded.
    /// </summary>
    internal static PaymentTransaction? ToTransaction(
        OrderPayment payment, StraumurSettings settings, Response response, PaymentEvent eventType)
    {
        var details = response.AdditionalData;
        var transaction = new PaymentTransaction
        {
            PaymentId = payment.PaymentId,
            Type = PaymentTransactionType.Captured,
            Amount = payment.Amount,
            TransactionId = response.PayfacReference,
            AuthorizationCode = details?.AuthCode,
            MaskedCardNumber = details?.CardNumber ?? details?.CardSummary,
            PaymentMethod = details?.PaymentMethod,
            Details =
            [
                new PaymentDetail("event", "Straumur event", eventType.ToString()),
                new PaymentDetail("checkoutReference", "Checkout reference", response.CheckoutReference, true),
                new PaymentDetail("threeDAuthenticated", "3-D Secure", details?.ThreeDAuthenticated),
                new PaymentDetail("cardUsage", "Card usage", details?.CardUsage),
            ],
            RawData = Sanitized(response),
        };

        // Straumur declined or could not complete the payment. This is a verified answer from the gateway.
        if (string.Equals(response.Success, "false", StringComparison.OrdinalIgnoreCase))
        {
            return eventType is PaymentEvent.Authorization or PaymentEvent.Capture
                ? transaction with { Type = PaymentTransactionType.Failed, Message = response.Reason ?? "Payment was not successful" }
                : null;
        }

        var recurring = settings.RecurringProcessingModel is RecurringProccessingModel.Subscription or RecurringProccessingModel.CardOnFile;

        switch (eventType)
        {
            case PaymentEvent.Authorization:
                // Recurring payments are confirmed by the event that follows the authorization.
                if (recurring) return null;

                // With delayed capture the money is only reserved now and captured later.
                if (settings.UseDelayedCapture)
                    return transaction with { Type = PaymentTransactionType.Authorized };

                // Otherwise Straumur captures straight away: the authorization is the payment, as before.
                return transaction with { IdempotencyKey = LegacyPaymentBridge.CaptureKey(payment.PaymentId) };

            case PaymentEvent.Capture:
            case PaymentEvent.Tokenization:
                return transaction with { IdempotencyKey = LegacyPaymentBridge.CaptureKey(payment.PaymentId) };

            case PaymentEvent.Refund:
                // Verify the original signed amount first. Ekom stores the magnitude of a refund.
                if (!decimal.TryParse(response.Amount, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minorUnits)
                    || minorUnits == 0)
                    return null;

                return transaction with
                {
                    Type = PaymentTransactionType.Refunded,
                    Amount = StraumurAmount.FromMinorUnits(Math.Abs(minorUnits)),
                    Message = response.Reason,
                };

            default:
                return null;
        }
    }

    /// <summary>Both old and order-aware references end with the payment ID.</summary>
    static bool TryGetPaymentId(string? merchantReference, out Guid paymentId)
    {
        paymentId = Guid.Empty;
        if (merchantReference == null) return false;

        return Guid.TryParse(merchantReference, out paymentId)
            || Guid.TryParse(merchantReference.Split(';').LastOrDefault(), out paymentId);
    }

    /// <summary>The webhook without its signature and card token.</summary>
    static string Sanitized(Response response) => JsonConvert.SerializeObject(new
    {
        response.CheckoutReference,
        response.PayfacReference,
        response.MerchantReference,
        response.Amount,
        response.Currency,
        response.Reason,
        response.Success,
        AdditionalData = response.AdditionalData == null ? null : new
        {
            EventType = response.AdditionalData.EventType.ToString(),
            response.AdditionalData.CardUsage,
            response.AdditionalData.CardNumber,
            response.AdditionalData.ThreeDAuthenticated,
            response.AdditionalData.OriginalPayfacReference,
            response.AdditionalData.PaymentMethod,
            response.AdditionalData.CardSummary,
            response.AdditionalData.AuthCode,
            response.AdditionalData.CardExpiryDate,
        },
    });
}
