using CommunityAbp.ProgressiveDelivery.Seeding;

namespace CommunityAbp.ProgressiveDelivery;

public class ProgressiveDeliveryOptions
{
    /// <summary>
    /// Logical name of this deployable (API, worker, web, mobile backend...). Emitted as
    /// <c>progressive_delivery.application</c>. Defaults to <c>IApplicationInfoAccessor.ApplicationName</c>.
    /// </summary>
    public string? ApplicationName { get; set; }

    public UnknownTrackBehavior UnknownTrackBehavior { get; set; } = UnknownTrackBehavior.UseLevelZero;

    /// <summary>Policy used when a level has no definition (unknown track or undefined level). Default: <see cref="FallbackPolicy.None"/>.</summary>
    public FallbackPolicy DefaultFallbackPolicy { get; set; } = FallbackPolicy.None;

    /// <summary>Persist rollout cohort inclusion as a sticky assignment plus transition. Default <c>true</c>.</summary>
    public bool PersistRolloutAssignments { get; set; } = true;

    /// <summary>Persist automatic demotions as sticky assignments plus transitions. Default <c>true</c>.</summary>
    public bool PersistDemotions { get; set; } = true;

    /// <summary>Absolute cache lifetime for track definitions. Explicit invalidation happens on every change; this is a safety net.</summary>
    public TimeSpan TrackDefinitionCacheDuration { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How long a negative lookup (unknown track) is cached.</summary>
    public TimeSpan MissingTrackCacheDuration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Absolute cache lifetime for subject assignments (including negative lookups).</summary>
    public TimeSpan AssignmentCacheDuration { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Minimum time between two <c>LastSeenAt</c> updates for the same subject and track. The runtime records the
    /// first resolution after this interval elapses (one set-based write per subject per interval, deferred past the
    /// caller's unit of work). <c>null</c> turns last-seen tracking off. Default 15 minutes.
    /// </summary>
    public TimeSpan? AssignmentLastSeenInterval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Emergency caps by track name (case-insensitive). A cap applies to every subject and may go below the
    /// official level. Bind from configuration for a config-driven kill switch.
    /// </summary>
    public Dictionary<string, int> LevelCaps { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Code-first track definitions upserted into the database by <see cref="ProgressiveDeliveryDataSeedContributor"/>
    /// on every seed. The definition (display name, description, level descriptions, support descriptions, fallback
    /// policy, performance flag) follows code and missing higher levels are appended; operational state (official
    /// level, enabled, rollouts, assignments) is never changed after creation. Tracks removed from code are retired
    /// (marked no longer defined in code), never deleted.
    /// </summary>
    public FeatureTrackDefinitionCollection Tracks { get; } = [];
}
