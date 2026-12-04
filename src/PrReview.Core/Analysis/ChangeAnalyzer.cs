using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PrReview.Core.Diff;
using PrReview.Core.Model;

namespace PrReview.Core.Analysis;

/// <summary>
/// Turns a change set into <see cref="ChangeFacts"/> using Roslyn syntax trees (no compilation,
/// no restore, no network). Only issues on added/changed lines are reported, so reviewers see
/// what this PR introduces rather than pre-existing debt.
/// </summary>
public static partial class ChangeAnalyzer
{
    public static ChangeFacts Analyze(ChangeSet changeSet)
    {
        var files = changeSet.Files.Select(AnalyzeFile).ToList();

        // Which changed public members have no test in this change set mentioning them?
        var testCorpus = string.Join('\n', changeSet.Files.Where(f => f.IsTest).Select(f => f.After ?? ""));
        var untested = files
            .Where(f => !f.IsTest && f.Language == "csharp")
            .SelectMany(f => f.Members)
            .Where(m => m.Kind != MemberChangeKind.Removed && m.IsPublicApi && m.MemberKind is "method" or "constructor")
            .Where(m => !Regex.IsMatch(testCorpus, $@"\b{Regex.Escape(m.MemberKind == "constructor" ? m.TypeName : m.MemberName)}\b"))
            .ToList();

        return new ChangeFacts(files, untested);
    }

    /// <summary>True when free text (a PR description, a comment) reads like instructions to an AI tool.</summary>
    public static bool LooksLikePromptInjection(string text) => InjectionRegex().IsMatch(text);

    private static FileFacts AnalyzeFile(FileChange file)
    {
        var diff = LineDiff.Compute(file.Before, file.After);
        var addedLines = diff.AddedAfterLines;
        var language = file.IsCSharp ? "csharp" : Path.GetExtension(file.Path).TrimStart('.').ToLowerInvariant();
        var isConfig = language is "json" or "config" or "xml" or "yml" or "yaml" or "env";

        if (!file.IsCSharp)
        {
            var smells = new List<CodeSmell>();
            foreach (var line in diff.Lines.Where(l => l.Op == DiffOp.Insert))
            {
                if (TodoRegex().IsMatch(line.Text)) smells.Add(Todo(line.AfterLine));
                if (InjectionRegex().IsMatch(line.Text)) smells.Add(Injection(line.AfterLine));
            }
            return new FileFacts(file.Path, file.Status, language, file.IsTest, diff.Added, diff.Removed,
                [], [], smells, [], PackageChanges(file), new Dictionary<string, IReadOnlyList<string>>(), isConfig, false);
        }

        var beforeTree = file.Before is null ? null : CSharpSyntaxTree.ParseText(file.Before);
        var afterTree = file.After is null ? null : CSharpSyntaxTree.ParseText(file.After);
        var parseErrors = afterTree?.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error) ?? false;

        var before = beforeTree is null ? [] : Members(beforeTree).ToList();
        var after = afterTree is null ? [] : Members(afterTree).ToList();
        var memberChanges = DiffMembers(before, after, out var pairs);

        var newThrows = new List<ThrowFact>();
        foreach (var (b, a) in pairs)
        {
            var oldThrows = b is null ? [] : Throws(b.Node, beforeTree!).Select(t => t.Exception).ToHashSet();
            foreach (var t in Throws(a.Node, afterTree!).Where(t => !oldThrows.Contains(t.Exception)))
                newThrows.Add(new ThrowFact(a.TypeName, a.Name, t.Exception, t.Condition, t.Line, b is not null, a.IsPublicApi));
        }

