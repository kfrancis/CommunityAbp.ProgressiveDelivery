namespace CommunityAbp.ProgressiveDelivery.Telemetry;

/// <summary>Point-in-time state of every track: levels, rollouts and how many subjects sit on each level.</summary>
public sealed record ProgressiveDeliveryStateSnapshot(DateTimeOffset TakenAt, IReadOnlyList<TrackStateSnapshot> Tracks)
{
    public static readonly ProgressiveDeliveryStateSnapshot Empty = new(DateTimeOffset.MinValue, []);
}

public sealed record TrackStateSnapshot(
    string Name,
    int OfficialLevel,
    int HighestAvailableLevel,
    bool IsEnabled,
    IReadOnlyList<RolloutStateSnapshot> Rollouts,
    IReadOnlyList<AssignmentCountSnapshot> Assignments);

/// <summary><paramref name="Status"/> is the <c>FeatureRolloutStatus</c> name (Active, Paused, Completed, Suspended).</summary>
public sealed record RolloutStateSnapshot(int TargetLevel, int PercentageBasisPoints, string Status);

public sealed record AssignmentCountSnapshot(int Level, string SubjectType, long Count);
