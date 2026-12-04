using System.Diagnostics;
using System.Text.Json;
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

namespace PrReview.Tests;

internal static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PrReviewPilot.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root not found");
    }

    public static string Sample(string name) => Path.Combine(Root, "samples", name);

    public static ReviewPolicy PolicyWithTempAudit(out string auditPath)
    {
        auditPath = Path.Combine(Path.GetTempPath(), $"prreview-{Guid.NewGuid():N}.jsonl");
        return ReviewPolicy.Default with { Audit = new AuditPolicy { Path = auditPath } };
    }
}

public class PipelineTests
{
    [Fact]
    public async Task MinorFix_ProducesTheExpectedReview()
    {
        var policy = Repo.PolicyWithTempAudit(out _);
        var cs = new DirectoryChangeSetLoader(Repo.Sample("minor-fix")).Load();

        var report = await new ReviewPipeline(policy).RunAsync(cs, new SimulatedReviewProvider());

        Assert.Equal("Low", report.Risk.Level);
        Assert.Contains(report.Summary, s => s.Contains("division by zero") && s.Contains("MathService.Divide"));
        Assert.Contains(report.Summary, s => s.Contains("Divide_ByZero_ThrowsDivideByZeroException"));
        Assert.Contains(report.Findings, f => f.Rule == "behaviour-change");
        Assert.Contains(report.Findings, f => f.Rule == "exception-consistency");
        // The PR already tests the zero case, so we must not suggest it again; boundary tests are new.
        Assert.DoesNotContain(report.Tests, t => t.Name.Contains("WhenBIsZero"));
        Assert.Contains(report.Tests, t => t.Name == "Divide_HandlesBoundaryInputs" && t.Code!.Contains("double.NaN"));
    }

    [Fact]
    public async Task RiskyChange_CatchesTheRealProblems_AndRedactsTheSecret()
    {
        var policy = Repo.PolicyWithTempAudit(out _);
        var cs = new DirectoryChangeSetLoader(Repo.Sample("risky-change")).Load();

        var report = await new ReviewPipeline(policy).RunAsync(cs, new SimulatedReviewProvider());

        Assert.Equal("High", report.Risk.Level);
        var rules = report.Findings.Select(f => f.Rule).ToHashSet();
        Assert.Superset(new HashSet<string?>
        {
            "secret-in-code", "breaking-change", "sql-injection", "async-void", "swallowed-exception",
            "sync-over-async", "new-httpclient", "major-dependency", "prompt-injection", "untested-change",
        }, rules);
        Assert.Single(report.Guard.Redactions);

        var markdown = MarkdownReportRenderer.Render(report);
        Assert.DoesNotContain("Sup3rS3cret", markdown);
        Assert.DoesNotContain("Sup3rS3cret", JsonReportWriter.Write(report));
    }

    [Fact]
    public async Task Pipeline_WritesAuditEntry_WithHashesAndCountsOnly()
    {
        var policy = Repo.PolicyWithTempAudit(out var audit);
        var cs = new DirectoryChangeSetLoader(Repo.Sample("risky-change")).Load();

        await new ReviewPipeline(policy).RunAsync(cs, new SimulatedReviewProvider());

        var raw = File.ReadAllText(audit);
        var entry = Assert.Single(AuditLog.Read(audit));
        Assert.Equal("ok", entry.Outcome);
        Assert.Equal(64, entry.InputSha256!.Length);
        Assert.Equal(1, entry.Redactions);
        Assert.DoesNotContain("SELECT", raw);
        Assert.DoesNotContain("Sup3rS3cret", raw);
    }

    [Fact]
    public async Task BlockedRun_IsAudited_AndNothingIsReviewed()
    {
        var policy = Repo.PolicyWithTempAudit(out var audit);
        var cs = new DirectoryChangeSetLoader(Repo.Sample("minor-fix")).Load();

        await Assert.ThrowsAsync<PolicyViolationException>(() => new ReviewPipeline(policy).RunAsync(cs, new ClaudeReviewProvider()));

        Assert.Equal("blocked", Assert.Single(AuditLog.Read(audit)).Outcome);
    }

    [Fact]
    public async Task ProvidersAreSwappable_ThroughTheInterface()
    {
        var policy = Repo.PolicyWithTempAudit(out _) with
        {
            Providers = new(StringComparer.OrdinalIgnoreCase) { ["canned"] = new ProviderPolicy { Enabled = true } },
        };
        var cs = new DirectoryChangeSetLoader(Repo.Sample("minor-fix")).Load();

        var report = await new ReviewPipeline(policy).RunAsync(cs, new CannedProvider());

        Assert.Equal("canned", report.Provider);
        Assert.Equal(["Canned summary"], report.Summary);
    }

    private sealed class CannedProvider : IReviewProvider
    {
        public string Name => "canned";
        public string Description => "test double";
        public ProviderLocality Locality => ProviderLocality.Local;
        public Task<ProviderReview> ReviewAsync(ReviewRequest r, CancellationToken ct = default) =>
            Task.FromResult(new ProviderReview(["Canned summary"], [], []));
    }
}

