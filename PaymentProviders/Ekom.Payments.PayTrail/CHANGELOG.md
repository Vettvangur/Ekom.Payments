# Changelog

## Unreleased

- Retry SQL Server deadlocks when recording callbacks without changing the verified payment outcome. Return HTTP 503 with Retry-After when retries are exhausted.

## [1.1.2](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.PayTrail-v1.1.1...Ekom.Payments.PayTrail-v1.1.2) (2026-12-08)


### Bug Fixes

* **paytrail:** retry callback payment recording after deadlocks ([#138](https://github.com/Vettvangur/Ekom.Payments/issues/138)) ([8fde7c3](https://github.com/Vettvangur/Ekom.Payments/commit/8fde7c3cee4e00cc58a7f6d526ae20bdcccecbbc))

## [1.1.1](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.PayTrail-v1.1.0...Ekom.Payments.PayTrail-v1.1.1) (2026-11-18)


### Bug Fixes

* correct amount, verification and redirect defects in the gateways ([#125](https://github.com/Vettvangur/Ekom.Payments/issues/125)) ([36ffbe3](https://github.com/Vettvangur/Ekom.Payments/commit/36ffbe33c8126ba747db9d9cd0985d6e9ea3cc9f))

## [1.1.0](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.PayTrail-v1.0.0...Ekom.Payments.PayTrail-v1.1.0) (2026-11-16)


### Features

* build the payment providers on Ekom's order payments ([#118](https://github.com/Vettvangur/Ekom.Payments/issues/118)) ([ede309e](https://github.com/Vettvangur/Ekom.Payments/commit/ede309e72485a176a7726d5dfb7a6a58de7de20d))

## [1.0.0](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.PayTrail-v0.2.98...Ekom.Payments.PayTrail-v1.0.0) (2026-11-12)


### Features

* **umbraco:** add Umbraco 19 package and Ekom package logo ([ffb8416](https://github.com/Vettvangur/Ekom.Payments/commit/ffb84167707f63ab2ea4d14892cc59d775431a74))


### Bug Fixes

* **packaging:** use the Ekom logo as the NuGet package icon ([7f01502](https://github.com/Vettvangur/Ekom.Payments/commit/7f015022c3541e1e17da969ce1863643dcacd2ea))

## [0.2.98](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.PayTrail-v0.2.97...Ekom.Payments.PayTrail-v0.2.98) (2026-11-05)


### Bug Fixes

* publish payment providers independently with GitHub Actions ([2463eb0](https://github.com/Vettvangur/Ekom.Payments/commit/2463eb04ada2125a57554e1c905e699869355633))
* publish payment providers independently with GitHub Actions ([1c58f9a](https://github.com/Vettvangur/Ekom.Payments/commit/1c58f9a3b5ec755f4485923f782c4e824ce06c84))
