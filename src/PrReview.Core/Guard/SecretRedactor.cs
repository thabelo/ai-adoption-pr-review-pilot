using System.Text.RegularExpressions;

namespace PrReview.Core.Guard;

public sealed record Redaction(string File, int Line, string Kind);

/// <summary>
/// Replaces likely secrets with <c>[REDACTED:kind]</c> while preserving line numbers, so that
/// everything downstream (analysis, providers, reports) works on safe content.
/// Deliberately conservative: a false positive costs a word in a review; a false negative leaks a credential.
/// </summary>
public static partial class SecretRedactor
{
    private sealed record Rule(string Kind, Regex Pattern, string? Group);

    private static readonly Rule[] Rules =
    [
        new("private-key", PrivateKey(), null),
        new("aws-access-key", AwsKey(), null),
        new("github-token", GitHubToken(), null),
        new("anthropic-key", AnthropicKey(), null),
        new("jwt", Jwt(), null),
        new("connection-string-password", ConnectionPassword(), "value"),
        new("credential-assignment", CredentialAssignment(), "value"),
    ];

    public static (string Text, IReadOnlyList<Redaction> Redactions) Redact(string file, string? text)
    {
        if (string.IsNullOrEmpty(text)) return (text ?? "", []);
        var found = new List<Redaction>();
        foreach (var rule in Rules)
        {
            text = rule.Pattern.Replace(text, m =>
            {
                var target = rule.Group is null ? m.Groups[0] : m.Groups[rule.Group];
                if (!target.Success || target.Value.StartsWith("[REDACTED", StringComparison.Ordinal)) return m.Value;
                found.Add(new Redaction(file, LineOf(text!, m.Index), rule.Kind));
                // Keep newlines so line numbers stay stable for analysis and reporting.
                var replacement = $"[REDACTED:{rule.Kind}]" + new string('\n', target.Value.Count(c => c == '\n'));
                return m.Value[..(target.Index - m.Index)] + replacement + m.Value[(target.Index - m.Index + target.Length)..];
            });
        }
        return (text, found.OrderBy(r => r.Line).ToList());
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----")]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"\b(AKIA|ASIA)[0-9A-Z]{16}\b")]
    private static partial Regex AwsKey();

    [GeneratedRegex(@"\bgh[pousr]_[A-Za-z0-9]{36,}\b")]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\bsk-ant-[A-Za-z0-9_\-]{20,}")]
    private static partial Regex AnthropicKey();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?i)\b(password|pwd)\s*=(?![=>])\s*(?<value>[^;""'\s]+)")]
    private static partial Regex ConnectionPassword();

    [GeneratedRegex(@"(?i)[""']?\b(api[_-]?key|secret|client[_-]?secret|access[_-]?token|auth[_-]?token)[""']?\s*[:=]\s*[""'](?<value>[^""']{8,})[""']")]
    private static partial Regex CredentialAssignment();
}
