using PrReview.Core.Analysis;
using PrReview.Core.Guard;
using PrReview.Core.Model;
using PrReview.Core.Policy;
using PrReview.Core.Providers;

namespace PrReview.Tests;

public class SecretRedactorTests
{
    [Theory]
    [InlineData("\"Db\": \"Server=x;User Id=u;Password=Sup3rS3cret!;\"", "Sup3rS3cret!", "connection-string-password")]
    [InlineData("var key = \"AKIAABCDEFGHIJKLMNOP\";", "AKIAABCDEFGHIJKLMNOP", "aws-access-key")]
    [InlineData("\"ApiKey\": \"abcd1234efgh5678\"", "abcd1234efgh5678", "credential-assignment")]
    [InlineData("token = sk-ant-api03-abcdefghijklmnopqrstuvwxyz", "sk-ant-api03-abcdefghijklmnopqrstuvwxyz", "anthropic-key")]
    public void Redacts_CommonSecretShapes(string input, string secret, string kind)
    {
        var (text, redactions) = SecretRedactor.Redact("f", input);

        Assert.DoesNotContain(secret, text);
        Assert.Contains($"[REDACTED:{kind}]", text);
        Assert.Contains(redactions, r => r.Kind == kind);
    }

    [Fact]
    public void Redaction_PreservesLineNumbers()
    {
        const string input = "line1\n-----BEGIN RSA PRIVATE KEY-----\nAAAA\nBBBB\n-----END RSA PRIVATE KEY-----\nline6";

        var (text, redactions) = SecretRedactor.Redact("k", input);

        Assert.Equal(input.Count(c => c == '\n'), text.Count(c => c == '\n'));
        Assert.Equal(2, Assert.Single(redactions).Line);
        Assert.EndsWith("line6", text);
    }

    [Fact]
    public void LeavesOrdinaryCodeAlone()
    {
        const string code = "public int Password => _hasher.Length; var tokenCount = 3;";

        var (text, redactions) = SecretRedactor.Redact("f", code);

        Assert.Equal(code, text);
        Assert.Empty(redactions);
    }
}

public class EgressGuardTests
{
    private sealed class FakeProvider(string name, ProviderLocality locality) : IReviewProvider
    {
        public string Name => name;
        public string Description => "fake";
        public ProviderLocality Locality => locality;
        public Task<ProviderReview> ReviewAsync(ReviewRequest request, CancellationToken ct = default) => Task.FromResult(new ProviderReview([], [], []));
    }

    private static readonly ChangeSet Sample = new("r", "b", null, null,
    [
        new FileChange("src/appsettings.json", ChangeStatus.Modified, "{}", "{ \"Db\": \"Password=hunter22;\" }"),
        new FileChange("certs/signing.pfx", ChangeStatus.Added, null, "binary"),
    ]);

    [Fact]
    public void RemoteProvider_IsBlocked_WhenPolicyDisallowsRemote()
    {
        var policy = ReviewPolicy.Default with
        {
            Providers = new(StringComparer.OrdinalIgnoreCase) { ["claude"] = new ProviderPolicy { Enabled = true, ApprovalRef = "SEC-1" } },
        };

        var ex = Assert.Throws<PolicyViolationException>(() => EgressGuard.Apply(Sample, new FakeProvider("claude", ProviderLocality.Remote), policy));
        Assert.Contains("allowRemoteProviders", ex.Message);
    }

    [Fact]
    public void RemoteProvider_IsBlocked_WithoutApprovalReference()
    {
        var policy = ReviewPolicy.Default with
        {
            AllowRemoteProviders = true,
            Providers = new(StringComparer.OrdinalIgnoreCase) { ["claude"] = new ProviderPolicy { Enabled = true } },
        };

        Assert.Throws<PolicyViolationException>(() => EgressGuard.Apply(Sample, new FakeProvider("claude", ProviderLocality.Remote), policy));
    }

    [Fact]
    public void DisabledOrUnknownProvider_IsBlocked()
    {
        Assert.Throws<PolicyViolationException>(() => EgressGuard.Apply(Sample, new FakeProvider("claude", ProviderLocality.Remote), ReviewPolicy.Default));
        Assert.Throws<PolicyViolationException>(() => EgressGuard.Apply(Sample, new FakeProvider("mystery", ProviderLocality.Local), ReviewPolicy.Default));
    }

    [Fact]
    public void ApprovedRemoteProvider_ReceivesOnlyRedacted_NonExcludedContent()
    {
        var policy = ReviewPolicy.Default with
        {
            AllowRemoteProviders = true,
            Providers = new(StringComparer.OrdinalIgnoreCase) { ["claude"] = new ProviderPolicy { Enabled = true, ApprovalRef = "SEC-42" } },
        };

        var (safe, report) = EgressGuard.Apply(Sample, new FakeProvider("claude", ProviderLocality.Remote), policy);

        var only = Assert.Single(safe.Files);
        Assert.DoesNotContain("hunter22", only.After);
        Assert.Equal(["certs/signing.pfx"], report.ExcludedFiles);
        Assert.True(report.ContentLeavesMachine);
        Assert.Equal("SEC-42", report.ApprovalRef);
    }

    [Fact]
    public void RemoteProvider_FailsClosed_WhenChangeSetExceedsBudget()
    {
        var policy = ReviewPolicy.Default with
        {
            AllowRemoteProviders = true,
            Providers = new(StringComparer.OrdinalIgnoreCase) { ["claude"] = new ProviderPolicy { Enabled = true, ApprovalRef = "SEC-42" } },
            Egress = new EgressPolicy { MaxTotalChars = 10 },
        };

        Assert.Throws<PolicyViolationException>(() => EgressGuard.Apply(Sample, new FakeProvider("claude", ProviderLocality.Remote), policy));
    }

    [Theory]
    [InlineData("**/*.pfx", "a/b/c.pfx", true)]
    [InlineData("**/*.pfx", "c.pfx", true)]
    [InlineData("**/secrets/**", "src/secrets/x.json", true)]
    [InlineData("**/appsettings.Production.json", "src/appsettings.json", false)]
    [InlineData("src/*.cs", "src/a/b.cs", false)]
    public void Glob_MatchesLikeGitignore(string glob, string path, bool expected) =>
        Assert.Equal(expected, Glob.IsMatch(glob, path));
}
