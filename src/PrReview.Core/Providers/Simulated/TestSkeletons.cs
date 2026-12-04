using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PrReview.Core.Analysis;

namespace PrReview.Core.Providers.Simulated;

/// <summary>Generates xUnit test skeletons so a suggestion is one copy-paste away from being a test.</summary>
internal static partial class TestSkeletons
{
    private static readonly HashSet<string> Integers = ["int", "long", "short", "Int32", "Int64"];
    private static readonly HashSet<string> Floats = ["double", "float", "Double", "Single"];

    public static string ConditionName(string? condition)
    {
        if (string.IsNullOrWhiteSpace(condition)) return "GuardConditionIsMet";
        var c = condition.Trim();
        var m = SimpleCondition().Match(c);
        if (m.Success)
        {
            var subject = Pascal(m.Groups["s"].Value);
            var tail = (m.Groups["op"].Value, m.Groups["v"].Value) switch
            {
                ("==" or "is", "0") => "IsZero",
                ("==" or "is", "null") => "IsNull",
                ("<", "0") => "IsNegative",
                ("<=", "0") => "IsZeroOrNegative",
                (">", var v) => $"IsGreaterThan{Pascal(v)}",
                ("<", var v) => $"IsLessThan{Pascal(v)}",
                ("==", var v) => $"Is{Pascal(v)}",
                ("!=", var v) => $"IsNot{Pascal(v)}",
                _ => "IsInvalid",
            };
            return subject + tail;
        }
        if (c.Contains("null or empty", StringComparison.OrdinalIgnoreCase) || c.Contains("IsNullOrEmpty", StringComparison.Ordinal))
            return Pascal(Regex.Match(c, @"\w+(?=\)?\s*(is|$))").Value) + "IsNullOrEmpty";
        return "GuardConditionIsMet";
    }

    public static string ThrowTest(MemberChange member, ThrowFact t)
    {
        var name = $"{member.MemberName}_When{ConditionName(t.Condition)}_Throws{t.ExceptionType.Replace("Exception", "")}";
        var args = string.Join(", ", member.Parameters.Select(p => ArgFor(p, t.Condition)));
        var isAsync = member.ReturnType?.StartsWith("Task", StringComparison.Ordinal) == true || member.ReturnType?.StartsWith("ValueTask", StringComparison.Ordinal) == true;
        var call = Call(member, args);
        var sb = new StringBuilder();
        sb.AppendLine("[Fact]");
        sb.AppendLine(isAsync ? $"public async Task {name}()" : $"public void {name}()");
        sb.AppendLine("{");
        if (!member.IsStatic) sb.AppendLine($"    var sut = new {member.TypeName}({(member.NeedsConstructorArgs ? "/* TODO: dependencies */" : "")});");
        sb.AppendLine(isAsync
            ? $"    await Assert.ThrowsAsync<{t.ExceptionType}>(() => {call});"
            : $"    Assert.Throws<{t.ExceptionType}>(() => {call});");
        sb.Append('}');
        return sb.ToString();
    }

    public static (string Name, string Rationale, string Code)? BoundaryTest(MemberChange member)
    {
        var numeric = member.Parameters.Where(p => Integers.Contains(p.Type) || Floats.Contains(p.Type)).ToList();
        var strings = member.Parameters.Where(p => p.Type is "string" or "string?").ToList();
        if (numeric.Count == 0 && strings.Count == 0) return null;

        // One theory per member, over one kind of input, so each row tests one thing.
        List<MethodParam> ps;
        List<string> rows;
        string rationale;
        if (strings.Count > 0)
        {
            ps = [strings[0]];
            rows = ["[InlineData(null)]", "[InlineData(\"\")]", "[InlineData(\"   \")]"];
            rationale = $"Covers null, empty and whitespace `{strings[0].Name}`, the most common source of `NullReferenceException`s in business code.";
        }
        else if (numeric.All(p => Floats.Contains(p.Type)))
        {
            ps = numeric;
            rows = BuildRows(member, numeric, ["-6.0", "double.NaN", "double.PositiveInfinity", "double.NegativeInfinity"], "6.0", "-2.0").ToList();
            rationale = $"Covers negative values, `NaN` and `±Infinity`. Floating-point maths does not throw on these, so decide what `{member.MemberName}` should return and pin it down.";
        }
        else
        {
            ps = numeric;
            var t = numeric.Any(p => p.Type is "long" or "Int64") ? "long" : "int";
            rows = BuildRows(member, numeric, ["-6", "0", $"{t}.MaxValue", $"{t}.MinValue"], "6", "-2").ToList();
            rationale = "Covers negative values, zero and min/max values.";
            if (member.HasDivision && numeric.Count >= 2)
            {
                rows.Add($"[InlineData({t}.MinValue, -1)] // {t}.MinValue / -1 overflows");
                rationale += $" Note `{t}.MinValue / -1` throws `OverflowException`, which is easy to miss.";
            }
        }

        var name = $"{member.MemberName}_HandlesBoundaryInputs";
        var sb = new StringBuilder();
        sb.AppendLine("[Theory]");
        foreach (var r in rows.Distinct().Take(6)) sb.AppendLine(r);
        sb.AppendLine($"public void {name}({string.Join(", ", ps.Select(p => (p.Type == "string" ? "string?" : p.Type) + " " + p.Name))})");
        sb.AppendLine("{");
        if (!member.IsStatic) sb.AppendLine($"    var sut = new {member.TypeName}({(member.NeedsConstructorArgs ? "/* TODO: dependencies */" : "")});");
        var args = string.Join(", ", member.Parameters.Select(p => ps.Contains(p) ? (p.Type == "string" ? p.Name + "!" : p.Name) : SampleFor(p.Type)));
        sb.AppendLine($"    var result = {Call(member, args)};");
        sb.AppendLine("    // TODO: assert the behaviour you expect for each input");
        sb.Append('}');
        return (name, rationale, sb.ToString());
    }

