using PrReview.Core.Analysis;
using PrReview.Core.Model;
using PrReview.Core.Policy;

namespace PrReview.Core.Providers;

/// <summary>Local = content never leaves the machine. Remote = content is sent to a service and needs approval.</summary>
public enum ProviderLocality { Local, Remote }

/// <summary>
/// Everything a provider gets. <see cref="ChangeSet"/> has already been through the egress guard;
/// <see cref="Facts"/> are deterministic, locally computed facts the provider should ground its review in.
/// </summary>
public sealed record ReviewRequest(ChangeSet ChangeSet, ChangeFacts Facts, ProviderPolicy Settings);

/// <summary>
/// THE extension point. Implement this to plug in another reviewer (Claude API, Claude Code headless,
/// an internal model, a rules engine). Register it in <see cref="ProviderRegistry"/>; the policy decides whether it may run.
/// </summary>
public interface IReviewProvider
{
    string Name { get; }
    string Description { get; }
    ProviderLocality Locality { get; }
    Task<ProviderReview> ReviewAsync(ReviewRequest request, CancellationToken cancellationToken = default);
}

public sealed class ProviderUnavailableException(string message) : Exception(message);

public sealed class ProviderRegistry
{
    private readonly Dictionary<string, Func<IReviewProvider>> _factories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Description, ProviderLocality Locality)> _info = new(StringComparer.OrdinalIgnoreCase);

    public ProviderRegistry Register(string name, string description, ProviderLocality locality, Func<IReviewProvider> factory)
    {
        _factories[name] = factory;
        _info[name] = (description, locality);
        return this;
    }

    public IReviewProvider Create(string name) =>
        _factories.TryGetValue(name, out var f)
            ? f()
            : throw new ProviderUnavailableException($"Unknown provider '{name}'. Known: {string.Join(", ", _factories.Keys)}");

    public IEnumerable<(string Name, string Description, ProviderLocality Locality)> List() =>
        _info.Select(kv => (kv.Key, kv.Value.Description, kv.Value.Locality));
}
