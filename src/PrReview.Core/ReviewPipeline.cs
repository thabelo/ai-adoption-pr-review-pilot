using System.Diagnostics;
using PrReview.Core.Analysis;
using PrReview.Core.Audit;
using PrReview.Core.Guard;
using PrReview.Core.Model;
using PrReview.Core.Policy;
using PrReview.Core.Providers;

namespace PrReview.Core;

/// <summary>
/// load → guard → analyse → provider → merge → (render, audit).
/// The order is the design: nothing reaches a provider without passing the egress guard, and the
/// deterministic facts are computed locally first so any provider is grounded in them.
/// </summary>
public sealed class ReviewPipeline(ReviewPolicy policy)
{
    public async Task<ReviewReport> RunAsync(ChangeSet changeSet, IReviewProvider provider, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var auditPath = policy.Audit.Enabled ? policy.Audit.Path : null;

        ChangeSet safe;
        GuardReport guard;
        try
        {
            (safe, guard) = EgressGuard.Apply(changeSet, provider, policy);
        }
        catch (PolicyViolationException ex)
        {
            if (auditPath is not null) AuditLog.Append(auditPath, AuditLog.Blocked(changeSet, provider.Name, provider.Locality.ToString(), ex.Message));
            throw;
        }

        var facts = ChangeAnalyzer.Analyze(safe);
        ProviderReview providerReview;
        try
        {
            providerReview = await provider.ReviewAsync(new ReviewRequest(safe, facts, policy.For(provider.Name)), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A remote call may already have sent the guarded content by the time it fails, so a failed run
            // is audited as well. Only the exception type is logged: messages can quote input.
            if (auditPath is not null)
                AuditLog.Append(auditPath, AuditLog.Failed(changeSet, provider.Name, provider.Locality.ToString(), guard, ex.GetType().Name));
            if (ex is ProviderUnavailableException) throw;
            throw new ProviderUnavailableException($"Provider '{provider.Name}' failed ({ex.GetType().Name}): {ex.Message}");
        }

        // Guard findings are added by the pipeline, not the provider, so they appear whatever provider runs.
        var guardFindings = guard.Redactions.Select(r => new Finding(FindingKind.Security, Severity.High,
            $"Possible secret committed ({r.Kind})",
            "A value that looks like a credential is in this change. It was redacted before review, but it is still in the commit: " +
            "remove it, rotate it, and load it from a secret store (Key Vault / user-secrets) instead.",
            r.File, r.Line, "secret-in-code"));

        // The PR title and description are the easiest place to plant instructions for an AI reviewer.
        var metaFindings = new[] { ("title", safe.Title), ("description", safe.Description) }
            .Where(m => m.Item2 is not null && ChangeAnalyzer.LooksLikePromptInjection(m.Item2))
            .Select(m => new Finding(FindingKind.Security, Severity.High,
                $"PR {m.Item1} contains text aimed at AI reviewers (possible prompt injection)",
                "AI providers are told to treat the change set as data, but a human should find out why this text is here.",
                Rule: "prompt-injection"));

        var report = new ReviewReport(
            safe, // the report never holds un-redacted content
            provider.Name,
            provider.Locality.ToString(),
            providerReview.Model ?? policy.For(provider.Name).Model,
            providerReview.Summary,
            guardFindings.Concat(metaFindings).Concat(providerReview.Findings).OrderByDescending(f => f.Severity).ToList(),
            providerReview.Tests,
            RiskScorer.Score(facts, guard),
            guard,
            DateTimeOffset.UtcNow,
            sw.Elapsed);

        if (auditPath is not null) AuditLog.Append(auditPath, AuditLog.FromReport(report, AuditLog.Sha256(changeSet)));
        return report;
    }
}
