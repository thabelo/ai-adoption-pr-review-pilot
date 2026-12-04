# D&E AI Adoption Plan: first 12 months

**For:** Head of D&E · **From:** AI Lead · **Status:** proposal for discussion

**In one minute**
- **Goal:** by month 12, AI drafts the routine work (code, tests, first-pass reviews) and our people make every decision.
- **Start with code review and tests:** easy to measure, and a human still approves every change. Then QA, then BA handoffs.
- **Get past Security** with a small, time-limited pilot, safety rules enforced by settings rather than trust, and a security engineer in the pilot squad.
- **Measure delivery speed and quality, not "lines written by AI".** It pays for itself at ~45 minutes saved per developer per week. We will know within 90 days.
- **I build it, then step back:** champions own the standards by month 9, the platform team owns the tooling by month 12.
- **What I need from you:** approval for a 60-day, 10-person pilot (~\$3k in licences plus training time), and Security named as co-owner.

**Claude Code in one paragraph.** Copilot mostly *suggests the next lines* as you type. Claude Code *carries out a task*: a developer asks "add validation to this endpoint and write the tests", and it reads the code, makes the change, runs the build and tests, and shows the result for review. It asks before editing files or running commands. The developer stays the author. Team guide: [`docs/CLAUDE-101.md`](docs/CLAUDE-101.md).

| Term | Meaning |
|---|---|
| **`CLAUDE.md`** | A short file in each repo telling Claude how that repo works: build commands, conventions, no-go areas |
| **Managed settings** | Company-wide rules IT pushes to every laptop; they override a user's own settings |
| **Connector (MCP)** | A controlled plug that lets Claude read a system such as Azure DevOps or Jira |

**Assumptions** (replace with real figures): D&E is ~115 people: ~62 developers in ~8 squads (~6 on legacy C++), ~20 QA, ~10 BAs, ~20 leads, architects and DevOps. Azure DevOps or GitHub for PRs, Azure as main cloud, Copilot Business licensed. Code is *Confidential*, customer data *Restricted*, POPIA applies. \$50/h developer cost; Claude Code ~\$150/developer/month on average.

## 1a. Roadmap

**North star: AI drafts, people decide.** A well-written ticket goes from story to reviewed PR with AI doing most of the typing, testing and first review. *Why:* most of our delivery time is *waiting* (for reviews, clarified stories, manual regression), not typing, and whole-task AI attacks the waiting. *Not* "AI ships on its own": AI gets more responsibility only while quality holds.

**Where to start.** Ranked by how often it happens × how measurable × how much damage a mistake could do × how sensitive the data is:
1. **Code review and tests, first.** Every PR, visible in cycle time, a human approves, only code we already hold. It builds the safety rails everything else reuses (hence the Part 2 pilot).
2. **QA (month 4+):** draft tests from acceptance criteria; sort flaky failures.
3. **BA → developer (month 7+):** a "ready check" that flags vague stories before refinement.
4. **Legacy C++ (early, no production changes):** explain and document old code; add tests that pin behaviour.

| When | What happens | Done when |
|---|---|---|
| **Days 0–30** Foundations | Interview every squad. Six months of delivery data as baseline. Copilot usage audit. Agree controls with Security, submit the pack. Pick pilot + comparison squad | Baseline live; Security's pilot decision, or a date for it |
| **Days 31–60** Pilot starts | One squad (~7 devs + QA + BA + security engineer), repos with no customer data. Claude Code from the day Security approves. `prreview` (Part 2, offline) from day 31 in *shadow mode*: it comments alongside human reviewers, nobody must act on it. `CLAUDE.md` per repo. Weekly retros | ≥70% weekly use; zero policy incidents |
| **Days 61–90** Prove | Pilot runs on to day 90. Results vs baseline and comparison squad. Standards v1, training course, licence plan. Go/no-go with Security | Signed decision memo |
| **Months 4–6** Scale | Two squads per sprint. Champions network. AI review comments on every PR (advisory). QA test drafting. Copilot retired per squad | All squads on; ≥60% weekly use |
| **Months 7–9** Whole tasks | Claude Code runs unattended on locked-down build servers (no production access) for set tasks (package updates, missing tests, small bugs); a person reviews each PR. Connectors to ADO/Jira | AI PRs cause no more incidents than human PRs |
| **Months 10–12** Hand over | Champions own standards, platform team owns tooling. Year-2 plan | Nothing waits on the AI Lead |

**The dependency I don't control** is Security's timeline. If approval slips, the Claude Code dates slip with it; the baseline, standards, training material and offline `prreview` trial do not wait.

**Build vs licence vs SaaS:** *buy the AI model and commodity tools; build only the thin layer that captures how we work.* In order: (1) would customer data leave our boundary? then self-host or don't; (2) does it set us apart? if not, buy; (3) can ≥2 vendors pass Security? if not, build thin and revisit in 6 months; (4) could we leave within a quarter? **Applied:** Claude Code → licence. PR review → our own thin layer that can switch AI model, replaced by SaaS if one beats it on our past PRs. Internal connectors → build.

## 1b. Copilot → Claude Code under strict security

