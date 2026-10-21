using CommunityAbp.ProgressiveDelivery.Subjects;
using TUnit.Core;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Validation;

namespace CommunityAbp.ProgressiveDelivery.Assignments;

public class FeatureAssignmentAppService_Tests : ProgressiveDeliveryApplicationTestBase
{
    private const string TrackName = ProgressiveDeliveryTestData.ClaimsTrack;

    private IFeatureAssignmentAppService Assignments => GetRequiredService<IFeatureAssignmentAppService>();

    private async Task<Guid> SeedAsync()
    {
        await OverrideAsync(ProgressiveDeliveryTestData.UserId.ToString("D"), 3, null);
        await OverrideAsync(ProgressiveDeliveryTestData.OtherUserId.ToString("D"), 0, null);
        await OverrideAsync(ProgressiveDeliveryTestData.HexUserId.ToString("D"), 2, ProgressiveDeliveryTestData.TenantA);

        var list = await Assignments.GetListAsync(new GetFeatureAssignmentsInput { IncludeAllTenants = true });
        return list.Items.First().FeatureTrackId;
    }

    private Task OverrideAsync(string subjectId, int level, Guid? tenantId)
        => Assignments.OverrideAsync(new OverrideFeatureAssignmentDto
        {
            TrackName = TrackName,
            SubjectType = FeatureSubjectTypes.User,
            SubjectId = subjectId,
            Level = level,
            TenantId = tenantId,
            UseCurrentTenant = false
        });

    [Test]
    public async Task Experimental_Only_Hides_Assignments_At_Or_Below_Official()
    {
        var trackId = await SeedAsync();

        var result = await Assignments.GetListAsync(new GetFeatureAssignmentsInput { FeatureTrackId = trackId, ExperimentalOnly = true });

        result.Items.Count.ShouldBe(1);
        result.Items[0].AssignedLevel.ShouldBe(3);
        result.Items[0].SubjectDisplayName.ShouldNotBeNull();
    }

    [Test]
    public async Task Experimental_Only_Requires_A_Track()
    {
        await Should.ThrowAsync<AbpValidationException>(() => Assignments.GetListAsync(new GetFeatureAssignmentsInput { ExperimentalOnly = true }));
    }

    [Test]
    public async Task Host_Sees_Other_Tenants_Only_With_IncludeAllTenants()
    {
        var trackId = await SeedAsync();

        (await Assignments.GetListAsync(new GetFeatureAssignmentsInput { FeatureTrackId = trackId })).TotalCount.ShouldBe(2);

        var all = await Assignments.GetListAsync(new GetFeatureAssignmentsInput { FeatureTrackId = trackId, IncludeAllTenants = true });
        all.TotalCount.ShouldBe(3);
        all.Items.ShouldContain(i => i.TenantId == ProgressiveDeliveryTestData.TenantA);
    }

    [Test]
    public async Task Tenant_Caller_Cannot_Include_All_Tenants()
    {
        var trackId = await SeedAsync();

        using (GetRequiredService<ICurrentTenant>().Change(ProgressiveDeliveryTestData.TenantA))
        {
            var result = await Assignments.GetListAsync(new GetFeatureAssignmentsInput { FeatureTrackId = trackId, IncludeAllTenants = true });

            result.Items.Count.ShouldBe(1);
            result.Items[0].TenantId.ShouldBe(ProgressiveDeliveryTestData.TenantA);
        }
    }

    [Test]
    public async Task Level_Counts_Include_Zero_Levels_And_Experimental_Total()
    {
        var trackId = await SeedAsync();

        var counts = await Assignments.GetLevelCountsAsync(new GetFeatureAssignmentLevelCountsInput { FeatureTrackId = trackId, IncludeAllTenants = true });

        var dto = counts.ShouldHaveSingleItem();
        dto.Levels.Count.ShouldBe(4);
        dto.Levels[3].SubjectCount.ShouldBe(1);
        dto.Levels[2].SubjectCount.ShouldBe(1);
        dto.Levels[0].SubjectCount.ShouldBe(1);
        dto.Levels[1].SubjectCount.ShouldBe(0);
        dto.ExperimentalSubjects.ShouldBe(2);
        dto.TotalSubjects.ShouldBe(3);
        dto.Levels[2].Description.ShouldBe("Caching");
    }

    [Test]
    public async Task Level_Counts_For_All_Tracks_Returns_Every_Track()
    {
        var counts = await Assignments.GetLevelCountsAsync(new GetFeatureAssignmentLevelCountsInput());

        counts.Select(c => c.TrackName).ShouldBe(["Test.Claims.Loading", "Test.Disabled", "Test.PatientSearch"]);
    }

    [Test]
    public async Task Seen_Since_Filters_Unseen_Assignments()
    {
        var trackId = await SeedAsync();

        var result = await Assignments.GetListAsync(new GetFeatureAssignmentsInput { FeatureTrackId = trackId, SeenSince = DateTime.Now.AddDays(-1) });

        result.Items.Count.ShouldBe(0);
    }
}
