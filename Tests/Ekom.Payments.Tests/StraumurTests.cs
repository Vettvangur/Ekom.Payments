using Ekom.Payments.Straumur;
using LinqToDB;
using LinqToDB.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Ekom.Payments.Tests;

public sealed class StraumurTests
{
    const string RotatedKey = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task RefundAfterRotationPreservesPaymentAndDoesNotRepeatCheckout()
    {
        using var f = await Fixture.CreateAsync();
        f.Configuration["Ekom:Payments:straumur:terminalIdentifier"] = "shop";
        f.Configuration["Ekom:Payments:straumur:hmacKey"] = RotatedKey;
        await f.PayAsync();
        using var db = f.GetDatabase();
        var before = await db.PaymentData.SingleAsync();
        var original = (await f.Orders.GetAsync(f.PaymentId))!;
        var refund = f.Refund("-447700", "refund-1", RotatedKey);
        refund.AdditionalData.Token = "private-token";

        // No completion handler is registered after PayAsync.
        Assert.IsType<OkResult>(await f.Controller.Post(refund));
        Assert.IsType<OkResult>(await f.Controller.Post(refund));

        var order = (await f.Orders.GetAsync(f.PaymentId))!;
        Assert.True(order.Paid);
        Assert.Equal(original.Amount, order.Amount);
        Assert.Equal(original.EkomPaymentProviderData, order.EkomPaymentProviderData);
        var after = await db.PaymentData.SingleAsync();
        Assert.Equal(before.Amount, after.Amount);
        Assert.Equal(before.CardNumber, after.CardNumber);
        var data = JObject.Parse(after.CustomData);
        var entry = Assert.Single((JArray)data["Refunds"]!);
        Assert.Equal("refund-1", (string?)entry["PayfacReference"]);
        Assert.Equal(4477m, (decimal)entry["Amount"]!);
        Assert.Equal("-447700", (string?)entry["SignedMinorUnits"]);
        Assert.Equal("ISK", (string?)entry["Currency"]);
        Assert.DoesNotContain(refund.HmacSignature, after.CustomData, StringComparison.Ordinal);
        Assert.DoesNotContain("private-token", after.CustomData, StringComparison.Ordinal);
        data.Remove("Refunds");
        Assert.True(JToken.DeepEquals(JObject.Parse(before.CustomData), data));
    }

    [Fact]
    public async Task MissingPaymentDetailsAllowRefundRedeliveryAfterRecovery()
    {
        using var f = await Fixture.CreateAsync();
        await f.PayAsync();
        using var db = f.GetDatabase();
        var payment = await db.PaymentData.SingleAsync();
        await db.DeleteAsync(payment);

        var refund = f.Refund("-50000", "refund-1");
        Assert.Equal(500, Assert.IsType<StatusCodeResult>(await f.Controller.Post(refund)).StatusCode);
        Assert.Empty(await db.PaymentData.ToListAsync());
        await db.InsertAsync(payment);
        Assert.IsType<OkResult>(await f.Controller.Post(refund));
        Assert.Single((JArray)JObject.Parse((await db.PaymentData.SingleAsync()).CustomData)["Refunds"]!);
    }

    [Fact]
    public async Task ConcurrentPartialRefundsKeepOneEntryPerReference()
    {
        using var f = await Fixture.CreateAsync();
        await f.PayAsync();
        f.Orders = new ConcurrentReads(f.Orders);
        var results = await Task.WhenAll(
            f.Controller.Post(f.Refund("50000", "refund-1")),
            f.Controller.Post(f.Refund("-1089500", "refund-2")),
            f.Controller.Post(f.Refund("50000", "refund-1"))).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.All(results, r => Assert.IsType<OkResult>(r));
        using var db = f.GetDatabase();
        var data = JObject.Parse((await db.PaymentData.SingleAsync()).CustomData);
        var refunds = ((JArray)data["Refunds"]!).ToDictionary(r => (string)r["PayfacReference"]!, r => (decimal)r["Amount"]!);
        Assert.Equal(2, refunds.Count);
        Assert.Equal(500m, refunds["refund-1"]);
        Assert.Equal(10895m, refunds["refund-2"]);
        Assert.True((await f.Orders.GetAsync(f.PaymentId))!.Paid);
    }

