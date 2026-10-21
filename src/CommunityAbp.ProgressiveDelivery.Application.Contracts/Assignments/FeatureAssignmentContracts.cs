using System.ComponentModel.DataAnnotations;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace CommunityAbp.ProgressiveDelivery.Assignments;

public class FeatureAssignmentDto : AuditedEntityDto<Guid>
{
    public Guid? TenantId { get; set; }

    public Guid FeatureTrackId { get; set; }

    public string SubjectType { get; set; } = default!;

    public string SubjectId { get; set; } = default!;

    /// <summary>Human-readable subject name (user name, tenant name, ...) when a lookup provider knows the subject.</summary>
    public string? SubjectDisplayName { get; set; }

    public int AssignedLevel { get; set; }

    public string? AssignmentReason { get; set; }

    /// <summary>Last time the runtime resolved this assignment (throttled); null if never.</summary>
    public DateTime? LastSeenAt { get; set; }
}

public class GetFeatureAssignmentsInput : PagedAndSortedResultRequestDto
{
    public Guid? FeatureTrackId { get; set; }

    [StringLength(ProgressiveDeliveryConsts.MaxSubjectTypeLength)]
    public string? SubjectType { get; set; }

    [StringLength(ProgressiveDeliveryConsts.MaxSubjectIdLength)]
    public string? SubjectId { get; set; }

    /// <summary>Exact assigned level.</summary>
    [Range(0, int.MaxValue)]
    public int? AssignedLevel { get; set; }

    /// <summary>Only assignments above the track's official level. Requires <see cref="FeatureTrackId"/>.</summary>
    public bool ExperimentalOnly { get; set; }

    /// <summary>Only assignments seen at or after this instant.</summary>
    public DateTime? SeenSince { get; set; }

    /// <summary>Host callers only: include every tenant's assignments. Ignored for tenant callers.</summary>
    public bool IncludeAllTenants { get; set; }
}

public class GetFeatureAssignmentLevelCountsInput
{
    /// <summary>Limit to one track; omit for every track.</summary>
    public Guid? FeatureTrackId { get; set; }

    [StringLength(ProgressiveDeliveryConsts.MaxSubjectTypeLength)]
    public string? SubjectType { get; set; }

    public DateTime? SeenSince { get; set; }

    public bool IncludeAllTenants { get; set; }
}

public class FeatureTrackAssignmentCountsDto
{
    public Guid FeatureTrackId { get; set; }

    public string TrackName { get; set; } = default!;

    public string? TrackDisplayName { get; set; }

    public int OfficialLevel { get; set; }

    public int HighestAvailableLevel { get; set; }

    /// <summary>Subjects with any assignment on this track (after filters).</summary>
    public long TotalSubjects { get; set; }

    /// <summary>Subjects assigned above the official level (after filters).</summary>
    public long ExperimentalSubjects { get; set; }

    /// <summary>One entry per level 0..HighestAvailableLevel, zero counts included.</summary>
    public List<FeatureAssignmentLevelCountDto> Levels { get; set; } = [];
}

public class FeatureAssignmentLevelCountDto
{
    public int Level { get; set; }

    public string? Description { get; set; }

    public bool IsExperimental { get; set; }

    public long SubjectCount { get; set; }
}

public class SubjectRefDto
{
    [Required]
    [StringLength(ProgressiveDeliveryConsts.MaxSubjectTypeLength)]
    public string SubjectType { get; set; } = default!;

    [Required]
    [StringLength(ProgressiveDeliveryConsts.MaxSubjectIdLength)]
    public string SubjectId { get; set; } = default!;

    /// <summary>Tenant of the subject. Defaults to the current tenant when omitted.</summary>
    public Guid? TenantId { get; set; }

    public bool UseCurrentTenant { get; set; } = true;
}

public class OverrideFeatureAssignmentDto : SubjectRefDto
{
    [Required]
    [StringLength(ProgressiveDeliveryConsts.MaxTrackNameLength)]
    public string TrackName { get; set; } = default!;

    [Range(0, int.MaxValue)]
    public int Level { get; set; }

    [StringLength(ProgressiveDeliveryConsts.MaxReasonLength)]
    public string? Reason { get; set; }

    /// <summary>Records the transition as <see cref="FeatureTransitionType.EmergencyOverride"/> instead of <see cref="FeatureTransitionType.ManualOverride"/>.</summary>
    public bool IsEmergency { get; set; }
}

public class ResetFeatureAssignmentDto : SubjectRefDto
{
    [Required]
    [StringLength(ProgressiveDeliveryConsts.MaxTrackNameLength)]
    public string TrackName { get; set; } = default!;

    [StringLength(ProgressiveDeliveryConsts.MaxReasonLength)]
    public string? Reason { get; set; }
}

/// <summary>
/// Sticky assignment listing and overrides. Listing requires <c>ProgressiveDelivery.Assignments.View</c>;
/// override/reset require <c>ProgressiveDelivery.Assignments.Override</c>; level counts require <c>Assignments.View</c>.
/// </summary>
public interface IFeatureAssignmentAppService : IApplicationService
{
    Task<PagedResultDto<FeatureAssignmentDto>> GetListAsync(GetFeatureAssignmentsInput input);

    Task<List<FeatureTrackAssignmentCountsDto>> GetLevelCountsAsync(GetFeatureAssignmentLevelCountsInput input);

    Task<FeatureAssignmentDto> OverrideAsync(OverrideFeatureAssignmentDto input);

    Task ResetAsync(ResetFeatureAssignmentDto input);
}
