using System.Text.RegularExpressions;
using PrReview.Core.Model;
using PrReview.Core.Policy;
using PrReview.Core.Providers;

namespace PrReview.Core.Guard;

public sealed record GuardReport(
    IReadOnlyList<Redaction> Redactions,
    IReadOnlyList<string> ExcludedFiles,
    IReadOnlyList<string> Warnings,
    bool ContentLeavesMachine,
    string? ApprovalRef);

public sealed class PolicyViolationException(string message) : Exception(message);

/// <summary>
/// The single choke point between the developer's code and any review provider.
/// Every provider, local or remote, receives only what comes out of <see cref="Apply"/>.
/// </summary>
public static class EgressGuard
{
    public static (ChangeSet Safe, GuardReport Report) Apply(ChangeSet changeSet, IReviewProvider provider, ReviewPolicy policy)
    {
        var providerPolicy = policy.For(provider.Name);
        var remote = provider.Locality == ProviderLocality.Remote;

        // 1. Is this provider allowed at all?
        if (!providerPolicy.Enabled)
            throw new PolicyViolationException(
                $"Provider '{provider.Name}' is disabled by policy." +
                (remote ? " It sends code off this machine and needs security approval before it can be enabled." : ""));
        if (remote && !policy.AllowRemoteProviders)
            throw new PolicyViolationException(
                $"Provider '{provider.Name}' is remote but the policy has allowRemoteProviders=false. Nothing was sent.");
        if (remote && string.IsNullOrWhiteSpace(providerPolicy.ApprovalRef))
            throw new PolicyViolationException(
                $"Provider '{provider.Name}' is remote and has no approvalRef in the policy. Record the security approval first.");

        // 2. Drop files that must never leave the machine (or even be read by a model).
        var excluded = new List<string>();
        var kept = new List<FileChange>();
        foreach (var f in changeSet.Files)
        {
            if (policy.Egress.ExcludePaths.Any(g => Glob.IsMatch(g, f.Path))) excluded.Add(f.Path);
            else kept.Add(f);
        }

        // 3. Redact secrets in whatever remains.
        var redactions = new List<Redaction>();
        if (policy.Egress.RedactSecrets)
        {
            kept = kept.Select(f =>
            {
                var (before, r1) = SecretRedactor.Redact(f.Path, f.Before);
                var (after, r2) = SecretRedactor.Redact(f.Path, f.After);
                // Report against the new version (what is being introduced); for deletions, the old one.
                redactions.AddRange(f.After is null ? r1 : r2);
                return f with { Before = f.Before is null ? null : before, After = f.After is null ? null : after };
            }).ToList();
        }

        // The PR title and description (the commit message, for the git loader) reach the provider too.
        string? RedactMeta(string label, string? text)
        {
            if (text is null || !policy.Egress.RedactSecrets) return text;
            var (clean, found) = SecretRedactor.Redact(label, text);
            redactions.AddRange(found);
            return clean;
        }
        var title = RedactMeta("(PR title)", changeSet.Title);
        var description = RedactMeta("(PR description)", changeSet.Description);

        // 4. Size budget. Fail closed for remote providers; warn for local ones.
        var warnings = new List<string>();
        var totalChars = kept.Sum(f => f.Size);
        if (kept.Count > policy.Egress.MaxFiles || totalChars > policy.Egress.MaxTotalChars)
        {
            var msg = $"Change set is {kept.Count} files / {totalChars:N0} chars; policy limit is {policy.Egress.MaxFiles} files / {policy.Egress.MaxTotalChars:N0} chars.";
            if (remote) throw new PolicyViolationException(msg + " Split the PR or review locally.");
            warnings.Add(msg + " Reviewed locally anyway; a remote provider would refuse this.");
        }

        var report = new GuardReport(redactions, excluded, warnings, remote, providerPolicy.ApprovalRef);
        return (changeSet with { Title = title, Description = description, Files = kept }, report);
    }
}

/// <summary>Tiny glob matcher: <c>**</c> spans folders, <c>*</c> and <c>?</c> stay within one segment.</summary>
public static class Glob
{
    public static bool IsMatch(string glob, string path)
    {
        var pattern = "^" + Regex.Escape(glob.Replace('\\', '/'))
            .Replace(@"\*\*/", "(?:.*/)?")
            .Replace(@"\*\*", ".*")
            .Replace(@"\*", "[^/]*")
            .Replace(@"\?", "[^/]") + "$";
        return Regex.IsMatch(path.Replace('\\', '/'), pattern, RegexOptions.IgnoreCase);
    }
}
