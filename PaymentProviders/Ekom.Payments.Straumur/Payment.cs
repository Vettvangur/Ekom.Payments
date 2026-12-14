using Ekom.Payments.Helpers;
using Ekom.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace Ekom.Payments.Straumur;

/// <summary>
/// Initiate a payment request with Straumur
/// </summary>
public class Payment : IPaymentProvider
{
    internal const string _ppNodeName = "straumur";
    /// <summary>
    /// Ekom.Payments ResponseController
    /// </summary>
    const string reportPath = "/ekom/payments/straumurresponse";

    readonly ILogger<Payment> _logger;
    readonly PaymentsConfiguration _settings;
    readonly IUmbracoService _uService;
    readonly IOrderPayments _payments;
    readonly HttpContext _httpCtx;
    readonly IHttpClientFactory _httpClientFactory;
    readonly IConfiguration _config;

    /// <summary>
    /// ctor for Unit Tests
    /// </summary>
    public Payment(
        ILogger<Payment> logger,
        PaymentsConfiguration settings,
        IUmbracoService uService,
        IOrderPayments payments,
        IHttpContextAccessor httpContext,
        IHttpClientFactory httpClientFactory,
        IConfiguration config)
    {
        _logger = logger;
        _settings = settings;
        _uService = uService;
        _payments = payments;
        _httpCtx = httpContext.HttpContext ?? throw new NotSupportedException("Payment requests require an httpcontext");
        _httpClientFactory = httpClientFactory;
        _config = config;
    }

