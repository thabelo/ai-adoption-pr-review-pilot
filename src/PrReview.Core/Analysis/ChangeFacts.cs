using PrReview.Core.Model;

namespace PrReview.Core.Analysis;

public enum MemberChangeKind { Added, Removed, SignatureChanged, BodyChanged }

public sealed record MethodParam(string Type, string Name);

public sealed record MemberChange(
    MemberChangeKind Kind,
    string TypeName,
    string MemberName,
    string MemberKind,
    string? BeforeSignature,
    string? AfterSignature,
    bool IsPublicApi,
    bool IsStatic,
    IReadOnlyList<MethodParam> Parameters,
    string? ReturnType,
    int Line,
    bool HasDivision,
    bool NeedsConstructorArgs)
{
    public string Display => MemberKind == "constructor" ? $"new {TypeName}(…)" : $"{TypeName}.{MemberName}";
}

/// <summary>An exception the new code can throw that the old code could not.</summary>
public sealed record ThrowFact(
    string TypeName,
    string MemberName,
    string ExceptionType,
    string? Condition,
    int Line,
    bool InExistingMember,
    bool IsPublicApi);

public sealed record CodeSmell(string Rule, Severity Severity, FindingKind Kind, string Title, string Advice, int Line);

public sealed record PackageChange(string Name, string? From, string? To)
{
    public bool IsMajorBump =>
        From is not null && To is not null &&
        int.TryParse(From.Split('.')[0], out var a) && int.TryParse(To.Split('.')[0], out var b) && b > a;
}

/// <summary>Deterministic, locally computed facts about one file. No opinions, no prose.</summary>
public sealed record FileFacts(
    string Path,
    ChangeStatus Status,
    string Language,
    bool IsTest,
    int Added,
    int Removed,
    IReadOnlyList<MemberChange> Members,
    IReadOnlyList<ThrowFact> NewThrows,
    IReadOnlyList<CodeSmell> Smells,
    IReadOnlyList<string> NewTestMethods,
    IReadOnlyList<PackageChange> Packages,
    IReadOnlyDictionary<string, IReadOnlyList<string>> GuardExceptionsByType,
    bool IsConfig,
    bool HasParseErrors);

public sealed record ChangeFacts(IReadOnlyList<FileFacts> Files, IReadOnlyList<MemberChange> UntestedMembers)
{
    public bool HasTestChanges => Files.Any(f => f.IsTest);
    public bool HasProductionCodeChanges => Files.Any(f => !f.IsTest && f.Language == "csharp");
}
