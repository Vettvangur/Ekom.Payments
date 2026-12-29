using LinqToDB;
using LinqToDB.Mapping;
using System.Data.Common;

namespace Ekom.Payments.Straumur;

/// <summary>Verified events for manual reconciliation only. Never replay these as order transactions.</summary>
[Table(Name = "EkomStraumurUnmatchedWebhooks")]
internal sealed class UnmatchedWebhook
{
    [PrimaryKey, Column(Length = 200), NotNull]
    public string PayfacReference { get; init; } = null!;

    [Column]
    public Guid? PaymentId { get; init; }

    [Column(Length = 200)]
    public string? CheckoutReference { get; init; }

    [Column(Length = 32), NotNull]
    public string EventType { get; init; } = null!;

    [Column(Length = 32), NotNull]
    public string AmountMinorUnits { get; init; } = null!;

    [Column(Length = 3), NotNull]
    public string Currency { get; init; } = null!;

    [Column(Length = 5), NotNull]
    public string Success { get; init; } = null!;

    [Column, NotNull]
    public DateTime ReceivedUtc { get; init; }

    internal static async Task SaveAsync(IDatabaseFactory factory, Guid? paymentId, Response response)
    {
        // Keep only the fields needed to find the event at Straumur. Even Reason can contain card details.
        var receipt = new UnmatchedWebhook
        {
            PayfacReference = response.PayfacReference,
            PaymentId = paymentId,
            CheckoutReference = response.CheckoutReference,
            EventType = (response.AdditionalData?.EventType ?? PaymentEvent.Authorization).ToString(),
            AmountMinorUnits = response.Amount,
            Currency = response.Currency,
            Success = response.Success,
            ReceivedUtc = DateTime.UtcNow,
        };

        await using var db = factory.GetDatabase();
        var table = await db.CreateTableAsync<UnmatchedWebhook>(tableOptions: TableOptions.CreateIfNotExists);
        try
        {
            await db.InsertAsync(receipt);
        }
        catch (DbException)
        {
            // Concurrent deliveries share one payfac reference. Only acknowledge a confirmed duplicate.
            var saved = await table.SingleOrDefaultAsync(x => x.PayfacReference == receipt.PayfacReference);
            if (saved == null || saved.PayfacReference != receipt.PayfacReference || saved.PaymentId != receipt.PaymentId
                || saved.CheckoutReference != receipt.CheckoutReference || saved.EventType != receipt.EventType
                || saved.AmountMinorUnits != receipt.AmountMinorUnits || saved.Currency != receipt.Currency
                || saved.Success != receipt.Success)
                throw;
        }
    }
}
