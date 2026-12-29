# Straumur refunds on Ekom 0.2

Use Ekom 0.2.390 or later on the 0.2 line with Ekom.Payments.Core 0.2.100
and matching payment adapters. Checkout still requires the completion handler
introduced in Ekom 0.2.390.

Straumur sends refunds to the existing `/ekom/payments/straumurresponse`
endpoint. The provider verifies the signed amount as received. For a paid
checkout it appends each successful refund once per `PayfacReference` to
the `Refunds` array in `EkomPayments.CustomData`. Each entry includes the
reference, currency, original `SignedMinorUnits`, positive `Amount` in
currency units and `ReceivedUtc`. For example, `-447700` and `447700`
both represent a refund of 4,477 ISK.

The original payment details, total and paid flag stay intact. Refunds do
not trigger checkout or payment success callbacks. Ekom 0.2 has no native
refunded order status. No schema change is needed.

Refunds for unpaid orders, unsuccessful refunds, zero or malformed amounts,
currency mismatches and missing references are ignored. A paid order with
missing payment details returns HTTP 500 so Straumur can retry.

## Webhook key rotation

The callback checks the key saved at checkout first. For payments stamped
as Straumur it can also use the current `Ekom:Payments:straumur:hmacKey`.
When checkout used a custom `ConfigurationKey`, the callback uses that
section instead of `straumur`. A configured `terminalIdentifier` must match
the stored terminal. Use a separate section for each independent webhook
key. Older payments without a provider stamp require their original key.
