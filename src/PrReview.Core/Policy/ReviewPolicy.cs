using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrReview.Core.Policy;

/// <summary>
/// Security policy as code. Lives in the repo (or is pushed centrally) so that what the tool is
/// allowed to do is reviewable, versioned and identical for every developer.
/// Defaults are fail-closed: local providers only, secrets redacted, content never logged.
/// </summary>
public sealed record ReviewPolicy
{
    public int Version { get; init; } = 1;
    public string DefaultProvider { get; init; } = "simulated";

    /// <summary>Master switch. While false, no provider that sends code off the machine can run.</summary>
    public bool AllowRemoteProviders { get; init; }

    public Dictionary<string, ProviderPolicy> Providers { get; init; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["simulated"] = new() { Enabled = true },
    };

    public EgressPolicy Egress { get; init; } = new();
    public AuditPolicy Audit { get; init; } = new();

    public ProviderPolicy For(string provider) =>
        Providers.TryGetValue(provider, out var p) ? p : new ProviderPolicy { Enabled = false };

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static ReviewPolicy Default { get; } = new();

    public static ReviewPolicy Load(string path)
    {
        var policy = JsonSerializer.Deserialize<ReviewPolicy>(File.ReadAllText(path), Json)
                     ?? throw new InvalidOperationException($"Empty policy file: {path}");
        // Re-wrap so provider lookups are case-insensitive regardless of how the JSON was written.
        return policy with { Providers = new(policy.Providers, StringComparer.OrdinalIgnoreCase) };
    }
}

public sealed record ProviderPolicy
{
    public bool Enabled { get; init; }
    public string? Model { get; init; }

    /// <summary>Reference to the security approval ticket. Shown in reports and the audit log.</summary>
    public string? ApprovalRef { get; init; }

    /// <summary>Name of the environment variable holding the credential. Never the credential itself.</summary>
    public string? ApiKeyEnvVar { get; init; }

    /// <summary>Optional company gateway / private endpoint the provider must use.</summary>
    public string? BaseUrl { get; init; }

    public string? Effort { get; init; }
}

public sealed record EgressPolicy
{
    public bool RedactSecrets { get; init; } = true;
    public List<string> ExcludePaths { get; init; } = ["**/*.pfx", "**/*.p12", "**/*.pem", "**/*.key", "**/.env", "**/.env.*", "**/appsettings.Production.json", "**/local.settings.json", "**/secrets.json", "**/secrets/**"];
    public int MaxFiles { get; init; } = 50;
    public int MaxTotalChars { get; init; } = 200_000;
}

public sealed record AuditPolicy
{
    /// <summary>Where the audit log goes. It records run metadata, hashes and counts, never code; there is no switch to change that.</summary>
    public string Path { get; init; } = ".prreview/audit.jsonl";

    [JsonIgnore] public bool Enabled => !string.IsNullOrWhiteSpace(Path);
}
