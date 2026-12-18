using Ekom.Models.Payments;
using Ekom.Payments.Teya.Hosted.Checkout;
using Ekom.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;
using HostedPayment = Ekom.Payments.Teya.Hosted.Checkout.Payment;

namespace Ekom.Payments.Tests;

public sealed class TeyaHostedCheckoutTests : IDisposable
{
    readonly ProviderTestSite _site = new();
    readonly Gateway _gateway = new();
    readonly RSA _key = RSA.Create(2048);
    readonly ServiceProvider _services;
    readonly TeyaHostedCheckoutSettings _options;

    public TeyaHostedCheckoutTests()
    {
        _options = new()
        {
            StoreId = Guid.NewGuid().ToString(), TestMode = true, WebhookPublicKey = _key.ExportSubjectPublicKeyInfoPem(),
            ClientId = "private-client", ClientSecret = "private-secret"
        };
        _site.ProviderNode = obj =>
        {
            var settings = Assert.IsType<TeyaHostedCheckoutSettings>(obj);
            settings.ClientId ??= _options.ClientId;
            settings.ClientSecret ??= _options.ClientSecret;
            settings.StoreId ??= _options.StoreId;
            settings.TestMode ??= _options.TestMode;
            settings.WebhookPublicKey ??= _options.WebhookPublicKey;
        };
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IUmbracoService>(_site);
        services.AddSingleton<IHttpContextAccessor>(_site);
        services.AddSingleton<IOrderPayments>(_site.Payments);
        services.AddSingleton<IPaymentExecutionContext>(_ => new PaymentContext());
        new TeyaHostedCheckoutModule().ConfigureServices(services, configuration);
        services.AddSingleton<IHttpClientFactory>(_gateway);
        services.AddTransient<HostedPayment>();
        services.AddTransient<TeyaHostedCheckoutController>();
        _services = services.BuildServiceProvider(validateScopes: true);
    }

    HostedPayment Provider => _services.GetRequiredService<HostedPayment>();
    TeyaHostedCheckoutController Controller => ProviderTestSite.WithRequest(_services.GetRequiredService<TeyaHostedCheckoutController>());
    OrderPayment Payment => Assert.Single(_site.Payments.Payments);

