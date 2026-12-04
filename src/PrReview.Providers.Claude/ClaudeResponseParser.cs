using System.Text.Json;
using PrReview.Core.Model;

namespace PrReview.Providers.Claude;

/// <summary>Maps Claude's structured JSON output onto the provider-neutral <see cref="ProviderReview"/>.</summary>
public static class ClaudeResponseParser
{
    public static ProviderReview Parse(string json, string model, IReadOnlySet<string> knownFiles)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var summary = root.GetProperty("summary").EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList();

        var findings = new List<Finding>();
        foreach (var f in root.GetProperty("findings").EnumerateArray())
        {
            var file = f.GetProperty("file").GetString();
            var line = f.GetProperty("line").GetInt32();
            // Trust, but verify: drop locations the model invented.
            if (string.IsNullOrWhiteSpace(file) || !knownFiles.Contains(file)) { file = null; line = 0; }
            findings.Add(new Finding(
                Enum.Parse<FindingKind>(f.GetProperty("kind").GetString()!, ignoreCase: true),
                Enum.Parse<Severity>(f.GetProperty("severity").GetString()!, ignoreCase: true),
                f.GetProperty("title").GetString() ?? "",
                f.GetProperty("detail").GetString() ?? "",
                file,
                line > 0 ? line : null,
                "claude"));
        }

        var tests = root.GetProperty("tests").EnumerateArray()
            .Select(t => new SuggestedTest(
                t.GetProperty("name").GetString() ?? "",
                t.GetProperty("rationale").GetString() ?? "",
                null,
                t.GetProperty("code").GetString() is { Length: > 0 } code ? code : null))
            .ToList();

        return new ProviderReview(summary, findings, tests, model);
    }
}