**Make it easy for Security to say yes:** ask for a small pilot, not blanket approval, and make Security co-designers. The approval pack:
1. **Scope:** 10 named people, 60 days, named repos, no customer data, exit criteria.
2. **Data flow:** what leaves the laptop (code Claude reads, prompts), where it goes, how long it is kept.
3. **Route:** I recommend buying Claude through our existing Azure agreement (Microsoft Foundry), so sign-on, billing and logging are ours; Security confirms where the data is processed. Fallback: a direct Anthropic contract with zero data retention (nothing kept after each request).
4. **Vendor assurance:** SOC 2 / ISO 27001, no training on our data, data processing agreement, POPIA position on cross-border data.
5. **Controls set centrally:** managed settings that block secret files and unapproved web access, keep approval prompts on and allow approved connectors only; company sign-on; usage logs to Security's monitoring; a central off switch.
6. **Evidence:** `prreview --dry-run` shows the *exact* text a model would receive, before anything is sent.

| Expected risk | Control |
|---|---|
| Code leaves our boundary | Approved route, confirmed data location; named repos; no customer data |
| Secrets or personal data in prompts | Secret files blocked; secret scanning; redaction in our own tools |
| Hidden instructions in code or tickets trick the AI ("prompt injection") | Commands and web access need approval; isolated build servers; the pilot tool flags such text |
| Insecure or invented code and packages | Same review and scans as human code; approved-package list |
| Over-reliance; runaway cost | Author accountable; juniors pair with seniors; spend limits |

**Usage standards** (one page, in a repo, changed by PR): (1) **you own it**: the author is accountable, the review bar is unchanged, AI never approves; (2) approved tools only, no personal accounts; (3) no secrets, customer or production data in prompts; (4) every repo has a squad-written `CLAUDE.md`; (5) AI-written code comes with meaningful tests; (6) an "AI-assisted" tick-box on PRs, for learning not blame. **Making them stick:** enforce through settings and CI where possible; make the rest the easy path (starter `CLAUDE.md`, shared prompts); champions spot-check 10 AI-assisted PRs a month.

**Rollout and training**
- **Pilot squad:** mid-complexity, willing lead, one healthy sceptic, plus QA, BA and the security engineer. *Not* the enthusiasts: results must hold for everyone.
- **Training:** (1) *safe use*, 60 min, required before a licence; (2) *hands-on labs*, two half-days on **our** code with real tickets; (3) *champions*: workflows, writing `CLAUDE.md`, connectors, measurement.
- **Sharing and stepping out:** a champion per squad, fortnightly demos, office hours. Months 1–3 I run it; 4–6 I coach champions; 7–9 they run it, I watch the numbers; 10–12 platform team owns tooling. I'm done when squads, not me, change the standards.

**Copilot:** no big-bang switch; everyone keeps it until their squad moves. The pilot squad keeps both for 60 days for a fair comparison. Retire it per squad 30 days after moving, line the renewal up with the month-6 decision, and keep it where data shows it still pays (in-editor typing suggestions are a different job). Quick win while approval is pending, if Security confirms our Copilot agreement covers it: Claude models inside Copilot.

## 1c. Measuring adoption, value, quality and cost

**Rule:** measure teams, never individuals: no leaderboards, nothing in performance reviews.

| Area | What we track | Source |
|---|---|---|
| **Adoption** | % licensed people active weekly; % squads onboarded; % repos with `CLAUDE.md` | Usage reports; repo scan |
| **Usage** | Sessions per dev per week; % PRs ticked AI-assisted; % AI comments acted on | Usage reports; PRs; `prreview` log |
| **Value** | PR open → merge time; first-review wait; commit → production; throughput; survey | ADO/GitHub ("DORA" metrics); survey |
| **Quality** | % releases with incidents; escaped bugs; reverts; coverage of changed code | CI; incident tracker |
| **Cost** | Spend per active developer; cost per merged PR; unused licences | Billing |

**Baseline and ROI**
- **Baseline:** six months of history before day 30, plus a two-week sample of where time goes.
- **Fair comparison:** pilot vs comparison squad over the same 60 days; the *difference in their improvement* is the effect. One squad shows direction, not proof: the real test is months 4–6, where squads still waiting are the comparison.
- **ROI** = hours saved (from measured cycle time, checked against the survey) × hourly cost − total cost. \$150 × 60 developers × 12 months ≈ \$108k/year → break-even at ~45 min per developer per week. Saving 2 h/week × 46 working weeks ≈ 5,500 h (≈\$275k): about 2.5× before training time, and only if incidents don't rise.

**Helping squads that struggle:** monthly, place each squad on *usage* × *results*.
- **Low usage, flat results:** usually setup (slow build, no `CLAUDE.md`). *Fix the repo before the people:* a champion joins for a sprint.
- **High usage, flat or worse:** usually habits (huge AI PRs, weak tests): coach smaller PRs, tests first.
- **High usage, improving:** share their habits; they run the next demo.
- **Quality drops:** AI review becomes mandatory there and unattended AI tasks pause.

**How Part 2 fits:** `prreview` is that day-31 tool, and its design is the safety pattern the rollout reuses.
