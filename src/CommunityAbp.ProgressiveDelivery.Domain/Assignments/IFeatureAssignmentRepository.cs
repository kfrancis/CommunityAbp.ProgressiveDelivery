using Volo.Abp.Domain.Repositories;

namespace CommunityAbp.ProgressiveDelivery.Assignments;

public interface IFeatureAssignmentRepository : IRepository<FeatureAssignment, Guid>
{
    /// <summary>Tenant scope comes from the ambient <c>ICurrentTenant</c> (data filter).</summary>
    Task<FeatureAssignment?> FindAsync(Guid featureTrackId, string subjectType, string subjectId, CancellationToken cancellationToken = default);

    Task<List<FeatureAssignment>> GetListAsync(
        Guid? featureTrackId = null,
        string? subjectType = null,
        string? subjectId = null,
        string? sorting = null,
        int maxResultCount = int.MaxValue,
        int skipCount = 0,
        CancellationToken cancellationToken = default);

    Task<long> GetCountAsync(
        Guid? featureTrackId = null,
        string? subjectType = null,
        string? subjectId = null,
        CancellationToken cancellationToken = default);

    Task<List<FeatureAssignment>> GetListAsync(
        FeatureAssignmentFilter filter,
        string? sorting = null,
        int maxResultCount = int.MaxValue,
        int skipCount = 0,
        CancellationToken cancellationToken = default);

    Task<long> GetCountAsync(FeatureAssignmentFilter filter, CancellationToken cancellationToken = default);

    /// <summary>Subject counts grouped by track, subject type and assigned level.</summary>
    Task<List<FeatureAssignmentLevelCount>> GetLevelCountsAsync(FeatureAssignmentFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets <see cref="FeatureAssignment.LastSeenAt"/> with a set-based update (no change tracking, no audit, no
    /// concurrency stamp, no entity-changed events). Runs under the ambient tenant filter: callers establish
    /// <c>CurrentTenant.Change(subject.TenantId)</c> first. Returns <c>false</c> when no row matched.
    /// </summary>
    Task<bool> TouchAsync(Guid featureTrackId, string subjectType, string subjectId, DateTime seenAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Distinct subject ids of <paramref name="subjectType"/> that have at least one assignment, optionally
    /// containing <paramref name="filter"/>. Feeds subject pickers for types without a lookup provider.
    /// </summary>
    Task<List<string>> GetSubjectIdsAsync(
        string subjectType,
        string? filter = null,
        int maxResultCount = int.MaxValue,
        CancellationToken cancellationToken = default);
}
