# CLAUDE.md: prreview

This file is the project guide Claude Code reads first. It is also the template we'd give every squad (PLAN.md, standard 4).

## Build and test
- Build: `dotnet build`
- Test: `dotnet test` (must stay green; add a test with every behaviour change)
- Run: `dotnet run --project src/PrReview.Cli -- review --changeset samples/minor-fix`
- Format: `dotnet format whitespace` (CI fails on unformatted code)
- Package versions live in `Directory.Packages.props`, not in project files.
- If you change review output, regenerate `docs/sample-reviews/`: CI compares them with what the tool produces.

## Architecture rules (do not break)
- Every provider call goes through `EgressGuard.Apply`. Never pass an unguarded `ChangeSet` to an `IReviewProvider`.
- `PrReview.Core` has **no network access** and no dependency on any AI SDK. Remote providers live in their own project.
- Policy defaults are fail-closed. New policy fields must default to the safe value.
- The audit log stores run metadata, hashes and counts, never file content. Blocked runs and provider failures are logged too.
- The analyzer reports issues on added lines only.

## Conventions
- .NET 8, C# 12, nullable enabled, warnings are errors.
- xUnit tests named `Method_Condition_Expectation`.
- Keep findings actionable: every rule needs a title a reviewer understands and a concrete fix.

## No-go zones
- Don't read or print `.env`, `*.pfx`, `appsettings.Production.json` or anything under `secrets/`.
- Don't add real credentials, endpoints or customer data to samples or tests.
