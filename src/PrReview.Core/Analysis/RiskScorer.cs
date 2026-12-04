using System.Text.RegularExpressions;
using PrReview.Core.Guard;
using PrReview.Core.Model;

namespace PrReview.Core.Analysis;

/// <summary>
/// Transparent, explainable risk score (0-100). Every point comes with a reason a reviewer can read,
/// which matters more for trust than a clever number.
/// </summary>
public static partial class RiskScorer
{
    public static RiskAssessment Score(ChangeFacts facts, GuardReport guard)
    {
        var files = facts.Files.Select(f => ScoreFile(f, guard)).OrderByDescending(f => f.Score).ToList();
        if (files.Count == 0) return new RiskAssessment(0, "Low", 0, []);

        var max = files.Max(f => f.Score);
        var avg = files.Average(f => f.Score);
        var score = (int)Math.Round(max * 0.7 + avg * 0.3);
        if (facts.HasProductionCodeChanges && !facts.HasTestChanges) score += 10;
        score = Math.Clamp(score, 0, 100);

        var changedLines = files.Sum(f => f.Added + f.Removed);
        var highs = facts.Files.Sum(f => f.Smells.Count(s => s.Severity == Severity.High)) + guard.Redactions.Count;
        var minutes = 5 + changedLines / 15 + highs * 5 + facts.Files.Sum(f => f.Members.Count(m => m.IsPublicApi && m.Kind is MemberChangeKind.SignatureChanged or MemberChangeKind.Removed)) * 5;

        return new RiskAssessment(score, RiskAssessment.LevelFor(score), minutes, files);
    }

    private static FileRisk ScoreFile(FileFacts f, GuardReport guard)
    {
        var reasons = new List<string>();
        double score = Math.Min(25, (f.Added + f.Removed) / 3.0);
        if (f.Added + f.Removed >= 30) reasons.Add($"{f.Added + f.Removed} lines changed");

        var breaking = f.Members.Where(m => m.IsPublicApi && m.Kind is MemberChangeKind.SignatureChanged or MemberChangeKind.Removed).ToList();
        if (breaking.Count > 0) { score += 30; reasons.Add($"public API changed ({string.Join(", ", breaking.Select(b => b.MemberName).Distinct())})"); }

        var behaviour = f.NewThrows.Where(t => t.InExistingMember && t.IsPublicApi).ToList();
        if (behaviour.Count > 0) { score += 15; reasons.Add($"new exception path in existing public member ({string.Join(", ", behaviour.Select(t => t.MemberName).Distinct())})"); }

        foreach (var g in f.Smells.Where(s => s.Severity >= Severity.Medium).GroupBy(s => s.Rule))
        {
            score += g.First().Severity == Severity.High ? 20 : 10;
            reasons.Add(g.Key.Replace('-', ' '));
        }

        if (f.Packages.Any(p => p.IsMajorBump)) { score += 15; reasons.Add("major dependency upgrade"); }
        if (SensitivePath().IsMatch(f.Path)) { score += 15; reasons.Add("sensitive area (auth/payments/data)"); }
        if (f.Status == ChangeStatus.Deleted) { score += 10; reasons.Add("file deleted"); }
        if (f.HasParseErrors) { score += 10; reasons.Add("does not parse"); }

        var secrets = guard.Redactions.Count(r => r.File == f.Path);
        if (secrets > 0) { score += 40; reasons.Add($"{secrets} possible secret(s) redacted"); }

        if (f.IsTest) score *= 0.3;
        if (reasons.Count == 0) reasons.Add(f.IsTest ? "test code" : "small, contained change");
        return new FileRisk(f.Path, f.Status, f.Added, f.Removed, (int)Math.Clamp(Math.Round(score), 0, 100), reasons);
    }

    [GeneratedRegex(@"(?i)(auth|login|password|token|crypto|payment|billing|invoice|migration|security|permission)")]
    private static partial Regex SensitivePath();
}
