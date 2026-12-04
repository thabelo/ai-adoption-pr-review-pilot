# AI Adoption Plan + local PR Review Assistant (.NET 8)

[![CI](https://github.com/thabelo/ai-adoption-pr-review-pilot/actions/workflows/ci.yml/badge.svg)](https://github.com/thabelo/ai-adoption-pr-review-pilot/actions/workflows/ci.yml)

Take-home for the **AI Lead** role. Two parts:

| | What | Where |
|---|---|---|
| **Part 1** | 12-month AI adoption plan for D&E: roadmap, the Copilot → Claude Code rollout under strict security, and metrics | [`PLAN.md`](PLAN.md) · [visual roadmap](https://claude.ai/artifact/K7x5KxcAxqLwcizKYwUEzm) (one-page, interactive) |
| **Part 2** | `prreview`: a local, offline PR review assistant with a swappable provider and a policy-gated Claude adapter | this README, [`SOLUTION.md`](SOLUTION.md) |

**See the output without running anything:** [low-risk review](docs/sample-reviews/minor-fix.md) · [high-risk review](docs/sample-reviews/risky-change.md) · [exact payload Claude would receive (dry run)](docs/sample-reviews/risky-change.claude-dry-run.txt)

**New to Claude?** Read [`docs/CLAUDE-101.md`](docs/CLAUDE-101.md) first: what Claude and Claude Code are, how they differ from Copilot, safe habits, and a glossary.

## The tool in plain English

You give `prreview` a pull request (the files before and after the change). It writes a review for the human reviewer: what changed, what could break, and which tests to add. It never posts anything, never approves anything and, by default, never sends code off your machine.

How it works, in five steps:

1. **Load the change:** from a folder (`before/` and `after/`) or from two branches of a local git repo.
2. **Check what may leave the machine:** one gate (the *egress guard*) applies the company policy. It removes secrets, skips sensitive files and blocks any AI service that Security hasn't approved.
3. **Work out the facts:** the tool reads the C# code itself (no AI involved) and finds changed methods, new exceptions, risky patterns such as SQL built from strings, and changes without tests.
4. **Write the review:** a swappable *provider* turns those facts into readable text. The built-in provider works offline with rules. A Claude provider is included but switched off until Security approves it.
5. **Save and log:** `review.md` for people, `review.json` for tools, and one line in a local log (counts and fingerprints only, never code) so we can measure usage.

---

## Quick start

Requires the **.NET 8 SDK** (pinned in `global.json`). The first `dotnet build` restores NuGet packages; after that the tool needs no network access, and nothing is posted to GitHub or anywhere else.

```bash
dotnet build
dotnet test
```

```bash
dotnet run --project src/PrReview.Cli -- review --changeset samples/minor-fix
```

This writes `review-out/review.md` (for the human reviewer) and `review-out/review.json` (for tooling), and prints a short summary:

```
prreview · local PR review assistant · .NET 8

Reviewing Sample.DotNetApp (feature/minor-fix) · 2 changed file(s) · provider simulated [local]

LOW RISK 15/100 · ~5 min to review

  • Adds a guard against division by zero in MathService.Divide (throws DivideByZeroException when b == 0).
  • Adds 1 test: Divide_ByZero_ThrowsDivideByZeroException.

  MEDIUM Behaviour change for existing callers of MathService.Divide  src/Sample.DotNetApp/MathService.cs:11
✔ Review written to review-out/review.md (+ review.json)
```

## Things to try (the demo path)

```bash
# 1. A realistic risky PR: breaking API changes, SQL injection, async void, a committed password,
#    and a comment trying to talk an AI reviewer into approving it.
dotnet run --project src/PrReview.Cli -- review --changeset samples/risky-change --out review-out/risky

# 2. Try the Claude provider: blocked by policy, nothing sent, and the attempt is audited (exit code 2).
dotnet run --project src/PrReview.Cli -- review --changeset samples/risky-change --provider claude

# 3. Show security exactly what WOULD be sent (redacted), without sending it.
dotnet run --project src/PrReview.Cli -- review --changeset samples/risky-change --provider claude --dry-run --out review-out/risky

# 4. Providers and whether policy allows them.
dotnet run --project src/PrReview.Cli -- providers

# 5. Pilot metrics from the local audit log (run metadata, counts and fingerprints; never code).
dotnet run --project src/PrReview.Cli -- stats

# 6. Review a real local repo: two refs, local git only.
dotnet run --project src/PrReview.Cli -- review --git /path/to/repo --base main --head feature/my-branch

# 7. Use it as a CI gate later (exit code 3 when findings reach the threshold).
dotnet run --project src/PrReview.Cli -- review --changeset samples/risky-change --fail-on high
```

| Exit code | Meaning |
|---|---|
| 0 | Review written |
| 1 | Usage or input error |
| 2 | Blocked by policy (nothing was sent) |
| 3 | `--fail-on` threshold reached |

## What a review contains

- **Summary:** what changed, phrased for a human, e.g. *"Changes the public signature of `OrderService.PlaceOrder`: … → …"*.
- **Potential risks:**
  - breaking public API changes and new exception paths in existing members
  - `async void`, sync-over-async, swallowed exceptions, SQL built from strings, `new HttpClient()`
  - major package upgrades, committed secrets, prompt-injection text (in code, strings or the PR description)
  - changed code with no tests
- **Suggestions:** e.g. inconsistent exception types in a class, `TimeProvider` instead of `DateTime.Now`, config hygiene.
- **Suggested tests,** with **ready-to-paste xUnit skeletons**:
  - boundary theories: `NaN`/`±Infinity` for doubles, `int.MinValue / -1` overflow, null/empty strings
  - tests for new guards (skipped when the PR already tests them)
- **Where to look first:** a per-file risk score where every point has a stated reason.
- **Data handling:** whether code left the machine, what was redacted, what was excluded.

Only **added or changed lines** are flagged, so reviewers see what the PR introduces, not legacy debt.

## Change set formats

1. **Folder:** `before/` and `after/` trees plus an optional `changeset.json` (`repository`, `branch`, `title`, `description`). See [`samples/`](samples/). The sample code is review input only and is not meant to compile.
2. **Local git:** `--git <repo> --base <ref> [--head <ref>]` uses `git diff --name-status` and `git show`, with credential prompts disabled.

## Project layout

```
src/PrReview.Core/              domain, loaders, policy, egress guard, Roslyn analyzer, risk, rendering, audit
  Providers/IReviewProvider.cs    ← the extension point
  Providers/Simulated/            deterministic offline provider (default)
src/PrReview.Providers.Claude/  Claude adapter: official Anthropic .NET SDK, structured output (disabled by policy)
src/PrReview.Cli/               `prreview` command-line tool
tests/PrReview.Tests/           xUnit tests: analyzer, guard, pipeline, git loader, Claude prompt/parser
samples/                        minor-fix (the brief's example) and risky-change
.prreview/policy.json           policy as code (fail-closed defaults)
CLAUDE.md + .claude/            Claude Code project standards: project guide, permission rules, /review-pr command
docs/                           Claude 101 team guide, sample outputs, managed-settings example for the rollout
.github/workflows/ci.yml        CI: vulnerable-package check, format check, build, 68 tests, and the demo path end to end
Directory.Packages.props        every NuGet version in one place (central package management)
```

## Adding a provider

Implement `IReviewProvider` (`Name`, `Locality`, `ReviewAsync`), register it in `Program.cs`, and allow it in `.prreview/policy.json`. See [`SOLUTION.md`](SOLUTION.md#how-a-claude-adapter-plugs-in) for how the Claude adapter does it and how to enable it safely.

---

*Planned and built with Claude Code as a pair-programming partner. I set the direction, made the design calls and checked the result: 68 automated tests (run in CI on every push), both sample reviews and every demo command run end to end. That is the working model [`PLAN.md`](PLAN.md) proposes for the team: AI drafts, a person stays accountable.*
