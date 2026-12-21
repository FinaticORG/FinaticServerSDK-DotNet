# Contributing

Issue hygiene (templates, sizing, status flow) follows
[`.github/CONTRIBUTING.md`](.github/CONTRIBUTING.md). This file covers the code.

## Branches

Work on a feature branch, open a pull request into `develop`, then promote
`develop` to `main` with a pull request. Releases are cut from `main`.
Use conventional commit subjects (`feat:`, `fix:`, `docs:`, `chore:`); the
release changelog is written from them.

## Generated vs hand-written code

Files listed in `.openapi-generator/FILES` are generated; never edit them by
hand. `src/Finatic.Server/Helpers/*.g.cs` are written by
`scripts/post_generate.sh` (webhook event types from the spec, and the list of
scalar union models that `PrimitiveUnionConverterFactory` handles). Everything
else (`Helpers/*.cs`, the `.csproj`, the solution, tests, examples) is
hand-written.

```bash
scripts/generate.sh      # curate spec/finaticapi-v1.json and regenerate (Docker)
scripts/tooling.sh check_drift   # CI gate: the committed tree equals a fresh generation
dotnet test tests/Finatic.Server.Tests
mock/run.sh server && dotnet run --project examples/Smoke   # Prism mock smoke test
```

`scripts/dotnet.sh '<command>'` runs any of these in the .NET SDK container if
you do not have .NET installed.

`curate_spec.py` (shared FinaticORG/.github sdk-tooling) keeps only operations marked for SDKs, drops internal,
portal, owner and MCP routes (and fails if any MCP marker survives), and gives
every operation a reviewed method name. A new FinaticAPI operation fails
curation until it gets a `METHOD_NAMES` entry in the shared `curate_spec.py` (one PR in FinaticORG/.github `sdk-tooling/`, then `sdk-tooling/repin.sh`).

## Spec updates

`.github/workflows/spec-sync.yml` pins the newest FinaticAPI artifact,
regenerates, tests, and opens a `bot/spec-sync` pull request against
`develop`. It runs nightly and on a `repository_dispatch` event of type
`finatic-api-spec-updated` (optional `client_payload.sha`). It needs the
`FINATIC_API_SPEC_TOKEN` secret (contents:read on FinaticORG/FinaticAPI).
Locally: `GH_TOKEN=... scripts/tooling.sh pull_spec main && scripts/generate.sh`.

## Releases

1. Run the **Prepare release** workflow with the version. It opens
   `chore(release): vX.Y.Z` against `main` (version bump + CHANGELOG entry).
2. Merge it, then tag the merge commit: `git tag vX.Y.Z <sha> && git push origin vX.Y.Z`.
3. `release.yml` verifies the tag matches `Finatic.Server.csproj`, runs the
   tests, packs, creates the GitHub release from the CHANGELOG entry (with the
   `.nupkg`/`.snupkg` attached), and opens a version-sync PR to `develop`. Its
   `publish` job then pushes to nuget.org with Trusted Publishing.

### nuget.org Trusted Publishing

No long-lived NuGet API key is stored. The `publish` job runs in the GitHub
environment `nuget` with `id-token: write`; `NuGet/login@v1` exchanges the
GitHub OIDC token for a short-lived API key, which `dotnet nuget push` uses.
The policy on nuget.org (Account > Trusted Publishing) is:

| Field | Value |
|-------|-------|
| Repository owner | `FinaticORG` |
| Repository | `FinaticServerSDK-DotNet` |
| Workflow file | `release.yml` (keep this file name) |
| Environment | `nuget` |

Set the repository variable `NUGET_USER` to the nuget.org user name that owns
the policy (a user, not the org). Without it the publish job is skipped with a
notice. The policy owner needs push rights on `Finatic.*` (the `Finatic` org,
with the `Finatic.*` prefix reserved).

Versions follow semver and live in `Finatic.Server.csproj`,
`Helpers/SdkInfo.cs` and the generator config; `scripts/tooling.sh version set` updates
all three.

## Sources of truth

The API surface of this SDK has one owner: the published Finatic API contract (OpenAPI), pulled into `spec/` by the `bot/spec-sync` PR (`scripts/tooling.sh pull_spec`). Files generated from it (`scripts/generate.sh`) must not be edited by hand; `scripts/tooling.sh check_drift` (the CI gate) fails when the committed generated code is not reproducible from `spec/`. If an operation, field or enum value is wrong, fix the contract in the API and regenerate here.

Webhook event names, signature verification rules and error codes also come from the API contract and documentation, not from this repository.

## How we work here

- **Where docs live:** `README.md` is for SDK consumers; `docs/README.md` is this overview; `CHANGELOG.md` is written from conventional commits at release; shared SDK facts (generation, auth, webhooks, release) live once in the [FinaticORG/.github architecture doc](https://github.com/FinaticORG/.github/blob/develop/docs/ARCHITECTURE.md).
- **Who owns what:** the API contract belongs to FinaticAPI (OpenAPI), so generated code is never hand-edited, shared tooling to FinaticORG/.github `sdk-tooling/`, shared test vectors to `sdk-conformance/`. Cross-repo truths (service ownership, credentials, flags) are in the cross-repo sources-of-truth map (workspace file `knowledgebase/arch-review/SOURCES_OF_TRUTH.md`, not in this repo).
- **Reuse before writing new:** `FinaticRetryHandler`, `FinaticApiException`, `FinaticPagination`, `FinaticDecimal`, `FinaticJson`, `FinaticWebhooks`. Do not add a second retry, pagination, decimal or error layer.
- **Docs rule:** a PR that changes behavior, config or flags, endpoints, schemas or service-to-service auth updates the matching doc in the same PR (PR template line: "Docs updated, or not needed because").
