using CommunityAbp.ProgressiveDelivery.Assignments;
using CommunityAbp.ProgressiveDelivery.Subjects;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using Volo.Abp.Caching;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace CommunityAbp.ProgressiveDelivery.Caching;

/// <summary>
/// Cached sticky assignment for one subject on one track. Negative lookups are cached too
/// (<see cref="Level"/> is <c>null</c>). Keys are tenant-prefixed automatically by ABP, and every
/// read/write is performed inside <c>CurrentTenant.Change(subject.TenantId)</c>, so tenants never share entries.
/// </summary>
[CacheName("PdAssignment")]
public class FeatureAssignmentCacheItem
{
    public int? Level { get; set; }

    public string? Reason { get; set; }

    public DateTime? LastSeenAt { get; set; }

    public static readonly FeatureAssignmentCacheItem None = new();
}

public interface IFeatureAssignmentCache
{
    Task<FeatureAssignmentCacheItem> GetAsync(Guid featureTrackId, FeatureSubject subject, CancellationToken cancellationToken = default);

    Task InvalidateAsync(Guid featureTrackId, FeatureSubject subject, CancellationToken cancellationToken = default);

    /// <summary>Records that the subject was just seen, in the cache only (the database write is scheduled separately).</summary>
    Task MarkSeenAsync(Guid featureTrackId, FeatureSubject subject, DateTime seenAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Keys compare type and id ordinally, exactly like the repository lookup behind them. Upper-casing only the
    /// key would let two subjects the database keeps apart (custom types differing in case) share one entry.
    /// </summary>
    static string BuildKey(Guid featureTrackId, string subjectType, string subjectId)
        => $"{featureTrackId:N}:{FeatureSubject.NormalizeType(subjectType)}:{FeatureSubject.NormalizeId(subjectId)}";
}

public class FeatureAssignmentCache : IFeatureAssignmentCache, ITransientDependency
{
    private readonly IDistributedCache<FeatureAssignmentCacheItem, string> _cache;
    private readonly IFeatureAssignmentRepository _assignmentRepository;
    private readonly ICurrentTenant _currentTenant;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly ProgressiveDeliveryOptions _options;

    public FeatureAssignmentCache(
        IDistributedCache<FeatureAssignmentCacheItem, string> cache,
        IFeatureAssignmentRepository assignmentRepository,
        ICurrentTenant currentTenant,
        IUnitOfWorkManager unitOfWorkManager,
        IOptions<ProgressiveDeliveryOptions> options)
    {
        _cache = cache;
        _assignmentRepository = assignmentRepository;
        _currentTenant = currentTenant;
        _unitOfWorkManager = unitOfWorkManager;
        _options = options.Value;
    }

    public virtual async Task<FeatureAssignmentCacheItem> GetAsync(Guid featureTrackId, FeatureSubject subject, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);

        using (_currentTenant.Change(subject.TenantId))
        {
            var key = IFeatureAssignmentCache.BuildKey(featureTrackId, subject.Type, subject.Id);

            return await _cache.GetOrAddAsync(
                key,
                async () =>
                {
                    var assignment = await _assignmentRepository.FindAsync(featureTrackId, subject.Type, subject.Id, cancellationToken);
                    return assignment is null
                        ? new FeatureAssignmentCacheItem()
                        : new FeatureAssignmentCacheItem { Level = assignment.AssignedLevel, Reason = assignment.AssignmentReason, LastSeenAt = assignment.LastSeenAt };
                },
                () => new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = _options.AssignmentCacheDuration
                },
                token: cancellationToken) ?? FeatureAssignmentCacheItem.None;
        }
    }

    public virtual async Task MarkSeenAsync(Guid featureTrackId, FeatureSubject subject, DateTime seenAt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);

        using (_currentTenant.Change(subject.TenantId))
        {
            var key = IFeatureAssignmentCache.BuildKey(featureTrackId, subject.Type, subject.Id);
            var item = await _cache.GetAsync(key, token: cancellationToken);
            if (item is null || item.Level is null)
            {
                return;
            }

            item.LastSeenAt = seenAt;
            await _cache.SetAsync(
                key,
                item,
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = _options.AssignmentCacheDuration },
                token: cancellationToken);
        }
    }

    /// <summary>
    /// Removes the entry now and again after the ambient unit of work commits, so a concurrent reader cannot
    /// re-populate the cache with pre-commit data. The tenant scope is re-established for the deferred removal
    /// because ABP normalises cache keys (tenant prefix) at removal time, not at scheduling time.
    /// </summary>
    public virtual async Task InvalidateAsync(Guid featureTrackId, FeatureSubject subject, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);

        var key = IFeatureAssignmentCache.BuildKey(featureTrackId, subject.Type, subject.Id);
        var tenantId = subject.TenantId;

        using (_currentTenant.Change(tenantId))
        {
            await _cache.RemoveAsync(key, token: cancellationToken);
        }

        _unitOfWorkManager.Current?.OnCompleted(async () =>
        {
            using (_currentTenant.Change(tenantId))
            {
                await _cache.RemoveAsync(key);
            }
        });
    }
}
