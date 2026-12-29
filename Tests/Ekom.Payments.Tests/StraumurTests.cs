using Ekom.Models.Orders;
using Ekom.Models.Payments;
using Ekom.Payments.Straumur;
using LinqToDB;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using StraumurPayment = Ekom.Payments.Straumur.Payment;
using StraumurResponse = Ekom.Payments.Straumur.Response;

namespace Ekom.Payments.Tests;

/// <summary>
/// Straumur reports payment events by webhook. A verified event is recorded on the Ekom order as what it
/// means for the order (authorized, captured, failed, refunded); an unverified one records nothing.
/// </summary>
public sealed class StraumurTests
{
    const string RotatedKey = "0123456789abcdef0123456789abcdef";
    const string Key = "a1b2c3d4e5f60718293a4b5c6d7e8f90";

    [Fact]
    public async Task AuthorizationIsThePaymentWhenStraumurCapturesStraightAway()
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });

        Assert.IsType<OkResult>(await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Authorization)));
        // The capture event that follows is the same payment.
        Assert.IsType<OkResult>(await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Capture, payfacReference: "payfac-2")));

        var capture = Assert.Single(site.Payments.Recorded);
        Assert.Equal(PaymentTransactionType.Captured, capture.Type);
        Assert.Equal(1990m, capture.Amount);
        Assert.Equal("payfac-1", capture.TransactionId);
        Assert.Equal("383528", capture.AuthorizationCode);
        Assert.Equal("****1111", capture.MaskedCardNumber);
        Assert.Contains(capture.Details!, x => x.Label == "Checkout reference" && x.Value == "checkout-1");
    }

    [Fact]
    public async Task DelayedCaptureRecordsTheAuthorizationFirstAndTheCaptureWhenItHappens()
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key, UseDelayedCapture = true });

        Assert.IsType<OkResult>(await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Authorization)));
        Assert.IsType<OkResult>(await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Authorization)));
        Assert.IsType<OkResult>(await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Capture, payfacReference: "payfac-2")));

        Assert.Equal(
            new[] { PaymentTransactionType.Authorized, PaymentTransactionType.Captured },
            site.Payments.Recorded.Select(x => x.Type));
    }

    [Fact]
    public async Task DeclinedPaymentIsRecordedAsFailedWithStraumursReason()
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });

        var result = await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Authorization, success: "false", reason: "Refused"));

        Assert.IsType<OkObjectResult>(result);
        var failed = Assert.Single(site.Payments.Recorded);
        Assert.Equal(PaymentTransactionType.Failed, failed.Type);
        Assert.Equal("Refused", failed.Message);
    }

    [Fact]
    public async Task NegativeRefundAfterKeyRotationIsRecordedOnceAsAPositivePartialRefund()
    {
        var site = new ProviderTestSite();
        var payment = await site.Payments.CreateAsync(site.Settings(37215), StraumurPayment._ppNodeName,
            37215m, new StraumurSettings { HmacKey = Key, TerminalIdentifier = "shop" });
        using var configuration = new ConfigurationManager
        {
            ["Ekom:Payments:straumur:terminalIdentifier"] = "shop",
            ["Ekom:Payments:straumur:hmacKey"] = RotatedKey,
        };
        var controller = Controller(site, configuration);
        Assert.IsType<OkResult>(await controller.Post(Event(payment.PaymentId, PaymentEvent.Authorization, amount: "3721500")));

        var refund = Event(payment.PaymentId, PaymentEvent.Refund, reason: "", payfacReference: "refund-1",
            amount: "-447700", merchantReference: StraumurMerchantReference.Create(payment.OrderNumber, site.OrderId, payment.PaymentId),
            key: RotatedKey);
        Assert.IsType<OkResult>(await controller.Post(refund));
        Assert.IsType<OkResult>(await controller.Post(refund));

        Assert.Equal(2, site.Payments.Recorded.Count);
        var recorded = site.Payments.Recorded[1];
        Assert.Equal(PaymentTransactionType.Refunded, recorded.Type);
        Assert.Equal(4477m, recorded.Amount);
        Assert.Equal("refund-1", recorded.TransactionId);
        Assert.Contains("-447700", recorded.RawData, StringComparison.Ordinal);
        Assert.DoesNotContain(refund.HmacSignature, recorded.RawData, StringComparison.Ordinal);
        var rows = site.Payments.Recorded.Select(t => new OrderPaymentTransaction
            { Type = t.Type, Amount = Assert.IsType<decimal>(t.Amount) });
        Assert.Equal(PaymentStatus.PartiallyRefunded, PaymentStatusCalculator.Calculate(rows, payment.Amount));
    }

    [Fact]
    public async Task RotationRespectsTheConfiguredShopAndKeepsDelayedCapture()
    {
        var site = new ProviderTestSite();
        var settings = site.Settings(1990);
        settings.ConfigurationKey = "secondShop";
        var payment = await site.Payments.CreateAsync(settings, StraumurPayment._ppNodeName, 1990m,
            new StraumurSettings { HmacKey = Key, UseDelayedCapture = true });
        const string otherKey = "00112233445566778899aabbccddeeff";
        using var configuration = new ConfigurationManager
        {
            ["Ekom:Payments:straumur:hmacKey"] = otherKey,
            ["Ekom:Payments:secondShop:hmacKey"] = RotatedKey,
        };
        var controller = Controller(site, configuration);

        var rejected = await controller.Post(Event(payment.PaymentId, PaymentEvent.Authorization, key: otherKey));
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(rejected).StatusCode);
        Assert.Empty(site.Payments.Recorded);
        Assert.IsType<OkResult>(await controller.Post(Event(payment.PaymentId, PaymentEvent.Authorization, key: RotatedKey)));
        Assert.Equal(PaymentTransactionType.Authorized, Assert.Single(site.Payments.Recorded).Type);
    }

    [Fact]
    public async Task CurrentKeyCannotVerifyAnotherTerminalOrAnUnstampedLegacyPayment()
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key, TerminalIdentifier = "other" });
        var legacy = site.AddLegacyPayment(1990, new StraumurSettings { HmacKey = Key, TerminalIdentifier = "shop" }, null);
        using var configuration = new ConfigurationManager
        {
            ["Ekom:Payments:straumur:terminalIdentifier"] = "shop",
            ["Ekom:Payments:straumur:hmacKey"] = RotatedKey,
        };
        var controller = Controller(site, configuration);

        foreach (var id in new[] { payment.PaymentId, legacy.UniqueId })
        {
            var result = await controller.Post(Event(id, PaymentEvent.Authorization, key: RotatedKey));
            Assert.Equal(403, Assert.IsType<StatusCodeResult>(result).StatusCode);
        }
        Assert.Empty(site.Payments.Recorded);
    }

    [Fact]
    public async Task RefundSignIsPartOfTheSignature()
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });
        var refund = Event(payment.PaymentId, PaymentEvent.Refund, amount: "50000", key: RotatedKey);
        refund.Amount = "-50000";
        using var configuration = new ConfigurationManager { ["Ekom:Payments:straumur:hmacKey"] = RotatedKey };
        var controller = Controller(site, configuration);

        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await controller.Post(refund)).StatusCode);
        Assert.Empty(site.Payments.Recorded);
    }

    [Theory]
    [InlineData("0", "true")]
    [InlineData("-0", "true")]
    [InlineData("-12.34", "true")]
    [InlineData("-50000", "false")]
    public async Task InvalidOrUnsuccessfulRefundRecordsNothing(string amount, string success)
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });
        var refund = Event(payment.PaymentId, PaymentEvent.Refund, amount: amount, success: success);

        Assert.IsType<OkResult>(await Controller(site).Post(refund));
        Assert.Empty(site.Payments.Recorded);
    }

    [Theory]
    [InlineData("50000")]
    [InlineData("-50000")]
    public async Task RefundMadeAtStraumurIsRecordedWithItsAmount(string amount)
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });
        await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Authorization));

        Assert.IsType<OkResult>(await Controller(site).Post(
            Event(payment.PaymentId, PaymentEvent.Refund, payfacReference: "refund-1", amount: amount)));

        var refund = site.Payments.Recorded[^1];
        Assert.Equal(PaymentTransactionType.Refunded, refund.Type);
        Assert.Equal(500m, refund.Amount);
        Assert.Equal("refund-1", refund.TransactionId);
    }

    [Theory]
    [InlineData(RecurringProccessingModel.Subscription)]
    [InlineData(RecurringProccessingModel.CardOnFile)]
    public async Task RecurringPaymentIsConfirmedByTheEventAfterItsAuthorization(RecurringProccessingModel model)
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key, RecurringProcessingModel = model });

        Assert.IsType<OkResult>(await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Authorization)));
        Assert.Empty(site.Payments.Recorded);

        // Card registration itself carries no charge. The tokenization event confirms the stored payment.
        var amount = model == RecurringProccessingModel.CardOnFile ? "0" : "199000";
        Assert.IsType<OkResult>(await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Tokenization, amount: amount)));
        Assert.Equal(1990m, Assert.Single(site.Payments.Captures(payment.PaymentId)).Amount);
    }

    [Fact]
    public async Task ReferenceWithItemNamesStillFindsThePayment()
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });

        var response = Event(payment.PaymentId, PaymentEvent.Authorization, merchantReference: $"Blue dress;Shirt;{payment.PaymentId}");

        Assert.IsType<OkResult>(await Controller(site).Post(response));
        Assert.Single(site.Payments.Captures(payment.PaymentId));
    }

    [Fact]
    public async Task UnverifiedWebhookRecordsNothingNotEvenAFailure()
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });
        var forged = Event(payment.PaymentId, PaymentEvent.Authorization, success: "false", reason: "Refused");
        forged.HmacSignature = Convert.ToBase64String(new byte[32]);
        var unsigned = Event(payment.PaymentId, PaymentEvent.Authorization);
        unsigned.Amount = "1";

        Assert.IsNotType<OkResult>(await Controller(site).Post(forged));
        Assert.IsNotType<OkResult>(await Controller(site).Post(unsigned));
        Assert.Empty(site.Payments.Recorded);
    }

    [Fact]
    public async Task DoesNotConfirmPaymentsWithoutAHmacKeyOrOfOtherProviders()
    {
        var site = new ProviderTestSite();
        var keyless = await CreateAsync(site, new StraumurSettings { HmacKey = "" });
        // Shares no settings with Straumur, apart from the name of the key
        var other = await site.Payments.CreateAsync(site.Settings(1990), "otherprovider", 1990m, new { HmacKey = "" });

        foreach (var id in new[] { keyless.PaymentId, other.PaymentId, Guid.NewGuid() })
        {
            var result = await Controller(site).Post(Event(id, PaymentEvent.Authorization));
            Assert.Equal(503, Assert.IsType<StatusCodeResult>(result).StatusCode);
        }
        Assert.Empty(site.Payments.Recorded);
    }

    [Fact]
    public async Task VerifiedMissingPaymentIsSavedOnceAcrossRetriesWithoutCompletingAnOrder()
    {
        var site = new ProviderTestSite();
        using var database = new WebhookDatabase();
        using var config = new ConfigurationManager { ["Ekom:Payments:straumur:hmacKey"] = Key };
        var id = Guid.NewGuid();
        var response = Event(id, PaymentEvent.Authorization);
        var logger = new AlertLogger();
        var controller = ProviderTestSite.WithRequest(new StraumurResponseController(
            logger, site.Configuration, site.Payments, site.LegacyOrders, site, config, database));

        Assert.IsType<OkResult>(await controller.Post(response));
        Assert.IsType<OkResult>(await Controller(site, config, database).Post(response));

        using var db = database.GetDatabase();
        var saved = Assert.Single(db.GetTable<UnmatchedWebhook>().ToList());
        Assert.Equal(id, saved.PaymentId);
        Assert.Equal(response.PayfacReference, saved.PayfacReference);
        Assert.Equal(response.CheckoutReference, saved.CheckoutReference);
        Assert.Equal("Authorization", saved.EventType);
        Assert.Equal("199000", saved.AmountMinorUnits);
        Assert.Equal("ISK", saved.Currency);
        Assert.Equal("true", saved.Success);
        Assert.NotEqual(default, saved.ReceivedUtc);
        Assert.Contains(logger.Messages, line => line.Contains(id.ToString()) && line.Contains(response.PayfacReference));
        var output = JsonSerializer.Serialize(saved) + string.Join(" ", logger.Messages);
        foreach (var secret in new[] { response.HmacSignature, response.AdditionalData.Token!, response.Reason!, Key })
            Assert.DoesNotContain(secret, output);
        Assert.Empty(site.Payments.Payments);
        Assert.Empty(site.Payments.Recorded);
    }

    [Fact]
    public async Task VerifiedForeignReferencesNeverModifyOrImportOtherProvidersPayments()
    {
        var site = new ProviderTestSite();
        using var database = new WebhookDatabase();
        using var config = new ConfigurationManager { ["Ekom:Payments:straumur:hmacKey"] = Key };
        var controller = Controller(site, config, database);
        var other = await site.Payments.CreateAsync(site.Settings(1990), "other", 1990m, new { HmacKey = RotatedKey });
        var legacy = site.AddLegacyPayment(1990, new { HmacKey = RotatedKey }, "other");
        legacy.Paid = true;

        Assert.IsType<OkResult>(await controller.Post(Event(other.PaymentId, PaymentEvent.Authorization)));
        Assert.IsType<OkResult>(await controller.Post(Event(legacy.UniqueId, PaymentEvent.Authorization, payfacReference: "other-2")));
        Assert.IsType<OkResult>(await controller.Post(Event(Guid.Empty, PaymentEvent.Refund,
            merchantReference: "payment-link", payfacReference: "refund-1", amount: "-199000")));

        using var db = database.GetDatabase();
        var saved = db.GetTable<UnmatchedWebhook>().ToList();
        Assert.Equal(3, saved.Count);
        Assert.Contains(saved, x => x.PaymentId == null && x.AmountMinorUnits == "-199000");
        Assert.Same(other, Assert.Single(site.Payments.Payments));
        Assert.Empty(site.Payments.Recorded);
    }

    [Fact]
    public async Task WrongSignatureCannotSaveAnUnmatchedEventOrImportAPaidLegacyRow()
    {
        var site = new ProviderTestSite();
        using var database = new WebhookDatabase();
        using var config = new ConfigurationManager
        {
            ["Ekom:Payments:straumur:hmacKey"] = Key,
            ["Ekom:Payments:other:hmacKey"] = RotatedKey,
        };
        var controller = Controller(site, config, database);
        var legacy = site.AddLegacyPayment(1990, new StraumurSettings { HmacKey = Key }, "straumur");
        legacy.Paid = true;
        foreach (var reference in new[] { "payment-link", Guid.NewGuid().ToString(), legacy.UniqueId.ToString() })
        {
            var response = Event(Guid.Empty, PaymentEvent.Authorization, merchantReference: reference, key: RotatedKey);
            Assert.Equal(403, Assert.IsType<StatusCodeResult>(await controller.Post(response)).StatusCode);
        }
        Assert.False(database.Opened);
        Assert.Empty(site.Payments.Payments);
        Assert.Empty(site.Payments.Recorded);
    }

    [Fact]
    public async Task FailedStorageAndConflictingDeliveriesAreNotAcknowledged()
    {
        var site = new ProviderTestSite();
        using var config = new ConfigurationManager { ["Ekom:Payments:straumur:hmacKey"] = Key };
        using var database = new WebhookDatabase();
        var controller = Controller(site, config, database);
        var id = Guid.NewGuid();
        var response = Event(id, PaymentEvent.Authorization);
        database.Unavailable = true;
        Assert.Equal(503, Assert.IsType<StatusCodeResult>(await controller.Post(response)).StatusCode);
        database.Unavailable = false;
        Assert.IsType<OkResult>(await controller.Post(response));
        var conflict = Event(id, PaymentEvent.Authorization, amount: "200000");
        Assert.Equal(503, Assert.IsType<StatusCodeResult>(await controller.Post(conflict)).StatusCode);
        using var db = database.GetDatabase();
        Assert.Equal(response.Amount, Assert.Single(db.GetTable<UnmatchedWebhook>().ToList()).AmountMinorUnits);
        Assert.Empty(site.Payments.Recorded);
    }

    sealed class WebhookDatabase : IDatabaseFactory, IDisposable
    {
        readonly string path = Path.Combine(Path.GetTempPath(), $"straumur-{Guid.NewGuid():N}.sqlite");
        public bool Unavailable { get; set; }
        public bool Opened { get; private set; }
        public DbContext GetDatabase()
        {
            Opened = true;
            if (Unavailable) throw new TimeoutException();
            return new DbContext(ProviderName.SQLiteMS, $"Data Source={path};Pooling=False");
        }
        public SqlConnection GetSqlConnection() => throw new NotSupportedException();
        public void Dispose() => File.Delete(path);
    }

    [Fact]
    public async Task StampedLegacyPaymentCanStillBeVerifiedWithItsOwnRotatedKeyBeforeImport()
    {
        var site = new ProviderTestSite();
        var legacy = site.AddLegacyPayment(1990, new StraumurSettings { HmacKey = Key, TerminalIdentifier = "shop" }, "straumur");
        using var config = new ConfigurationManager
        {
            ["Ekom:Payments:straumur:terminalIdentifier"] = "shop",
            ["Ekom:Payments:straumur:hmacKey"] = RotatedKey,
        };
        var response = Event(legacy.UniqueId, PaymentEvent.Authorization, key: RotatedKey);

        Assert.IsType<OkResult>(await Controller(site, config).Post(response));
        Assert.Single(site.Payments.Captures(legacy.UniqueId));
    }

    [Fact]
    public async Task PaymentStartedBeforeTheUpgradeIsCopiedToEkomWhenItsWebhookArrives()
    {
        var site = new ProviderTestSite();
        var legacy = site.AddLegacyPayment(1990, new StraumurSettings { HmacKey = Key }, "straumur");

        Assert.IsType<OkResult>(await Controller(site).Post(Event(legacy.UniqueId, PaymentEvent.Authorization)));

        var payment = Assert.Single(site.Payments.Payments);
        Assert.Equal(legacy.UniqueId, payment.PaymentId);
        Assert.Equal(site.OrderId, payment.OrderUniqueId);
        Assert.Single(site.Payments.Captures(legacy.UniqueId));
    }

    [Theory]
    [InlineData("ISK", 1990, 199000)]
    [InlineData("ISK", 1234.60, 123500)]
    [InlineData("ISK", 19.49, 1900)]
    [InlineData("ISK", 19.99, 2000)]
    [InlineData("ISK", 19.5, 2000)]
    [InlineData("EUR", 19.99, 1999)]
    [InlineData("EUR", 19.995, 2000)]
    [InlineData("EUR", 19.994, 1999)]
    public async Task RequestSendsAmountsInMinorUnitsWithoutLosingTheDecimals(string currency, decimal price, int expected)
    {
        var site = new ProviderTestSite();
        using var api = new StraumurApi();
        var settings = site.Settings(price);
        settings.Currency = currency;
        settings.CustomSettings[typeof(StraumurSettings)] = new StraumurSettings
        {
            TerminalIdentifier = "terminal-1", ApiKey = "straumur-test-api-key", HmacKey = Key,
            PaymentPageUrl = new Uri("https://straumur.example/api/v1/hostedcheckout"),
        };

        await new StraumurPayment(NullLogger<StraumurPayment>.Instance, site.Configuration, site, site.Payments, site, api,
            new ConfigurationBuilder().Build()).RequestAsync(settings);

        var request = api.Request!.RootElement;
        var orderHint = StraumurMerchantReference.ReadOrderHint(request.GetProperty("reference").GetString());
        Assert.Equal("IS0001", orderHint.OrderNumber);
        Assert.Equal(site.OrderId, orderHint.OrderId);
        Assert.Equal(expected, request.GetProperty("amount").GetInt32());
        var item = Assert.Single(request.GetProperty("items").EnumerateArray());
        Assert.Equal(expected, item.GetProperty("unitPrice").GetInt32());
        Assert.Equal(expected, item.GetProperty("amount").GetInt32());

        var payment = Assert.Single(site.Payments.Payments);
        var expectedAmount = expected / 100m;
        Assert.Equal(expectedAmount, payment.Amount);
        var authorization = Event(payment.PaymentId, PaymentEvent.Authorization,
            amount: expected.ToString(CultureInfo.InvariantCulture), currency: currency);
        Assert.IsType<OkResult>(await Controller(site).Post(authorization));
        Assert.Equal(expectedAmount, Assert.Single(site.Payments.Captures(payment.PaymentId)).Amount);
    }

    [Fact]
    public async Task SignedAuthorizationForAnOlderFractionalIskRequestPaysTheWholeOrder()
    {
        var site = new ProviderTestSite();
        var payment = await site.Payments.CreateAsync(site.Settings(1234.60m), StraumurPayment._ppNodeName,
            1234.60m, new StraumurSettings { HmacKey = Key });

        var response = Event(payment.PaymentId, PaymentEvent.Authorization, amount: "123500");
        Assert.IsType<OkResult>(await Controller(site).Post(response));
        Assert.IsType<OkResult>(await Controller(site).Post(response));

        var capture = Assert.Single(site.Payments.Captures(payment.PaymentId));
        Assert.Equal(1235m, capture.Amount);
        var row = new OrderPaymentTransaction { Type = capture.Type, Amount = Assert.IsType<decimal>(capture.Amount) };
        Assert.Equal(PaymentStatus.Paid, PaymentStatusCalculator.Calculate([row], 1235m));
    }

    [Fact]
    public async Task DelayedAuthorizationAndPartialCaptureEachUseTheirSignedAmount()
    {
        var site = new ProviderTestSite();
        var settings = site.Settings(19.995m);
        settings.Currency = "EUR";
        var payment = await site.Payments.CreateAsync(settings, StraumurPayment._ppNodeName,
            19.995m, new StraumurSettings { HmacKey = Key, UseDelayedCapture = true });

        Assert.IsType<OkResult>(await Controller(site).Post(Event(payment.PaymentId,
            PaymentEvent.Authorization, amount: "2000", currency: "EUR")));
        Assert.IsType<OkResult>(await Controller(site).Post(Event(payment.PaymentId,
            PaymentEvent.Capture, amount: "1234", currency: "EUR")));

        Assert.Equal(20m, site.Payments.Recorded[0].Amount);
        var capture = Assert.Single(site.Payments.Captures(payment.PaymentId));
        Assert.Equal(12.34m, capture.Amount);
        var row = new OrderPaymentTransaction { Type = capture.Type, Amount = Assert.IsType<decimal>(capture.Amount) };
        Assert.Equal(PaymentStatus.PartiallyPaid, PaymentStatusCalculator.Calculate([row], 20m));
    }

    [Theory]
    [InlineData("notanamount", "ISK")]
    [InlineData("-100", "ISK")]
    [InlineData("0", "ISK")]
    [InlineData("199000", "EUR")]
    public async Task InvalidSignedCaptureCannotRecordTheRequestedAmount(string amount, string currency)
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });

        var response = Event(payment.PaymentId, PaymentEvent.Capture, amount: amount, currency: currency);
        Assert.IsType<BadRequestResult>(await Controller(site).Post(response));
        Assert.Empty(site.Payments.Recorded);
    }

    /// <summary>
    /// Straumur refuses an expiry with fewer than three fraction digits, which is what the default
    /// serialisation writes whenever the milliseconds end in zero.
    /// </summary>
    [Theory]
    [InlineData(940, "2026-12-15T13:05:43.940Z")]
    [InlineData(90, "2026-12-15T13:05:43.090Z")]
    [InlineData(500, "2026-12-15T13:05:43.500Z")]
    [InlineData(0, "2026-12-15T13:05:43.000Z")]
    [InlineData(557, "2026-12-15T13:05:43.557Z")]
    public void ExpiryIsSentWithThreeFractionDigits(int milliseconds, string expected)
    {
        var request = new PaymentRequest { ExpiresAt = new DateTime(2026, 12, 15, 13, 5, 43, milliseconds, DateTimeKind.Utc) };

        // The options PostAsJsonAsync sends the request with.
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        Assert.Equal(expected, json.RootElement.GetProperty("expiresAt").GetString());
    }

    [Fact]
    public async Task RequestSendsTheCheckoutExpiryInStraumursFormatOnlyWhenConfigured()
    {
        var site = new ProviderTestSite();
        using var api = new StraumurApi();
        var straumur = new StraumurSettings
        {
            TerminalIdentifier = "terminal-1", ApiKey = "straumur-test-api-key", HmacKey = Key,
            PaymentPageUrl = new Uri("https://straumur.example/api/v1/hostedcheckout"),
        };
        var settings = site.Settings(1990m);
        settings.CustomSettings[typeof(StraumurSettings)] = straumur;
        var provider = new StraumurPayment(NullLogger<StraumurPayment>.Instance, site.Configuration, site, site.Payments, site, api,
            new ConfigurationBuilder().Build());

        await provider.RequestAsync(settings);
        Assert.False(api.Request!.RootElement.TryGetProperty("expiresAt", out _));

        straumur.CheckoutExpiresInMinutes = 5;
        await provider.RequestAsync(settings);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", api.Request!.RootElement.GetProperty("expiresAt").GetString());
    }

    [Theory]
    [InlineData(4)]
    [InlineData(500)]
    public async Task OptionalItemNamesCannotPushOrderReferenceBeyondGatewayLimit(int titleLength)
    {
        var site = new ProviderTestSite();
        using var api = new StraumurApi();
        var settings = site.Settings(1990);
        settings.Orders.First().Title = new string('x', titleLength);
        settings.CustomSettings[typeof(StraumurSettings)] = new StraumurSettings
        {
            TerminalIdentifier = "terminal-1", ApiKey = "test-key", HmacKey = Key,
            AddOrderToReference = "true", PaymentPageUrl = new Uri("https://straumur.example/api/v1/hostedcheckout"),
        };
        await new StraumurPayment(NullLogger<StraumurPayment>.Instance, site.Configuration, site, site.Payments, site, api,
            new ConfigurationBuilder().Build()).RequestAsync(settings);
        var reference = api.Request!.RootElement.GetProperty("reference").GetString()!;
        Assert.True(reference.Length <= 200);
        Assert.Equal("IS0001", StraumurMerchantReference.ReadOrderHint(reference).OrderNumber);
        Assert.Equal(site.OrderId, StraumurMerchantReference.ReadOrderHint(reference).OrderId);
        Assert.Equal(titleLength == 4, reference.StartsWith("xxxx;", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RefundInACurrencyWithDecimalsIsRecordedInTheCurrencysOwnUnit()
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });
        await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Authorization));

        var refund = Event(payment.PaymentId, PaymentEvent.Refund, payfacReference: "refund-1", amount: "1999", currency: "EUR");
        Assert.IsType<OkResult>(await Controller(site).Post(refund));

        Assert.Equal(19.99m, site.Payments.Recorded[^1].Amount);
    }

    [Fact]
    public async Task LookupTimeoutAlertIdentifiesOrderWithoutAnotherDatabaseRead()
    {
        var site = new ProviderTestSite();
        site.Configuration.SendEmailAlerts = true;
        var failure = new TimeoutException("Database timed out");
        site.LegacyOrders.LookupFailure = failure;
        var paymentId = Guid.NewGuid();
        var reference = StraumurMerchantReference.Create("IS0001", site.OrderId, paymentId);
        var logger = new AlertLogger();
        var controller = ProviderTestSite.WithRequest(new StraumurResponseController(
            logger, site.Configuration, site.Payments, site.LegacyOrders, site));

        var result = await controller.Post(Event(paymentId, PaymentEvent.Authorization, merchantReference: reference));
        Assert.Equal(503, Assert.IsType<StatusCodeResult>(result).StatusCode);

        var mail = Assert.Single(site.SentMail);
        Assert.Contains("Order IS0001 (unverified reference)", mail.Subject);
        Assert.Contains(site.OrderId.ToString(), mail.Body);
        Assert.Contains(paymentId.ToString(), mail.Subject);
        Assert.Contains(logger.Messages, x => x.Contains("OrderNumber: IS0001") && x.Contains(site.OrderId.ToString())
            && x.Contains("Unverified merchant reference"));
        Assert.Empty(site.Payments.Recorded);
    }

    [Fact]
    public async Task StoredOrderDetailsOverrideUntrustedReferenceInFailureAlert()
    {
        var site = new ProviderTestSite();
        site.Configuration.SendEmailAlerts = true;
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });
        site.Payments.RecordFailures.Enqueue(new TimeoutException());
        var reference = StraumurMerchantReference.Create("WRONG", Guid.NewGuid(), payment.PaymentId);
        var result = await Controller(site).Post(Event(payment.PaymentId, PaymentEvent.Authorization, merchantReference: reference));
        Assert.Equal(503, Assert.IsType<StatusCodeResult>(result).StatusCode);
        var mail = Assert.Single(site.SentMail);
        Assert.Contains("Order IS0001", mail.Subject);
        Assert.DoesNotContain("WRONG", mail.Subject);
        Assert.Contains("Order context: Stored payment", mail.Body);
    }

    [Fact]
    public async Task OldReferenceTimeoutExplainsHowToCorrelateThePayment()
    {
        var site = new ProviderTestSite();
        site.Configuration.SendEmailAlerts = true;
        site.LegacyOrders.LookupFailure = new TimeoutException();
        var id = Guid.NewGuid();
        var result = await Controller(site).Post(Event(id, PaymentEvent.Authorization));
        Assert.Equal(503, Assert.IsType<StatusCodeResult>(result).StatusCode);
        var mail = Assert.Single(site.SentMail);
        Assert.Contains("Order unknown", mail.Subject);
        Assert.Contains(id.ToString(), mail.Subject);
        Assert.Contains("Search the payment request logs", mail.Body);
    }

    [Fact]
    public async Task OrderAwareReferenceStillRequiresSignatureAndRecordsCaptureOnlyOnce()
    {
        var site = new ProviderTestSite();
        var payment = await CreateAsync(site, new StraumurSettings { HmacKey = Key });
        var response = Event(payment.PaymentId, PaymentEvent.Authorization,
            merchantReference: StraumurMerchantReference.Create(payment.OrderNumber, site.OrderId, payment.PaymentId));
        response.MerchantReference = response.MerchantReference!.Replace("IS0001", "FORGED");
        Assert.IsNotType<OkResult>(await Controller(site).Post(response));
        Assert.Empty(site.Payments.Recorded);
        response.MerchantReference = response.MerchantReference.Replace("FORGED", "IS0001");
        Assert.IsType<OkResult>(await Controller(site).Post(response));
        Assert.IsType<OkResult>(await Controller(site).Post(response));
        Assert.Single(site.Payments.Recorded);
    }

    [Theory]
    [InlineData("IS0001")]
    [InlineData("IS;001 / æð")]
    [InlineData("")]
    public void OrderReferencesRoundTrip(string number)
    {
        var orderId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var reference = StraumurMerchantReference.Create(number, orderId, paymentId);
        var hint = StraumurMerchantReference.ReadOrderHint(reference);
        Assert.Equal(string.IsNullOrEmpty(number) ? null : number, hint.OrderNumber);
        Assert.Equal(orderId, hint.OrderId);
        Assert.EndsWith(paymentId.ToString(), reference);
        Assert.True(reference.Length <= 200);
    }

    [Fact]
    public void OversizedNumberKeepsFullOrderIdAndControlCharactersAreNotUsedInAlerts()
    {
        var orderId = Guid.NewGuid();
        var reference = StraumurMerchantReference.Create(new string('x', 300), orderId, Guid.NewGuid());
        Assert.True(reference.Length <= 200);
        Assert.Equal(orderId, StraumurMerchantReference.ReadOrderHint(reference).OrderId);
        Assert.Null(StraumurMerchantReference.ReadOrderHint(reference).OrderNumber);
        reference = StraumurMerchantReference.Create("IS0001\r\nInjected", orderId, Guid.NewGuid());
        Assert.Null(StraumurMerchantReference.ReadOrderHint(reference).OrderNumber);
    }

    sealed class AlertLogger : ILogger<StraumurResponseController>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    static Task<OrderPayment> CreateAsync(ProviderTestSite site, StraumurSettings settings)
        => site.Payments.CreateAsync(site.Settings(1990), StraumurPayment._ppNodeName, 1990m, settings);

    static StraumurResponseController Controller(ProviderTestSite site, IConfiguration? configuration = null,
        IDatabaseFactory? database = null)
        => ProviderTestSite.WithRequest(new StraumurResponseController(
            NullLogger<StraumurResponseController>.Instance, site.Configuration, site.Payments, site.LegacyOrders, site, configuration, database));

    static StraumurResponse Event(Guid paymentId, PaymentEvent eventType, string success = "true", string? reason = "383528:1111:03/2030",
        string payfacReference = "payfac-1", string amount = "199000", string? merchantReference = null, string key = Key,
        string currency = "ISK")
    {
        var response = new StraumurResponse
        {
            CheckoutReference = "checkout-1",
            PayfacReference = payfacReference,
            MerchantReference = merchantReference ?? paymentId.ToString(),
            Amount = amount,
            Currency = currency,
            Reason = reason,
            Success = success,
            AdditionalData = new PaymentEventDetails { EventType = eventType, CardNumber = "****1111", AuthCode = "383528", Token = "card-token" },
        };
        // HMAC SHA256, hex key, of checkoutReference:payfacReference:merchantReference:amount:currency:reason:success
        response.HmacSignature = Convert.ToBase64String(new HMACSHA256(Convert.FromHexString(key)).ComputeHash(
            Encoding.UTF8.GetBytes(string.Join(':',
                response.CheckoutReference, response.PayfacReference, response.MerchantReference,
                response.Amount, response.Currency, response.Reason, response.Success))));

        return response;
    }

    /// <summary>Stands in for Straumur's hosted checkout API: keeps the payment request and answers with a checkout url.</summary>
    sealed class StraumurApi : HttpMessageHandler, IHttpClientFactory
    {
        public JsonDocument? Request { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"url\":\"https://straumur.example/checkout/1\",\"checkoutReference\":\"checkout-1\"}",
                    Encoding.UTF8, "application/json"),
            };
        }
    }
}
