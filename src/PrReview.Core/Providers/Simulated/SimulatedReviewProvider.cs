using PrReview.Core.Analysis;
using PrReview.Core.Model;

namespace PrReview.Core.Providers.Simulated;

/// <summary>
/// A deterministic, fully offline reviewer. It turns the Roslyn facts into the same shape of review an
/// LLM provider returns. It is the default provider, the fallback when a remote provider is unavailable,
/// and the baseline any LLM provider must beat in the pilot.
/// </summary>
public sealed class SimulatedReviewProvider : IReviewProvider
{
    public const string ProviderName = "simulated";
    public string Name => ProviderName;
    public string Description => "Deterministic offline reviewer (Roslyn facts + rules). No network.";
    public ProviderLocality Locality => ProviderLocality.Local;

    private static readonly Dictionary<string, string> GuardPhrases = new()
    {
        ["DivideByZeroException"] = "division by zero",
        ["ArgumentNullException"] = "null arguments",
        ["ArgumentOutOfRangeException"] = "out-of-range arguments",
        ["ArgumentException"] = "invalid arguments",
        ["InvalidOperationException"] = "invalid state",
        ["ObjectDisposedException"] = "use after dispose",
        ["UnauthorizedAccessException"] = "unauthorised access",
    };

    public Task<ProviderReview> ReviewAsync(ReviewRequest request, CancellationToken cancellationToken = default)
    {
        var facts = request.Facts;
        var summary = new List<string>();
        var findings = new List<Finding>();
        var tests = new List<SuggestedTest>();
        var testCorpus = string.Join('\n', request.ChangeSet.Files.Where(f => f.IsTest).Select(f => f.After ?? ""));

        foreach (var file in facts.Files.OrderBy(f => f.IsTest))
        {
            Summarise(file, summary);
            FindRisks(file, findings);
            Suggest(file, findings);
            SuggestTests(file, tests, testCorpus);
        }

        // Changed public code with no test touching it.
        var untested = facts.UntestedMembers.Where(m => m.Kind != MemberChangeKind.Removed).ToList();
        if (untested.Count > 0 && facts.HasProductionCodeChanges)
        {
            findings.Add(new Finding(FindingKind.Risk, Severity.Medium,
                "Changed public code has no tests in this PR",
                $"No test in the change set references {Join(untested.Select(m => $"`{m.Display}`"))}. Add or update tests so the new behaviour is pinned down.",
                Rule: "untested-change"));
            foreach (var m in untested.Where(m => m.Parameters.Count == 0 || tests.All(t => !t.Name.StartsWith(m.MemberName + "_", StringComparison.Ordinal))).Take(2))
                tests.Add(new SuggestedTest(m.MemberKind == "constructor" ? $"{m.TypeName}_CanBeConstructed" : $"{m.MemberName}_ReturnsExpectedResult",
                    $"`{m.Display}` changed and nothing tests it yet.", null, TestSkeletons.HappyPathTest(m)));
        }

        return Task.FromResult(new ProviderReview(
            summary.Distinct().ToList(),
            findings.DistinctBy(f => (f.Rule, f.Title, f.Line)).ToList(),
            tests.DistinctBy(t => t.Name).Take(6).ToList()));
    }

    // ---------------------------------------------------------------- summary: what changed

