using PrReview.Cli;
using PrReview.Core;
using PrReview.Core.Analysis;
using PrReview.Core.Audit;
using PrReview.Core.Guard;
using PrReview.Core.Loading;
using PrReview.Core.Model;
using PrReview.Core.Policy;
using PrReview.Core.Providers;
using PrReview.Core.Providers.Simulated;
using PrReview.Core.Rendering;
using PrReview.Providers.Claude;

// The extension point: register another IReviewProvider here (e.g. "claude-code" headless, an internal model).
// Registering makes it visible; .prreview/policy.json decides whether it may run.
var registry = new ProviderRegistry()
    .Register(SimulatedReviewProvider.ProviderName, new SimulatedReviewProvider().Description, ProviderLocality.Local, () => new SimulatedReviewProvider())
    .Register(ClaudeReviewProvider.ProviderName, new ClaudeReviewProvider().Description, ProviderLocality.Remote, () => new ClaudeReviewProvider());

var opts = Args.Parse(args);
try
{
    return opts.Command switch
    {
        "review" => await Review(opts),
        "providers" => Providers(opts),
        "stats" => Stats(opts),
        _ => Help(),
    };
}
catch (PolicyViolationException ex)
{
    Ui.Error($"Blocked by policy: {ex.Message}");
    return 2;
}
catch (Exception ex) when (ex is ProviderUnavailableException or DirectoryNotFoundException or InvalidOperationException or ArgumentException)
{
    Ui.Error(ex.Message);
    return 1;
}

async Task<int> Review(Args o)
{
    var policy = LoadPolicy(o);
    // Validate up front: a mistyped threshold must fail the step, not silently switch the gate off.
    Severity? failOn = null;
    if (o.Has("fail-on"))
    {
        var raw = o.Get("fail-on");
        if (raw is null || int.TryParse(raw, out _) || !Enum.TryParse<Severity>(raw, true, out var parsed))
            throw new ArgumentException($"--fail-on needs one of: info, low, medium, high (got '{raw}').");
        failOn = parsed;
    }
    IChangeSetLoader loader = o.Get("git") is { } repo
        ? new GitChangeSetLoader(repo, o.Get("base") ?? throw new ArgumentException("--git needs --base <ref>"), o.Get("head") ?? "HEAD")
        : new DirectoryChangeSetLoader(o.Get("changeset") ?? throw new ArgumentException("Pass --changeset <folder> or --git <repo> --base <ref>. See --help."));
    var changeSet = loader.Load();
    var providerName = o.Get("provider") ?? policy.DefaultProvider;
    var provider = registry.Create(providerName);
    var outDir = o.Get("out") ?? "review-out";
    Directory.CreateDirectory(outDir);

    Ui.Banner();
    Ui.Line($"Reviewing {Ui.Bold(changeSet.Repository)} ({changeSet.Branch}) · {changeSet.Files.Count} changed file(s) · provider {Ui.Bold(provider.Name)} [{provider.Locality.ToString().ToLowerInvariant()}]");

    if (o.Has("dry-run"))
    {
        // Show security exactly what would be sent, without sending anything.
        var dryPolicy = policy with
        {
            AllowRemoteProviders = true,
            Providers = new(policy.Providers, StringComparer.OrdinalIgnoreCase) { [provider.Name] = policy.For(provider.Name) with { Enabled = true, ApprovalRef = "DRY-RUN" } },
        };
        var (safe, guard) = EgressGuard.Apply(changeSet, provider, dryPolicy);
        var request = new ReviewRequest(safe, ChangeAnalyzer.Analyze(safe), dryPolicy.For(provider.Name));
        var path = Path.Combine(outDir, $"{provider.Name}-request.txt");
        File.WriteAllText(path, $"### SYSTEM\n{ClaudePrompt.System}\n\n### USER\n{ClaudePrompt.BuildUserContent(request)}");
        Ui.Ok($"Dry run: nothing was sent. {guard.Redactions.Count} secret(s) redacted, {guard.ExcludedFiles.Count} file(s) excluded.");
        Ui.Line($"Exact payload written to {Ui.Bold(path)}");
        return 0;
    }

    var report = await new ReviewPipeline(policy).RunAsync(changeSet, provider);
    var md = Path.Combine(outDir, "review.md");
    var json = Path.Combine(outDir, "review.json");
    File.WriteAllText(md, MarkdownReportRenderer.Render(report));
    File.WriteAllText(json, JsonReportWriter.Write(report));

    Ui.Risk(report.Risk);
    foreach (var s in report.Summary.Take(4)) Ui.Line($"  • {Ui.StripMd(s)}");
    Ui.Line("");
    foreach (var f in report.Findings.Where(f => f.Severity >= Severity.Medium).Take(6)) Ui.Finding(f);
    Ui.Line($"\n{report.Findings.Count} finding(s), {report.Tests.Count} suggested test(s), {report.Guard.Redactions.Count} secret(s) redacted · {report.Duration.TotalMilliseconds:N0} ms");
    Ui.Ok($"Review written to {Ui.Bold(md)} (+ {Path.GetFileName(json)})");

    // Optional CI gate: fail the step when findings reach a severity. Off by default (advisory mode).
    if (failOn is { } threshold && report.Findings.Any(f => f.Severity >= threshold))
    {
        Ui.Error($"Findings at or above '{threshold}' present (--fail-on).");
        return 3;
    }
    return 0;
}

