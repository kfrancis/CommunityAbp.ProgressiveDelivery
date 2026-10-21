using CommunityAbp.ProgressiveDelivery.Assignments;
using CommunityAbp.ProgressiveDelivery.Subjects;
using CommunityAbp.ProgressiveDelivery.Tracks;
using CommunityAbp.ProgressiveDelivery.Transitions;
using TUnit.Core;
using Volo.Abp.MultiTenancy;

namespace CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.Repositories;

public class FeatureAssignmentRepository_Tests : ProgressiveDeliveryEntityFrameworkCoreTestBase
{
    private IFeatureAssignmentRepository Repository => GetRequiredService<IFeatureAssignmentRepository>();

    private async Task<FeatureTrack> SeedAsync()
    {
        return await WithUnitOfWorkAsync(async () =>
        {
            var track = await GetRequiredService<FeatureTrackManager>().GetByNameAsync(ProgressiveDeliveryTestData.ClaimsTrack);
            var manager = GetRequiredService<FeatureAssignmentManager>();
            await manager.AssignAsync(track, FeatureSubject.User(ProgressiveDeliveryTestData.UserId), 3, FeatureTransitionType.ManualOverride);
            await manager.AssignAsync(track, FeatureSubject.User(ProgressiveDeliveryTestData.OtherUserId), 1, FeatureTransitionType.ManualOverride);
            await manager.AssignAsync(track, FeatureSubject.User(ProgressiveDeliveryTestData.HexUserId, ProgressiveDeliveryTestData.TenantA), 2, FeatureTransitionType.ManualOverride);
            return track;
        });
    }

    [Test]
    public async Task Filter_By_Min_Level_And_Exact_Level()
    {
        var track = await SeedAsync();

        var min = await WithUnitOfWorkAsync(() => Repository.GetListAsync(new FeatureAssignmentFilter { FeatureTrackId = track.Id, MinAssignedLevel = 2 }));
        min.Count.ShouldBe(1);
        min[0].AssignedLevel.ShouldBe(3);

        var exact = await WithUnitOfWorkAsync(() => Repository.GetCountAsync(new FeatureAssignmentFilter { FeatureTrackId = track.Id, AssignedLevel = 1 }));
        exact.ShouldBe(1);
    }

    [Test]
    public async Task Host_Query_Includes_Other_Tenants_Only_When_Asked()
    {
        var track = await SeedAsync();

        (await WithUnitOfWorkAsync(() => Repository.GetCountAsync(new FeatureAssignmentFilter { FeatureTrackId = track.Id }))).ShouldBe(2);
        (await WithUnitOfWorkAsync(() => Repository.GetCountAsync(new FeatureAssignmentFilter { FeatureTrackId = track.Id, IncludeAllTenants = true }))).ShouldBe(3);
    }

    [Test]
    public async Task Level_Counts_Group_By_Track_Type_And_Level()
    {
        var track = await SeedAsync();

        var counts = await WithUnitOfWorkAsync(() => Repository.GetLevelCountsAsync(new FeatureAssignmentFilter { FeatureTrackId = track.Id, IncludeAllTenants = true }));

        counts.Count.ShouldBe(3);
        counts.Select(c => c.AssignedLevel).ShouldBe([1, 2, 3]);
        counts.ShouldAllBe(c => c.Count == 1 && c.SubjectType == FeatureSubjectTypes.User && c.FeatureTrackId == track.Id);
    }

    [Test]
    public async Task Touch_Sets_LastSeenAt_Without_Changing_Audit_Fields()
    {
        var track = await SeedAsync();
        var userId = ProgressiveDeliveryTestData.UserId.ToString("D");
        var before = await WithUnitOfWorkAsync(() => Repository.FindAsync(track.Id, FeatureSubjectTypes.User, userId));
        before.ShouldNotBeNull();
        before.LastSeenAt.ShouldBeNull();

        var now = DateTime.UtcNow;
        (await WithUnitOfWorkAsync(() => Repository.TouchAsync(track.Id, FeatureSubjectTypes.User, userId, now))).ShouldBeTrue();

        // Re-read in a new unit of work (new DbContext): the set-based update bypasses the change tracker.
        var after = await WithUnitOfWorkAsync(() => Repository.FindAsync(track.Id, FeatureSubjectTypes.User, userId));
        after.ShouldNotBeNull();
        after.LastSeenAt.ShouldNotBeNull();
        Math.Abs((after.LastSeenAt.Value - now).TotalSeconds).ShouldBeLessThan(1);
        after.LastModificationTime.ShouldBe(before.LastModificationTime);
        after.ConcurrencyStamp.ShouldBe(before.ConcurrencyStamp);

        (await WithUnitOfWorkAsync(() => Repository.GetCountAsync(new FeatureAssignmentFilter { FeatureTrackId = track.Id, SeenSince = now.AddMinutes(-1) }))).ShouldBe(1);
        (await WithUnitOfWorkAsync(() => Repository.TouchAsync(track.Id, FeatureSubjectTypes.User, Guid.NewGuid().ToString("D"), now))).ShouldBeFalse();
    }

    [Test]
    public async Task Touch_Respects_Tenant_Filter()
    {
        var track = await SeedAsync();
        var tenantUserId = ProgressiveDeliveryTestData.HexUserId.ToString("D");
        var now = DateTime.UtcNow;

        (await WithUnitOfWorkAsync(() => Repository.TouchAsync(track.Id, FeatureSubjectTypes.User, tenantUserId, now))).ShouldBeFalse();

        using (GetRequiredService<ICurrentTenant>().Change(ProgressiveDeliveryTestData.TenantA))
        {
            (await WithUnitOfWorkAsync(() => Repository.TouchAsync(track.Id, FeatureSubjectTypes.User, tenantUserId, now))).ShouldBeTrue();
        }
    }
}
