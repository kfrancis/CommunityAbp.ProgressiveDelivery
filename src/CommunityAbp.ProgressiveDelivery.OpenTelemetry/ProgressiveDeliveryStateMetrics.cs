using System.Diagnostics.Metrics;
using CommunityAbp.ProgressiveDelivery.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CommunityAbp.ProgressiveDelivery.OpenTelemetry;

/// <summary>
/// State gauges fed from a periodically refreshed <see cref="ProgressiveDeliveryStateSnapshot"/>:
/// <c>progressive_delivery.assignment.subjects</c>, <c>progressive_delivery.rollout.percentage</c> and
/// <c>progressive_delivery.track.official_level</c>. Owns its own <see cref="Meter"/> (same name as the static one,
/// so exporters pick it up) because observable instruments cannot be removed individually: a per-instance meter is
/// disposed with the container and never leaks callbacks into later applications.
/// </summary>
public sealed class ProgressiveDeliveryStateMetrics : IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ProgressiveDeliveryStateMetrics> _logger;
    private readonly TimeSpan? _interval;

    private volatile ProgressiveDeliveryStateSnapshot _snapshot = ProgressiveDeliveryStateSnapshot.Empty;
    private int _refreshing;
    private volatile bool _providerMissingLogged;
    private volatile bool _disposed;

    public ProgressiveDeliveryStateMetrics(
        IServiceScopeFactory scopeFactory,
        IOptions<ProgressiveDeliveryOpenTelemetryOptions> options,
        ILogger<ProgressiveDeliveryStateMetrics> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = options.Value.StateMetricsRefreshInterval;

        Meter = new Meter(ProgressiveDeliveryInstrumentation.MeterName, ProgressiveDeliveryInstrumentation.Version);

        if (_interval is null)
        {
            return;
        }

        AssignmentSubjects = Meter.CreateObservableGauge(
            ProgressiveDeliveryInstrumentation.AssignmentSubjectsGaugeName,
            ObserveAssignmentSubjects,
            unit: "{subject}",
            description: "Subjects with a sticky assignment, per track, level and subject type (all tenants).");

        RolloutPercentage = Meter.CreateObservableGauge(
            ProgressiveDeliveryInstrumentation.RolloutPercentageGaugeName,
            ObserveRolloutPercentage,
            unit: "%",
            description: "Configured rollout percentage per track and target level.");

        OfficialLevel = Meter.CreateObservableGauge(
            ProgressiveDeliveryInstrumentation.OfficialLevelGaugeName,
            ObserveOfficialLevel,
            unit: "{level}",
            description: "Official level per track.");
    }

    public Meter Meter { get; }

    public bool Enabled => _interval is not null;

    public ObservableGauge<long>? AssignmentSubjects { get; }

    public ObservableGauge<double>? RolloutPercentage { get; }

    public ObservableGauge<long>? OfficialLevel { get; }

    /// <summary>Reloads the snapshot now. Public so tests and hosts wanting a warm first collection can call it.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var provider = scope.ServiceProvider.GetService<IProgressiveDeliveryStateSnapshotProvider>();
            if (provider is null)
            {
                if (!_providerMissingLogged)
                {
                    _providerMissingLogged = true;
                    _logger.LogWarning("State gauges are registered but no IProgressiveDeliveryStateSnapshotProvider is available; add the Domain module.");
                }

                return;
            }

            _snapshot = await provider.GetSnapshotAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Refreshing progressive delivery state metrics failed.");
        }
        finally
        {
            Volatile.Write(ref _refreshing, 0);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Meter.Dispose();
    }

    private ProgressiveDeliveryStateSnapshot EnsureFresh()
    {
        if (_disposed || _interval is not { } interval)
        {
            return ProgressiveDeliveryStateSnapshot.Empty;
        }

        var snapshot = _snapshot;
        if (DateTimeOffset.UtcNow - snapshot.TakenAt >= interval && Interlocked.CompareExchange(ref _refreshing, 1, 0) == 0)
        {
            _ = Task.Run(() => RefreshAsync());
        }

        return snapshot;
    }

    private IEnumerable<Measurement<long>> ObserveAssignmentSubjects()
    {
        var result = new List<Measurement<long>>();
        foreach (var track in EnsureFresh().Tracks)
        {
            foreach (var assignment in track.Assignments)
            {
                result.Add(new Measurement<long>(
                        assignment.Count,
                        new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.Track, track.Name),
                        new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.Level, assignment.Level),
                        new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.OfficialLevel, track.OfficialLevel),
                        new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.Experimental, assignment.Level > track.OfficialLevel),
                        new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.SubjectType, assignment.SubjectType)));
            }
        }

        return result;
    }

    private IEnumerable<Measurement<double>> ObserveRolloutPercentage()
    {
        var result = new List<Measurement<double>>();
        foreach (var track in EnsureFresh().Tracks)
        {
            foreach (var rollout in track.Rollouts)
            {
                result.Add(new Measurement<double>(
                        rollout.PercentageBasisPoints / 100.0,
                        new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.Track, track.Name),
                        new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.Level, rollout.TargetLevel),
                        new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.RolloutStatus, rollout.Status)));
            }
        }

        return result;
    }

    private IEnumerable<Measurement<long>> ObserveOfficialLevel()
    {
        var result = new List<Measurement<long>>();
        foreach (var track in EnsureFresh().Tracks)
        {
            result.Add(new Measurement<long>(
                    track.OfficialLevel,
                    new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.Track, track.Name),
                    new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.TrackEnabled, track.IsEnabled),
                    new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.HighestAvailableLevel, track.HighestAvailableLevel)));
        }

        return result;
    }
}
