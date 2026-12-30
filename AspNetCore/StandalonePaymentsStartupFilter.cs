using Ekom.Models.Payments;
using LinqToDB;
using LinqToDB.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Data.Common;

namespace Ekom.Payments.AspNetCore;

sealed class StandalonePaymentsStartupFilter(
    IDatabaseFactory databaseFactory,
    IConfiguration configuration,
    ILogger<StandalonePaymentsStartupFilter> logger) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        try
        {
            using var db = databaseFactory.GetDatabase();
            db.CreateTable<OrderPayment>(tableOptions: TableOptions.CreateIfNotExists);
            db.CreateTable<OrderPaymentTransaction>(tableOptions: TableOptions.CreateIfNotExists);

            var sqlServer = UmbracoDatabaseConfiguration.GetDatabaseProvider(configuration) == UmbracoDatabaseProvider.SqlServer;
            EnsureIndex(db, sqlServer, "EkomOrderPayments", nameof(OrderPayment.PaymentId), unique: true);
            EnsureIndex(db, sqlServer, "EkomOrderPayments", nameof(OrderPayment.OrderUniqueId));
            EnsureIndex(db, sqlServer, "EkomOrderPaymentTransactions", nameof(OrderPaymentTransaction.IdempotencyKey), unique: true);
            EnsureIndex(db, sqlServer, "EkomOrderPaymentTransactions", nameof(OrderPaymentTransaction.PaymentId));
            EnsureIndex(db, sqlServer, "EkomOrderPaymentTransactions", nameof(OrderPaymentTransaction.OrderUniqueId));
        }
        catch (DbException ex)
        {
            logger.LogError(ex, "Failed to create the standalone payment tables.");
        }

        next(app);
    };

    private static void EnsureIndex(DbContext db, bool sqlServer, string table, string column, bool unique = false)
    {
        var index = $"IX_{table}_{column}";
        var kind = unique ? "UNIQUE INDEX" : "INDEX";
        db.Execute(sqlServer
            ? $"""
               IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{index}' AND object_id = OBJECT_ID('{table}'))
                   CREATE {kind} {index} ON {table} ([{column}]);
               """
            : $"CREATE {kind} IF NOT EXISTS {index} ON {table} ([{column}]);");
    }
}
