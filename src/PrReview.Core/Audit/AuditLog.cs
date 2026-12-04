using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrReview.Core.Model;
using PrReview.Core.Rendering;

namespace PrReview.Core.Audit;

/// <summary>
/// One line per run: run metadata (repository, branch, provider), a hash of the input and counts.
/// Enough for security to audit and for the AI lead to measure adoption, never any code.
/// </summary>
public sealed record AuditEntry(
    DateTimeOffset Timestamp,
    string RunId,
    string UserHash,
    string Repository,
    string Branch,
    string Provider,
    string Locality,
    string? Model,
    string Outcome,
    string? InputSha256,
    int Files,
    int LinesAdded,
    int LinesRemoved,
    int Redactions,
    int ExcludedFiles,
    int High,
    int Medium,
    int Low,
    int TestsSuggested,
    int RiskScore,
    int EstimatedReviewMinutes,
    long DurationMs,
    string? ApprovalRef,
    string? Error = null);

public static class AuditLog
{
    public static AuditEntry FromReport(ReviewReport r, string inputSha256) => new(
        r.GeneratedAt, Guid.NewGuid().ToString("N")[..12], UserHash(), r.ChangeSet.Repository, r.ChangeSet.Branch,
        r.Provider, r.ProviderLocality, r.Model, "ok", inputSha256, r.Risk.Files.Count, r.LinesAdded, r.LinesRemoved,
        r.Guard.Redactions.Count, r.Guard.ExcludedFiles.Count,
        r.Findings.Count(f => f.Severity == Severity.High), r.Findings.Count(f => f.Severity == Severity.Medium),
        r.Findings.Count(f => f.Severity == Severity.Low), r.Tests.Count, r.Risk.Score, r.Risk.EstimatedReviewMinutes,
        (long)r.Duration.TotalMilliseconds, r.Guard.ApprovalRef);

    public static AuditEntry Blocked(ChangeSet cs, string provider, string locality, string reason) => new(
        DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N")[..12], UserHash(), cs.Repository, cs.Branch, provider, locality,
        null, "blocked", null, cs.Files.Count, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, reason);

    /// <summary>The provider was called and failed. For a remote provider the guarded content may already have left.</summary>
    public static AuditEntry Failed(ChangeSet cs, string provider, string locality, Guard.GuardReport guard, string errorType) => new(
        DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N")[..12], UserHash(), cs.Repository, cs.Branch, provider, locality,
        null, "error", Sha256(cs), cs.Files.Count, 0, 0, guard.Redactions.Count, guard.ExcludedFiles.Count, 0, 0, 0, 0, 0, 0, 0,
        guard.ApprovalRef, errorType);

    public static void Append(string path, AuditEntry entry)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.AppendAllText(path, JsonSerializer.Serialize(entry, JsonReportWriter.Options).ReplaceLineEndings(" ") + "\n");
    }

    public static IReadOnlyList<AuditEntry> Read(string path) =>
        !File.Exists(path)
            ? []
            : File.ReadAllLines(path).Where(l => l.Trim().Length > 0)
                .Select(l => JsonSerializer.Deserialize<AuditEntry>(l, JsonReportWriter.Options)!)
                .ToList();

    public static string Sha256(ChangeSet cs)
    {
        var sb = new StringBuilder();
        foreach (var f in cs.Files.OrderBy(f => f.Path, StringComparer.Ordinal))
            sb.Append(f.Path).Append('\0').Append(f.Before).Append('\0').Append(f.After).Append('\0');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    /// <summary>Pseudonymous: lets us count distinct users and spot struggling teams without naming individuals.</summary>
    private static string UserHash() =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "@" + Environment.MachineName)))[..12].ToLowerInvariant();
}
