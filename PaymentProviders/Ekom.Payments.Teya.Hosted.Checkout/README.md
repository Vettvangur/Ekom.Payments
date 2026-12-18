# Teya Hosted Checkout for Ekom

Install `Ekom.Payments.Teya.Hosted.Checkout` and create an Umbraco payment provider node with `basePaymentProvider` set to `teyaHostedCheckout`. Ekom discovers the provider and its background service at startup. Configure the shop's receipt, cancellation and error URLs on the node or through `PaymentSettings`.

This provider handles one-off sales. Teya hosts the payment page and 3D Secure. For a SecurePay migration, keep `Ekom.Payments.Teya`, the `borgun` node and its callback available for payments already started. Switch new orders to the new node after staging verification. The two packages can coexist.

## Set up a store

1. Request a development store with ecommerce enabled. Create ecommerce credentials under Integrations in the [staging Business Portal](https://business.teya.xyz). The OAuth scopes used are `checkout/sessions/create` and `checkout/sessions/id/get`.
2. Register the public HTTPS endpoint `https://shop.example/ekom/payments/teyahostedcheckout/webhook` for the store. Use the PEM public key issued for that webhook, including the header, footer and newlines. Ensure the host preserves the original request body.
3. Configure the store and use a secret provider for the credentials. For example, set `Ekom__Payments__teyaHostedCheckout__ClientId` and `Ekom__Payments__teyaHostedCheckout__ClientSecret` in the deployment environment. Replace the example store ID and public key below.

```json
{
  "Ekom": {
    "Payments": {
      "teyaHostedCheckout": {
        "TestMode": true,
        "StoreId": "11111111-1111-1111-1111-111111111111",
        "WebhookPublicKey": "-----BEGIN PUBLIC KEY-----\n...\n-----END PUBLIC KEY-----",
        "SkipReceiptPage": true,
        "SendLineItems": true
      }
    }
  }
}
```

Set `TestMode` explicitly. Both optional flags default to true. A direct return is requested when `SkipReceiptPage` is enabled. Teya may still display a receipt for currency conversion. The provider sends an item breakdown only when the lines add up to the charged amount. A line with a fractional quantity or indivisible discount is shown as a single line total. Amounts are rounded once to the currency's minor units. Ekom stores up to two decimal places, so a total requiring more precision is rejected.

Use a distinct node and configuration key per store. For per-payment overrides use `settings.SetTeyaHostedCheckoutSettings(new TeyaHostedCheckoutSettings { SendLineItems = false })`. Keep OAuth credentials available through the node or configuration for recovery after restarts and across servers. Credentials supplied only in code are available to lookups on the originating process for up to 24 hours. The webhook uses the public key saved with the attempt.

## Confirmation and recovery

The success URL points to `/ekom/payments/teyahostedcheckout/return?reference=<payment-id>`. Configure your reverse proxy so the request scheme, host and path base reflect the public shop address. The return handler retrieves the stored session from Teya. Confirmed sales redirect to the shop receipt with the payment reference. Unconfirmed returns show a pending message. Customers can refresh to check again. Cancel and terminal error links lead to the configured shop URLs.

The signed webhook, session lookup and recovery worker share one capture key per Ekom payment. The worker checks open attempts aged two minutes to one day every two minutes. An expired session is recorded as cancelled and a completed failed sale as failed. Storage failures on webhook delivery return an error so Teya can retry. Keep the transaction ID for refunds in the Business Portal. This package does not issue refunds, perform delayed capture or store cards.

## Before enabling production

Use [Teya's staging cards](https://docs.teya.com/online-payments/testing) to verify the charged amount in the portal, a 3D Secure challenge, decline and retry, cancellation, expiry and a completed payment with the browser closed. Replay the webhook and confirm a single Ekom capture. Test a refund in the portal. Then create separate credentials and webhook in the [production Business Portal](https://business.teya.com), set the production key and store ID, and set `TestMode` to false.

See the [SecurePay migration guide](https://docs.teya.com/online-payments/migration/securepay-hosted-checkout), [API reference](https://docs.teya.com/apis/online-payments/apis) and [webhook verification guide](https://docs.teya.com/online-payments/webhooks).
