using CommunityAbp.ProgressiveDelivery.Assignments;
using CommunityAbp.ProgressiveDelivery.Tracks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace CommunityAbp.ProgressiveDelivery.Telemetry;

/// <summary>Host-wide (all tenants) state snapshot for the state gauges. Read-only, non-transactional.</summary>
public class ProgressiveDeliveryStateSnapshotProvider : IProgressiveDeliveryStateSnapshotProvider, ITransientDependency
{
    private readonly IFeatureTrackRepository _trackRepository;
    private readonly IFeatureAssignmentRepository _assignmentRepository;
    private readonly ICurrentTenant _currentTenant;
    private readonly IUnitOfWorkManager _unitOfWorkManager;

    public ProgressiveDeliveryStateSnapshotProvider(
        IFeatureTrackRepository trackRepository,
        IFeatureAssignmentRepository assignmentRepository,
        ICurrentTenant currentTenant,
        IUnitOfWorkManager unitOfWorkManager)
    {
        _trackRepository = trackRepository;
        _assignmentRepository = assignmentRepository;
        _currentTenant = currentTenant;
        _unitOfWorkManager = unitOfWorkManager;
    }

    public virtual async Task<ProgressiveDeliveryStateSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        using (_currentTenant.Change(null))
        {
            using var uow = _unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = false }, requiresNew: true);

            var tracks = await _trackRepository.GetListAsync(includeDetails: true, cancellationToken: cancellationToken);
            var counts = await _assignmentRepository.GetLevelCountsAsync(new FeatureAssignmentFilter { IncludeAllTenants = true }, cancellationToken);
            var countsByTrack = counts.GroupBy(c => c.FeatureTrackId).ToDictionary(g => g.Key, g => g.ToList());

            var list = new List<TrackStateSnapshot>(tracks.Count);
            foreach (var track in tracks)
            {
                var assignments = countsByTrack.TryGetValue(track.Id, out var trackCounts)
                    ? trackCounts
                        .OrderBy(c => c.AssignedLevel).ThenBy(c => c.SubjectType, StringComparer.Ordinal)
                        .Select(c => new AssignmentCountSnapshot(c.AssignedLevel, c.SubjectType, c.Count))
                        .ToList()
                    : [];

                list.Add(new TrackStateSnapshot(
                        track.Name,
                        track.OfficialLevel,
                        track.HighestAvailableLevel,
                        track.IsEnabled,
                        track.Rollouts.Select(r => new RolloutStateSnapshot(r.TargetLevel, r.PercentageBasisPoints, r.Status.ToString())).ToList(),
                        assignments));
            }

            await uow.CompleteAsync(cancellationToken);

            return new ProgressiveDeliveryStateSnapshot(DateTimeOffset.UtcNow, list);
        }
    }
}