int Providers(Args o)
{
    var policy = LoadPolicy(o);
    Ui.Line(Ui.Bold("Providers") + $" (remote providers allowed by policy: {(policy.AllowRemoteProviders ? "yes" : "no")})\n");
    foreach (var (name, description, locality) in registry.List())
    {
        var p = policy.For(name);
        var usable = p.Enabled && (locality == ProviderLocality.Local || (policy.AllowRemoteProviders && p.ApprovalRef is not null));
        var status = usable ? Ui.Green("enabled") : Ui.Red("disabled");
        Ui.Line($"  {Ui.Bold(name),-22} {status,-20} {locality.ToString().ToLowerInvariant(),-7} {description}");
        if (p.ApprovalRef is not null) Ui.Line($"  {"",-14} approval: {p.ApprovalRef}");
    }
    return 0;
}

int Stats(Args o)
{
    var policy = LoadPolicy(o);
    var path = o.Get("audit") ?? policy.Audit.Path;
    var entries = AuditLog.Read(path);
    if (entries.Count == 0) { Ui.Line($"No audit entries in {path} yet. Run a review first."); return 0; }

    var ok = entries.Where(e => e.Outcome == "ok").ToList();
    Ui.Line(Ui.Bold($"Pilot usage from {path}") + "\n");
    var blocked = entries.Count(e => e.Outcome == "blocked");
    Ui.Line($"  Runs                {entries.Count} ({ok.Count} ok, {blocked} blocked by policy, {entries.Count - ok.Count - blocked} failed)");
    Ui.Line($"  Distinct users      {entries.Select(e => e.UserHash).Distinct().Count()} (pseudonymous)");
    Ui.Line($"  Repositories        {entries.Select(e => e.Repository).Distinct().Count()}");
    Ui.Line($"  Providers           {string.Join(", ", entries.GroupBy(e => e.Provider).Select(g => $"{g.Key} ×{g.Count()}"))}");
    if (ok.Count > 0)
    {
        Ui.Line($"  Avg risk score      {ok.Average(e => e.RiskScore):N0}/100");
        Ui.Line($"  Findings per run    high {ok.Average(e => e.High):N1} · medium {ok.Average(e => e.Medium):N1} · low {ok.Average(e => e.Low):N1}");
        Ui.Line($"  Tests suggested     {ok.Sum(e => e.TestsSuggested)} ({ok.Average(e => e.TestsSuggested):N1} per run)");
        Ui.Line($"  Secrets caught      {ok.Sum(e => e.Redactions)} (redacted before any provider saw them)");
        Ui.Line($"  Median run time     {ok.Select(e => e.DurationMs).Order().ElementAt(ok.Count / 2)} ms");
    }
    return 0;
}

ReviewPolicy LoadPolicy(Args o)
{
    var path = o.Get("policy") ?? Path.Combine(".prreview", "policy.json");
    if (File.Exists(path)) return ReviewPolicy.Load(path);
    if (o.Get("policy") is not null) throw new ArgumentException($"Policy file not found: {path}");
    return ReviewPolicy.Default;
}

int Help()
{
    Ui.Banner();
    Console.WriteLine("""
        Local PR review assistant for .NET teams. Offline by default; nothing is posted anywhere.

        USAGE
          prreview review --changeset <folder>                 review a before/after folder (see samples/)
          prreview review --git <repo> --base <ref> [--head <ref>]   review two refs of a local git repo
          prreview providers                                   list providers and whether policy allows them
          prreview stats                                       adoption/usage metrics from the local audit log

        OPTIONS
          --provider <name>    reviewer to use (default from policy: simulated)
          --out <folder>       where review.md / review.json go (default: review-out)
          --policy <file>      policy file (default: .prreview/policy.json, else built-in safe defaults)
          --fail-on <sev>      exit 3 if any finding >= info|low|medium|high (for CI gates)
          --dry-run            write the exact payload a remote provider would receive; send nothing
        """);
    return 0;
}
