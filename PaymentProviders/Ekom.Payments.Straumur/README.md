# Straumur callback order identification

New checkout requests use `ekom:v1;<escaped order number>;<order ID>;<payment ID>`
as the merchant reference. The payment ID stays last, so old callbacks containing
only a payment ID or item names followed by a payment ID continue to work.
The callback signature covers the complete merchant reference.

Failure emails prefer the order number in the subject and include both the order
number and ID in the body and structured error log. If the payment lookup fails,
these details come from the callback reference and are explicitly marked
**unverified**. They are diagnostic hints only: they never select the payment or
allow a transaction to be recorded without signature verification. Stored payment
details take precedence once available.

References respect Straumur's [200-character limit](https://docs.straumur.is/hosted-checkout/basic-checkout-request).
If an encoded order number alone is too long, the full order ID is retained instead.
The existing `AddOrderToReference` option still includes item names when they fit;
otherwise the order and payment identifiers take priority.

For payments initiated before this change, a database outage can still prevent
order identification. Search the payment ID in `Straumur Payment Request` logs,
which contain `OrderNumber`, `OrderUniqueId` and `PaymentId` together. This change
cannot add order details to references already sent to Straumur.

## Webhook key rotation and refunds

The controller checks the key saved at checkout first. If verification fails for
a payment identified as Straumur, it also checks the current webhook HMAC key
under `Ekom:Payments:straumur:hmacKey`. A payment with a custom `ConfigurationKey`
uses that section instead of `straumur`. If the section specifies a
`terminalIdentifier`, it must match the terminal saved at checkout.

Use a separate configuration section for each independent webhook key. After a
rotation, make sure the application has loaded the new value. The callback never
rewrites the checkout settings. Legacy payments without a provider stamp can
only use their stored key.

Straumur can send positive or negative refund amounts in minor units. The
controller verifies the amount exactly as received and records its absolute
value in currency units. A repeated delivery with the same refund reference
counts once.

## Unmatched webhooks

Straumur may send events for other sales channels on the same contract. A
checkout can also be missing after a migration. [Repeated delivery failures](https://docs.straumur.is/release-notes/2026/10/15/failing-webhooks)
can disable the whole webhook even while new payments are succeeding.

If a reference has no payment ID, neither payment table has that ID, or the
payment belongs to another provider, the callback verifies the signature with
`Ekom:Payments:straumur:hmacKey`. Configure this key for the receiving webhook.
Without a matching checkout there is no trusted shop alias, so the controller
does not try other shops' keys. Matched payments keep the checks described above.

A verified unmatched event returns HTTP 200 after the provider saves a receipt
in `EkomStraumurUnmatchedWebhooks`. The first such event creates the table in the
payments database, which requires table creation permission. A repeated delivery
with the same `PayfacReference` and receipt fields returns 200 without another row.
A conflicting receipt or unavailable storage returns 503. Missing configuration
returns 503 and an invalid signature returns 403.

Monitor the **Unmatched webhook saved for review** warning. Look up the
`PayfacReference` in Straumur and reconcile the payment and any later refunds
before taking action. Receipts include the payment ID when available, checkout
reference, reported event type, signed amount in minor units, currency, success
flag and UTC receipt time. They exclude the raw payload, card data, reason,
signature and token. Saving a receipt never changes an order or replays a payment.

## Deployment

Straumur requires **Ekom.Payments.Core 1.1.6 or later**, which includes the exact
legacy payment lookup. Updating to this Straumur release brings that minimum Core
version transitively; consumers do not need a separate Core reference solely for
this fix. No production payment is retried by this change.
