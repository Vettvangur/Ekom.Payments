using LinqToDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Globalization;

namespace Ekom.Payments.Straumur;

// Ekom 0.2 has one payment detail row per checkout, with the original response in CustomData.
internal sealed record StraumurRefund(string PayfacReference, decimal Amount, string Currency, string SignedMinorUnits, DateTime ReceivedUtc)
{
    internal static StraumurRefund? TryCreate(Response response, string currency)
    {
        if (string.IsNullOrWhiteSpace(response.PayfacReference)
            || string.IsNullOrWhiteSpace(currency)
            || !string.Equals(response.Currency, currency, StringComparison.OrdinalIgnoreCase)
            || !decimal.TryParse(response.Amount, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minorUnits)
            || minorUnits == 0)
            return null;

        return new(response.PayfacReference, Math.Abs(minorUnits) / 100m, currency, response.Amount, DateTime.UtcNow);
    }

    internal async Task<bool> TryRecordAsync(IDatabaseFactory databaseFactory, Guid paymentId)
    {
        await using var db = databaseFactory.GetDatabase();
        var payment = db.PaymentData.Where(p => p.Id == paymentId);

        // Compare and update the same snapshot so simultaneous partial refunds cannot overwrite each other.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var original = await payment.Select(p => p.CustomData).SingleOrDefaultAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(original))
                return false;

            var data = JsonConvert.DeserializeObject<JObject>(original, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })
                ?? throw new JsonSerializationException("Missing Straumur payment details.");
            var refunds = (JArray?)data["Refunds"] ?? new JArray();

            // The event type is outside the signed fields. A replay of the original payment is not a refund.
            if ((string?)data["PayfacReference"] == PayfacReference
                || refunds.Any(r => (string?)r["PayfacReference"] == PayfacReference))
                return true;

            refunds.Add(JObject.FromObject(this));
            data["Refunds"] = refunds;
            var updated = data.ToString(Formatting.None);
            if (await payment.Where(p => p.CustomData == original)
                .Set(p => p.CustomData, updated).UpdateAsync().ConfigureAwait(false) == 1)
                return true;
        }

        throw new InvalidOperationException($"Concurrent updates prevented recording a Straumur refund for payment {paymentId}.");
    }
}
