# Release-please authentication

The organization-owned `Vettvangur Payments Releases` GitHub App is installed only
on `Vettvangur/Ekom.Payments`. It has Contents, Issues and Pull requests read/write
permissions, plus mandatory Metadata read access. Webhooks and user OAuth are not used.

Repository Actions configuration:

- Variable `RELEASE_PLEASE_APP_CLIENT_ID`: `Iv23liSx5nAWbvQ9UI7F` (App ID `6106916`).
- Secret `RELEASE_PLEASE_APP_PRIVATE_KEY`: the complete PEM private key generated
  in the App's Credentials > Key pairs settings.

Both `main` and `release/0.2` mint a short-lived installation token scoped to the
current repository. The token action revokes it after the job. The built-in
`GITHUB_TOKEN` has read-only access; release-please uses the App token so its tags
can trigger package publishing. `RELEASE_PLEASE_TOKEN` is no longer used.

To rotate the signing key, generate a new key in the App settings, update the
repository secret, verify a successful workflow run, then revoke the old key.
Never commit a key or place it in workflow logs.

Changing authentication does not authorize merging release PRs or publishing
additional packages. Ekom uses a separate repository and is outside this App's access.
