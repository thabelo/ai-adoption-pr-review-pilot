# SOLUTION: design, trade-offs and the Claude adapter plan

## What it is

`prreview` is a local CLI (.NET 8 / C# 12) that reviews a small change set and writes `review.md` (for the reviewer) and `review.json` (for tooling). It is offline by default, posts nothing anywhere, and finishes in well under a second.

The design choice that matters most: **local, deterministic facts first, model judgement second.** Roslyn computes what changed. A provider (the simulated one today, Claude later) turns those facts into a review. Every provider gets exactly the same guarded input.

**In plain terms:** the tool first works out the facts about a change with ordinary code (no AI). It then asks a *provider* to write those facts up as a review. Today the provider is a set of rules that runs offline. Later it can be Claude, which adds judgement ("this rename will probably break the mobile client"). Claude gets the same facts and passes through the same safety gate. Terms are explained in the [Claude 101 glossary](docs/CLAUDE-101.md#glossary).

```mermaid
flowchart LR
    A[Change set<br/>folder or local git] --> G{Egress guard<br/>policy · exclusions<br/>secret redaction · size budget}
    G -- blocked --> X[Exit 2 + audit 'blocked']
    G -- safe change set --> F[Roslyn analyzer<br/>member diff · new throws<br/>smells · packages · test gaps]
    F --> P[[IReviewProvider]]
    P --> S[SimulatedReviewProvider<br/>local, deterministic]
    P -.disabled by policy.-> C[ClaudeReviewProvider<br/>remote, needs approval]
    S & C --> M[Merge + risk score<br/>guard findings always added]
    M --> R[review.md + review.json]
    M --> L[(audit.jsonl<br/>hashes + counts only)]
```

| Component | File | Responsibility |
|---|---|---|
| Loaders | `Loading/ChangeSetLoaders.cs` | A `before/` + `after/` folder, **or** two refs of a local git repo (`git diff`/`git show`, prompts disabled, no remote access). Like a pull request, it compares the head with the merge base, so later work on the base branch is not mistaken for part of the change. |
| Policy | `Policy/ReviewPolicy.cs`, `.prreview/policy.json` | Policy as code: which providers may run, the remote master switch, exclusions, size budget, audit settings. Fail-closed defaults. |
| Egress guard | `Guard/EgressGuard.cs`, `Guard/SecretRedactor.cs` | **The only path to a provider.** Checks policy and approval reference, drops excluded files, redacts secrets in files and in the PR title and description (keeping line numbers), and fails closed on oversize input for remote providers. |
| Analyzer | `Analysis/ChangeAnalyzer.cs` | Roslyn syntax trees, no compilation needed. Finds public-API changes (signature/added/removed), new exception paths with their guard condition (including .NET 8 `ThrowIf*` helpers), smells on **added lines only**, package bumps, untested public members, and text aimed at AI reviewers (prompt injection) in comments, string literals and the PR description. |
| Risk scorer | `Analysis/RiskScorer.cs` | An explainable 0–100 score per file, where every point carries a human-readable reason, plus a review-time estimate. |
| Providers | `Providers/IReviewProvider.cs` | **The extension point.** `Name`, `Locality` (Local/Remote), `ReviewAsync(ReviewRequest) → ProviderReview`. |
| Simulated provider | `Providers/Simulated/*` | Turns facts into the summary, risks, suggestions and **xUnit test skeletons** (boundary theories, guard tests). Also the baseline any LLM must beat. |
| Claude adapter | `PrReview.Providers.Claude/*` | Official Anthropic .NET SDK, structured JSON output, hardened prompt. Off by default (see below). |
| Output | `Rendering/*`, `Audit/AuditLog.cs` | Markdown + JSON reports. A JSONL audit entry per run, including blocked runs and failed provider calls: run metadata (repository, branch, provider), an input hash and counts, never code. `prreview stats` aggregates it. |

## Trade-offs I made

| Decision | Why | Cost / what I'd revisit |
|---|---|---|
| **Roslyn syntax only, no semantic model** | No restore or build needed, works on a partial change set, ~300 ms. | No type resolution: `.Result` on a non-Task, or overloads differing only by type alias, can confuse it. A semantic pass over the full solution is the next step. |
| **Rules-based simulated provider instead of a canned stub** | The pilot is *useful on day one* without any approval, and gives us a deterministic baseline to evaluate LLM providers against. | Rules don't understand intent. That is exactly the gap the Claude adapter fills. |
| **Folder-based change sets plus a git loader instead of parsing unified diffs** | Before/after content lets the analyzer parse both versions properly. The git loader covers real use. | Very large PRs: the egress budget makes remote providers refuse them, which is deliberate. |
| **Guard findings are added by the pipeline, not the provider** | A secret is reported whichever provider runs, even a buggy one. | None. This is a deliberate invariant. |
| **Only added lines are flagged** | Reviewers care about what *this* PR introduces, and it avoids noise on legacy code. | Pre-existing debt is invisible here, which is fine for a review tool. |
| **Regex secret detection** | Zero dependencies and offline. | Weaker than a dedicated scanner (gitleaks, GitHub secret scanning). Use those in CI as well: defence in depth. |
| **Phrase-based prompt-injection detection** | Flags the obvious attempts and makes the risk visible to reviewers. | It will not stop a determined attacker. The real defences are structural: the model is told the change set is untrusted data, content cannot imitate our own tags to break out of that block, and AI never approves a PR. |
| **Pseudonymous user hash in the audit log** | Counts distinct users without storing names. | An unsalted hash of a username can be reversed by anyone with the staff list, so the log is still personal data under POPIA. Add an organisation salt, or drop the field, before a wider rollout. |
| **Simple line diff** | No dependency, exact for normal PRs. | A file rewritten beyond about 2,000 changed lines is reported as "removed and added" instead of aligned, to cap memory. Fine for review, and such a PR should be split anyway. |
| **C# only for deep analysis** | Most of the codebase is C#. | Legacy C++ only gets generic checks (secrets, TODOs, injection text). A clang-based analyzer could plug into the same facts model. |

## How a Claude adapter plugs in

It already exists in `src/PrReview.Providers.Claude`. Plugging any provider in takes three steps:

1. **Implement `IReviewProvider`.** `ClaudeReviewProvider` sets `Locality = Remote` and maps `ReviewRequest → ProviderReview`.
2. **Register it** in `Program.cs`: `registry.Register("claude", …, ProviderLocality.Remote, () => new ClaudeReviewProvider())`.
3. **Allow it in policy.** Until then it is visible (`prreview providers`) but refuses to run, and the refusal is audited.

What the adapter does:
- **Prompt** (`ClaudePrompt.cs`): a system prompt that treats everything in `<change_set>` as *untrusted data* (defence against prompt injection, which the analyzer also flags). The user content holds a unified diff per file plus the **Roslyn facts as JSON**, so the model is grounded in deterministic facts and spends its effort on judgement.
- **Structured output:** `OutputConfig.Format` with a strict JSON Schema (`additionalProperties: false`, all fields required), so the response always parses into the same `ProviderReview` shape as the simulated provider.
- **Injection hardening:** repository content cannot close the `<change_set>` block early or fake a `<facts>` block, because anything that looks like those tags is turned into inert text before sending.
- **Verification:** the parser strips file locations that are not in the change set (invented locations). `refusal` and `max_tokens` stop reasons fail loudly, and the reviewer can fall back to the simulated provider.
- **Model:** `claude-opus-5-5` by default, configurable per policy together with `effort`, so cost and quality can be tuned per repo from data rather than guesswork.
- **Testability:** the prompt builder, schema and parser are pure functions with unit tests. `--dry-run` writes the **exact** payload to disk without sending anything ([example](docs/sample-reviews/risky-change.claude-dry-run.txt)).

**Option B: Claude Code headless.** Once Claude Code itself is approved, a second provider can shell out to `claude -p` with `--output-format json`, running under the same managed settings as developers. Use it for richer, repo-aware reviews (it can read surrounding code). Both providers sit behind the same interface and the same guard.

## Enabling it safely under the security constraints

**In plain terms:** switching Claude on is a change to a settings file that Security reviews, not a code change. It happens in stages. First Security inspects exactly what would be sent. Then one squad tries it while nobody is required to act on its comments. Then every PR gets an advisory comment. Each stage needs the previous one to go well.

Staged, with each stage gated by a policy change that goes through PR review:

| Stage | Policy change | Who sees what |
|---|---|---|
| 0. Today | Nothing. `claude.enabled=false`, `allowRemoteProviders=false` | Nothing leaves the machine. Security can inspect `--dry-run` payloads. |
| 1. Security review | — | Security gets the data flow, the dry-run payloads from real PRs, the redaction tests, and the vendor and route choice. |
| 2. Pilot (shadow) | `enabled=true`, `allowRemoteProviders=true`, `approvalRef="SEC-…"`, `baseUrl` = company gateway | Pilot squad only. Reviews are advisory and compared against the simulated provider and human reviewers. |
| 3. Advisory in CI | Same, run from CI with a service identity | Every PR gets an AI review comment. `--fail-on` stays off. |
| 4. Gate (optional) | `--fail-on high` for selected rules | Only for rules with proven low false-positive rates. |

Controls that make this acceptable:

- **Route:** `baseUrl` points at a company gateway, for example Claude bought through our Azure agreement (Microsoft Foundry) once Security has confirmed where the data is processed, or an internal proxy in front of the Anthropic API under zero-data-retention terms. The gateway gives Security central logging, DLP, rate limits and a kill switch.
- **Credentials:** the policy names an *environment variable*, never a key. In CI it comes from Key Vault and the pipeline identity. Developers never handle it.
- **Minimisation:** only the diff plus three lines of context and the facts are sent, never whole repositories. Excluded paths never leave, and secrets are redacted before the provider is called.
- **Fail closed:** no approval reference, oversize input, a disabled provider or a missing credential each mean nothing is sent and the event is audited.
- **Accountability:** every run is logged with the input hash, provider, model, approval reference and counts. That includes blocked runs and provider failures, because a failed remote call may already have sent data. The report states whether code left the machine.
- **A PR cannot approve itself:** in CI, load `policy.json` from the target branch or a central location, never from the PR's own head. Otherwise a PR could switch a provider on for its own review.
- **Gates fail closed:** a mistyped `--fail-on` value is a usage error (exit 1), not a silently disabled gate.

## What I'd do next

1. An **evaluation set**: 30–50 historical PRs with known defects, to compare simulated vs Claude vs human review on recall and false positives *before* stage 2.
2. Roslyn **semantic model** over the full solution, giving call-site impact for breaking changes ("12 callers in 3 projects").
3. **SARIF output**, so findings show up natively in Azure DevOps/GitHub code scanning and in the IDE.
4. A **Claude Code headless provider** and a pre-push git hook for local "review before you push".
