# Signing releases

The Release workflow signs `Markdowny.exe`, `Markdowny.dll`, and `Markdowny.Core.dll` with
[Azure Artifact Signing](https://learn.microsoft.com/azure/artifact-signing/) (formerly Trusted
Signing) once the settings below exist. Until then it builds the same zips unsigned and says so with
a warning on the run. The .NET and Windows App SDK files in the zip are already signed by Microsoft.

Signed files show the publisher's name instead of "Unknown publisher" when Windows asks before running
them. SmartScreen can still warn about a new download until enough people have run it; the warning
goes away as the signature builds reputation.

Every tagged release also gets a [build provenance attestation](https://docs.github.com/actions/security-for-github-actions/using-artifact-attestations),
signed or not: GitHub's own record that the zips were built by this repository's Release workflow
from the tagged commit. That needs no setup.

## One-time setup in Azure

1. Create an Artifact Signing account and a **Public Trust** certificate profile, and complete
   identity validation for the name the certificate should show (Microsoft's quickstart covers it).
   Note the account's endpoint (for example `https://eus.codesigning.azure.net/`), the account name,
   and the profile name.
2. Create an app registration (or a user-assigned managed identity) for GitHub Actions. Give it the
   **Artifact Signing Certificate Profile Signer** role on the certificate profile, and nothing else.
3. Add a federated credential to it for GitHub Actions with:
   - Organization and repository: this repository.
   - Entity type: **Environment**, name `release`.

   The workflow's signing job runs in the `release` environment, so no other job, branch, or pull
   request can get a token for this identity.

## One-time setup in GitHub

In the repository's **Settings > Environments**, open (or create) `release`:

- **Environment secrets**: `AZURE_CLIENT_ID` (the app registration's client ID), `AZURE_TENANT_ID`,
  and `AZURE_SUBSCRIPTION_ID` (the subscription that holds the signing account).
- **Environment variables**: `SIGNING_ENDPOINT`, `SIGNING_ACCOUNT`, and `SIGNING_PROFILE`, from step 1.
  Signing turns on when `SIGNING_ACCOUNT` is set.
- **Deployment branches and tags** (optional): limit it to tags matching `v*` so only releases
  can sign. Manual dry runs from a branch are then refused at the signing job; leave `main` allowed
  too if you want dry runs to test signing.
- **Required reviewers** (optional): someone has to approve each release before it is signed.

## Checking it

Run **Actions > Release > Run workflow** on `main`. The `package` job's "Check signatures" step lists
each file with `Valid` and the certificate's subject, and fails if a file isn't signed and timestamped.
The signed zips are kept as the run's `markdowny-zips` artifact; no release is created.
