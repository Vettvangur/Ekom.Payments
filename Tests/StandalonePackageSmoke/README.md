# Standalone package smoke test

Run from the repository root with the .NET 11 SDK. The test consumes NuGet packages, not
project references. It enumerates the payment plugin types and checks that the real
composer registers and can construct the providers and polling services without starting
Umbraco, opening a database connection, or making a gateway request.

```powershell
$scratch = Join-Path $env:TEMP ("ekom-payment-smoke-" + [Guid]::NewGuid().ToString("N"))
$feed = Join-Path $scratch "feed"
$env:NUGET_PACKAGES = Join-Path $scratch "packages"
$test = "Tests/StandalonePackageSmoke/StandalonePackageSmoke.csproj"

dotnet pack AspNetCore/Ekom.Payments.AspNetCore.csproj -c Release -o $feed
dotnet pack Umbraco/Ekom.Payments.U19/Ekom.Payments.U19.csproj -c Release -o $feed

foreach ($scenario in "Baseline", "MinLidan", "Current") {
    dotnet restore $test -p:PackageScenario=$scenario "-p:RestoreAdditionalProjectSources=$feed"
    if ($LASTEXITCODE -ne 0) { throw "Restore failed: $scenario" }
    dotnet run --no-restore -c Release --project $test -p:PackageScenario=$scenario -- $scenario
    if ($LASTEXITCODE -ne 0) { throw "Smoke test failed: $scenario" }
}
```

`Baseline` reproduces the two missing interface errors with the published 1.0.0 adapter.
`MinLidan` uses the new adapter with published Borgun and Consumer Loans binaries.
`Current` uses the new adapter with published Teya, Teya Hosted Checkout and Consumer Loans binaries.
