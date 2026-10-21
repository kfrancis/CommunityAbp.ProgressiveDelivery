using CommunityAbp.ProgressiveDelivery.Execution;
using CommunityAbp.ProgressiveDelivery.Resolution;
using CommunityAbp.ProgressiveDelivery.Subjects;
using Microsoft.Extensions.Options;
using TUnit.Core;

namespace CommunityAbp.ProgressiveDelivery.Assignments;

public class AssignmentLastSeen_Tests : ProgressiveDeliveryDomainTestBase
{
    private const string Track = ProgressiveDeliveryTestData.ClaimsTrack;

    private IProgressiveDelivery ProgressiveDelivery => GetRequiredService<IProgressiveDelivery>();

    [Test]
    public async Task Resolving_An_Assigned_Subject_Records_Last_Seen_Once_Per_Interval()
    {
        var subject = FeatureSubject.User(ProgressiveDeliveryTestData.UserId);
        await AssignAsync(Track, subject, 3);

        var before = await FindAssignmentAsync(Track, subject);
        before.ShouldNotBeNull();
        before.LastSeenAt.ShouldBeNull();
        var scheduledBefore = DeferredWrites.Scheduled;

        using (ChangeUser(ProgressiveDeliveryTestData.UserId))
        {
            await ProgressiveDelivery.ResolveAsync(Track);
            await ProgressiveDelivery.ResolveAsync(Track);
        }

        DeferredWrites.Scheduled.ShouldBe(scheduledBefore + 1);
        await DeferredWrites.WaitForIdleAsync();

        var after = await FindAssignmentAsync(Track, subject);
        after.ShouldNotBeNull();
        after.LastSeenAt.ShouldNotBeNull();
        after.LastModificationTime.ShouldBe(before.LastModificationTime);
        after.ConcurrencyStamp.ShouldBe(before.ConcurrencyStamp);
    }

    [Test]
    public async Task Last_Seen_Is_Not_Recorded_When_Disabled()
    {
        GetRequiredService<IOptions<ProgressiveDeliveryOptions>>().Value.AssignmentLastSeenInterval = null;

        var subject = FeatureSubject.User(ProgressiveDeliveryTestData.UserId);
        await AssignAsync(Track, subject, 3);
        var scheduledBefore = DeferredWrites.Scheduled;

        using (ChangeUser(ProgressiveDeliveryTestData.UserId))
        {
            await ProgressiveDelivery.ResolveAsync(Track);
        }

        DeferredWrites.Scheduled.ShouldBe(scheduledBefore);
        await DeferredWrites.WaitForIdleAsync();
        (await FindAssignmentAsync(Track, subject))!.LastSeenAt.ShouldBeNull();
    }

    [Test]
    public async Task Read_Only_Resolution_Does_Not_Record_Last_Seen()
    {
        var subject = FeatureSubject.User(ProgressiveDeliveryTestData.UserId);
        await AssignAsync(Track, subject, 3);
        var scheduledBefore = DeferredWrites.Scheduled;

        await GetRequiredService<IFeatureLevelResolver>()
            .ResolveForSubjectAsync(Track, subject, new FeatureLevelResolutionOptions { RecordLastSeen = false });

        DeferredWrites.Scheduled.ShouldBe(scheduledBefore);
        await DeferredWrites.WaitForIdleAsync();
        (await FindAssignmentAsync(Track, subject))!.LastSeenAt.ShouldBeNull();
    }

    [Test]
    public async Task Cohort_Inclusion_Sets_Last_Seen()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            var track = await TrackManager.GetByNameAsync(Track);
            await TrackManager.StartRolloutAsync(track, targetLevel: 2, percentageBasisPoints: 10_000);
        });

        using (ChangeUser(ProgressiveDeliveryTestData.UserId))
        {
            await ProgressiveDelivery.ResolveAsync(Track);
        }

        await DeferredWrites.WaitForIdleAsync();

        var assignment = await FindAssignmentAsync(Track, FeatureSubject.User(ProgressiveDeliveryTestData.UserId));
        assignment.ShouldNotBeNull();
        assignment.LastSeenAt.ShouldNotBeNull();
    }

    [Test]
    public async Task Unassigned_Subjects_Do_Not_Schedule_Writes()
    {
        var scheduledBefore = DeferredWrites.Scheduled;

        using (ChangeUser(ProgressiveDeliveryTestData.OtherUserId))
        {
            await ProgressiveDelivery.ResolveAsync(Track);
        }

        DeferredWrites.Scheduled.ShouldBe(scheduledBefore);
    }
}
