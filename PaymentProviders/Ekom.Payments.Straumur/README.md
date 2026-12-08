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

Straumur requires **Ekom.Payments.Core 1.1.6 or later**, which includes the exact
legacy payment lookup. Updating to this Straumur release brings that minimum Core
version transitively; consumers do not need a separate Core reference solely for
this fix. No production payment is retried by this change.
