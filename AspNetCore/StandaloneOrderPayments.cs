using Ekom.Models.Orders;
using Ekom.Models.Payments;
using Ekom.Services;
using LinqToDB;
using System.Data;
using System.Text.Json;

namespace Ekom.Payments.AspNetCore;

/// <summary>Persists gateway payments for sites that do not have Ekom orders.</summary>
sealed class StandaloneOrderPayments(IDatabaseFactory databaseFactory) : IOrderPayments
{
    public async Task<OrderPayment> CreateAsync(NewOrderPayment payment, CancellationToken ct = default)
    {
        var now = payment.CreatedUtc?.ToUniversalTime() ?? DateTime.UtcNow;
        var paymentId = payment.PaymentId == Guid.Empty ? Guid.NewGuid() : payment.PaymentId;
        var row = new OrderPayment
        {
            PaymentId = paymentId,
            OrderUniqueId = payment.OrderUniqueId == Guid.Empty ? paymentId : payment.OrderUniqueId,
            OrderNumber = payment.OrderNumber,
            AttemptId = payment.AttemptId,
            StoreAlias = payment.StoreAlias,
            ProviderKey = payment.ProviderKey,
            ProviderName = payment.ProviderName,
            ProviderType = payment.ProviderType,
            Amount = payment.Amount,
            Currency = payment.Currency,
            ProviderReference = payment.ProviderReference,
            Settings = payment.Settings,
            ProviderData = payment.ProviderData,
            Member = payment.Member,
            IPAddress = payment.IPAddress,
            UserAgent = payment.UserAgent,
            CreatedUtc = now,
        };

        await using var db = databaseFactory.GetDatabase();
        await using var transaction = await db.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
        row.Sequence = Convert.ToInt32(await db.InsertWithIdentityAsync(row, token: ct).ConfigureAwait(false));
        await db.InsertAsync(new OrderPaymentTransaction
        {
            PaymentId = row.PaymentId,
            OrderUniqueId = row.OrderUniqueId,
            Type = PaymentTransactionType.Requested,
            Amount = row.Amount,
            Currency = row.Currency,
            Actor = payment.Actor ?? "Customer",
            OccurredUtc = now,
            ReceivedUtc = now,
            IdempotencyKey = $"{row.PaymentId:N}:Requested",
        }, token: ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return row;
    }

    public async Task<PaymentRecordResult> RecordAsync(PaymentTransaction transaction, CancellationToken ct = default)
    {
        // Commit the verified outcome before running site event handlers.
        var isCapture = transaction.Type == PaymentTransactionType.Captured;
        var commitToken = isCapture ? CancellationToken.None : ct;
        var key = string.IsNullOrWhiteSpace(transaction.IdempotencyKey)
            ? $"{transaction.PaymentId:N}:{transaction.Type}:{transaction.TransactionId}"
            : transaction.IdempotencyKey;
        OrderStatus? success = null;
        OrderPayment payment;
        OrderPaymentTransaction row;

        await using (var db = databaseFactory.GetDatabase())
        {
            await using var scope = await db.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
            payment = await db.GetTable<OrderPayment>()
                .SingleAsync(x => x.PaymentId == transaction.PaymentId, ct).ConfigureAwait(false);
            var transactions = db.GetTable<OrderPaymentTransaction>().Where(x => x.PaymentId == payment.PaymentId);
            var existing = await transactions.SingleOrDefaultAsync(x => x.IdempotencyKey == key, ct).ConfigureAwait(false);
            if (existing != null)
            {
                return new PaymentRecordResult(false, null, existing);
            }

            var previousCapture = isCapture && await transactions
                .AnyAsync(x => x.TypeCol == nameof(PaymentTransactionType.Captured), ct).ConfigureAwait(false);
            var now = DateTime.UtcNow;
            row = new OrderPaymentTransaction
            {
                PaymentId = payment.PaymentId,
                OrderUniqueId = payment.OrderUniqueId,
                Type = transaction.Type,
                Amount = transaction.Amount ?? payment.Amount,
                Currency = payment.Currency,
                TransactionId = transaction.TransactionId,
                AuthorizationCode = transaction.AuthorizationCode,
                MaskedCardNumber = transaction.MaskedCardNumber,
                CardBrand = transaction.CardBrand,
                PaymentMethod = transaction.PaymentMethod,
                Message = transaction.Message,
                Actor = transaction.Actor ?? payment.ProviderName,
                OccurredUtc = transaction.OccurredUtc?.ToUniversalTime() ?? now,
                ReceivedUtc = now,
                IdempotencyKey = key,
                Details = transaction.Details == null ? null : JsonSerializer.Serialize(transaction.Details),
                RawData = transaction.RawData,
            };
            row.Id = Convert.ToInt32(await db.InsertWithIdentityAsync(row, token: ct).ConfigureAwait(false));

            if (isCapture && !previousCapture)
            {
                // An imported payment may have been completed by a 1.0 provider already.
                var legacyRow = await db.OrderStatus.SingleOrDefaultAsync(x => x.UniqueId == payment.PaymentId, ct)
                    .ConfigureAwait(false);
                if (legacyRow is not { Paid: true })
                {
                    success = legacyRow ?? LegacyEventOrder(payment);
                    success.Paid = true;
                    if (legacyRow != null)
                    {
                        await db.OrderStatus.Where(x => x.UniqueId == payment.PaymentId)
                            .Set(x => x.Paid, true).UpdateAsync(ct).ConfigureAwait(false);
                    }
                }
            }

            await scope.CommitAsync(commitToken).ConfigureAwait(false);
        }

        if (success != null)
        {
            await Events.OnSuccessAsync(this, new SuccessEventArgs { OrderStatus = success }).ConfigureAwait(false);
        }

        return new PaymentRecordResult(true, isCapture ? PaymentStatus.Paid : null, row, success != null);
    }

    private static OrderStatus LegacyEventOrder(OrderPayment payment) => new()
    {
        UniqueId = payment.PaymentId,
        ReferenceId = payment.Sequence,
        OrderName = payment.GetPaymentSettings()?.OrderName ?? payment.OrderNumber,
        Member = payment.Member,
        Amount = payment.Amount,
        Date = DateTime.SpecifyKind(payment.CreatedUtc, DateTimeKind.Utc).ToLocalTime(),
        IPAddress = payment.IPAddress ?? string.Empty,
        UserAgent = payment.UserAgent,
        EkomPaymentSettingsData = payment.Settings ?? "{}",
        EkomPaymentProviderData = payment.ProviderData,
        CustomData = payment.ProviderReference,
    };

    public async Task<OrderPayment?> GetAsync(Guid paymentId, CancellationToken ct = default)
    {
        await using var db = databaseFactory.GetDatabase();
        return await db.GetTable<OrderPayment>().SingleOrDefaultAsync(x => x.PaymentId == paymentId, ct).ConfigureAwait(false);
    }

    public async Task<OrderPayment?> GetByProviderReferenceAsync(string providerType, string providerReference, CancellationToken ct = default)
    {
        await using var db = databaseFactory.GetDatabase();
        return await db.GetTable<OrderPayment>()
            .Where(x => x.ProviderType == providerType && x.ProviderReference == providerReference)
            .OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OrderPayment>> GetOpenPaymentsAsync(string providerType, DateTime createdAfterUtc, CancellationToken ct = default)
    {
        await using var db = databaseFactory.GetDatabase();
        var transactions = db.GetTable<OrderPaymentTransaction>();
        return await db.GetTable<OrderPayment>()
            .Where(x => x.ProviderType == providerType && x.CreatedUtc >= createdAfterUtc
                && !transactions.Any(t => t.PaymentId == x.PaymentId && t.TypeCol != nameof(PaymentTransactionType.Requested)))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<OrderPaymentsView> GetForOrderAsync(Guid orderId, CancellationToken ct = default)
    {
        await using var db = databaseFactory.GetDatabase();
        var payments = await db.GetTable<OrderPayment>().Where(x => x.OrderUniqueId == orderId)
            .OrderByDescending(x => x.Sequence).ToListAsync(ct).ConfigureAwait(false);
        var transactions = await db.GetTable<OrderPaymentTransaction>().Where(x => x.OrderUniqueId == orderId)
            .OrderBy(x => x.Id).ToListAsync(ct).ConfigureAwait(false);
        var byPayment = transactions.ToLookup(x => x.PaymentId);
        var attempts = payments.Select(x => ToAttempt(x, byPayment[x.PaymentId])).ToArray();
        var current = attempts.FirstOrDefault(x => x.Status is "Paid" or "Authorized") ?? attempts.FirstOrDefault();
        return new OrderPaymentsView(current, attempts, []);
    }

    private static OrderPaymentAttempt ToAttempt(OrderPayment payment, IEnumerable<OrderPaymentTransaction> transactions)
    {
        var capture = transactions.LastOrDefault(x => x.Type == PaymentTransactionType.Captured);
        var authorization = transactions.LastOrDefault(x => x.Type == PaymentTransactionType.Authorized);
        var latest = transactions.LastOrDefault(x => x.Type != PaymentTransactionType.Note);
        var details = capture ?? authorization ?? latest;
        return new OrderPaymentAttempt
        {
            PaymentId = payment.PaymentId,
            AttemptId = payment.AttemptId,
            Provider = payment.ProviderName,
            ProviderType = payment.ProviderType,
            Status = latest?.Type switch
            {
                PaymentTransactionType.Refunded => "Refunded",
                PaymentTransactionType.Voided => "Voided",
                _ when capture != null => "Paid",
                _ when authorization != null => "Authorized",
                PaymentTransactionType.Failed => "Failed",
                PaymentTransactionType.Cancelled => "Cancelled",
                _ => "Pending",
            },
            Amount = details?.Amount ?? payment.Amount,
            Currency = payment.Currency,
            TransactionId = details?.TransactionId,
            CreatedUtc = payment.CreatedUtc,
            AuthorizedUtc = authorization?.OccurredUtc,
            CapturedUtc = capture?.OccurredUtc,
            AuthorizationCode = details?.AuthorizationCode,
            MaskedCardNumber = details?.MaskedCardNumber,
            CardBrand = details?.CardBrand,
            PaymentMethod = details?.PaymentMethod,
            Message = latest?.Message,
            Details = details?.GetDetails() ?? [],
            RawData = details?.RawData,
            Events = transactions.Select(x => new OrderPaymentEvent(
                x.TypeCol, x.Amount, x.Currency, x.OccurredUtc, x.Message, x.Actor, x.TransactionId, x.ManualStatusCol)).ToArray(),
        };
    }

    public async Task<IReadOnlyDictionary<Guid, OrderPaymentAttempt>> GetCurrentPaymentsAsync(
        IReadOnlyCollection<Guid> orderIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, OrderPaymentAttempt>();
        foreach (var orderId in orderIds)
        {
            if ((await GetForOrderAsync(orderId, ct).ConfigureAwait(false)).Current is { } current)
            {
                result[orderId] = current;
            }
        }
        return result;
    }

    public async Task<Guid?> FindOrderAsync(string paymentIdOrTransactionId, CancellationToken ct = default)
    {
        if (Guid.TryParse(paymentIdOrTransactionId, out var id) && await GetAsync(id, ct).ConfigureAwait(false) is { } payment)
        {
            return payment.OrderUniqueId;
        }

        await using var db = databaseFactory.GetDatabase();
        return await db.GetTable<OrderPaymentTransaction>().Where(x => x.TransactionId == paymentIdOrTransactionId)
            .OrderByDescending(x => x.Id).Select(x => (Guid?)x.OrderUniqueId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }
}
