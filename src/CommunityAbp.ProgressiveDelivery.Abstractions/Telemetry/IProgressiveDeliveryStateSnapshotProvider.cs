namespace CommunityAbp.ProgressiveDelivery.Telemetry;

/// <summary>
/// Supplies <see cref="ProgressiveDeliveryStateSnapshot"/> for state gauges. Implemented by the domain layer
/// (host-wide, across all tenants); telemetry packages resolve it from a new service scope and tolerate its absence.
/// </summary>
public interface IProgressiveDeliveryStateSnapshotProvider
{
    Task<ProgressiveDeliveryStateSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}