    private static void Summarise(FileFacts f, List<string> summary)
    {
        var described = new HashSet<string>();
        foreach (var group in f.NewThrows.Where(t => t.Condition is not null).GroupBy(t => (t.TypeName, t.MemberName)))
        {
            var first = group.First();
            var phrase = GuardPhrases.GetValueOrDefault(first.ExceptionType, "invalid input");
            var conditions = Join(group.Select(t => $"`{t.ExceptionType}` when `{t.Condition}`"));
            summary.Add($"Adds a guard against {phrase} in `{first.TypeName}.{first.MemberName}` (throws {conditions}).");
            described.Add(first.MemberName);
        }

        foreach (var m in f.Members.Where(m => !described.Contains(m.MemberName)))
        {
            switch (m.Kind)
            {
                case MemberChangeKind.SignatureChanged when m.IsPublicApi:
                    summary.Add($"Changes the public signature of `{m.Display}`: `{m.BeforeSignature}` → `{m.AfterSignature}`.");
                    break;
                case MemberChangeKind.Removed:
                    summary.Add($"Removes {(m.IsPublicApi ? "public " : "")}{m.MemberKind} `{m.Display}`.");
                    break;
                case MemberChangeKind.Added when !f.IsTest && m.IsPublicApi:
                    summary.Add($"Adds public {m.MemberKind} `{m.Display}`.");
                    break;
            }
        }

        var helpers = f.Members.Where(m => m.Kind == MemberChangeKind.Added && !m.IsPublicApi && !f.IsTest).Select(m => $"`{m.MemberName}`").ToList();
        if (helpers.Count > 0) summary.Add($"Adds internal helper{(helpers.Count == 1 ? "" : "s")} {Join(helpers)} to `{f.Members.First(m => m.Kind == MemberChangeKind.Added && !m.IsPublicApi).TypeName}`.");

        var updated = f.Members.Where(m => m.Kind is MemberChangeKind.BodyChanged || (m.Kind == MemberChangeKind.SignatureChanged && !m.IsPublicApi))
            .Where(m => !described.Contains(m.MemberName)).Select(m => $"`{m.Display}`").Distinct().ToList();
        if (updated.Count > 0 && !f.IsTest) summary.Add($"Updates the implementation of {Join(updated)}.");

        if (f.IsTest && f.NewTestMethods.Count > 0)
            summary.Add($"Adds {f.NewTestMethods.Count} test{(f.NewTestMethods.Count == 1 ? "" : "s")}: {Join(f.NewTestMethods.Select(t => $"`{t.Split('.').Last()}`"))}.");
        else if (f.IsTest && f.Language == "csharp" && f.Members.Count > 0)
            summary.Add($"Updates tests in `{f.Path}`.");

        foreach (var p in f.Packages)
            summary.Add(p switch
            {
                { From: null } => $"Adds package `{p.Name}` {p.To}.",
                { To: null } => $"Removes package `{p.Name}`.",
                _ => $"Upgrades `{p.Name}` from {p.From} to {p.To}.",
            });

        if (f.IsConfig) summary.Add($"{(f.Status == ChangeStatus.Added ? "Adds" : "Changes")} configuration in `{f.Path}`.");
        else if (f.Language != "csharp" && f.Packages.Count == 0)
            summary.Add($"{f.Status switch { ChangeStatus.Added => "Adds", ChangeStatus.Deleted => "Deletes", _ => "Modifies" }} `{f.Path}` (+{f.Added}/−{f.Removed}).");
        if (f.Status == ChangeStatus.Deleted && f.Language == "csharp") summary.Add($"Deletes `{f.Path}`.");
    }

    // ---------------------------------------------------------------- risks: why it matters

