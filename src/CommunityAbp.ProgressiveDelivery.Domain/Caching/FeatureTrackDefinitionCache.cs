using CommunityAbp.ProgressiveDelivery.Tracks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using Volo.Abp.Caching;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;

namespace CommunityAbp.ProgressiveDelivery.Caching;

/// <summary>
/// Read-through cache for track definitions keyed by normalised track name.
/// </summary>
public interface IFeatureTrackDefinitionCache
{
    /// <summary>Returns the cached definition, or <c>null</c> when the track does not exist.</summary>
    Task<FeatureTrackDefinitionCacheItem?> GetAsync(string trackName, CancellationToken cancellationToken = default);

    Task InvalidateAsync(string trackName, CancellationToken cancellationToken = default);

    static string NormalizeKey(string trackName) => trackName.Trim().ToUpperInvariant();
}

public class FeatureTrackDefinitionCache : IFeatureTrackDefinitionCache, ITransientDependency
{
    /// <summary>Only has to outlive one definition load; expiry during a load merely costs an extra removal.</summary>
    private static readonly TimeSpan StampDuration = TimeSpan.FromMinutes(10);

    private readonly IDistributedCache<FeatureTrackDefinitionCacheItem, string> _cache;
    private readonly IDistributedCache<FeatureTrackDefinitionCacheStamp, string> _stampCache;
    private readonly IFeatureTrackRepository _trackRepository;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly ProgressiveDeliveryOptions _options;

    public FeatureTrackDefinitionCache(
        IDistributedCache<FeatureTrackDefinitionCacheItem, string> cache,
        IDistributedCache<FeatureTrackDefinitionCacheStamp, string> stampCache,
        IFeatureTrackRepository trackRepository,
        IUnitOfWorkManager unitOfWorkManager,
        IOptions<ProgressiveDeliveryOptions> options)
    {
        _cache = cache;
        _stampCache = stampCache;
        _trackRepository = trackRepository;
        _unitOfWorkManager = unitOfWorkManager;
        _options = options.Value;
    }

    public virtual async Task<FeatureTrackDefinitionCacheItem?> GetAsync(string trackName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trackName);

        var key = IFeatureTrackDefinitionCache.NormalizeKey(trackName);
        FeatureTrackDefinitionCacheItem? loaded = null;
        Guid? stampBeforeLoad = null;

        var item = await _cache.GetOrAddAsync(
            key,
            async () =>
            {
                stampBeforeLoad = await GetStampAsync(key, cancellationToken);
                var track = await _trackRepository.FindByNameAsync(trackName, includeDetails: true, cancellationToken);
                loaded = track is null ? FeatureTrackDefinitionCacheItem.Missing(trackName) : FeatureTrackDefinitionCacheItem.FromEntity(track);
                return loaded;
            },
            () =>
                new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = loaded is { Exists: false } ? _options.MissingTrackCacheDuration : _options.TrackDefinitionCacheDuration
                },
            token: cancellationToken);

        // An invalidation that ran between the load and the cache write removed nothing: the entry just written may
        // hold the old row, so drop it. Invalidation stamps before it removes, so one of the two always cleans up.
        if (loaded is not null && await GetStampAsync(key, cancellationToken) != stampBeforeLoad)
        {
            await _cache.RemoveAsync(key, token: cancellationToken);
        }

        return item is { Exists: true } ? item : null;
    }

    /// <summary>Removes the entry now and again after the ambient unit of work commits (see <see cref="FeatureAssignmentCache.InvalidateAsync"/>).</summary>
    public virtual async Task InvalidateAsync(string trackName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trackName);

        var key = IFeatureTrackDefinitionCache.NormalizeKey(trackName);
        await StampAndRemoveAsync(key, cancellationToken);
        _unitOfWorkManager.Current?.OnCompleted(() => StampAndRemoveAsync(key, CancellationToken.None));
    }

    private async Task StampAndRemoveAsync(string key, CancellationToken cancellationToken)
    {
        await _stampCache.SetAsync(
            key,
            new FeatureTrackDefinitionCacheStamp { Value = Guid.NewGuid() },
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = StampDuration },
            token: cancellationToken);
        await _cache.RemoveAsync(key, token: cancellationToken);
    }

    private async Task<Guid?> GetStampAsync(string key, CancellationToken cancellationToken)
        => (await _stampCache.GetAsync(key, token: cancellationToken))?.Value;
}
