<h1 align="center">
Ekom 
 
[![Nuget](https://img.shields.io/nuget/vpre/Ekom.U10?color=ed0f0f)](https://www.nuget.org/packages/Ekom.U10/)
[![License](https://img.shields.io/badge/license-MIT-green)](./LICENSE)

</h1>

<h2 align="center">
Open Source Ecommerce package for Umbraco
</h2>

Supports Umbraco version 10+

## Installation
Install the appropriate Umbraco versioned package to your solution (f.x. Ekom.U10)
Install the Ekom.Web package into your sites main project (contains wwwroot)

**NuGet:** [https://www.nuget.org/packages/Ekom.U10](https://www.nuget.org/packages/Ekom.U10)

`dotnet add package Ekom.U10`

`PM> Install-Package Ekom.U10`

##### Ekom.Web

`dotnet add package Ekom.Web`

`PM> Install-Package Ekom.Web`

## Features

- B2B and B2C support
- Headless support
- Multiple currency and language support
- Powerful order management
- Multiple payment providers out of the box and pluggable providers
- Flexible Shipping provider configuration with connection to external services with Íslandspóst, TVG Zimsen or Dropp
- Flexible discounts
- Complex variant support
- Supports integration with external systems like Business Central, Dynamic AX, DK, Salesforce and many more.
- Powerful inventory management
- Google Analytics Ecommerce support
- Built with ASP NET Core with focus on performance and security
- Fully extendable
- And much more...

## Documentation

[Link to documentation](https://vettvangur.gitbook.io/ekom/)


### Straumur callback completion

Straumur uses `Events.CheckoutCompletionAsync` for checkout completion, including verified redeliveries. The Ekom integration must register this handler before callbacks arrive. A missing handler returns an error before payment state is changed. Deploy the matching Ekom and Payments assemblies together; other providers retain their existing success-event flow.

The payment's atomic `Paid` transition claims provider and global success notifications once. `SuccessEventArgs.CompletionHandledSeparately` tells the Ekom success subscriber to log acceptance without running completion there. Notifications are at most once: a process crash after the claim, or a failing subscriber, can leave notifications undelivered. They are not a durable delivery queue and callbacks must not replay them to recover external business effects.

Checkout ownership conflicts can be retried by redelivering the verified gateway callback. Once fulfillment has started, a failure or interruption requires manual reconciliation; callbacks must not replay coupons or fulfillment subscribers. Completed attempts are acknowledged without repeating fulfillment. Refund and adjustment events do not update payment acceptance.

The 0.2 maintenance line is `release/0.2`; `main` retains the newer payment architecture. The planned shared Payments and Straumur releases are both `0.2.100`, with Straumur requiring Core `0.2.100`. Release-please will advance the last-released `0.2.99` version files and manifest entries in separate release PRs. Follow [RELEASING.md](RELEASING.md) for the Core-first release order and the published-package lock-file gate. No package is published by building or testing these changes.
