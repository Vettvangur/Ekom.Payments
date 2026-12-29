# Changelog

## [0.2.101](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v0.2.100...Ekom.Payments.Straumur-v0.2.101) (2026-12-29)


### Bug Fixes

* **straumur:** handle refund webhooks and key rotation on Ekom 0.2 ([#154](https://github.com/Vettvangur/Ekom.Payments/issues/154)) ([54740c7](https://github.com/Vettvangur/Ekom.Payments/commit/54740c780a95e890c5931478463f40b082dc3c1f))

## [0.2.100](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v0.2.99...Ekom.Payments.Straumur-v0.2.100) (2026-12-07)

- Retry verified checkout completion through a dedicated Core callback without replaying provider/global payment-success notifications. Claim payment acceptance and details atomically across concurrent requests.
- Ignore refund and adjustment callbacks before payment writes. Preserve order context and both notification/completion failures when reporting errors.
- Requires the matching Ekom completion integration and Core contract. Target Straumur `0.2.100` on `release/0.2`, requiring published Core `0.2.100`; nothing is published by this change.

## [0.2.99](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v0.2.98...Ekom.Payments.Straumur-v0.2.99) (2026-11-11)


### Bug Fixes

* tighten payment callback verification ([1e1e5bb](https://github.com/Vettvangur/Ekom.Payments/commit/1e1e5bb743df8e9d9367bf0bdf39034d91a2c000))
* tighten payment callback verification ([2139022](https://github.com/Vettvangur/Ekom.Payments/commit/2139022b8efe9cc57fedd16e5b7f71a044484fec))

## [0.2.98](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v0.2.97...Ekom.Payments.Straumur-v0.2.98) (2026-11-05)


### Bug Fixes

* publish payment providers independently with GitHub Actions ([2463eb0](https://github.com/Vettvangur/Ekom.Payments/commit/2463eb04ada2125a57554e1c905e699869355633))
* publish payment providers independently with GitHub Actions ([1c58f9a](https://github.com/Vettvangur/Ekom.Payments/commit/1c58f9a3b5ec755f4485923f782c4e824ce06c84))