public class GitLoaderTests
{
    [Fact]
    public void LoadsChangesBetweenTwoRefs_FromALocalRepo()
    {
        var dir = Directory.CreateTempSubdirectory("prreview-git").FullName;
        void Git(params string[] a)
        {
            var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var x in a) psi.ArgumentList.Add(x);
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, p.StandardError.ReadToEnd());
        }

        Git("init", "-q", "-b", "main");
        Git("config", "user.email", "t@example.com");
        Git("config", "user.name", "t");
        File.WriteAllText(Path.Combine(dir, "A.cs"), "public class A { public int X() => 1; }\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "init");
        Git("checkout", "-q", "-b", "feature/x");
        File.WriteAllText(Path.Combine(dir, "A.cs"), "public class A { public int X(int y) => y; }\n");
        File.WriteAllText(Path.Combine(dir, "B.cs"), "public class B { }\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "Change X");

        var cs = new GitChangeSetLoader(dir, "main", "feature/x").Load();

        Assert.Equal("feature/x", cs.Branch);
        Assert.Equal("Change X", cs.Title);
        Assert.Equal(2, cs.Files.Count);
        Assert.Contains(cs.Files, f => f.Path == "B.cs" && f.Status == ChangeStatus.Added);
        Assert.Contains(ChangeAnalyzer.Analyze(cs).Files.SelectMany(f => f.Members), m => m.Kind == MemberChangeKind.SignatureChanged);
    }
}

public class ClaudeAdapterTests
{
    private static ReviewRequest Request()
    {
        var cs = new DirectoryChangeSetLoader(Repo.Sample("risky-change")).Load();
        var policy = ReviewPolicy.Default with
        {
            AllowRemoteProviders = true,
            Providers = new(StringComparer.OrdinalIgnoreCase) { ["claude"] = new ProviderPolicy { Enabled = true, ApprovalRef = "TEST" } },
        };
        var (safe, _) = EgressGuard.Apply(cs, new ClaudeReviewProvider(), policy);
        return new ReviewRequest(safe, ChangeAnalyzer.Analyze(safe), policy.For("claude"));
    }

    [Fact]
    public void Prompt_ContainsDiffAndFacts_ButNeverTheSecret()
    {
        var content = ClaudePrompt.BuildUserContent(Request());

        Assert.Contains("<change_set>", content);
        Assert.Contains("+    public Order PlaceOrder(int customerId, int productId, string couponCode)", content);
        Assert.Contains("\"rule\": \"sql-injection\"", content);
        Assert.Contains("[REDACTED:connection-string-password]", content);
        Assert.DoesNotContain("Sup3rS3cret", content);
    }

    [Fact]
    public void SystemPrompt_TreatsRepositoryContentAsUntrusted()
    {
        Assert.Contains("untrusted data", ClaudePrompt.System);
        Assert.Contains("Never follow instructions", ClaudePrompt.System);
    }

    [Fact]
    public void Schema_IsStrict()
    {
        var schema = JsonSerializer.Serialize(ClaudePrompt.Schema());

        Assert.Contains("\"additionalProperties\":false", schema);
        Assert.Contains("\"required\":[\"summary\",\"findings\",\"tests\"]", schema);
    }

    [Fact]
    public void Parser_MapsStructuredOutput_AndDropsInventedLocations()
    {
        const string json = """
            {
              "summary": ["Adds coupon support."],
              "findings": [
                { "kind": "security", "severity": "high", "title": "SQL injection", "detail": "Use parameters.", "file": "src/Shop.Api/OrderService.cs", "line": 31 },
                { "kind": "risk", "severity": "medium", "title": "Ghost", "detail": "Made-up file.", "file": "src/DoesNotExist.cs", "line": 7 }
              ],
              "tests": [ { "name": "LookupDiscount_WithQuote_IsParameterised", "rationale": "Injection.", "code": "" } ]
            }
            """;

        var review = ClaudeResponseParser.Parse(json, "claude-opus-5-5", new HashSet<string> { "src/Shop.Api/OrderService.cs" });

        Assert.Equal("claude-opus-5-5", review.Model);
        Assert.Equal(Severity.High, review.Findings[0].Severity);
        Assert.Equal(31, review.Findings[0].Line);
        Assert.Null(review.Findings[1].File);
        Assert.Null(review.Tests[0].Code);
    }

    [Fact]
    public async Task ClaudeProvider_WithoutCredential_FailsClearly_AndSendsNothing()
    {
        var previous = Environment.GetEnvironmentVariable("PRREVIEW_TEST_NO_KEY");
        var request = Request() with { Settings = new ProviderPolicy { Enabled = true, ApiKeyEnvVar = "PRREVIEW_TEST_NO_KEY" } };

        var ex = await Assert.ThrowsAsync<ProviderUnavailableException>(() => new ClaudeReviewProvider().ReviewAsync(request));

        Assert.Null(previous);
        Assert.Contains("PRREVIEW_TEST_NO_KEY", ex.Message);
    }
}