    private static void FindRisks(FileFacts f, List<Finding> findings)
    {
        foreach (var t in f.NewThrows.Where(t => t.InExistingMember && t.IsPublicApi))
            findings.Add(new Finding(FindingKind.Risk, Severity.Medium,
                $"Behaviour change for existing callers of `{t.TypeName}.{t.MemberName}`",
                $"Callers that relied on the previous behaviour will now get `{t.ExceptionType}`{(t.Condition is null ? "" : $" when `{t.Condition}`")}. " +
                "Check call sites (including other services) and call it out in the release notes.",
                f.Path, t.Line, "behaviour-change"));

        foreach (var m in f.Members.Where(m => m.IsPublicApi && m.Kind == MemberChangeKind.SignatureChanged))
            findings.Add(new Finding(FindingKind.Risk, Severity.High,
                $"Breaking change: `{m.Display}` signature changed",
                $"`{m.BeforeSignature}` → `{m.AfterSignature}`. Every caller must change, including code in other repositories that references this assembly. " +
                "Consider keeping the old overload with `[Obsolete]` for one release.",
                f.Path, m.Line, "breaking-change"));

        foreach (var m in f.Members.Where(m => m.IsPublicApi && m.Kind == MemberChangeKind.Removed))
            findings.Add(new Finding(FindingKind.Risk, Severity.High,
                $"Breaking change: public `{m.Display}` removed",
                "Any external caller will fail to compile or fail at runtime. Deprecate first, remove later.",
                f.Path, null, "breaking-change"));

        foreach (var s in f.Smells.Where(s => s.Kind is FindingKind.Risk or FindingKind.Security))
            findings.Add(new Finding(s.Kind, s.Severity, s.Title, s.Advice, f.Path, s.Line, s.Rule));

        foreach (var p in f.Packages.Where(p => p.IsMajorBump))
            findings.Add(new Finding(FindingKind.Risk, Severity.Medium,
                $"Major upgrade of `{p.Name}` ({p.From} → {p.To})",
                "Major versions usually contain breaking changes. Read the changelog and run the integration tests.",
                f.Path, null, "major-dependency"));

        if (f.HasParseErrors)
            findings.Add(new Finding(FindingKind.Risk, Severity.High, $"`{f.Path}` does not parse",
                "The new version has syntax errors. This would not build.", f.Path, null, "parse-error"));

        if (f.Status == ChangeStatus.Deleted && !f.IsTest)
            findings.Add(new Finding(FindingKind.Risk, Severity.Low, $"`{f.Path}` deleted",
                "Make sure nothing still references it (DI registrations, reflection, config).", f.Path, null, "file-deleted"));
    }

    // ---------------------------------------------------------------- suggestions

    private static void Suggest(FileFacts f, List<Finding> findings)
    {
        foreach (var (type, exceptions) in f.GuardExceptionsByType)
        {
            if (exceptions.Count < 2 || !f.NewThrows.Any(t => t.TypeName == type)) continue;
            findings.Add(new Finding(FindingKind.Suggestion, Severity.Low,
                $"Standardise exception types in `{type}`",
                $"Guards in this class now throw {Join(exceptions.Select(e => $"`{e}`"))}. Pick one convention for invalid input " +
                "(e.g. `ArgumentOutOfRangeException` with a consistent message) so callers can handle failures predictably.",
                f.Path, null, "exception-consistency"));
        }

        foreach (var s in f.Smells.Where(s => s.Kind == FindingKind.Suggestion))
            findings.Add(new Finding(FindingKind.Suggestion, s.Severity, s.Title, s.Advice, f.Path, s.Line, s.Rule));

        if (f.IsConfig && f.Status != ChangeStatus.Deleted)
            findings.Add(new Finding(FindingKind.Suggestion, Severity.Low, $"Check `{f.Path}` across environments",
                "Confirm dev/test/prod have matching keys and that environment-specific values come from configuration providers or a vault, not the repo.",
                f.Path, null, "config-change"));
    }

    // ---------------------------------------------------------------- tests

    private static void SuggestTests(FileFacts f, List<SuggestedTest> tests, string testCorpus)
    {
        if (f.IsTest) return;
        var members = f.Members.Where(m => m.Kind != MemberChangeKind.Removed && m.MemberKind == "method" && m.IsPublicApi).ToList();

        foreach (var t in f.NewThrows.Where(t => t.Condition is not null))
        {
            var member = members.FirstOrDefault(m => m.TypeName == t.TypeName && m.MemberName == t.MemberName);
            if (member is null) continue;
            var covered = testCorpus.Contains(t.MemberName, StringComparison.Ordinal) && testCorpus.Contains(t.ExceptionType, StringComparison.Ordinal);
            if (covered) continue;
            var code = TestSkeletons.ThrowTest(member, t);
            tests.Add(new SuggestedTest(code.Split('\n')[1].Split(' ').Last().TrimEnd('(', ')', '\r'),
                $"Pins down the new guard: `{t.ExceptionType}` when `{t.Condition}`.", f.Path, code));
        }

        foreach (var m in members)
        {
            if (TestSkeletons.BoundaryTest(m) is not { } b) continue;
            tests.Add(new SuggestedTest(b.Name, b.Rationale, f.Path, b.Code));
        }
    }

    private static string Join(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            2 => $"{list[0]} and {list[1]}",
            _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1],
        };
    }
}
