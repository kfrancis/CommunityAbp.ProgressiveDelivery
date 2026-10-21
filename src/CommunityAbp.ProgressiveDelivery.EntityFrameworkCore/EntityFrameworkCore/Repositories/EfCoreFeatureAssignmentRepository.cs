using System.Linq.Dynamic.Core;
using CommunityAbp.ProgressiveDelivery.Assignments;
using CommunityAbp.ProgressiveDelivery.Subjects;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.Repositories;

public class EfCoreFeatureAssignmentRepository : EfCoreRepository<IProgressiveDeliveryDbContext, FeatureAssignment, Guid>, IFeatureAssignmentRepository
{
    public EfCoreFeatureAssignmentRepository(IDbContextProvider<IProgressiveDeliveryDbContext> dbContextProvider)
        : base(dbContextProvider)
    {
    }

    public virtual async Task<FeatureAssignment?> FindAsync(Guid featureTrackId, string subjectType, string subjectId, CancellationToken cancellationToken = default)
    {
        subjectType = FeatureSubject.NormalizeType(subjectType);
        subjectId = FeatureSubject.NormalizeId(subjectId);

        return await (await GetQueryableAsync())
            .FirstOrDefaultAsync(
                a => a.FeatureTrackId == featureTrackId && a.SubjectType == subjectType && a.SubjectId == subjectId,
                GetCancellationToken(cancellationToken));
    }

    public virtual Task<List<FeatureAssignment>> GetListAsync(
        Guid? featureTrackId = null,
        string? subjectType = null,
        string? subjectId = null,
        string? sorting = null,
        int maxResultCount = int.MaxValue,
        int skipCount = 0,
        CancellationToken cancellationToken = default)
    {
        return GetListAsync(
            new FeatureAssignmentFilter { FeatureTrackId = featureTrackId, SubjectType = subjectType, SubjectId = subjectId },
            sorting,
            maxResultCount,
            skipCount,
            cancellationToken);
    }

    public virtual async Task<List<FeatureAssignment>> GetListAsync(
        FeatureAssignmentFilter filter,
        string? sorting = null,
        int maxResultCount = int.MaxValue,
        int skipCount = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        using (filter.IncludeAllTenants ? DataFilter.Disable<IMultiTenant>() : null)
        {
            return await ApplyFilter(await GetQueryableAsync(), filter)
                .OrderBy(string.IsNullOrWhiteSpace(sorting) ? $"{nameof(FeatureAssignment.LastModificationTime)} desc, {nameof(FeatureAssignment.CreationTime)} desc" : sorting)
                .Skip(skipCount)
                .Take(maxResultCount)
                .ToListAsync(GetCancellationToken(cancellationToken));
        }
    }

    public virtual Task<long> GetCountAsync(
        Guid? featureTrackId = null,
        string? subjectType = null,
        string? subjectId = null,
        CancellationToken cancellationToken = default)
    {
        return GetCountAsync(
            new FeatureAssignmentFilter { FeatureTrackId = featureTrackId, SubjectType = subjectType, SubjectId = subjectId },
            cancellationToken);
    }

    public virtual async Task<long> GetCountAsync(FeatureAssignmentFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        using (filter.IncludeAllTenants ? DataFilter.Disable<IMultiTenant>() : null)
        {
            return await ApplyFilter(await GetQueryableAsync(), filter)
                .LongCountAsync(GetCancellationToken(cancellationToken));
        }
    }

    public virtual async Task<List<FeatureAssignmentLevelCount>> GetLevelCountsAsync(FeatureAssignmentFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        using (filter.IncludeAllTenants ? DataFilter.Disable<IMultiTenant>() : null)
        {
            var groups = await ApplyFilter(await GetQueryableAsync(), filter)
                .GroupBy(a => new { a.FeatureTrackId, a.SubjectType, a.AssignedLevel })
                .Select(g => new { g.Key.FeatureTrackId, g.Key.SubjectType, g.Key.AssignedLevel, Count = g.LongCount() })
                .OrderBy(g => g.FeatureTrackId).ThenBy(g => g.SubjectType).ThenBy(g => g.AssignedLevel)
                .ToListAsync(GetCancellationToken(cancellationToken));

            return groups.Select(g => new FeatureAssignmentLevelCount(g.FeatureTrackId, g.SubjectType, g.AssignedLevel, g.Count)).ToList();
        }
    }

    public virtual async Task<bool> TouchAsync(Guid featureTrackId, string subjectType, string subjectId, DateTime seenAt, CancellationToken cancellationToken = default)
    {
        subjectType = FeatureSubject.NormalizeType(subjectType);
        subjectId = FeatureSubject.NormalizeId(subjectId);

        var affected = await (await GetQueryableAsync())
            .Where(a => a.FeatureTrackId == featureTrackId && a.SubjectType == subjectType && a.SubjectId == subjectId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastSeenAt, seenAt), GetCancellationToken(cancellationToken));

        return affected > 0;
    }

    public virtual async Task<List<string>> GetSubjectIdsAsync(
        string subjectType,
        string? filter = null,
        int maxResultCount = int.MaxValue,
        CancellationToken cancellationToken = default)
    {
        subjectType = FeatureSubject.NormalizeType(subjectType);
        var query = (await GetQueryableAsync()).Where(a => a.SubjectType == subjectType);

        if (!string.IsNullOrWhiteSpace(filter))
        {
            filter = filter.Trim();
            query = query.Where(a => a.SubjectId.Contains(filter));
        }

        return await query
            .Select(a => a.SubjectId)
            .Distinct()
            .OrderBy(id => id)
            .Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    private static IQueryable<FeatureAssignment> ApplyFilter(IQueryable<FeatureAssignment> query, FeatureAssignmentFilter filter)
    {
        if (filter.FeatureTrackId is { } trackId)
        {
            query = query.Where(a => a.FeatureTrackId == trackId);
        }

        if (!string.IsNullOrWhiteSpace(filter.SubjectType))
        {
            var subjectType = FeatureSubject.NormalizeType(filter.SubjectType);
            query = query.Where(a => a.SubjectType == subjectType);
        }

        if (!string.IsNullOrWhiteSpace(filter.SubjectId))
        {
            var subjectId = FeatureSubject.NormalizeId(filter.SubjectId);
            query = query.Where(a => a.SubjectId == subjectId);
        }

        if (filter.AssignedLevel is { } level)
        {
            query = query.Where(a => a.AssignedLevel == level);
        }

        if (filter.MinAssignedLevel is { } minLevel)
        {
            query = query.Where(a => a.AssignedLevel >= minLevel);
        }

        if (filter.SeenSince is { } seenSince)
        {
            query = query.Where(a => a.LastSeenAt != null && a.LastSeenAt >= seenSince);
        }

        return query;
    }
}