    [Theory]
    [InlineData("0", "true", "ISK", "refund-1")]
    [InlineData("-0", "true", "ISK", "refund-1")]
    [InlineData("-12.34", "true", "ISK", "refund-1")]
    [InlineData("-50000", "false", "ISK", "refund-1")]
    [InlineData("-50000", "unknown", "ISK", "refund-1")]
    [InlineData("-50000", "true", "EUR", "refund-1")]
    [InlineData("-50000", "true", "ISK", " ")]
    [InlineData("1139500", "true", "ISK", "transaction-test")]
    public async Task InvalidRefundLeavesPaymentUntouched(string amount, string success, string currency, string reference)
    {
        using var f = await Fixture.CreateAsync();
        await f.PayAsync();
        using var db = f.GetDatabase();
        var before = (await db.PaymentData.SingleAsync()).CustomData;
        var refund = f.Refund(amount, reference, success: success, currency: currency);
        await f.Controller.Post(refund);
        Assert.Equal(before, (await db.PaymentData.SingleAsync()).CustomData);
    }

    [Theory]
    [InlineData("unstamped")]
    [InlineData("wrong-terminal")]
    [InlineData("wrong-shop")]
    [InlineData("modified-sign")]
    public async Task RotatedKeyMustMatchStoredProviderShopTerminalAndSignedAmount(string scenario)
    {
        using var f = await Fixture.CreateAsync(stamped: scenario != "unstamped", alias: scenario == "wrong-shop" ? "other" : null);
        await f.PayAsync();
        f.Configuration["Ekom:Payments:straumur:hmacKey"] = RotatedKey;
        f.Configuration["Ekom:Payments:straumur:terminalIdentifier"] = scenario == "wrong-terminal" ? "other" : "shop";
        var refund = f.Refund("-50000", "refund-1", RotatedKey);
        if (scenario == "modified-sign") refund.Amount = "50000";
        using var db = f.GetDatabase();
        var before = (await db.PaymentData.SingleAsync()).CustomData;

        Assert.Equal(500, Assert.IsType<StatusCodeResult>(await f.Controller.Post(refund)).StatusCode);
        Assert.Equal(before, (await db.PaymentData.SingleAsync()).CustomData);
        Assert.IsType<OkResult>(await f.Controller.Post(f.Refund("-50000", "refund-1")));
        Assert.Single((JArray)JObject.Parse((await db.PaymentData.SingleAsync()).CustomData)["Refunds"]!);
    }

    [Fact]
    public async Task UsesConfiguredShopForRotatedKey()
    {
        using var f = await Fixture.CreateAsync(alias: "secondShop");
        await f.PayAsync();
        f.Configuration["Ekom:Payments:secondShop:hmacKey"] = RotatedKey;
        Assert.IsType<OkResult>(await f.Controller.Post(f.Refund("50000", "refund-1", RotatedKey)));
        using var db = f.GetDatabase();
        Assert.Single((JArray)JObject.Parse((await db.PaymentData.SingleAsync()).CustomData)["Refunds"]!);
    }

