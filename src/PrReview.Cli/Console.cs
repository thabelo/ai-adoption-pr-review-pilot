using System.Text.RegularExpressions;
using PrReview.Core.Model;

namespace PrReview.Cli;

internal sealed class Args
{
    public string Command { get; private init; } = "help";
    private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);

    public static Args Parse(string[] argv)
    {
        var a = new Args { Command = argv.Length > 0 && !argv[0].StartsWith('-') ? argv[0].ToLowerInvariant() : "help" };
        for (var i = a.Command == "help" ? 0 : 1; i < argv.Length; i++)
        {
            if (!argv[i].StartsWith("--", StringComparison.Ordinal)) continue;
            var key = argv[i][2..];
            var value = i + 1 < argv.Length && !argv[i + 1].StartsWith("--", StringComparison.Ordinal) ? argv[++i] : null;
            a._values[key] = value;
        }
        return a;
    }

    public string? Get(string key) => _values.TryGetValue(key, out var v) ? v : null;
    public bool Has(string key) => _values.ContainsKey(key);
}

internal static partial class Ui
{
    private static readonly bool Color = !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null;
    private static string Wrap(string code, string s) => Color ? $"\u001b[{code}m{s}\u001b[0m" : s;

    public static string Bold(string s) => Wrap("1", s);
    public static string Green(string s) => Wrap("32", s);
    public static string Red(string s) => Wrap("31", s);
    public static string Yellow(string s) => Wrap("33", s);
    public static string Dim(string s) => Wrap("2", s);

    public static void Banner() => Console.WriteLine(Bold("prreview") + Dim(" · local PR review assistant · .NET 8") + "\n");
    public static void Line(string s) => Console.WriteLine(s);
    public static void Ok(string s) => Console.WriteLine(Green("✔ ") + s);
    public static void Error(string s) => Console.Error.WriteLine(Red("✖ ") + s);

    public static void Risk(RiskAssessment r)
    {
        var label = r.Level switch { "High" => Red($"HIGH RISK {r.Score}/100"), "Medium" => Yellow($"MEDIUM RISK {r.Score}/100"), _ => Green($"LOW RISK {r.Score}/100") };
        Console.WriteLine($"\n{Bold(label)} · ~{r.EstimatedReviewMinutes} min to review\n");
    }

    public static void Finding(Finding f)
    {
        var sev = f.Severity switch { Severity.High => Red("HIGH  "), Severity.Medium => Yellow("MEDIUM"), _ => Dim(f.Severity.ToString().ToUpperInvariant().PadRight(6)) };
        Console.WriteLine($"  {sev} {StripMd(f.Title)}{(f.Location.Length > 0 ? Dim($"  {f.Location}") : "")}");
    }

    public static string StripMd(string s) => Backticks().Replace(s, "$1");

    [GeneratedRegex("`([^`]*)`")]
    private static partial Regex Backticks();
}
