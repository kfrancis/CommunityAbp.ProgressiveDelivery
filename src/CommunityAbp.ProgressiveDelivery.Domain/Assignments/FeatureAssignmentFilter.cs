namespace CommunityAbp.ProgressiveDelivery.Assignments;

/// <summary>Query filter for assignment listings and counts. All members are optional and combine with AND.</summary>
public sealed record FeatureAssignmentFilter
{
    public Guid? FeatureTrackId { get; init; }

    public string? SubjectType { get; init; }

    public string? SubjectId { get; init; }

    /// <summary>Exact assigned level.</summary>
    public int? AssignedLevel { get; init; }

    /// <summary>Inclusive lower bound on the assigned level (e.g. <c>OfficialLevel + 1</c> for "experimental only").</summary>
    public int? MinAssignedLevel { get; init; }

    /// <summary>Only assignments whose <c>LastSeenAt</c> is at or after this instant.</summary>
    public DateTime? SeenSince { get; init; }

    /// <summary>
    /// Disable the multi-tenant data filter for this query. Callers must only set this for host callers;
    /// the repository does not check.
    /// </summary>
    public bool IncludeAllTenants { get; init; }
}

/// <summary>One group of the level-count query.</summary>
public sealed record FeatureAssignmentLevelCount(Guid FeatureTrackId, string SubjectType, int AssignedLevel, long Count);
