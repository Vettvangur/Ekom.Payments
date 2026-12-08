using LinqToDB;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ekom.Payments.Tests;

public sealed class LegacyLookupTests
{
    [Fact]
    public async Task BridgeFindsExactPaymentDespiteAnEarlierCustomDataCollision()
    {
        using var factory = new Database();
        var site = new ProviderTestSite();
        var target = site.AddLegacyPayment(1990, new { }, "straumur");
        var collision = site.AddLegacyPayment(1990, new { }, "straumur");
        collision.CustomData = target.UniqueId.ToString();
        using (var db = factory.GetDatabase())
        {
            collision.IPAddress = target.IPAddress = "127.0.0.1";
            await db.InsertAsync(collision);
            await db.InsertAsync(target);
        }
        var orders = new OrderService(new PaymentsConfiguration(), factory);
        var imported = await LegacyPaymentBridge.GetOrImportAsync(site.Payments, orders, target.UniqueId);
        Assert.Equal(target.UniqueId, imported!.PaymentId);
        Assert.Equal(site.OrderId, imported.OrderUniqueId);
        Assert.Single(site.Payments.Payments);
        var predicate = factory.LastDatabase!.LastQuery!.Split("WHERE")[1];
        Assert.DoesNotContain("CustomData", predicate);
        Assert.Contains("UniqueId", predicate);
    }

    [Fact]
    public async Task MissingPaymentDoesNotMatchCustomDataButLegacyCustomLookupStillWorks()
    {
        using var factory = new Database();
        var site = new ProviderTestSite();
        var row = site.AddLegacyPayment(1990, new { }, "straumur");
        row.IPAddress = "127.0.0.1";
        using (var db = factory.GetDatabase()) await db.InsertAsync(row);
        var orders = new OrderService(new PaymentsConfiguration(), factory);
        Assert.Null(await orders.GetByPaymentIdAsync(site.OrderId));
        Assert.Null(await LegacyPaymentBridge.GetOrImportAsync(site.Payments, orders, site.OrderId));
        Assert.Empty(site.Payments.Payments);
        Assert.Equal(row.UniqueId, (await orders.GetAsync(site.OrderId))!.UniqueId);
        Assert.Equal(row.UniqueId, (await orders.GetByCustomAsync(site.OrderId.ToString()))!.UniqueId);
    }

    sealed class Database : IDatabaseFactory, IDisposable
    {
        readonly string path = Path.Combine(Path.GetTempPath(), $"legacy-lookup-{Guid.NewGuid():N}.sqlite");
        public DbContext? LastDatabase { get; private set; }
        public Database()
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
            }).Build();
            new EnsureTablesExist(this, config, NullLogger<EnsureTablesExist>.Instance).Create();
        }
        public DbContext GetDatabase() => LastDatabase = new(ProviderName.SQLiteMS, $"Data Source={path};Pooling=False");
        public SqlConnection GetSqlConnection() => throw new NotSupportedException();
        public void Dispose() => File.Delete(path);
    }
}
