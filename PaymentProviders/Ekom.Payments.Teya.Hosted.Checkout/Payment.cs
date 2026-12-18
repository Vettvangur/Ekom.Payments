using Ekom.Payments.Helpers;
using Ekom.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json;

namespace Ekom.Payments.Teya.Hosted.Checkout;

sealed class Payment(ILogger<Payment> logger, IUmbracoService umbraco, IOrderPayments payments,
    IHttpContextAccessor context, IConfiguration configuration, TeyaApiClient api, IMemoryCache cache) : IPaymentProvider
{
    internal const string _ppNodeName = "teyaHostedCheckout";
    static readonly string[] Languages = ["en-GB", "hu-HU", "is-IS", "cs-CZ", "hr-HR", "sk-SK", "pt-PT",
        "pt-BR", "de-DE", "es-ES", "fr-FR", "it-IT", "pl-PL"];

    public async Task<string> RequestAsync(PaymentSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(settings.Orders);
        var http = context.HttpContext ?? throw new InvalidOperationException("Hosted Checkout requires an HTTP request.");
        using var scope = PaymentLog.BeginScope(logger, settings, _ppNodeName);
        var id = Guid.NewGuid();
        settings.CustomSettings.TryGetValue(typeof(TeyaHostedCheckoutSettings), out var custom);
        var options = (custom as TeyaHostedCheckoutSettings)?.Copy() ?? new();
        var hasOverrides = options.ClientId != null || options.ClientSecret != null
            || options.StoreId != null || options.TestMode != null;
        umbraco.PopulatePaymentProviderProperties(settings, _ppNodeName, options, TeyaHostedCheckoutSettings.Properties);
        options.Validate();

        var request = BuildRequest(settings, options, id, http.Request);
        var total = request.Amount.Value / (decimal)Amount.Scale(request.Amount.Currency);
        var session = await api.CreateAsync(options, request, http.RequestAborted);
        ValidateSession(session, options.TestMode == true);
        await payments.CreateAsync(settings, _ppNodeName, total, options, session.SessionId.ToString(), http, id,
            ct: http.RequestAborted);
        if (hasOverrides)
        {
            // Only code-supplied credentials need a bridge to the next request. Never write them to a payment row.
            cache.Set((_ppNodeName, id), (options.ClientId!, options.ClientSecret!), TimeSpan.FromHours(24));
        }
        logger.LogInformation(PaymentLog.Template + " Teya checkout session created.",
            settings.OrderNumber, settings.OrderUniqueId, id);
        return Redirect(session.SessionUrl, CspHelper.GetCspNonce(http, configuration));
    }

    static void ValidateSession(CreatedSession session, bool testMode)
    {
        if (session.SessionId == Guid.Empty || session.SessionStatus is not (null or "ACTIVE")
            || !Uri.TryCreate(session.SessionUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps
            || !url.IsDefaultPort || url.UserInfo.Length != 0
            || !(url.Host.EndsWith(".teya.com", StringComparison.OrdinalIgnoreCase)
                || testMode && url.Host.EndsWith(".teya.xyz", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Invalid Teya checkout session or redirect URL.");
    }

    static string Redirect(string sessionUrl, string? nonce)
    {
        var attribute = nonce == null ? "" : $" nonce=\"{WebUtility.HtmlEncode(nonce)}\"";
        return $"<script{attribute}>window.location.href = {JsonSerializer.Serialize(sessionUrl)};</script>"
            + $"<noscript><a href=\"{WebUtility.HtmlEncode(sessionUrl)}\">Continue to payment</a></noscript>";
    }

    static CheckoutSessionRequest BuildRequest(PaymentSettings settings, TeyaHostedCheckoutSettings options, Guid id, HttpRequest http)
    {
        var currency = settings.Currency?.Trim().ToUpperInvariant();
        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetterUpper))
            throw new ArgumentException("Expected a three-letter currency code.", nameof(settings));
        settings.Currency = currency;
        var scale = Amount.Scale(currency);
        var lines = settings.Orders.ToArray();
        var value = Amount.MinorUnits(lines.Sum(line => line.GrandTotal), scale);
        var total = value / (decimal)scale;
        if (value <= 0 || total != decimal.Round(total, 2))
            throw new ArgumentException("Expected a positive sale representable in Ekom's payment amount.", nameof(settings));

        settings.SuccessUrl = FullUrl(settings.SuccessUrl);
        settings.CancelUrl = FullUrl(settings.CancelUrl);
        settings.ErrorUrl = FullUrl(settings.ErrorUrl);
        var returnUrl = new Uri($"{http.Scheme}://{http.Host}{http.PathBase}/ekom/payments/teyahostedcheckout/return?reference={id}");
        return new CheckoutSessionRequest(options.StoreId!, id, new Amount(currency, value),
            returnUrl.AbsoluteUri,
            QueryHelpers.AddQueryString(settings.CancelUrl.AbsoluteUri, "paymentError", "cancelPayment"),
            QueryHelpers.AddQueryString(settings.ErrorUrl.AbsoluteUri, "paymentError", "errorPayment"),
            options.SkipReceiptPage == false ? "SHOW_SUCCESS_PAGE" : "REDIRECT",
            Language(settings.Language), CustomerDetails(settings.CustomerInfo),
            options.SendLineItems == false ? null : Items(lines, scale, value),
            string.IsNullOrWhiteSpace(settings.OrderNumber) ? null : new() { ["order_number"] = settings.OrderNumber });

        Uri FullUrl(Uri uri)
        {
            ArgumentNullException.ThrowIfNull(uri);
            var full = PaymentsUriHelper.EnsureFullUri(uri, http);
            if (full.Scheme is not ("http" or "https"))
                throw new ArgumentException("Expected an HTTP or HTTPS shop URL.", nameof(uri));
            return full;
        }
    }

    static string? Language(string? culture)
    {
        var tag = culture?.Replace('_', '-');
        return Languages.FirstOrDefault(x => x.Equals(tag, StringComparison.OrdinalIgnoreCase))
            ?? Languages.FirstOrDefault(x => x[..2].Equals(tag?.Split('-')[0], StringComparison.OrdinalIgnoreCase));
    }

    static Customer? CustomerDetails(CustomerInfo? customer)
    {
        if (customer == null) return null;
        var phone = customer.PhoneNumber;
        if (phone is not { Length: >= 3 and <= 16 } || phone[0] != '+' || phone[1] == '0' || !phone[1..].All(char.IsAsciiDigit))
            phone = null;
        return new Customer(customer.Name, customer.Email, phone);
    }

    static LineItem[]? Items(OrderItem[] orders, int scale, long total)
    {
        var items = new List<LineItem>();
        foreach (var order in orders)
        {
            if (string.IsNullOrWhiteSpace(order.Title)) return null;
            var line = Amount.MinorUnits(order.GrandTotal, scale);
            // A discounted or fractional line may have no exact integer unit price.
            var quantity = order.Quantity is >= 1 and <= int.MaxValue && order.Quantity == decimal.Truncate(order.Quantity)
                && line % (int)order.Quantity == 0 ? (int)order.Quantity : 1;
            items.Add(new LineItem(order.Title, quantity, line / quantity));
        }
        return items.Sum(i => i.Quantity * i.UnitPrice) == total ? items.ToArray() : null;
    }
}
