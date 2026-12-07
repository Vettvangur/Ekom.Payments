# Publishing Payments 0.2 maintenance releases

`release/0.2` is the maintenance branch for the legacy payment integration. It starts at
`e5c66af85686c698edbc10edf1cec6ba9af19aeb`, the final 0.2-era commit with the published
0.2.99 callback-verification fixes. `main` retains the newer 1.x payment architecture;
never merge the maintenance implementation into main as a replacement for it.

Release-please on this branch targets `release/0.2`. Publishing is tag-triggered or
explicitly dispatched against a release tag; pushing a maintenance or fix branch does
not publish packages. Component groups remain defined in `.github/publish-projects.json`.

## Reserved callback-fix releases

| Component | Last released | Next release | Dependency |
| --- | --- | --- | --- |
| Shared Payments group (Core, AspNetCore, U10, U17, U18) | 0.2.99 | 0.2.100 | Existing dependencies |
| Ekom.Payments.Straumur | 0.2.99 | 0.2.100 | Ekom.Payments.Core 0.2.100 |
| Ekom adapters, in Vettvangur/Ekom release/0.2 | 0.2.389 | 0.2.390 | Ekom.Payments.Core 0.2.100 |

NuGet was checked on 2026-12-07: Core/Straumur 0.2.100 and Ekom.U17 0.2.390 were
not published. The production dependency is 0.2.100, with no prerelease suffix.

Payments' version files and manifest retain the last released 0.2.99. Explicit
`release-as` entries reserve 0.2.100 for Core and Straumur. Their release PRs, not the
fix PR, advance the component version files, manifest entries and changelogs together.
Remove these one-release pins after the releases so later maintenance fixes can advance.
Other providers retain their own versions and Core requirements.

## Release order (requires explicit approval)

1. Merge Payments PR #131 into `release/0.2`. Let release-please create or update the
   separate shared-Payments and Straumur 0.2.100 release PRs. Do not merge both release
   PRs together.
2. Merge the shared Payments 0.2.100 release PR first. Tag `Ekom.Payments-v0.2.100`
   publishes Core, AspNetCore, U10, U17 and U18. Wait for the workflow to succeed and
   for Core 0.2.100 to appear on NuGet.org.
3. Verify Straumur against that published Core using `UsePublishedCore=true` and a
   lock file under `obj`. Merge the Straumur 0.2.100 release PR only then. Tag
   `Ekom.Payments.Straumur-v0.2.100` publishes only Straumur; the workflow refuses to
   build it until its declared Core dependency is available on NuGet.org.
4. Refresh Ekom PR #1303's lock files against Core 0.2.100 from NuGet.org, rerun the
   completion/reservation suite on .NET 8 and .NET 10, then merge into Ekom's
   `release/0.2`. Its existing patch-only policy advances 0.2.389 to Ekom 0.2.390; recheck the generated release PR if another release lands first. Merge that release PR to create
   `Ekom-v0.2.390` and publish the Ekom packages.
5. Update the consuming site to Ekom 0.2.390, Straumur 0.2.100 and matching Payments
   Core/adapter packages 0.2.100 in one deployment. The new Straumur callback requires
   the new Ekom completion subscriber. Do not deploy only the provider update.

Steps 3 and 4 both depend on the published Core in step 2. Keeping this sequence
serial makes the release and deployment gate explicit. Neither PR enables auto-merge.

## Validation before publication

The new dependency cannot be restored from NuGet.org until approved publication.
For pre-release validation, pack Core with `-p:Version=0.2.100` into a temporary local
feed and use a separate temporary package cache. This candidate is never uploaded.
The locally generated Ekom lock hashes are candidate hashes, not proof of publication.
After step 2, regenerate them from NuGet.org in a fresh cache before merging Ekom
PR #1303. Do not publish local candidate artifacts or reuse their hashes as release
artifact hashes. This hash refresh is the unavoidable gate while publication is prohibited.

Provider packaging uses `UsePublishedCore=true` and
`NuGetLockFilePath=obj/published-core.packages.lock.json`. The publishing workflow
checks tag/version/manifest consistency, dependency version and public Core availability.
It does not use the checkout's Core project to bypass that dependency.

If a tagged publication fails, rerun that tag's workflow after fixing the cause; do not
move the tag or overwrite a published NuGet version. A branch dispatch without an
explicit release tag is rejected. Leave the separate 1.x release workflow on main alone.
