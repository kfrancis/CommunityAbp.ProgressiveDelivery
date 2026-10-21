namespace CommunityAbp.ProgressiveDelivery.OpenTelemetry;

public class ProgressiveDeliveryOpenTelemetryOptions
{
    /// <summary>
    /// Emit <c>progressive_delivery.subject_id</c> on activities. Off by default: subject ids are usually user ids.
    /// </summary>
    public bool IncludeSubjectId { get; set; }

    /// <summary>Record the exception on the activity (<c>Activity.AddException</c>) when a route fails. Default <c>true</c>.</summary>
    public bool RecordExceptions { get; set; } = true;

    /// <summary>
    /// How often the state gauges (<c>progressive_delivery.assignment.subjects</c>, <c>progressive_delivery.rollout.percentage</c>,
    /// <c>progressive_delivery.track.official_level</c>) refresh their snapshot from the database. Refresh runs in the
    /// background after a collection finds the snapshot stale; the first collection after startup reports nothing.
    /// <c>null</c> disables the gauges. Default 60 seconds.
    /// </summary>
    public TimeSpan? StateMetricsRefreshInterval { get; set; } = TimeSpan.FromSeconds(60);
}
