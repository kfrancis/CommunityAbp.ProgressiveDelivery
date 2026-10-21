using CommunityAbp.ProgressiveDelivery.Assignments;
using CommunityAbp.ProgressiveDelivery.Permissions;
using CommunityAbp.ProgressiveDelivery.Tracks;
using Microsoft.AspNetCore.Authorization;

namespace CommunityAbp.ProgressiveDelivery.Web.Pages.ProgressiveDelivery.Tracks;

public class IndexModel : ProgressiveDeliveryPageModel
{
    private readonly IFeatureTrackAppService _trackAppService;
    private readonly IFeatureAssignmentAppService _assignmentAppService;

    public IndexModel(IFeatureTrackAppService trackAppService, IFeatureAssignmentAppService assignmentAppService)
    {
        _trackAppService = trackAppService;
        _assignmentAppService = assignmentAppService;
    }

    public int TrackCount { get; private set; }

    public int DisabledCount { get; private set; }

    public int ActiveRolloutCount { get; private set; }

    public int PausedRolloutCount { get; private set; }

    public int ExperimentalLevelCount { get; private set; }

    /// <summary>Subjects assigned above official across all tracks; <c>null</c> when the caller cannot view assignments.</summary>
    public long? ExperimentalSubjectCount { get; private set; }

    public async Task OnGetAsync()
    {
        var tracks = await _trackAppService.GetListAsync(new GetFeatureTracksInput { MaxResultCount = 1000 });

        TrackCount = (int)tracks.TotalCount;
        DisabledCount = tracks.Items.Count(t => !t.IsEnabled);
        ActiveRolloutCount = tracks.Items.Sum(t => t.Rollouts.Count(r => r.Status == FeatureRolloutStatus.Active));
        PausedRolloutCount = tracks.Items.Sum(t => t.Rollouts.Count(r => r.Status == FeatureRolloutStatus.Paused));
        ExperimentalLevelCount = tracks.Items.Sum(t => Math.Max(0, t.HighestAvailableLevel - t.OfficialLevel));

        if (await AuthorizationService.IsGrantedAsync(ProgressiveDeliveryPermissions.Assignments.View))
        {
            var counts = await _assignmentAppService.GetLevelCountsAsync(new GetFeatureAssignmentLevelCountsInput
            {
                IncludeAllTenants = CurrentTenant.Id is null
            });
            ExperimentalSubjectCount = counts.Sum(c => c.ExperimentalSubjects);
        }
    }
}
