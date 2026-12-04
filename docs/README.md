# docs

- `CLAUDE-101.md`: a plain-English guide for teams new to Claude: what it is, Copilot vs Claude Code, a typical session,
  safe habits, starter prompts for developers, QA and BAs, an FAQ and a glossary.
- `sample-reviews/`: real output of `prreview` on the two samples, plus the exact Claude payload from `--dry-run`.
- `managed-settings.example.json`: an *example* of the organisation-wide Claude Code managed settings described in PLAN.md §1b
  (pushed by MDM, cannot be overridden by users). It denies reading secrets, blocks web fetch and network tools, disables
  bypass-permissions mode, starts with an empty MCP allow-list, routes through Microsoft Foundry and exports usage
  telemetry to our OpenTelemetry collector. Check the key names against the current Claude Code documentation and
  agree the values with Security before rollout.
