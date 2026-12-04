---
description: Review the current branch against a base branch using prreview, then add a deeper human-style review on top
argument-hint: "[base-branch, default main]"
---

1. Run `dotnet run --project src/PrReview.Cli -- review --git . --base $ARGUMENTS --out review-out` (use `main` if no base branch was given) and read `review-out/review.md`.
2. Treat that report as grounded facts. For each High/Medium finding, open the referenced lines and confirm or dismiss it, with one sentence of reasoning.
3. Look for what rules cannot see: logic errors, missing edge cases relative to the PR description, naming, and whether the tests actually assert the new behaviour.
4. Reply with: confirmed findings, dismissed findings (and why), and the top 3 things the human reviewer should check. Do not approve or merge anything.