    [Theory]
    [InlineData("ISK", 15990, 15990, 15990)]
    [InlineData("ISK", 100.5, 101, 101)]
    [InlineData("EUR", 54.43, 5443, 54.43)]
    [InlineData("usd", 100, 10000, 100)]
    [InlineData("GBP", 12.50, 1250, 12.50)]
    [InlineData("KWD", 12.50, 12500, 12.50)]
    public async Task CheckoutUsesMinorUnitsAndPersistsOnlyTheRequestedAmount(string currency, decimal total, long minor, decimal stored)
    {
        var settings = _site.Settings(total);
        settings.Currency = currency;
        settings.CustomerInfo = new CustomerInfo { Name = "Eva", Email = "eva@example.org", PhoneNumber = "+3545555555", NationalRegistryId = "excluded-id" };
        _site.HttpContext!.Items["CspNonce"] = "abc";
        var html = await Provider.RequestAsync(settings);
        var sale = _gateway.Sale;
        Assert.Equal("teyaHostedCheckout", Payment.ProviderType);
        Assert.Equal(_gateway.Session.ToString(), Payment.ProviderReference);
        Assert.Equal(stored, Payment.Amount);
        Assert.Equal("SALE", sale["type"]!.ToString());
        Assert.Equal(_options.StoreId, sale["store_id"]!.ToString());
        Assert.Equal(minor, sale["amount"]!["value"]!.GetValue<long>());
        Assert.Equal(currency.ToUpperInvariant(), sale["amount"]!["currency"]!.ToString());
        Assert.Equal(minor, sale["line_items"]![0]!["unit_price"]!.GetValue<long>());
        Assert.Equal("is-IS", sale["language"]!.ToString());
        Assert.Equal("REDIRECT", sale["post_success_payment"]!.ToString());
        Assert.Equal("+3545555555", sale["customer"]!["phone_number"]!.ToString());
        Assert.DoesNotContain("excluded-id", sale.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(Payment.PaymentId.ToString(), sale["merchant_reference"]!.ToString());
        Assert.Equal("https://shop.example/ekom/payments/teyahostedcheckout/return?reference=" + Payment.PaymentId, sale["success_url"]!.ToString());
        Assert.Contains("cancelPayment", sale["cancel_url"]!.ToString(), StringComparison.Ordinal);
        Assert.Contains("errorPayment", sale["failure_url"]!.ToString(), StringComparison.Ordinal);
        Assert.Contains("nonce=\"abc\"", html, StringComparison.Ordinal);
        Assert.Contains(_gateway.Url, html, StringComparison.Ordinal);
        Assert.DoesNotContain("private-", Payment.ProviderData + Payment.Settings + html, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", Payment.ProviderData + Payment.Settings + html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnbalancedRoundedLinesAndUnsupportedLocaleAreOmitted()
    {
        var settings = _site.Settings(1);
        settings.Language = "da-DK";
        settings.Orders = [new() { Title = "A", GrandTotal = 1.4m }, new() { Title = "B", GrandTotal = 1.4m }];
        await Provider.RequestAsync(settings);
        Assert.Null(_gateway.Sale["line_items"]);
        Assert.Null(_gateway.Sale["language"]);
        Assert.Equal(3m, Payment.Amount);
    }

    [Fact]
    public async Task MissingCredentialsOrInvalidPublicKeyFailBeforePayment()
    {
        _options.ClientSecret = null;
        await Assert.ThrowsAsync<ArgumentNullException>(() => Provider.RequestAsync(_site.Settings(1)));
        _options.ClientSecret = "private-secret";
        _options.WebhookPublicKey = "invalid";
        await Assert.ThrowsAsync<ArgumentException>(() => Provider.RequestAsync(_site.Settings(1)));
        Assert.Empty(_site.Payments.Payments);
        Assert.Empty(_gateway.AuthHosts);
    }

    [Fact]
    public async Task FluentOverridesWorkAcrossRequestsWithoutPersistingCredentials()
    {
        var settings = _site.Settings(100);
        _options.SendLineItems = false;
        _options.SkipReceiptPage = false;
        settings.SetTeyaHostedCheckoutSettings(_options);
        await Provider.RequestAsync(settings);
        Assert.Null(_gateway.Sale["line_items"]);
        Assert.Equal("SHOW_SUCCESS_PAGE", _gateway.Sale["post_success_payment"]!.ToString());
        Assert.DoesNotContain("private-", Payment.Settings + Payment.ProviderData, StringComparison.Ordinal);
        _site.ProviderNode = _ => throw new InvalidOperationException();
        Assert.IsType<RedirectResult>(await Controller.Return(Payment.PaymentId, default));
        Assert.Single(_site.Payments.Captures(Payment.PaymentId));
    }

    [Fact]
    public async Task ChangingEnvironmentNeverSendsNewCredentialsToTheOldStore()
    {
        await Provider.RequestAsync(_site.Settings(100));
        _options.TestMode = false;
        _options.ClientId = "production";
        Assert.IsType<ContentResult>(await Controller.Return(Payment.PaymentId, default));
        Assert.Single(_gateway.AuthHosts);
        Assert.Equal(0, _gateway.Lookups);
        Assert.Empty(_site.Payments.Recorded);
        Assert.IsType<OkResult>(await PostAsync());
    }

    [Fact]
    public async Task InvalidNotificationsNeverRecordPayment()
    {
        await Provider.RequestAsync(_site.Settings(100));
        Assert.IsType<BadRequestResult>(await Controller.Webhook(default));
        Assert.IsType<BadRequestResult>(await PostAsync(eventName: "payment.failed.v1"));
        Assert.IsType<BadRequestResult>(await PostAsync(status: "FAILED"));
        using var otherKey = RSA.Create(2048);
        Assert.IsType<BadRequestResult>(await PostAsync(signingKey: otherKey));
        Assert.Empty(_site.Payments.Recorded);
    }

    [Fact]
    public async Task LookupOutageLeavesPaymentOpenForSignedWebhook()
    {
        await Provider.RequestAsync(_site.Settings(100));
        _gateway.LookupUnavailable = true;
        Assert.IsType<ContentResult>(await Controller.Return(Payment.PaymentId, default));
        Assert.Empty(_site.Payments.Recorded);
        Assert.IsType<OkResult>(await PostAsync());
        Assert.Single(_site.Payments.Captures(Payment.PaymentId));
    }

    [Fact]
    public async Task UntrustedCheckoutUrlStoresNothing()
    {
        _gateway.Url = "https://checkout.teya.com.example.org/pay";
        await Assert.ThrowsAsync<InvalidDataException>(() => Provider.RequestAsync(_site.Settings(100)));
        Assert.Empty(_site.Payments.Payments);
    }

    [Fact]
    public async Task TokenRefreshAndTransientRetryReuseTheOriginalRequest()
    {
        _gateway.Errors.Enqueue(HttpStatusCode.Unauthorized);
        _gateway.Errors.Enqueue(HttpStatusCode.BadGateway);
        await Provider.RequestAsync(_site.Settings(100));
        Assert.Equal(2, _gateway.AuthHosts.Count);
        Assert.Equal(3, _gateway.Requests.Count);
        Assert.Single(_gateway.Requests.Distinct());
        Assert.Equal(Payment.PaymentId.ToString(), _gateway.Requests[0].Key);
        Assert.Equal("Bearer secret-token2", _gateway.Authorization);
    }

    [Fact]
    public async Task TokensAreScopedToEnvironmentStoreAndClient()
    {
        await Provider.RequestAsync(_site.Settings(100));
        await Provider.RequestAsync(_site.Settings(200));
        Assert.Single(_gateway.AuthHosts);
        _options.TestMode = false;
        await Provider.RequestAsync(_site.Settings(300));
        _options.StoreId = Guid.NewGuid().ToString();
        await Provider.RequestAsync(_site.Settings(400));
        _options.ClientId = "other";
        await Provider.RequestAsync(_site.Settings(500));
        Assert.Equal(new[] { "id.teya.xyz", "id.teya.com", "id.teya.com", "id.teya.com" }, _gateway.AuthHosts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothDeliveryOrdersAndRetriesCaptureOnce(bool webhookFirst)
    {
        await Provider.RequestAsync(_site.Settings(100));
        if (webhookFirst) Assert.IsType<OkResult>(await PostAsync());
        var redirect = Assert.IsType<RedirectResult>(await Controller.Return(Payment.PaymentId, default));
        Assert.Contains("orderId=" + _site.OrderId, redirect.Url, StringComparison.Ordinal);
        Assert.Contains("reference=" + Payment.PaymentId, redirect.Url, StringComparison.Ordinal);
        Assert.IsType<OkResult>(await PostAsync());
        Assert.IsType<OkResult>(await PostAsync());
        var capture = Assert.Single(_site.Payments.Recorded);
        Assert.Equal(PaymentTransactionType.Captured, capture.Type);
        Assert.Equal("tr_123", capture.TransactionId);
        Assert.Equal(LegacyPaymentBridge.CaptureKey(Payment.PaymentId), capture.IdempotencyKey);
        Assert.DoesNotContain("secret-token", capture.RawData, StringComparison.Ordinal);
        Assert.DoesNotContain("signature", capture.RawData, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebhookAloneCompletesWithoutOAuthAndRejectsTampering()
    {
        await Provider.RequestAsync(_site.Settings(100));
        _site.ProviderNode = _ => throw new InvalidOperationException();
        Assert.IsType<BadRequestResult>(await PostAsync(tamper: true));
        Assert.IsType<BadRequestResult>(await PostAsync(signature: "bad signature"));
        Assert.Empty(_site.Payments.Recorded);
        Assert.IsType<OkResult>(await PostAsync());
        var capture = Assert.Single(_site.Payments.Recorded);
        Assert.Equal("****4242", capture.MaskedCardNumber);
        Assert.Equal("VISA", capture.CardBrand);
        Assert.Equal("1234", capture.AuthorizationCode);
        Assert.Equal("CARD", capture.PaymentMethod);
        Assert.Equal(0, _gateway.Lookups);
    }

    [Theory]
    [InlineData("session_id", "1d98f189-309e-4381-b66c-5b77b8985598")]
    [InlineData("merchant_reference", "f1137b40-f6f3-4b36-bfc3-fc5b51d693d1")]
    [InlineData("currency", "EUR")]
    [InlineData("value", "1")]
    [InlineData("transaction_id", "")]
    [InlineData("type", "PRE_AUTHORISATION")]
    [InlineData("store_id", "other")]
    public async Task MismatchedGatewayResponsesRecordNothing(string field, string value)
    {
        await Provider.RequestAsync(_site.Settings(100));
        var response = _gateway.Response;
        if (field == "currency") response["amount"]!["currency"] = value;
        else if (field == "value") response["amount"]!["value"] = 1;
        else response[field] = value;
        _gateway.Modified = response;
        Assert.IsType<BadRequestResult>(await PostAsync());
        Assert.IsNotType<RedirectResult>(await Controller.Return(Payment.PaymentId, default));
        Assert.Empty(_site.Payments.Recorded);
    }

    [Fact]
    public async Task AnotherProviderCannotBeConfirmed()
    {
        await Provider.RequestAsync(_site.Settings(100));
        Payment.ProviderType = "borgun";
        Assert.IsType<BadRequestResult>(await PostAsync());
        Assert.IsType<NotFoundResult>(await Controller.Return(Payment.PaymentId, default));
        Assert.Empty(_site.Payments.Recorded);
        Assert.Equal(0, _gateway.Lookups);
    }

    [Theory]
    [InlineData("PROCESSING", "SUCCESS", null)]
    [InlineData("ACTIVE", "FAILED", null)]
    [InlineData("EXPIRED", "NONE", PaymentTransactionType.Cancelled)]
    [InlineData("COMPLETED", "FAILED", PaymentTransactionType.Failed)]
    public async Task ReturnOnlyRecordsVerifiedFinalStates(string session, string status, PaymentTransactionType? expected)
    {
        await Provider.RequestAsync(_site.Settings(100));
        var response = _gateway.Response;
        response["session_status"] = session;
        response["payment_status"] = status;
        _gateway.Modified = response;
        var result = await Controller.Return(Payment.PaymentId, default);
        if (expected == null)
        {
            Assert.IsType<ContentResult>(result);
            Assert.Empty(_site.Payments.Recorded);
        }
        else
        {
            Assert.Contains("paymentError", Assert.IsType<RedirectResult>(result).Url, StringComparison.Ordinal);
            Assert.Equal(expected, Assert.Single(_site.Payments.Recorded).Type);
        }
    }

    [Fact]
    public async Task FailedStorageIsRetriedWithoutLosingTheCapture()
    {
        await Provider.RequestAsync(_site.Settings(100));
        _site.Payments.RecordFailures.Enqueue(new InvalidOperationException());
        await Assert.ThrowsAsync<InvalidOperationException>(() => PostAsync());
        Assert.Empty(_site.Payments.Recorded);
        Assert.IsType<OkResult>(await PostAsync());
        Assert.Single(_site.Payments.Recorded);
    }

    [Fact]
    public async Task RecoveryFindsUnfinishedPaymentsWithoutABrowserOrWebhook()
    {
        await Provider.RequestAsync(_site.Settings(100));
        var worker = _services.GetServices<IHostedService>().OfType<TeyaReconciliationService>().Single();
        await worker.ReconcileAsync(default);
        Assert.Empty(_site.Payments.Recorded);
        Payment.CreatedUtc = DateTime.UtcNow.AddMinutes(-10);
        await worker.ReconcileAsync(default);
        await worker.ReconcileAsync(default);
        Assert.Single(_site.Payments.Captures(Payment.PaymentId));
        Assert.Equal(1, _gateway.Lookups);
    }

    Task<IActionResult> PostAsync(bool tamper = false, string? signature = null, RSA? signingKey = null,
        string eventName = "payment.succeeded.v1", string status = "SUCCESS")
    {
        var data = _gateway.Response;
        data.Remove("session_status");
        data.Remove("payment_status");
        if (data["type"]?.ToString() == "SALE") data.Remove("type");
        data["status"] = status;
        var json = new JsonObject { ["event"] = eventName, ["data"] = data }.ToJsonString();
        var signed = Encoding.UTF8.GetBytes(json);
        var controller = Controller;
        controller.Request.Headers["x-teya-signature"] = signature ?? Convert.ToBase64String(
            (signingKey ?? _key).SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        controller.Request.Body = new MemoryStream(tamper ? Encoding.UTF8.GetBytes(json + " ") : signed);
        return controller.Webhook(default);
    }

    public void Dispose()
    {
        _services.Dispose();
        _gateway.Dispose();
        _key.Dispose();
    }

    sealed class PaymentContext : IPaymentExecutionContext, IDisposable
    {
        public IDisposable EnsureContext() => this;
        public void Dispose() { }
    }

    sealed class Gateway : HttpMessageHandler, IHttpClientFactory
    {
        public readonly Guid Session = Guid.NewGuid();
        public string Url = "https://checkout.teya.com/session/123?abc=123";
        public readonly List<string> AuthHosts = [];
        public readonly List<(string Key, string Body)> Requests = [];
        public readonly Queue<HttpStatusCode> Errors = [];
        public string? Authorization;
        public int Lookups;
        public bool LookupUnavailable;
        public JsonObject? Modified;
        public JsonObject Sale => JsonNode.Parse(Requests.Last().Body)!.AsObject();
        public JsonObject Response => Modified?.DeepClone().AsObject() ?? new JsonObject
        {
            ["merchant_reference"] = Sale["merchant_reference"]!.ToString(), ["session_id"] = Session.ToString(),
            ["transaction_id"] = "tr_123", ["amount"] = Sale["amount"]!.DeepClone(), ["type"] = "SALE",
            ["session_status"] = "COMPLETED", ["payment_status"] = "SUCCESS", ["authorisation_code"] = "1234",
            ["payment_method"] = new JsonObject { ["type"] = "CARD", ["brand"] = "VISA", ["last4"] = "4242" },
            ["token_response"] = new JsonObject { ["token_id"] = "secret-token" }
        };

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            Assert.NotEmpty(request.Headers.UserAgent);
            if (uri.AbsolutePath == "/oauth/v2/oauth-token")
            {
                AuthHosts.Add(uri.Host);
                var form = await request.Content!.ReadAsStringAsync(ct);
                Assert.Contains("grant_type=client_credentials", form, StringComparison.Ordinal);
                Assert.Contains("client_secret=private-secret", form, StringComparison.Ordinal);
                return Json(new JsonObject { ["access_token"] = "secret-token" + AuthHosts.Count, ["expires_in"] = 900 });
            }

            Authorization = request.Headers.Authorization!.ToString();
            Assert.Equal(AuthHosts.Last().Replace("id.", "api.", StringComparison.Ordinal), uri.Host);
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/v2/checkout/sessions", uri.AbsolutePath);
                Requests.Add((request.Headers.GetValues("Idempotency-Key").Single(), await request.Content!.ReadAsStringAsync(ct)));
                if (Errors.TryDequeue(out var status)) return new HttpResponseMessage(status);
                return Json(new JsonObject { ["session_id"] = Session.ToString(), ["session_url"] = Url, ["session_token"] = "secret-token" });
            }
            Assert.Equal("/v2/checkout/sessions/" + Session, uri.AbsolutePath);
            Lookups++;
            if (LookupUnavailable) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return Json(Response);
        }

        static HttpResponseMessage Json(JsonObject payload)
            => new(HttpStatusCode.OK) { Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
