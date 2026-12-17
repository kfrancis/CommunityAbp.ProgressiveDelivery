using System.Reflection;
using CommunityAbp.ProgressiveDelivery.Execution;
using CommunityAbp.ProgressiveDelivery.Tracks;
using Microsoft.Extensions.DependencyInjection;
using TUnit.Core;
using Volo.Abp.Caching;
using Volo.Abp.Data;

namespace CommunityAbp.ProgressiveDelivery.Caching;

public class StaleTrackDefinition_Tests : ProgressiveDeliveryDomainTestBase
{
    private const string AdminTrack = ProgressiveDeliveryTestData.ClaimsTrack;
    private const string CodeTrack = "Test.Seeded";

    /// <summary>
    /// A cache miss loads the old row, the promotion commits and invalidates, and only then does the miss write its
    /// (old) value to the cache. That value must not outlive the miss.
    /// </summary>
    [Test]
    public async Task Miss_Overlapping_A_Promotion_Does_Not_Leave_The_Old_Level_Cached()
    {
        await SetOfficialLevelAsync(AdminTrack, 0);

        var repository = DispatchProxy.Create<IFeatureTrackRepository, PausingRepository>();
        var pausing = (PausingRepository)(object)repository;
        pausing.Inner = TrackRepository;
        var cache = ActivatorUtilities.CreateInstance<FeatureTrackDefinitionCache>(ServiceProvider, repository);

        var miss = Task.Run(() => cache.GetAsync(AdminTrack));
        await pausing.Loaded.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await SetOfficialLevelAsync(AdminTrack, 1);
        pausing.Release.SetResult();
        (await miss)!.OfficialLevel.ShouldBe(0); // proves the miss really loaded the old row

        (await ResolveOfficialLevelAsync(AdminTrack)).ShouldBe(1);
    }

    /// <summary>A shared cache outlives the process, so a wrong entry must not survive a restart.</summary>
    [Test]
    public async Task Seeding_Without_Drift_Discards_A_Stale_Cached_Definition()
    {
        var stale = FeatureTrackDefinitionCacheItem.FromEntity(await GetTrackAsync(CodeTrack));
        stale.OfficialLevel = 0;
        await GetRequiredService<IDistributedCache<FeatureTrackDefinitionCacheItem, string>>()
            .SetAsync(IFeatureTrackDefinitionCache.NormalizeKey(CodeTrack), stale);
        (await ResolveOfficialLevelAsync(CodeTrack)).ShouldBe(0);

        await GetRequiredService<IDataSeeder>().SeedAsync(new DataSeedContext());

        (await ResolveOfficialLevelAsync(CodeTrack)).ShouldBe(1);
    }

    private Task SetOfficialLevelAsync(string trackName, int level)
        => WithUnitOfWorkAsync(async () => await TrackManager.SetOfficialLevelAsync(await TrackManager.GetByNameAsync(trackName), level));

    private async Task<int> ResolveOfficialLevelAsync(string trackName)
    {
        using (ChangeUser(ProgressiveDeliveryTestData.UserId))
        {
            return (await GetRequiredService<IProgressiveDelivery>().ResolveAsync(trackName)).OfficialLevel;
        }
    }

    /// <summary>Holds the result of <c>FindByNameAsync</c> back until released.</summary>
    public class PausingRepository : DispatchProxy
    {
        public IFeatureTrackRepository Inner { get; set; } = default!;

        public TaskCompletionSource Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod!.Name == nameof(IFeatureTrackRepository.FindByNameAsync) ? FindAsync((string)args![0]!) : targetMethod.Invoke(Inner, args);

        private async Task<FeatureTrack?> FindAsync(string name)
        {
            var track = await Inner.FindByNameAsync(name);
            Loaded.SetResult();
            await Release.Task;
            return track;
        }
    }
}
