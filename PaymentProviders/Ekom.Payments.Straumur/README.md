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

## Deployment

Publish and install the updated **Ekom.Payments.Core** for the exact legacy lookup
and **Ekom.Payments.Straumur** for order-aware references and alerts. Updating only
Straumur does not force an update to Core: its existing minimum Core dependency is
unchanged so independent provider publishing continues to work. Consumers must
explicitly update Core as well. No production payment is retried by this change.
