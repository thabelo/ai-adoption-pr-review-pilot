using System.Text.RegularExpressions;

namespace PrReview.Core.Model;

public enum ChangeStatus { Added, Modified, Deleted }

/// <summary>One changed file. <see cref="Before"/> is null for added files, <see cref="After"/> is null for deleted files.</summary>
public sealed record FileChange(string Path, ChangeStatus Status, string? Before, string? After)
{
    public bool IsCSharp => Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Test code is weighted lower in the risk score, so this must not misfire on production code:
    /// <c>Contest.cs</c> or <c>LatestPrices/</c> contain "test" but are not tests.
    /// </summary>
    public bool IsTest =>
        Path.Replace('\\', '/').Split('/').Any(IsTestName) ||
        (After ?? Before ?? "").Contains("[Fact", StringComparison.Ordinal) ||
        (After ?? Before ?? "").Contains("[Theory", StringComparison.Ordinal) ||
        (After ?? Before ?? "").Contains("[Test]", StringComparison.Ordinal) ||
        (After ?? Before ?? "").Contains("[TestMethod", StringComparison.Ordinal);

    public int Size => (Before?.Length ?? 0) + (After?.Length ?? 0);

    // "Test"/"Tests" as its own word in a folder or file name: tests/, Orders.Tests/, MathServiceTests.cs, TestHelpers/, test_utils.py
    private static bool IsTestName(string segment) =>
        PascalTestWord.IsMatch(segment) || LowerTestWord.IsMatch(segment);

    private static readonly Regex PascalTestWord = new(@"(^|[a-z0-9._-])Tests?($|[A-Z0-9._-])", RegexOptions.CultureInvariant);
    private static readonly Regex LowerTestWord = new(@"(^|[._-])tests?($|[._-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

/// <summary>A small, self-contained change set: the unit a reviewer looks at.</summary>
public sealed record ChangeSet(
    string Repository,
    string Branch,
    string? Title,
    string? Description,
    IReadOnlyList<FileChange> Files);
