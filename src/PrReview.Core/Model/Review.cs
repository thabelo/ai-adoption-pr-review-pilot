namespace PrReview.Core.Model;

public enum Severity { Info = 0, Low = 1, Medium = 2, High = 3 }

/// <summary>Risk = something that could break or hurt; Suggestion = an improvement; Security = data or secret exposure.</summary>
public enum FindingKind { Risk, Suggestion, Security }

public sealed record Finding(
    FindingKind Kind,
    Severity Severity,
    string Title,
    string Detail,
    string? File = null,
    int? Line = null,
    string? Rule = null)
{
    public string Location => File is null ? "" : Line is > 0 ? $"{File}:{Line}" : File;
}

public sealed record SuggestedTest(string Name, string Rationale, string? TargetFile = null, string? Code = null);

/// <summary>What a provider returns. Providers add judgement; they never see un-redacted content.</summary>
public sealed record ProviderReview(
    IReadOnlyList<string> Summary,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<SuggestedTest> Tests,
    string? Model = null);

public sealed record FileRisk(string Path, ChangeStatus Status, int Added, int Removed, int Score, IReadOnlyList<string> Reasons);

public sealed record RiskAssessment(int Score, string Level, int EstimatedReviewMinutes, IReadOnlyList<FileRisk> Files)
{
    public static string LevelFor(int score) => score switch { < 25 => "Low", < 55 => "Medium", _ => "High" };
}

/// <summary>The final, merged review that gets rendered and audited.</summary>
public sealed record ReviewReport(
    ChangeSet ChangeSet,
    string Provider,
    string ProviderLocality,
    string? Model,
    IReadOnlyList<string> Summary,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<SuggestedTest> Tests,
    RiskAssessment Risk,
    Guard.GuardReport Guard,
    DateTimeOffset GeneratedAt,
    TimeSpan Duration)
{
    public IEnumerable<Finding> Risks => Findings.Where(f => f.Kind is FindingKind.Risk or FindingKind.Security);
    public IEnumerable<Finding> Suggestions => Findings.Where(f => f.Kind is FindingKind.Suggestion);
    public int LinesAdded => Risk.Files.Sum(f => f.Added);
    public int LinesRemoved => Risk.Files.Sum(f => f.Removed);
}