    public static string HappyPathTest(MemberChange member)
    {
        var name = member.MemberKind == "constructor" ? $"{member.TypeName}_CanBeConstructed" : $"{member.MemberName}_ReturnsExpectedResult";
        var args = string.Join(", ", member.Parameters.Select(p => SampleFor(p.Type)));
        var sb = new StringBuilder().AppendLine("[Fact]").AppendLine($"public void {name}()").AppendLine("{");
        if (member.MemberKind == "constructor") sb.AppendLine($"    var sut = new {member.TypeName}({args});").AppendLine("    Assert.NotNull(sut);");
        else
        {
            if (!member.IsStatic) sb.AppendLine($"    var sut = new {member.TypeName}({(member.NeedsConstructorArgs ? "/* TODO: dependencies */" : "")});");
            sb.AppendLine($"    var result = {Call(member, args)};").AppendLine("    // TODO: assert the expected result");
        }
        return sb.Append('}').ToString();
    }

    private static IEnumerable<string> BuildRows(MemberChange member, List<MethodParam> numeric, string[] values, string normal, string negative)
    {
        // For division the interesting operand is usually the last one (the divisor).
        var vary = member.HasDivision ? numeric.Count - 1 : 0;
        foreach (var v in values)
            yield return $"[InlineData({string.Join(", ", numeric.Select((_, i) => i == vary ? v : normal))})]";
        if (numeric.Count >= 2)
            yield return $"[InlineData({string.Join(", ", numeric.Select((_, i) => i == vary ? normal : negative))})]";
    }

    private static string Call(MemberChange m, string args) =>
        m.IsStatic ? $"{m.TypeName}.{m.MemberName}({args})" : $"sut.{m.MemberName}({args})";

    private static string ArgFor(MethodParam p, string? condition)
    {
        if (condition is not null && Regex.IsMatch(condition, $@"\b{Regex.Escape(p.Name)}\b"))
        {
            if (Regex.IsMatch(condition, @"(==|is)\s*null|null or")) return "null!";
            if (Regex.IsMatch(condition, @"empty", RegexOptions.IgnoreCase)) return "\"\"";
            if (Regex.IsMatch(condition, @"<\s*0")) return Floats.Contains(p.Type) ? "-1.0" : "-1";
            if (Regex.IsMatch(condition, @"(==|<=)\s*0")) return Floats.Contains(p.Type) ? "0.0" : "0";
        }
        return SampleFor(p.Type);
    }

    private static string SampleFor(string type) => type switch
    {
        _ when Integers.Contains(type) => "6",
        _ when Floats.Contains(type) => "6.0",
        "decimal" => "6m",
        "string" or "string?" => "\"value\"",
        "bool" => "true",
        "Guid" => "Guid.NewGuid()",
        "CancellationToken" => "CancellationToken.None",
        _ => $"default({type})!",
    };

    private static string Pascal(string s)
    {
        var cleaned = Regex.Replace(s, @"[^A-Za-z0-9]+", " ").Trim();
        if (cleaned.Length == 0) return "";
        return string.Concat(cleaned.Split(' ').Select(w => char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..]));
    }

    [GeneratedRegex(@"^\(?\s*(?<s>[\w\.]+)\s*(?<op>==|!=|<=|>=|<|>|is)\s*(?<v>[\w\.]+)\s*\)?$")]
    private static partial Regex SimpleCondition();
}
