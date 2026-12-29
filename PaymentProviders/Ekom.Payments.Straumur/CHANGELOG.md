# Changelog

## [1.1.7](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v1.1.6...Ekom.Payments.Straumur-v1.1.7) (2026-12-29)


### Bug Fixes

* **straumur:** acknowledge verified unmatched webhooks after saving them for review ([#156](https://github.com/Vettvangur/Ekom.Payments/issues/156)) ([21c5932](https://github.com/Vettvangur/Ekom.Payments/commit/21c5932b86ab4a05648f9bed96781a9752105d11))

## [1.1.6](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v1.1.5...Ekom.Payments.Straumur-v1.1.6) (2026-12-29)


### Bug Fixes

* **straumur:** handle webhook key rotation and negative refund amounts ([16b6885](https://github.com/Vettvangur/Ekom.Payments/commit/16b6885732c473114b52be1d98628927ee86ebe0))
* **straumur:** handle webhook key rotation and negative refund amounts ([c02caca](https://github.com/Vettvangur/Ekom.Payments/commit/c02caca20a10a8b064e2ba44896e81d43fdb2de5))

## [1.1.5](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v1.1.4...Ekom.Payments.Straumur-v1.1.5) (2026-12-16)


### Bug Fixes

* **straumur:** send expiresAt with three fraction digits ([#146](https://github.com/Vettvangur/Ekom.Payments/issues/146)) ([55250e6](https://github.com/Vettvangur/Ekom.Payments/commit/55250e640384e8ae929995a74a3bbb00eae464af))

## [1.1.4](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v1.1.3...Ekom.Payments.Straumur-v1.1.4) (2026-12-14)


### Bug Fixes

* **straumur:** prevent fractional ISK totals from leaving fully paid orders PartiallyPaid ([9644510](https://github.com/Vettvangur/Ekom.Payments/commit/9644510b8dd8935281fb1377a54b3bbcfa98ac33))
* **straumur:** record the rounded checkout total and signed payment amounts ([542df96](https://github.com/Vettvangur/Ekom.Payments/commit/542df96baff70de272798b74840e1ba804a5e4de))

## [1.1.3](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v1.1.2...Ekom.Payments.Straumur-v1.1.3) (2026-12-08)


### Bug Fixes

* **straumur:** require Payments Core 1.1.6 ([#142](https://github.com/Vettvangur/Ekom.Payments/issues/142)) ([6d85aa7](https://github.com/Vettvangur/Ekom.Payments/commit/6d85aa7131a8f86d14383322b6889273d820cb23))

## [1.1.2](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v1.1.1...Ekom.Payments.Straumur-v1.1.2) (2026-12-08)


### Bug Fixes

* **payments:** use exact legacy lookup and identify Straumur orders ([#140](https://github.com/Vettvangur/Ekom.Payments/issues/140)) ([63be867](https://github.com/Vettvangur/Ekom.Payments/commit/63be8676d7e227041c394ebf15b846c5b50ea366))

## [1.1.1](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v1.1.0...Ekom.Payments.Straumur-v1.1.1) (2026-11-18)


### Bug Fixes

* correct amount, verification and redirect defects in the gateways ([#125](https://github.com/Vettvangur/Ekom.Payments/issues/125)) ([36ffbe3](https://github.com/Vettvangur/Ekom.Payments/commit/36ffbe33c8126ba747db9d9cd0985d6e9ea3cc9f))

## [1.1.0](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v1.0.0...Ekom.Payments.Straumur-v1.1.0) (2026-11-16)


### Features

* build the payment providers on Ekom's order payments ([#118](https://github.com/Vettvangur/Ekom.Payments/issues/118)) ([ede309e](https://github.com/Vettvangur/Ekom.Payments/commit/ede309e72485a176a7726d5dfb7a6a58de7de20d))

## [1.0.0](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v0.2.99...Ekom.Payments.Straumur-v1.0.0) (2026-11-12)


### Features

* **umbraco:** add Umbraco 19 package and Ekom package logo ([ffb8416](https://github.com/Vettvangur/Ekom.Payments/commit/ffb84167707f63ab2ea4d14892cc59d775431a74))


### Bug Fixes

* **packaging:** use the Ekom logo as the NuGet package icon ([7f01502](https://github.com/Vettvangur/Ekom.Payments/commit/7f015022c3541e1e17da969ce1863643dcacd2ea))

## [0.2.99](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v0.2.98...Ekom.Payments.Straumur-v0.2.99) (2026-11-11)


### Bug Fixes

* tighten payment callback verification ([1e1e5bb](https://github.com/Vettvangur/Ekom.Payments/commit/1e1e5bb743df8e9d9367bf0bdf39034d91a2c000))
* tighten payment callback verification ([2139022](https://github.com/Vettvangur/Ekom.Payments/commit/2139022b8efe9cc57fedd16e5b7f71a044484fec))

## [0.2.98](https://github.com/Vettvangur/Ekom.Payments/compare/Ekom.Payments.Straumur-v0.2.97...Ekom.Payments.Straumur-v0.2.98) (2026-11-05)


### Bug Fixes

* publish payment providers independently with GitHub Actions ([2463eb0](https://github.com/Vettvangur/Ekom.Payments/commit/2463eb04ada2125a57554e1c905e699869355633))
* publish payment providers independently with GitHub Actions ([1c58f9a](https://github.com/Vettvangur/Ekom.Payments/commit/1c58f9a3b5ec755f4485923f782c4e824ce06c84))
