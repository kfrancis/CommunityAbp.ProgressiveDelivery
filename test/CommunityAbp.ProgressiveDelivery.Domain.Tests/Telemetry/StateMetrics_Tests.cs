using System.Diagnostics.Metrics;
using CommunityAbp.ProgressiveDelivery.OpenTelemetry;
using CommunityAbp.ProgressiveDelivery.Subjects;
using TUnit.Core;

namespace CommunityAbp.ProgressiveDelivery.Telemetry;

public class StateMetrics_Tests : ProgressiveDeliveryDomainTestBase
{
    private const string Track = ProgressiveDeliveryTestData.ClaimsTrack;

    private sealed record Measured(string Instrument, object Value, Dictionary<string, object?> Tags);

    private List<Measured> Collect(ProgressiveDeliveryStateMetrics metrics)
    {
        var measurements = new List<Measured>();

        // Filter by instrument reference, not by meter name: every parallel test owns a meter with the same name.
        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (ReferenceEquals(instrument, metrics.AssignmentSubjects)
                    || ReferenceEquals(instrument, metrics.RolloutPercentage)
                    || ReferenceEquals(instrument, metrics.OfficialLevel))
                {
                    l.EnableMeasurementEvents(instrument);
                }
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        meterListener.Start();
        meterListener.RecordObservableInstruments();

        return measurements;

        void Record(Instrument instrument, object value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var dict = new Dictionary<string, object?>();
            foreach (var tag in tags)
            {
                dict[tag.Key] = tag.Value;
            }

            lock (measurements)
            {
                measurements.Add(new Measured(instrument.Name, value, dict));
            }
        }
    }

    [Test]
    public async Task Gauges_Report_Assignments_Rollouts_And_Official_Levels_Across_Tenants()
    {
        await AssignAsync(Track, FeatureSubject.User(ProgressiveDeliveryTestData.UserId), 3);
        await AssignAsync(Track, FeatureSubject.User(ProgressiveDeliveryTestData.HexUserId, ProgressiveDeliveryTestData.TenantA), 2);
        await WithUnitOfWorkAsync(async () =>
        {
            var track = await TrackManager.GetByNameAsync(Track);
            await TrackManager.StartRolloutAsync(track, targetLevel: 2, percentageBasisPoints: 2_500);
        });

        var metrics = GetRequiredService<ProgressiveDeliveryStateMetrics>();
        await metrics.RefreshAsync();

        var measurements = Collect(metrics);

        measurements.ShouldContain(m =>
                m.Instrument == ProgressiveDeliveryInstrumentation.AssignmentSubjectsGaugeName
                && (long)m.Value == 1
                && (string?)m.Tags[ProgressiveDeliveryTagNames.Track] == Track
                && (int)m.Tags[ProgressiveDeliveryTagNames.Level]! == 3
                && (string?)m.Tags[ProgressiveDeliveryTagNames.SubjectType] == FeatureSubjectTypes.User
                && (bool)m.Tags[ProgressiveDeliveryTagNames.Experimental]!);

        // The tenant-A row only shows up if the snapshot crosses tenants.
        measurements.ShouldContain(m =>
                m.Instrument == ProgressiveDeliveryInstrumentation.AssignmentSubjectsGaugeName
                && (long)m.Value == 1
                && (string?)m.Tags[ProgressiveDeliveryTagNames.Track] == Track
                && (int)m.Tags[ProgressiveDeliveryTagNames.Level]! == 2);

        measurements.ShouldContain(m =>
                m.Instrument == ProgressiveDeliveryInstrumentation.RolloutPercentageGaugeName
                && (double)m.Value == 25.0
                && (string?)m.Tags[ProgressiveDeliveryTagNames.Track] == Track
                && (int)m.Tags[ProgressiveDeliveryTagNames.Level]! == 2
                && (string?)m.Tags[ProgressiveDeliveryTagNames.RolloutStatus] == "Active");

        measurements.ShouldContain(m =>
                m.Instrument == ProgressiveDeliveryInstrumentation.OfficialLevelGaugeName
                && (long)m.Value == 1
                && (string?)m.Tags[ProgressiveDeliveryTagNames.Track] == Track);
    }

    [Test]
    public async Task Gauges_Report_Nothing_Before_First_Refresh()
    {
        var metrics = GetRequiredService<ProgressiveDeliveryStateMetrics>();

        var measurements = Collect(metrics);

        measurements.ShouldBeEmpty();
        await Task.CompletedTask;
    }
}
