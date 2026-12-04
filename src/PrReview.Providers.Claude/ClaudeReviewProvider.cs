using Anthropic;
using Anthropic.Models.Messages;
using PrReview.Core.Model;
using PrReview.Core.Providers;

namespace PrReview.Providers.Claude;

/// <summary>
/// Claude adapter (Messages API via the official Anthropic .NET SDK). Shipped DISABLED: the policy file
/// keeps it off until security approves, and the egress guard refuses to call it while
/// <c>allowRemoteProviders</c> is false. When enabled it only ever receives guarded, redacted content.
/// </summary>
public sealed class ClaudeReviewProvider : IReviewProvider
{
    public const string ProviderName = "claude";
    public const string DefaultModel = "claude-opus-5-5";

    public string Name => ProviderName;
    public string Description => "Claude via the Anthropic Messages API (or a company gateway). Remote: needs approval.";
    public ProviderLocality Locality => ProviderLocality.Remote;

    public async Task<ProviderReview> ReviewAsync(ReviewRequest request, CancellationToken cancellationToken = default)
    {
        var settings = request.Settings;
        var keyVar = settings.ApiKeyEnvVar ?? "ANTHROPIC_API_KEY";
        var apiKey = Environment.GetEnvironmentVariable(keyVar);
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ProviderUnavailableException($"Claude provider needs a credential in the {keyVar} environment variable (inject it from the vault; never put it in the policy file).");

        // BaseUrl lets security route all traffic through a company gateway (logging, DLP, rate limits).
        AnthropicClient client = string.IsNullOrWhiteSpace(settings.BaseUrl)
            ? new() { ApiKey = apiKey }
            : new() { ApiKey = apiKey, BaseUrl = settings.BaseUrl };

        var model = settings.Model ?? DefaultModel;
        var response = await client.Messages.Create(new MessageCreateParams
        {
            Model = model,
            MaxTokens = 16000,
            System = ClaudePrompt.System,
            OutputConfig = new OutputConfig
            {
                Effort = ParseEffort(settings.Effort),
                Format = new JsonOutputFormat { Schema = ClaudePrompt.Schema() },
            },
            Messages = [new UserMessageParam { Content = ClaudePrompt.BuildUserContent(request) }],
        }, cancellationToken);

        if (response.StopReason == "refusal")
            throw new ProviderUnavailableException("Claude declined to review this change set. Fall back to the simulated provider and review manually.");
        if (response.StopReason == "max_tokens")
            throw new ProviderUnavailableException("Claude's review was cut off (max_tokens). Split the change set into smaller PRs.");

        var json = string.Concat(response.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text));
        var knownFiles = request.ChangeSet.Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        return ClaudeResponseParser.Parse(json, model, knownFiles);
    }

    private static Effort ParseEffort(string? effort) => effort?.ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "max" => Effort.Max,
        _ => Effort.High,
    };
}