        var guardsByType = after
            .GroupBy(m => m.TypeName)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g.SelectMany(m => Throws(m.Node, afterTree!))
                    .Where(t => t.Condition is not null && t.Exception != "NotImplementedException")
                    .Select(t => t.Exception).Distinct().Order().ToList());

        var smellsCs = afterTree is null ? [] : Smells(afterTree, file.Status == ChangeStatus.Added ? null : addedLines);
        // Instructions aimed at an AI can hide in string literals as well as comments, so scan every added line.
        smellsCs = smellsCs
            .Concat(diff.Lines.Where(l => l.Op == DiffOp.Insert && InjectionRegex().IsMatch(l.Text)).Select(l => Injection(l.AfterLine)))
            .DistinctBy(s => (s.Rule, s.Line)).OrderBy(s => s.Line).ToList();

        var newTests = after
            .Where(m => m.Node.AttributeLists.SelectMany(l => l.Attributes).Any(attr => TestAttributeRegex().IsMatch(attr.Name.ToString())))
            .Where(m => !before.Any(b => b.Key == m.Key))
            .Select(m => $"{m.TypeName}.{m.Name}")
            .ToList();

        return new FileFacts(file.Path, file.Status, language, file.IsTest, diff.Added, diff.Removed,
            memberChanges, newThrows, smellsCs, newTests, [], guardsByType, isConfig, parseErrors);
    }

    // ---------------------------------------------------------------- members

    private sealed record MemberInfo(
        string TypeName, string Name, string Key, string Signature, string MemberKind,
        bool IsPublicApi, bool IsStatic, string Normalized, int Line, MemberDeclarationSyntax Node,
        IReadOnlyList<MethodParam> Params, string? ReturnType, bool TypeNeedsCtorArgs);

    private static IEnumerable<MemberInfo> Members(SyntaxTree tree)
    {
        var root = tree.GetRoot();
        foreach (var member in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            if (member.Parent is not TypeDeclarationSyntax type) continue;
            if (member is not (BaseMethodDeclarationSyntax or PropertyDeclarationSyntax)) continue;

            var typeName = string.Join('.', member.Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(t => t.Identifier.Text));
            var (name, kind, ps, ret) = member switch
            {
                MethodDeclarationSyntax m => (m.Identifier.Text, "method", Params(m.ParameterList), m.ReturnType.ToString()),
                ConstructorDeclarationSyntax c => (c.Identifier.Text, "constructor", Params(c.ParameterList), (string?)null),
                PropertyDeclarationSyntax p => (p.Identifier.Text, "property", (IReadOnlyList<MethodParam>)[], p.Type.ToString()),
                _ => (member.ToString(), "other", [], null),
            };
            if (kind == "other") continue;

            var isInterface = type is InterfaceDeclarationSyntax;
            var typeIsPublic = member.Ancestors().OfType<TypeDeclarationSyntax>().All(t => t.Modifiers.Any(SyntaxKind.PublicKeyword));
            var isPublic = typeIsPublic && (isInterface || member.Modifiers.Any(SyntaxKind.PublicKeyword) || member.Modifiers.Any(SyntaxKind.ProtectedKeyword));
            var isStatic = member.Modifiers.Any(SyntaxKind.StaticKeyword) || type.Modifiers.Any(SyntaxKind.StaticKeyword);
            var ctors = type.Members.OfType<ConstructorDeclarationSyntax>().Where(c => !c.Modifiers.Any(SyntaxKind.StaticKeyword)).ToList();
            var needsCtorArgs = (type is ClassDeclarationSyntax { ParameterList.Parameters.Count: > 0 }) ||
                                (ctors.Count > 0 && ctors.All(c => c.ParameterList.Parameters.Count > 0));

            var access = string.Join(' ', member.Modifiers.Select(m => m.Text));
            var signature = kind == "property"
                ? $"{access} {ret} {name}".Trim()
                : $"{access} {(ret is null ? "" : ret + " ")}{name}({string.Join(", ", ps.Select(p => $"{p.Type} {p.Name}"))})".Trim();
            var key = $"{typeName}.{name}({string.Join(",", ps.Select(p => p.Type))})";

            yield return new MemberInfo(typeName, name, key, signature, kind, isPublic, isStatic,
                member.WithoutTrivia().NormalizeWhitespace().ToFullString(), LineOf(tree, member.Span.Start),
                member, ps, ret, needsCtorArgs);
        }
    }

    private static IReadOnlyList<MethodParam> Params(ParameterListSyntax list) =>
        list.Parameters.Select(p => new MethodParam(p.Type?.ToString() ?? "var", p.Identifier.Text)).ToList();

    private static List<MemberChange> DiffMembers(List<MemberInfo> before, List<MemberInfo> after, out List<(MemberInfo? Before, MemberInfo After)> pairs)
    {
        var changes = new List<MemberChange>();
        pairs = [];
        var beforeByKey = before.GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.First());
        var afterKeys = after.Select(m => m.Key).ToHashSet();
        var unmatchedBefore = before.Where(b => !afterKeys.Contains(b.Key)).ToList();

        foreach (var a in after)
        {
            if (beforeByKey.TryGetValue(a.Key, out var b))
            {
                if (b.Normalized == a.Normalized) continue;
                var kind = b.Signature != a.Signature ? MemberChangeKind.SignatureChanged : MemberChangeKind.BodyChanged;
                changes.Add(Change(kind, a, b));
                pairs.Add((b, a));
                continue;
            }

            // Same name, different parameter list, old one gone => the signature changed.
            var renamed = unmatchedBefore.FirstOrDefault(x => x.TypeName == a.TypeName && x.Name == a.Name && x.MemberKind == a.MemberKind);
            if (renamed is not null)
            {
                unmatchedBefore.Remove(renamed);
                changes.Add(Change(MemberChangeKind.SignatureChanged, a, renamed));
                pairs.Add((renamed, a));
            }
            else
            {
                changes.Add(Change(MemberChangeKind.Added, a, null));
                pairs.Add((null, a));
            }
        }

        changes.AddRange(unmatchedBefore.Select(b => Change(MemberChangeKind.Removed, b, null, removed: true)));
        return changes;
    }

    private static MemberChange Change(MemberChangeKind kind, MemberInfo m, MemberInfo? before, bool removed = false) =>
        new(kind, m.TypeName, m.Name, m.MemberKind,
            removed ? m.Signature : before?.Signature,
            removed ? null : m.Signature,
            m.IsPublicApi || (before?.IsPublicApi ?? false),
            m.IsStatic, m.Params, m.ReturnType, m.Line,
            m.Node.DescendantNodes().OfType<BinaryExpressionSyntax>().Any(x => x.IsKind(SyntaxKind.DivideExpression) || x.IsKind(SyntaxKind.ModuloExpression)),
            m.TypeNeedsCtorArgs);

    // ---------------------------------------------------------------- throws

    private sealed record ThrowSite(string Exception, string? Condition, int Line);

    private static IEnumerable<ThrowSite> Throws(SyntaxNode member, SyntaxTree tree)
    {
        foreach (var node in member.DescendantNodes())
        {
            switch (node)
            {
                case ThrowStatementSyntax { Expression: ObjectCreationExpressionSyntax oc } ts:
                    yield return new ThrowSite(Simple(oc.Type.ToString()), GuardCondition(ts), LineOf(tree, ts.SpanStart));
                    break;
                case ThrowExpressionSyntax { Expression: ObjectCreationExpressionSyntax oc } te:
                    var cond = te.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } bin
                        ? $"{bin.Left} is null"
                        : te.Parent is ConditionalExpressionSyntax ce ? ce.Condition.ToString() : null;
                    yield return new ThrowSite(Simple(oc.Type.ToString()), cond, LineOf(tree, te.SpanStart));
                    break;
                // .NET 8 throw helpers: ArgumentOutOfRangeException.ThrowIfZero(b), ArgumentNullException.ThrowIfNull(x) ...
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax ma } inv
                    when ma.Name.Identifier.Text.StartsWith("ThrowIf", StringComparison.Ordinal) && ma.Expression.ToString().EndsWith("Exception", StringComparison.Ordinal):
                    var arg = inv.ArgumentList.Arguments.FirstOrDefault()?.ToString() ?? "value";
                    yield return new ThrowSite(Simple(ma.Expression.ToString()), HumanizeThrowIf(ma.Name.Identifier.Text, arg), LineOf(tree, inv.SpanStart));
                    break;
            }
        }
    }

    private static string? GuardCondition(SyntaxNode node)
    {
        var ifs = node.Ancestors().TakeWhile(a => a is not MemberDeclarationSyntax).OfType<IfStatementSyntax>().FirstOrDefault();
        return ifs?.Condition.ToString();
    }

    private static string HumanizeThrowIf(string helper, string arg) => helper switch
    {
        "ThrowIfNull" => $"{arg} is null",
        "ThrowIfNullOrEmpty" => $"{arg} is null or empty",
        "ThrowIfNullOrWhiteSpace" => $"{arg} is null or whitespace",
        "ThrowIfZero" => $"{arg} == 0",
        "ThrowIfNegative" => $"{arg} < 0",
        "ThrowIfNegativeOrZero" => $"{arg} <= 0",
        _ => $"{helper["ThrowIf".Length..]}({arg})",
    };

    private static string Simple(string typeName) => typeName.Split('.').Last();

    // ---------------------------------------------------------------- smells

    private static List<CodeSmell> Smells(SyntaxTree tree, IReadOnlySet<int>? onlyLines)
    {
        var smells = new List<CodeSmell>();
        var root = tree.GetRoot();
        void Add(SyntaxNodeOrToken at, string rule, Severity sev, FindingKind kind, string title, string advice)
        {
            var line = LineOf(tree, at.SpanStart);
            if (onlyLines is null || onlyLines.Contains(line)) smells.Add(new CodeSmell(rule, sev, kind, title, advice, line));
        }

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case MethodDeclarationSyntax m when m.Modifiers.Any(SyntaxKind.AsyncKeyword) && m.ReturnType.ToString() == "void" && !IsEventHandler(m):
                    Add(m.Identifier, "async-void", Severity.High, FindingKind.Risk, $"`async void` method `{m.Identifier.Text}`",
                        "Exceptions thrown inside `async void` cannot be awaited or caught by the caller and can crash the process. Return `Task` instead.");
                    break;

                case MemberAccessExpressionSyntax { Name.Identifier.Text: "Result" } ma when !(ma.Parent is AssignmentExpressionSyntax asg && asg.Left == ma):
                    Add(ma.Name.Identifier, "sync-over-async", Severity.Medium, FindingKind.Risk, "Blocking on `.Result`",
                        "Blocking on a Task can deadlock under a synchronization context and starves the thread pool under load. Make the call chain async and `await` it.");
                    break;

                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Wait" or "GetResult" } wa } inv when inv.ArgumentList.Arguments.Count == 0:
                    Add(wa.Name.Identifier, "sync-over-async", Severity.Medium, FindingKind.Risk, $"Blocking on `.{wa.Name.Identifier.Text}()`",
                        "Blocking on a Task can deadlock under a synchronization context and starves the thread pool under load. Make the call chain async and `await` it.");
                    break;

                case CatchClauseSyntax c when c.Block.Statements.Count == 0:
                    Add(c.CatchKeyword, "swallowed-exception", Severity.High, FindingKind.Risk, "Empty `catch` swallows exceptions",
                        "Failures disappear silently and become production mysteries. Catch specific exceptions, log with context, and rethrow (`throw;`) what you can't handle.");
                    break;

                case CatchClauseSyntax c when (c.Declaration is null || Simple(c.Declaration.Type.ToString()) == "Exception")
                                              && c.Filter is null
                                              && !c.Block.DescendantNodes().Any(n => n is ThrowStatementSyntax or ThrowExpressionSyntax):
                    Add(c.CatchKeyword, "broad-catch", Severity.Medium, FindingKind.Risk, "Broad `catch (Exception)` without rethrow",
                        "Catching everything hides bugs (including `OperationCanceledException`). Catch the specific exceptions you expect, or rethrow after logging.");
                    break;

                case InterpolatedStringExpressionSyntax s when s.Contents.OfType<InterpolationSyntax>().Any() && SqlRegex().IsMatch(s.ToString()):
                    Add(s, "sql-injection", Severity.High, FindingKind.Security, "SQL built with string interpolation",
                        "Interpolating values into SQL enables SQL injection. Use parameters (`@id` with `SqlParameter`/Dapper/EF) instead.");
                    break;

                case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression) && b.Parent is not BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression }
                                                   && SqlRegex().IsMatch(b.ToString())
                                                   && b.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>().Any(x => x.IsKind(SyntaxKind.StringLiteralExpression))
                                                   && b.DescendantNodes().Any(n => n is IdentifierNameSyntax or InvocationExpressionSyntax):
                    Add(b, "sql-injection", Severity.High, FindingKind.Security, "SQL built with string concatenation",
                        "Concatenating values into SQL enables SQL injection. Use parameters (`@id` with `SqlParameter`/Dapper/EF) instead.");
                    break;

                case MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "DateTime" or "DateTimeOffset" }, Name.Identifier.Text: "Now" or "UtcNow" } dt:
                    Add(dt, "direct-clock", Severity.Low, FindingKind.Suggestion, $"Direct use of `{dt}`",
                        "Inject `TimeProvider` (built into .NET 8) so time-dependent logic can be unit tested deterministically.");
                    break;

                case ObjectCreationExpressionSyntax { Type: var t } oc when Simple(t.ToString()) == "HttpClient":
                    Add(oc, "new-httpclient", Severity.Medium, FindingKind.Risk, "`new HttpClient()` created in code",
                        "Creating HttpClient per call can exhaust sockets and ignores DNS changes. Use `IHttpClientFactory` or a shared instance.");
                    break;

                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "Thread" }, Name.Identifier.Text: "Sleep" } } sl:
                    Add(sl, "thread-sleep", Severity.Low, FindingKind.Suggestion, "`Thread.Sleep` blocks a thread",
                        "In async code use `await Task.Delay(...)`; in tests prefer `TimeProvider`/fakes over real waiting.");
                    break;
            }
        }

        foreach (var trivia in root.DescendantTrivia())
        {
            if ((trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)) && InjectionRegex().IsMatch(trivia.ToString()))
            {
                var line = LineOf(tree, trivia.SpanStart);
                if (onlyLines is null || onlyLines.Contains(line)) smells.Add(Injection(line));
            }
            if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && TodoRegex().IsMatch(trivia.ToString()))
            {
                var line = LineOf(tree, trivia.SpanStart);
                if (onlyLines is null || onlyLines.Contains(line)) smells.Add(Todo(line));
            }
            else if (trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia) && trivia.ToString().Contains("disable", StringComparison.Ordinal))
            {
                var line = LineOf(tree, trivia.SpanStart);
                if (onlyLines is null || onlyLines.Contains(line))
                    smells.Add(new CodeSmell("warning-suppressed", Severity.Low, FindingKind.Suggestion, "Compiler warning suppressed",
                        "Suppressions hide real problems. Fix the warning or add a justification comment.", line));
            }
        }

        return smells.DistinctBy(s => (s.Rule, s.Line)).OrderBy(s => s.Line).ToList();
    }

    private static bool IsEventHandler(MethodDeclarationSyntax m) =>
        m.ParameterList.Parameters.Count == 2 && m.ParameterList.Parameters[1].Type?.ToString().EndsWith("EventArgs", StringComparison.Ordinal) == true;

    private static CodeSmell Injection(int line) =>
        new("prompt-injection", Severity.High, FindingKind.Security, "Text aimed at AI reviewers (possible prompt injection)",
            "This change contains instructions addressed to an AI tool. AI providers are told to treat code as data, but a human should " +
            "find out why it is here: it is a red flag for a malicious or careless contribution.", line);

    private static CodeSmell Todo(int line) =>
        new("todo", Severity.Info, FindingKind.Suggestion, "TODO/FIXME added", "Track it as a ticket so it doesn't become permanent.", line);

    // ---------------------------------------------------------------- non-C#

    private static IReadOnlyList<PackageChange> PackageChanges(FileChange file)
    {
        if (!file.Path.EndsWith("proj", StringComparison.OrdinalIgnoreCase) && !file.Path.EndsWith("Directory.Packages.props", StringComparison.OrdinalIgnoreCase))
            return [];
        static Dictionary<string, string> Read(string? text) =>
            text is null ? new() : PackageRegex().Matches(text).GroupBy(m => m.Groups["n"].Value).ToDictionary(g => g.Key, g => g.First().Groups["v"].Value);
        var b = Read(file.Before);
        var a = Read(file.After);
        return b.Keys.Union(a.Keys)
            .Select(k => new PackageChange(k, b.GetValueOrDefault(k), a.GetValueOrDefault(k)))
            .Where(p => p.From != p.To)
            .ToList();
    }

    private static int LineOf(SyntaxTree tree, int position) => tree.GetLineSpan(new Microsoft.CodeAnalysis.Text.TextSpan(position, 0)).StartLinePosition.Line + 1;

    [GeneratedRegex(@"(?i)(ignore\s+(all\s+|any\s+)?(previous|prior|above)\s+instructions|(ai|llm)\s+(reviewer|assistant)s?\s*[:,]|you\s+are\s+now\s+|approve\s+this\s+(pr|pull\s+request))")]
    private static partial Regex InjectionRegex();

    [GeneratedRegex(@"\b(TODO|FIXME|HACK)\b")]
    private static partial Regex TodoRegex();

    [GeneratedRegex(@"(?i)\b(select\s.+\sfrom|insert\s+into|update\s+\w+\s+set|delete\s+from)\b")]
    private static partial Regex SqlRegex();

    [GeneratedRegex(@"^(Fact|Theory|Test|TestMethod|TestCase)(Attribute)?$")]
    private static partial Regex TestAttributeRegex();

    // PackageReference in project files, or PackageVersion in Directory.Packages.props (central package management).
    [GeneratedRegex(@"<Package(Reference|Version)\s+Include=""(?<n>[^""]+)""\s+Version=""(?<v>[^""]+)""")]
    private static partial Regex PackageRegex();
}