    [Fact]
    public async Task PaymentDataFailureRollsBackNotificationClaimAndAllowsRetry()
    {
        using var f = await Fixture.CreateAsync();
        using var db = f.GetDatabase();
        db.Execute("CREATE TRIGGER FailPaymentData BEFORE INSERT ON EkomPayments BEGIN SELECT RAISE(ABORT, 'storage failed'); END");
        var notifications = 0;
        var completions = 0;
        Task Notify(object sender, SuccessEventArgs args) { notifications++; return Task.CompletedTask; }
        Task Complete(object sender, SuccessEventArgs args) { completions++; return Task.CompletedTask; }
        Events.SuccessAsync += Notify;
        Events.CheckoutCompletionAsync += Complete;
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => f.Controller.Post(f.Response));
            Assert.False((await f.Orders.GetAsync(f.PaymentId))!.Paid);
            Assert.Equal(0, notifications);
            Assert.Equal(0, completions);
            db.Execute("DROP TRIGGER FailPaymentData");
            Assert.IsType<OkResult>(await f.Controller.Post(f.Response));
            Assert.Equal(1, notifications);
            Assert.Equal(1, completions);
            Assert.Single(await db.GetTable<PaymentData>().ToListAsync());
        }
        finally
        {
            Events.SuccessAsync -= Notify;
            Events.CheckoutCompletionAsync -= Complete;
        }
    }

    [Fact]
    public async Task MissingCompletionIntegrationFailsBeforePaymentMutation()
    {
        using var f = await Fixture.CreateAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Controller.Post(f.Response));
        Assert.False((await f.Orders.GetAsync(f.PaymentId))!.Paid);
    }

    [Fact]
    public async Task NotificationAndCompletionFailuresAreBothPreserved()
    {
        using var f = await Fixture.CreateAsync();
        var notification = new InvalidOperationException("notification failed");
        var completion = new InvalidOperationException("checkout busy");
        Task Notify(object sender, SuccessEventArgs args) => throw notification;
        Task Complete(object sender, SuccessEventArgs args) => throw completion;
        Events.SuccessAsync += Notify;
        Events.CheckoutCompletionAsync += Complete;
        try
        {
            var error = await Assert.ThrowsAsync<AggregateException>(() => f.Controller.Post(f.Response));
            Assert.Equal(new[] { notification, completion }, error.InnerExceptions);
        }
        finally
        {
            Events.SuccessAsync -= Notify;
            Events.CheckoutCompletionAsync -= Complete;
        }
    }

    [Fact]
    public async Task VerifiedRetryCompletesAfterFirstDeliverySavedPaidAndFailed()
    {
        using var f = await Fixture.CreateAsync();
        var deliveries = 0;
        var notifications = 0;
        Task Notify(object sender, SuccessEventArgs args) { notifications++; return Task.CompletedTask; }
        ErrorEventArgs? failure = null;
        Task Complete(object sender, SuccessEventArgs args)
        {
            Assert.Equal(f.PaymentId, args.OrderStatus.UniqueId);
            if (++deliveries == 1) throw new InvalidOperationException("Checkout busy");
            return Task.CompletedTask;
        }
        Task Error(object sender, ErrorEventArgs args) { failure = args; return Task.CompletedTask; }
        Events.CheckoutCompletionAsync += Complete;
        Events.ErrorAsync += Error;
        Events.SuccessAsync += Notify;
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Controller.Post(f.Response));
            Assert.True((await f.Orders.GetAsync(f.PaymentId))!.Paid);
            Assert.Equal(f.PaymentId, failure?.OrderStatus?.UniqueId);
            Assert.IsType<InvalidOperationException>(failure?.Exception);

            // A fresh controller represents redelivery after the original request ended.
            Assert.IsType<OkResult>(await f.Controller.Post(f.Response));
            Assert.Equal(2, deliveries);
            Assert.Equal(1, notifications);
            using var db = f.GetDatabase();
            Assert.Single(await db.GetTable<PaymentData>().ToListAsync());
        }
        finally
        {
            Events.CheckoutCompletionAsync -= Complete;
            Events.ErrorAsync -= Error;
            Events.SuccessAsync -= Notify;
        }
    }

    [Fact]
    public async Task DuplicateSuccessfulCallbacksNotifyOnceAndRetryOnlyCompletion()
    {
        using var f = await Fixture.CreateAsync();
        var local = 0;
        var global = 0;
        var completions = 0;
        void Local(object? sender, SuccessEventArgs args) => local++;
        Task Global(object sender, SuccessEventArgs args)
        {
            Assert.True(args.CompletionHandledSeparately);
            global++;
            return Task.CompletedTask;
        }
        Task Complete(object sender, SuccessEventArgs args) { completions++; return Task.CompletedTask; }
        Straumur.Events.Success += Local;
        Events.SuccessAsync += Global;
        Events.CheckoutCompletionAsync += Complete;
        try
        {
            Assert.IsType<OkResult>(await f.Controller.Post(f.Response));
            Assert.IsType<OkResult>(await f.Controller.Post(f.Response));
            Assert.Equal(1, local);
            Assert.Equal(1, global);
            Assert.Equal(2, completions);
        }
        finally
        {
            Straumur.Events.Success -= Local;
            Events.SuccessAsync -= Global;
            Events.CheckoutCompletionAsync -= Complete;
        }
    }

    [Fact]
    public async Task ConcurrentCallbacksWithStaleUnpaidReadsClaimOnlyOneNotification()
    {
        using var f = await Fixture.CreateAsync();
        f.Orders = new ConcurrentReads(f.Orders);
        var notifications = 0;
        var completions = 0;
        Task Notify(object sender, SuccessEventArgs args) { Interlocked.Increment(ref notifications); return Task.CompletedTask; }
        Task Complete(object sender, SuccessEventArgs args) { Interlocked.Increment(ref completions); return Task.CompletedTask; }
        Events.SuccessAsync += Notify;
        Events.CheckoutCompletionAsync += Complete;
        try
        {
            var results = await Task.WhenAll(f.Controller.Post(f.Response), f.Controller.Post(f.Response)).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.All(results, result => Assert.IsType<OkResult>(result));
            Assert.Equal(1, notifications);
            Assert.Equal(2, completions);
        }
        finally
        {
            Events.SuccessAsync -= Notify;
            Events.CheckoutCompletionAsync -= Complete;
        }
    }

    [Fact]
    public async Task NotificationFailureStillAttemptsCompletionAndIsNotReplayed()
    {
        using var f = await Fixture.CreateAsync();
        var notifications = 0;
        var completions = 0;
        Task Notify(object sender, SuccessEventArgs args) { notifications++; throw new InvalidOperationException("notification failed"); }
        Task Complete(object sender, SuccessEventArgs args) { completions++; return Task.CompletedTask; }
        Events.SuccessAsync += Notify;
        Events.CheckoutCompletionAsync += Complete;
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Controller.Post(f.Response));
            Assert.Equal(1, completions);
            Assert.IsType<OkResult>(await f.Controller.Post(f.Response));
            Assert.Equal(1, notifications);
            Assert.Equal(2, completions);
        }
        finally
        {
            Events.SuccessAsync -= Notify;
            Events.CheckoutCompletionAsync -= Complete;
        }
    }

    [Theory]
    [InlineData(PaymentEvent.Refund)]
    [InlineData(PaymentEvent.Adjustment)]
    public async Task NonPaymentEventsDoNotWritePaymentState(PaymentEvent eventType)
    {
        using var f = await Fixture.CreateAsync();
        f.Response.AdditionalData.EventType = eventType;
        f.Sign();
        Assert.IsType<OkResult>(await f.Controller.Post(f.Response));
        Assert.False((await f.Orders.GetAsync(f.PaymentId))!.Paid);
        using var db = f.GetDatabase();
        Assert.Empty(await db.GetTable<PaymentData>().ToListAsync());
    }

    [Theory]
    [InlineData("invalid-signature")]
    [InlineData("declined")]
    [InlineData("refund")]
    [InlineData("adjustment")]
    [InlineData("recurring-authorization")]
    public async Task PaidRecordDoesNotBypassCallbackValidationOrEventFiltering(string scenario)
    {
        using var f = await Fixture.CreateAsync(scenario == "recurring-authorization");
        var order = (await f.Orders.GetAsync(f.PaymentId))!;
        order.Paid = true;
        await f.Orders.UpdateAsync(order);
        switch (scenario)
        {
            case "declined": f.Response.Success = "false"; break;
            case "refund": f.Response.AdditionalData.EventType = PaymentEvent.Refund; break;
            case "adjustment": f.Response.AdditionalData.EventType = PaymentEvent.Adjustment; break;
        }
        f.Sign();
        if (scenario == "invalid-signature") f.Response.HmacSignature = "invalid";
        var deliveries = 0;
        Task Complete(object sender, SuccessEventArgs args) { deliveries++; return Task.CompletedTask; }
        Events.CheckoutCompletionAsync += Complete;
        try
        {
            await f.Controller.Post(f.Response);
            Assert.Equal(0, deliveries);
            Assert.True((await f.Orders.GetAsync(f.PaymentId))!.Paid);
        }
        finally { Events.CheckoutCompletionAsync -= Complete; }
    }

    [Theory]
    [InlineData(PaymentEvent.Authorization)]
    [InlineData(PaymentEvent.Capture)]
    [InlineData(PaymentEvent.Tokenization)]
    public async Task PreviouslyPaidPaymentStillDeliversVerifiedCompletion(PaymentEvent eventType)
    {
        using var f = await Fixture.CreateAsync();
        var order = (await f.Orders.GetAsync(f.PaymentId))!;
        order.Paid = true;
        await f.Orders.UpdateAsync(order);
        f.Response.AdditionalData.EventType = eventType;
        f.Sign();
        var deliveries = 0;
        Task Complete(object sender, SuccessEventArgs args) { deliveries++; return Task.CompletedTask; }
        Events.CheckoutCompletionAsync += Complete;
        try
        {
            Assert.IsType<OkResult>(await f.Controller.Post(f.Response));
            Assert.Equal(1, deliveries);
        }
        finally { Events.CheckoutCompletionAsync -= Complete; }
    }

    sealed class ConcurrentReads(IOrderService inner) : IOrderService
    {
        readonly TaskCompletionSource _bothRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int _reads;
        public async Task<OrderStatus?> GetAsync(Guid id)
        {
            var order = await inner.GetAsync(id);
            if (Interlocked.Increment(ref _reads) == 2) _bothRead.TrySetResult();
            await _bothRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return order;
        }
        public Task<OrderStatus?> GetByCustomAsync(string id) => inner.GetByCustomAsync(id);
        public Task UpdateAsync(OrderStatus order) => inner.UpdateAsync(order);
        public Task<OrderStatus> InsertAsync(decimal total, PaymentSettings settings, object provider, string? data, HttpContext context)
            => inner.InsertAsync(total, settings, provider, data, context);
    }

    sealed class Fixture : IDisposable, IDatabaseFactory
    {
        const string HmacKey = "00112233445566778899aabbccddeeff";
        readonly string _path = Path.Combine(Path.GetTempPath(), $"straumur-test-{Guid.NewGuid():N}.sqlite");
        public Guid PaymentId { get; private set; }
        public IOrderService Orders { get; set; } = null!;
        public Response Response { get; private set; } = null!;
        public IConfiguration Configuration { get; } = new ConfigurationBuilder().AddInMemoryCollection().Build();
        public StraumurResponseController Controller => new(
            NullLogger<StraumurResponseController>.Instance,
            new PaymentsConfiguration { SendEmailAlerts = false }, Orders, this, null!, Configuration)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        public static async Task<Fixture> CreateAsync(bool recurring = false, bool stamped = true, string? alias = null)
        {
            var f = new Fixture();
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
            }).Build();
            new AspNetCore.EnsureTablesExist(f, configuration, NullLogger<AspNetCore.EnsureTablesExist>.Instance).Create();
            f.Orders = new OrderService(new PaymentsConfiguration(), f);
            var provider = JObject.FromObject(new StraumurSettings
            {
                HmacKey = HmacKey, TerminalIdentifier = "shop",
                RecurringProcessingModel = recurring ? RecurringProccessingModel.Subscription : null,
            });
            if (stamped) provider["ekomPaymentProvider"] = "straumur";
            var payment = await f.Orders.InsertAsync(11395, new PaymentSettings
            {
                OrderUniqueId = Guid.NewGuid(), OrderNumber = "HV-test", OrderName = "Test",
                Orders = [], Currency = "ISK", Store = "test", Language = "is-IS",
                ConfigurationKey = alias ?? "",
                CancelUrl = new Uri("https://shop.example/cancel"),
            }, provider, null, new DefaultHttpContext());
            f.PaymentId = payment.UniqueId;
            f.Response = new Response
            {
                MerchantReference = f.PaymentId.ToString(), CheckoutReference = "checkout-test",
                PayfacReference = "transaction-test", Amount = "1139500", Currency = "ISK", Success = "true",
                AdditionalData = new PaymentEventDetails { EventType = PaymentEvent.Authorization, CardNumber = "****1114" },
            };
            f.Sign();
            return f;
        }

        public async Task PayAsync()
        {
            static Task Complete(object sender, SuccessEventArgs args) => Task.CompletedTask;
            Events.CheckoutCompletionAsync += Complete;
            try { Assert.IsType<OkResult>(await Controller.Post(Response)); }
            finally { Events.CheckoutCompletionAsync -= Complete; }
        }

        public Response Refund(string amount, string reference, string key = HmacKey, string success = "true", string currency = "ISK")
        {
            var refund = new Response
            {
                MerchantReference = $"Item;{PaymentId}", CheckoutReference = Response.CheckoutReference,
                PayfacReference = reference, Amount = amount, Currency = currency, Success = success,
                AdditionalData = new PaymentEventDetails { EventType = PaymentEvent.Refund },
            };
            refund.HmacSignature = StraumurResponseHelper.GetHmacSignature(key, refund);
            return refund;
        }

        public void Sign() => Response.HmacSignature = StraumurResponseHelper.GetHmacSignature(HmacKey, Response);
        public DbContext GetDatabase() => new(ProviderName.SQLiteMS, $"Data Source={_path};Pooling=False");
        public SqlConnection GetSqlConnection() => throw new NotSupportedException();
        public void Dispose() => File.Delete(_path);
    }
}