    /// <summary>
    /// Initiate a payment request with Straumur.
    /// When calling RequestAsync, always await the result.
    /// </summary>
    /// <param name="paymentSettings">Configuration object for PaymentProviders</param>
    public async Task<string> RequestAsync(PaymentSettings paymentSettings)
    {
       if (paymentSettings == null)
            throw new ArgumentNullException(nameof(paymentSettings));
        if (paymentSettings.Orders == null)
            throw new ArgumentNullException(nameof(paymentSettings.Orders));
        if (string.IsNullOrEmpty(paymentSettings.Language))
            throw new ArgumentException(nameof(paymentSettings.Language));

        try
        {
            _logger.LogInformation("Straumur Payment Request - Start. OrderNumber: {OrderNumber} OrderId: {OrderUniqueId}",
                paymentSettings.OrderNumber, paymentSettings.OrderUniqueId);

            var straumurSettings = paymentSettings.CustomSettings.ContainsKey(typeof(StraumurSettings))
                ? paymentSettings.CustomSettings[typeof(StraumurSettings)] as StraumurSettings
                : new StraumurSettings();

            _uService.PopulatePaymentProviderProperties(
                paymentSettings,
                _ppNodeName,
                straumurSettings,
                StraumurSettings.Properties);

            // Store the same rounded total we send to Straumur, including whole ISK amounts.
            var minorUnits = StraumurAmount.ToMinorUnits(
                paymentSettings.Orders.Sum(x => x.GrandTotal), paymentSettings.Currency);
            var total = StraumurAmount.FromMinorUnits(minorUnits);

            ArgumentNullException.ThrowIfNull(straumurSettings.PaymentPageUrl);
            
            if (string.IsNullOrEmpty(straumurSettings.TerminalIdentifier))
            {
                throw new ArgumentNullException(nameof(straumurSettings.TerminalIdentifier));
            }
            if (straumurSettings.CheckoutExpiresInMinutes is <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(straumurSettings.CheckoutExpiresInMinutes),
                    "Checkout expiry must be greater than zero minutes.");
            }

            var expiresAt = straumurSettings.CheckoutExpiresInMinutes is int checkoutExpiresInMinutes
                ? TruncateToMilliseconds(DateTime.UtcNow.AddMinutes(checkoutExpiresInMinutes))
                : (DateTime?)null;

            // Store the payment on the Ekom order. Straumur echoes the payment id back as the merchant reference.
            var payment = await _payments.CreateAsync(
                paymentSettings,
                _ppNodeName,
                total,
                straumurSettings,
                httpContext: _httpCtx
            ).ConfigureAwait(false);

            paymentSettings.SuccessUrl = PaymentsUriHelper.EnsureFullUri(paymentSettings.SuccessUrl, _httpCtx.Request);
            paymentSettings.SuccessUrl = PaymentsUriHelper.AddQueryString(paymentSettings.SuccessUrl, "?reference=" + payment.PaymentId);

            var cancelUrl = PaymentsUriHelper.EnsureFullUri(paymentSettings.CancelUrl, _httpCtx.Request);
            var reportUrl = paymentSettings.ReportUrl == null ? PaymentsUriHelper.EnsureFullUri(new Uri(reportPath, UriKind.Relative), _httpCtx.Request) : paymentSettings.ReportUrl;

            var items = new List<Item>();

            foreach (var lineItem in paymentSettings.Orders)
            {
                var item = new Item()
                {
                    Name = lineItem.Title,
                    Quantity = lineItem.Quantity,
                    UnitPrice = StraumurAmount.ToMinorUnits(lineItem.Price, paymentSettings.Currency),
                    Amount = StraumurAmount.ToMinorUnits(lineItem.GrandTotal, paymentSettings.Currency),
                };

                items.Add(item);
            }

            var reference = StraumurMerchantReference.Create(payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId);

            if (straumurSettings.AddOrderToReference == "true")
            {
                var referenceParts = new List<string>();
                referenceParts.AddRange(items.Select(i => i.Name));
                referenceParts.Add(reference);
                var referenceWithItems = string.Join(";", referenceParts);
                // Preserve the identifiers if optional item names exceed Straumur's 200-character limit.
                if (referenceWithItems.Length <= 200) reference = referenceWithItems;
            }

            var request = new PaymentRequest
            {
                TerminalIdentifier = straumurSettings.TerminalIdentifier,
                Reference = reference,
                Currency = paymentSettings.Currency,
                Amount = minorUnits,
                ReturnUrl = paymentSettings.SuccessUrl.ToString(),
                Culture = ParseSupportedLanguages(paymentSettings.Language),
                ExpiresAt = expiresAt,
                Items = items
            };

            if(straumurSettings.RecurringProcessingModel == RecurringProccessingModel.CardOnFile)
            {
                request = new PaymentRequest()
                {
                    TerminalIdentifier = straumurSettings.TerminalIdentifier,
                    Reference = reference,
                    Currency = paymentSettings.Currency,
                    Amount = 0,
                    ReturnUrl = paymentSettings.SuccessUrl.ToString(),
                    Culture = ParseSupportedLanguages(paymentSettings.Language),
                    ExpiresAt = expiresAt,
                    Items = items,
                    RecurringProcessingModel = RecurringProccessingModel.CardOnFile.ToString()
                };
            }
            else if(straumurSettings.RecurringProcessingModel == RecurringProccessingModel.Subscription)
            {
                request = new PaymentRequest()
                {
                    TerminalIdentifier = straumurSettings.TerminalIdentifier,
                    Reference = reference,
                    Currency = paymentSettings.Currency,
                    Amount = minorUnits,
                    ReturnUrl = paymentSettings.SuccessUrl.ToString(),
                    Culture = ParseSupportedLanguages(paymentSettings.Language),
                    ExpiresAt = expiresAt,
                    Items = items,
                    RecurringProcessingModel = RecurringProccessingModel.Subscription.ToString()
                };
            }

            request.AbandonUrl = cancelUrl.ToString();

            if (straumurSettings.UseDelayedCapture && straumurSettings.DelayedCaptureDateTime.HasValue)
            {
                var hoursUntilCapture = (int)(straumurSettings.DelayedCaptureDateTime.Value - DateTime.UtcNow).TotalHours;

                if (hoursUntilCapture > 0)
                {
                    request.CaptureHoursDelay = hoursUntilCapture;
                }
            }

            _logger.LogInformation("Straumur Payment Request - " + PaymentLog.Template + " Amount: {Total}",
                payment.OrderNumber, payment.OrderUniqueId, payment.PaymentId, total);

            var httpClient = _httpClientFactory.CreateClient();

            ArgumentException.ThrowIfNullOrEmpty(straumurSettings.ApiKey);
            
            httpClient.DefaultRequestHeaders.Add("X-API-key", straumurSettings.ApiKey);

            var responseMessage = await httpClient.PostAsJsonAsync(straumurSettings.PaymentPageUrl, request);

            var responseContent = await responseMessage.Content.ReadAsStringAsync();

            if (!responseMessage.IsSuccessStatusCode)
            {
                _logger.LogError(
                    "Straumur Payment Request returned {StatusCode}. Response: {ResponseBody}",
                    (int)responseMessage.StatusCode,
                    responseContent);
            }
            
            responseMessage.EnsureSuccessStatusCode();
            
            var response = JsonSerializer.Deserialize<PaymentRequestResponse>(responseContent);

            var cspNonce = CspHelper.GetCspNonce(_httpCtx, _config);

            return FormHelper.CreateRequest(new Dictionary<string, string?>(), response.Url, "GET", cspNonce: cspNonce);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Straumur Payment Request - Failed. OrderNumber: {OrderNumber} OrderId: {OrderUniqueId}",
                paymentSettings.OrderNumber, paymentSettings.OrderUniqueId);
            throw;
        }
    }

    private static string ParseSupportedLanguages(string language)
    {
        var parsed
            = CultureInfo.GetCultureInfo(language).TwoLetterISOLanguageName.ToUpper();

        switch (parsed)
        {
            case "IS":
                return "is";
            case "EN":
                return "en";
            default:
                return "is";
        }
    }

    private static DateTime TruncateToMilliseconds(DateTime value)
        => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMillisecond));
}
