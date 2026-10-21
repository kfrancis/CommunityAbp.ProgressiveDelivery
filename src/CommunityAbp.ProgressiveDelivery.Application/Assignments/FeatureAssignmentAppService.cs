using CommunityAbp.ProgressiveDelivery.Permissions;
using CommunityAbp.ProgressiveDelivery.Subjects;
using CommunityAbp.ProgressiveDelivery.Tracks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Validation;

namespace CommunityAbp.ProgressiveDelivery.Assignments;

[Authorize(ProgressiveDeliveryPermissions.Assignments.View)]
public class FeatureAssignmentAppService : ProgressiveDeliveryAppServiceBase, IFeatureAssignmentAppService
{
    private readonly IFeatureAssignmentRepository _assignmentRepository;
    private readonly FeatureAssignmentManager _assignmentManager;
    private readonly FeatureTrackManager _trackManager;
    private readonly IFeatureTrackRepository _trackRepository;

    public FeatureAssignmentAppService(
        IFeatureAssignmentRepository assignmentRepository,
        FeatureAssignmentManager assignmentManager,
        FeatureTrackManager trackManager,
        IFeatureTrackRepository trackRepository)
    {
        _assignmentRepository = assignmentRepository;
        _assignmentManager = assignmentManager;
        _trackManager = trackManager;
        _trackRepository = trackRepository;
    }

    public virtual async Task<PagedResultDto<FeatureAssignmentDto>> GetListAsync(GetFeatureAssignmentsInput input)
    {
        var filter = await BuildFilterAsync(input);
        var count = await _assignmentRepository.GetCountAsync(filter);
        var items = await _assignmentRepository.GetListAsync(filter, input.Sorting, input.MaxResultCount, input.SkipCount);

        var dtos = ObjectMapper.Map<List<FeatureAssignment>, List<FeatureAssignmentDto>>(items);
        await FillSubjectDisplayNamesAsync(dtos, d => new FeatureSubject(d.SubjectType, d.SubjectId, d.TenantId), (d, name) => d.SubjectDisplayName = name);

        return new PagedResultDto<FeatureAssignmentDto>(count, dtos);
    }

    public virtual async Task<List<FeatureTrackAssignmentCountsDto>> GetLevelCountsAsync(GetFeatureAssignmentLevelCountsInput input)
    {
        var includeAll = input.IncludeAllTenants && CurrentTenant.Id is null;

        List<FeatureTrack> tracks = input.FeatureTrackId is { } trackId
            ? [await _trackRepository.GetAsync(trackId, includeDetails: true)]
            : await _trackRepository.GetListAsync(sorting: nameof(FeatureTrack.Name), includeDetails: true);

        var counts = await _assignmentRepository.GetLevelCountsAsync(new FeatureAssignmentFilter
        {
            FeatureTrackId = input.FeatureTrackId,
            SubjectType = input.SubjectType,
            SeenSince = input.SeenSince,
            IncludeAllTenants = includeAll
        });

        var result = new List<FeatureTrackAssignmentCountsDto>(tracks.Count);
        foreach (var track in tracks)
        {
            var trackCounts = counts.Where(c => c.FeatureTrackId == track.Id).ToList();
            var dto = new FeatureTrackAssignmentCountsDto
            {
                FeatureTrackId = track.Id,
                TrackName = track.Name,
                TrackDisplayName = track.DisplayName,
                OfficialLevel = track.OfficialLevel,
                HighestAvailableLevel = track.HighestAvailableLevel,
                TotalSubjects = trackCounts.Sum(c => c.Count),
                ExperimentalSubjects = trackCounts.Where(c => c.AssignedLevel > track.OfficialLevel).Sum(c => c.Count)
            };

            for (var level = 0; level <= Math.Max(track.HighestAvailableLevel, track.OfficialLevel); level++)
            {
                dto.Levels.Add(new FeatureAssignmentLevelCountDto
                {
                    Level = level,
                    Description = track.FindLevel(level)?.Description,
                    IsExperimental = level > track.OfficialLevel,
                    SubjectCount = trackCounts.Where(c => c.AssignedLevel == level).Sum(c => c.Count)
                });
            }

            result.Add(dto);
        }

        return result;
    }

    protected virtual async Task<FeatureAssignmentFilter> BuildFilterAsync(GetFeatureAssignmentsInput input)
    {
        int? minLevel = null;
        if (input.ExperimentalOnly)
        {
            if (input.FeatureTrackId is not { } trackId)
            {
                throw new AbpValidationException("FeatureTrackId is required when ExperimentalOnly is set.");
            }

            var track = await _trackRepository.GetAsync(trackId, includeDetails: false);
            minLevel = track.OfficialLevel + 1;
        }

        return new FeatureAssignmentFilter
        {
            FeatureTrackId = input.FeatureTrackId,
            SubjectType = input.SubjectType,
            SubjectId = input.SubjectId,
            AssignedLevel = input.AssignedLevel,
            MinAssignedLevel = minLevel,
            SeenSince = input.SeenSince,
            IncludeAllTenants = input.IncludeAllTenants && CurrentTenant.Id is null
        };
    }

    [Authorize(ProgressiveDeliveryPermissions.Assignments.Override)]
    public virtual async Task<FeatureAssignmentDto> OverrideAsync(OverrideFeatureAssignmentDto input)
    {
        var track = await _trackManager.GetByNameAsync(input.TrackName);
        var subject = ToSubject(input);
        var transitionType = input.IsEmergency ? FeatureTransitionType.EmergencyOverride : FeatureTransitionType.ManualOverride;

        var assignment = await _assignmentManager.AssignAsync(track, subject, input.Level, transitionType, input.Reason);
        return ObjectMapper.Map<FeatureAssignment, FeatureAssignmentDto>(assignment);
    }

    [Authorize(ProgressiveDeliveryPermissions.Assignments.Override)]
    public virtual async Task ResetAsync(ResetFeatureAssignmentDto input)
    {
        var track = await _trackManager.GetByNameAsync(input.TrackName);
        await _assignmentManager.ResetAsync(track, ToSubject(input), input.Reason);
    }
}
