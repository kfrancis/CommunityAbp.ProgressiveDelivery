# Plan 002: Rollout monitoring — who is on experimental levels, when they were last seen, and state gauges in OpenTelemetry

> **Executor instructions**: Follow this plan step by step. Run every
> verification command and confirm the expected result before moving to the
> next step. If anything in the "STOP conditions" section occurs, stop and
> report — do not improvise. When done, update the status row for this plan
> in `plans/README.md` — unless a reviewer dispatched you and told you they
> maintain the index.
>
> **Drift check (run first)**: `git diff --stat 6ef7151..HEAD -- src test README.md docs`
> If any in-scope file changed since this plan was written, compare the
> "Current state" excerpts against the live code before proceeding; on a
> mismatch, treat it as a STOP condition.

## Status

- **Priority**: P1
- **Effort**: L
- **Risk**: MED
- **Depends on**: none (plan 001 is DONE and merged)
- **Category**: direction (feature: rollout observability)
- **Planned at**: commit `6ef7151`, 2026-10-21
- **Executed**: 2026-10-21, APPROVED on review (all done criteria re-verified by the reviewer)
- **Worktree**: `D:\Github\CommunityAbp.ProgressiveDelivery\.claude\worktrees\agent-aa98f94dd1fc79328` — branch `worktree-agent-aa98f94dd1fc79328` (commits dfb158c, 814405f, 32657e9, e66784c, 4064a1a; based on `6ef7151`)

## Why this matters

A track is running in production with a rollout, and nobody can answer "which users are on the experimental
levels right now, and are they still using them?". The data mostly exists: every cohort inclusion is persisted as a
sticky `FeatureAssignment` (`ProgressiveDeliveryOptions.PersistRolloutAssignments` defaults to `true`), and the
assignment listing already resolves user names through `SubjectDisplayName`. What is missing:

1. The assignments listing cannot be filtered to "above official" or by level, has no per-level counts, and a host
   admin only ever sees host-tenant rows (the ABP multi-tenant data filter is never disabled), so tenant users in a
   cohort are invisible from the host.
2. An assignment proves a subject was *ever* placed on a level, not that it is *currently using* it. ADR 0006
   forbids per-execution rows, so "currently using" needs a throttled `LastSeenAt` timestamp on the assignment:
   one row per subject, written at most once per interval.
3. The OpenTelemetry meter emits execution counters but nothing about *state*: how many subjects sit on each level
   and what percentage each rollout is at. Those are the two numbers an operator overlays against error rate / p95
   to judge a rollout, and they belong in the same metrics backend as the execution histogram.

After this plan: the track detail page shows a per-level subject count strip and an experimental-only (by default)
user list with usernames and "last seen"; the API exposes level filters, a seen-since filter, a host-wide
(all tenants) switch and a level-counts endpoint; the OpenTelemetry package exports three observable gauges
(`progressive_delivery.assignment.subjects`, `progressive_delivery.rollout.percentage`,
`progressive_delivery.track.official_level`). Hosts need one migration (one nullable column).

## Current state

Solution: .NET 10, ABP 10.6.1 module, EF Core, TUnit 1.68 + Shouldly tests, Mapperly mapping, central package
management. `TreatWarningsAsErrors` is on (`Directory.Build.props`) — any compiler warning fails the build.
Test files must `using TUnit.Core;` explicitly (implicit usings off because `TUnit.Core.DependsOnAttribute` clashes
with ABP's). `Shouldly` is a global using in test projects.

### Decided design (do not deviate)

- `FeatureAssignment.LastSeenAt` (`DateTime?`) is written **only** through a repository `TouchAsync` that uses EF
  `ExecuteUpdateAsync`. This deliberately bypasses the change tracker so that `LastModificationTime`,
  `ConcurrencyStamp`, audit logging and `EntityChangedEventData<FeatureAssignment>` (which would invalidate the
  distributed cache on every node) are untouched. "Last seen" must not look like "last change" in the UI.
- The resolver throttles touches with the cached assignment: a touch is scheduled only when the cache item's
  `LastSeenAt` is null or older than `ProgressiveDeliveryOptions.AssignmentLastSeenInterval` (default 15 minutes;
  `null` disables the feature). The cache item is updated in place first (`MarkSeenAsync`), so concurrent requests
  for the same subject do not each schedule a write. The DB write goes through the existing
  `IProgressiveDeliveryWriteScheduler` (ADR 0007: deferred past the caller's unit of work, failures logged).
- Read-only inspection never touches: `FeatureLevelResolutionOptions.RecordLastSeen` (new, default `true`) is set
  to `false` by `ProgressiveDeliveryInspectionAppService`, next to the existing `PersistCohortAssignment = false`.
- Cross-tenant listing is opt-in (`IncludeAllTenants`) and honoured **only when the caller is the host**
  (`CurrentTenant.Id is null`). Tenant callers stay confined to their own tenant (ADR 0004). The repository takes
  the flag verbatim; the app service is where the host check lives.
- No per-execution table, no new SQL on the execution hot path (ADR 0006 stays intact; add ADR 0009 saying so).
- State gauges are **observable** instruments fed from a snapshot that the OpenTelemetry package refreshes in the
  background (at most once per `ProgressiveDeliveryOpenTelemetryOptions.StateMetricsRefreshInterval`, default
  60 s; `null` disables). The snapshot is produced by a provider interface in Abstractions and implemented in
  Domain, so the OpenTelemetry package keeps its single `Abstractions` project reference and still works with no
  provider registered (gauges simply report nothing).
- Tag cardinality: gauges are tagged by track, level, subject type (and rollout status). Never by subject id.

### Files and their roles

Domain / EF:

- `src/CommunityAbp.ProgressiveDelivery.Domain/Assignments/FeatureAssignment.cs` — aggregate (`AuditedAggregateRoot<Guid>`,
  `IMultiTenant`): `TenantId`, `FeatureTrackId`, `SubjectType`, `SubjectId`, `AssignedLevel`, `AssignmentReason`;
  private setters; `ChangeLevel(level, reason)` returns `this`; `ToSubject()`.
- `src/CommunityAbp.ProgressiveDelivery.Domain/Assignments/IFeatureAssignmentRepository.cs` — today:

  ```csharp
  Task<FeatureAssignment?> FindAsync(Guid featureTrackId, string subjectType, string subjectId, CancellationToken cancellationToken = default);
  Task<List<FeatureAssignment>> GetListAsync(Guid? featureTrackId = null, string? subjectType = null, string? subjectId = null, string? sorting = null, int maxResultCount = int.MaxValue, int skipCount = 0, CancellationToken cancellationToken = default);
  Task<long> GetCountAsync(Guid? featureTrackId = null, string? subjectType = null, string? subjectId = null, CancellationToken cancellationToken = default);
  Task<List<string>> GetSubjectIdsAsync(string subjectType, string? filter = null, int maxResultCount = int.MaxValue, CancellationToken cancellationToken = default);
  ```
- `src/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore/EntityFrameworkCore/Repositories/EfCoreFeatureAssignmentRepository.cs`
  — `EfCoreRepository<IProgressiveDeliveryDbContext, FeatureAssignment, Guid>`. Filtering lives in a private static
  `ApplyFilter(IQueryable<FeatureAssignment> query, Guid? featureTrackId, string? subjectType, string? subjectId)`
  which normalises with `FeatureSubject.NormalizeType/NormalizeId`. Default sort:
  `$"{nameof(FeatureAssignment.LastModificationTime)} desc, {nameof(FeatureAssignment.CreationTime)} desc"`
  via `System.Linq.Dynamic.Core`.
- `src/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore/EntityFrameworkCore/ProgressiveDeliveryDbContextModelCreatingExtensions.cs`
  lines 70–87 — `builder.Entity<FeatureAssignment>(b => { ... b.Property(x => x.AssignedLevel).IsRequired(); b.Property(x => x.AssignmentReason).HasMaxLength(...); ... })`.
  The library ships no migrations; tests create tables from the model (`CreateTables()` in
  `ProgressiveDeliveryEntityFrameworkCoreTestModule`), so a new mapped property is picked up automatically.
- `src/CommunityAbp.ProgressiveDelivery.Domain/Caching/FeatureAssignmentCache.cs` — `FeatureAssignmentCacheItem { int? Level; string? Reason; static None }`
  (`[CacheName("PdAssignment")]`), `IFeatureAssignmentCache { GetAsync; InvalidateAsync; static BuildKey }`,
  `FeatureAssignmentCache` using `IDistributedCache<FeatureAssignmentCacheItem, string>` with
  `GetOrAddAsync(key, factory, () => new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = _options.AssignmentCacheDuration }, token: ...)`,
  every call inside `using (_currentTenant.Change(subject.TenantId))`.
- `src/CommunityAbp.ProgressiveDelivery.Domain/Resolution/FeatureLevelResolver.cs` — the hot path. Relevant excerpt
  (lines 86–99):

  ```csharp
  if (definition.IsEnabled && subject is not null)
  {
      var cached = await _assignmentCache.GetAsync(definition.Id, subject, cancellationToken);
      assigned = cached.Level;

      if (assigned is null && definition.Rollouts.Count > 0)
      {
          cohort = EvaluateCohort(definition, subject, official, highest);

          if (cohort is { } cohortLevel && options.PersistCohortAssignment && _options.PersistRolloutAssignments)
          {
              await PersistCohortAssignmentAsync(definition, subject, cohortLevel, cancellationToken);
          }
      }
  }
  ```

  and the deferred-write helper (lines 225–237):

  ```csharp
  protected virtual Task PersistCohortAssignmentAsync(FeatureTrackDefinitionCacheItem definition, FeatureSubject subject, int level, CancellationToken cancellationToken)
  {
      var trackId = definition.Id;
      return _writeScheduler.ScheduleAsync(
          $"cohort assignment level {level} for {subject} on {definition.Name}",
          async (provider, ct) =>
          {
              var track = await provider.GetRequiredService<IFeatureTrackRepository>().GetAsync(trackId, includeDetails: false, ct);
              await provider.GetRequiredService<FeatureAssignmentManager>().AssignAsync(
                  track, subject, level, FeatureTransitionType.AutomaticPromotion, "Included in rollout cohort", cancellationToken: ct);
          },
          cancellationToken);
  }
  ```

  Constructor injects `IFeatureTrackDefinitionCache, IFeatureAssignmentCache, IFeatureSubjectResolver,
  IRolloutCohortAllocator, IEnumerable<IFeatureLevelConstraintProvider>, IProgressiveDeliveryWriteScheduler,
  IOptions<ProgressiveDeliveryOptions>, ILogger<FeatureLevelResolver>`. The class is `ITransientDependency`
  (not a `DomainService`, so no `Clock` property — inject `Volo.Abp.Timing.IClock`).
- `src/CommunityAbp.ProgressiveDelivery.Domain/Execution/ProgressiveDeliveryWriteScheduler.cs` — `ScheduleAsync(description, Func<IServiceProvider, CancellationToken, Task> work, ct)`.
  `RunAsync` creates a new scope, restores principal + correlation id, opens
  `unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = false }, requiresNew: true)`, runs `work`,
  completes, and logs (never throws) on failure. The work lambda must establish the subject's tenant itself
  (`provider.GetRequiredService<ICurrentTenant>().Change(subject.TenantId)`), exactly as `FeatureAssignmentManager`
  does internally.
- `src/CommunityAbp.ProgressiveDelivery.Abstractions/Resolution/FeatureLevelResolutionOptions.cs` — `sealed record`
  with `MaxLevel`, `MaxLevelSource`, `PersistCohortAssignment` (default `true`). `ProgressiveDelivery.ExecuteAsync`
  builds `new FeatureLevelResolutionOptions { MaxLevel = options.MaxLevel, MaxLevelSource = "execution-options" }`,
  so new properties with default `true` apply to executions automatically.
- `src/CommunityAbp.ProgressiveDelivery.Domain/ProgressiveDeliveryOptions.cs` — `PersistRolloutAssignments`,
  `PersistDemotions`, `TrackDefinitionCacheDuration`, `MissingTrackCacheDuration`, `AssignmentCacheDuration`
  (`TimeSpan`, 1 h), `LevelCaps`, `Tracks`. XML-doc every option.
- `src/CommunityAbp.ProgressiveDelivery.Domain/Tracks/IFeatureTrackRepository.cs` —
  `GetListAsync(string? filter = null, string? sorting = null, int maxResultCount = int.MaxValue, int skipCount = 0, bool includeDetails = false, ct)`,
  `FindByNameAsync`, `GetCountAsync`. `FeatureTrack` has `Name`, `OfficialLevel`, `HighestAvailableLevel`,
  `IsEnabled`, `Levels` (`FeatureLevel { Level, Description, ... }`), `Rollouts` (`FeatureRollout { TargetLevel,
  PercentageBasisPoints, Status }`; `FeatureRolloutStatus { Active = 0, Paused = 1, Completed = 2, Suspended = 3 }`
  lives in `Domain.Shared`, which `Abstractions` does **not** reference).
- `src/CommunityAbp.ProgressiveDelivery.Abstractions/Telemetry/` — `IProgressiveDeliveryTelemetry`,
  `ProgressiveExecutionContext`, `FeatureTransitionTelemetry`. The Abstractions csproj has **no package references at all**
  (BCL only); the new snapshot records use only BCL types, so add none.

Application / contracts / HTTP:

- `src/CommunityAbp.ProgressiveDelivery.Application.Contracts/Assignments/FeatureAssignmentContracts.cs` —
  `FeatureAssignmentDto : AuditedEntityDto<Guid> { TenantId, FeatureTrackId, SubjectType, SubjectId, SubjectDisplayName, AssignedLevel, AssignmentReason }`,
  `GetFeatureAssignmentsInput : PagedAndSortedResultRequestDto { FeatureTrackId, SubjectType, SubjectId }`,
  `SubjectRefDto`, `OverrideFeatureAssignmentDto`, `ResetFeatureAssignmentDto`,
  `IFeatureAssignmentAppService { GetListAsync; OverrideAsync; ResetAsync }`.
- `src/CommunityAbp.ProgressiveDelivery.Application/Assignments/FeatureAssignmentAppService.cs` — class-level
  `[Authorize(ProgressiveDeliveryPermissions.Assignments.View)]`; injects `IFeatureAssignmentRepository`,
  `FeatureAssignmentManager`, `FeatureTrackManager`. Current `GetListAsync`:

  ```csharp
  public virtual async Task<PagedResultDto<FeatureAssignmentDto>> GetListAsync(GetFeatureAssignmentsInput input)
  {
      var count = await _assignmentRepository.GetCountAsync(input.FeatureTrackId, input.SubjectType, input.SubjectId);
      var items = await _assignmentRepository.GetListAsync(input.FeatureTrackId, input.SubjectType, input.SubjectId, input.Sorting, input.MaxResultCount, input.SkipCount);

      var dtos = ObjectMapper.Map<List<FeatureAssignment>, List<FeatureAssignmentDto>>(items);
      await FillSubjectDisplayNamesAsync(dtos, d => new FeatureSubject(d.SubjectType, d.SubjectId, d.TenantId), (d, name) => d.SubjectDisplayName = name);

      return new PagedResultDto<FeatureAssignmentDto>(count, dtos);
  }
  ```

  `FillSubjectDisplayNamesAsync` (in `ProgressiveDeliveryAppServiceBase`) resolves names per item inside the
  item's own tenant, so cross-tenant rows get correct names without extra work. `CurrentTenant` is available on
  `ApplicationService`.
- `src/CommunityAbp.ProgressiveDelivery.Application/Mapping/ProgressiveDeliveryMappers.cs` — Mapperly
  `FeatureAssignmentToDtoMapper` with `RequiredMappingStrategy.Target` and
  `[MapperIgnoreTarget(nameof(FeatureAssignmentDto.SubjectDisplayName))]`. A same-named property on entity and DTO
  maps automatically; **no mapper edit is needed** for `LastSeenAt`.
- `src/CommunityAbp.ProgressiveDelivery.HttpApi/Controllers/FeatureAssignmentController.cs` — delegating controller:
  `[Route(ProgressiveDeliveryRemoteServiceConsts.RouteRoot + "/assignments")]`, `[HttpGet] GetListAsync`,
  `[HttpPost("override")]`, `[HttpPost("reset")]`. HttpApi.Client uses dynamic proxies and the Web JS uses ABP dynamic
  JS proxies (`communityAbp.progressiveDelivery.assignments.featureAssignment.getList(...)`), so a new app service
  method appears automatically as `getLevelCounts(input)`. No proxy files to regenerate.
- `src/CommunityAbp.ProgressiveDelivery.Application/Inspection/ProgressiveDeliveryInspectionAppService.cs:13` —
  `private static readonly FeatureLevelResolutionOptions ReadOnlyResolution = new() { PersistCohortAssignment = false };`

OpenTelemetry:

- `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryInstrumentation.cs` — static `Meter`
  (`MeterName = "CommunityAbp.ProgressiveDelivery"`), counters created as `Meter.CreateCounter<long>("progressive_delivery.execution.count", unit: "{execution}", description: "...")`.
- `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryOpenTelemetryOptions.cs` — `IncludeSubjectId`, `RecordExceptions`.
- `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryOpenTelemetryExtensions.cs` —
  `AddProgressiveDeliveryOpenTelemetry(this IServiceCollection, Action<Options>?)` registers options and
  `TryAddEnumerable(ServiceDescriptor.Singleton<IProgressiveDeliveryTelemetry, OpenTelemetryProgressiveDeliveryTelemetry>())`.
- `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryOpenTelemetryModule.cs` — `ConfigureServices` only.
- csproj references: `Abstractions` project, `Volo.Abp.Core`, `OpenTelemetry.Api`. Add nothing else.
- `src/CommunityAbp.ProgressiveDelivery.Abstractions/ProgressiveDeliveryTagNames.cs` — tag name constants
  (`Track`, `Level`, `OfficialLevel`, `Experimental`, `SubjectType`, ...). Add new names here, never inline strings.

Web:

- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/Tracks/Detail.cshtml` — assignments tab (lines 196–208):

  ```cshtml
  @if (canViewAssignments)
  {
      <abp-tab name="assignments" title="@L["Assignments"].Value">
          <div class="d-flex justify-content-between align-items-center mb-3">
              <p class="text-muted small mb-0">@L["AssignmentsIntro"]</p>
              @if (canOverride)
              {
                  <abp-button id="OverrideButton" text="@L["OverrideAssignment"].Value" icon="user-edit" button-type="Outline_Primary" size="Small" />
              }
          </div>
          <abp-table striped-rows="true" id="AssignmentsTable"></abp-table>
      </abp-tab>
  }
  ```

  Root `<div id="TrackDetail" data-track-id data-track-name data-official-level data-highest-level ...>`.
  `Pages/_ViewImports.cshtml` injects `L`, `PageLayout` and `AuthorizationService` only; `ICurrentTenant` is not
  injected anywhere in the Razor pages today.
- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/Tracks/detail.js` — the assignments DataTable
  (lines 114–189): `serverSide`, `ajax: abp.libs.datatables.createAjax(assignmentService.getList, function () { return { featureTrackId: trackId }; })`,
  columns `Actions | SubjectType | Subject (display name + mono id) | AssignedLevel (pill by tone) | Reason | TenantId | LastModificationTime (relative())`.
  Helpers at top: `l(...)`, `esc(value)`, `relative(isoString)` (luxon). `overrideModal.onResult(function () { assignmentsTable.ajax.reload(); })`.
- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/Tracks/Index.cshtml` lines 18–45 — three
  KPI cards in `<abp-row class="mb-3 pd-kpis">`, each `<abp-column size-md="_3"><abp-card><abp-card-body><div class="pd-kpi-label">…</div><div class="pd-kpi-value">…</div><div class="pd-kpi-meta">…</div>`.
- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/Tracks/Index.cshtml.cs` — `IndexModel`
  computes `TrackCount`, `DisabledCount`, `ActiveRolloutCount`, `PausedRolloutCount`, `ExperimentalLevelCount` from
  `IFeatureTrackAppService.GetListAsync(new GetFeatureTracksInput { MaxResultCount = 1000 })`.
- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/progressive-delivery.css` — `.pd-kpi-label`,
  `.pd-kpi-value`, `.pd-kpi-meta`, `.pd-pill`, `.pd-pill-official`, `.pd-pill-experimental`, `.pd-pill-muted`, `.pd-mono`.
- `src/CommunityAbp.ProgressiveDelivery.Domain.Shared/Localization/ProgressiveDelivery/en.json` — the only culture
  file; flat `"texts": { "Key": "Value" }`. Existing keys you will reuse: `Assignments`, `AssignmentsIntro`,
  `AssignedLevel`, `Subject`, `Host`, `ResolvesToOfficial`, `KpiAboveOfficial`, `ExperimentalLevels`.

Tests (patterns to copy):

- `test/CommunityAbp.ProgressiveDelivery.Domain.Tests/ProgressiveDeliveryDomainTestBase.cs` — helpers
  `ChangeUser(userId, tenantId)`, `AssignAsync(track, subject, level, type, reason)`, `FindAssignmentAsync(track, subject)`,
  `WithUnitOfWorkAsync`, `TrackManager`, `Telemetry` (recording listener), `DeferredWrites`
  (`DeferredWriteTracker { Scheduled; Completed; WaitForIdleAsync() }` — **always await `DeferredWrites.WaitForIdleAsync()`**
  before reading a deferred write's result; polling SQLite races).
- `test/CommunityAbp.ProgressiveDelivery.Domain.Tests/Rollouts/Rollout_Tests.cs` —
  `Rollout_Cohort_Members_Get_Sticky_Assignment` shows start-rollout → resolve → assert sticky assignment.
- `test/CommunityAbp.ProgressiveDelivery.Domain.Tests/Telemetry/OpenTelemetry_Tests.cs` — `MeterListener` setup
  (`InstrumentPublished` filtered on `ProgressiveDeliveryInstrumentation.MeterName`, `SetMeasurementEventCallback<long>` /
  `<double>`, `Start()`), then asserts on `(Instrument, Value, Tags)` tuples. For observable gauges call
  `meterListener.RecordObservableInstruments()` to trigger the callbacks.
- `test/CommunityAbp.ProgressiveDelivery.Domain.Tests/ProgressiveDeliveryDomainTestModule.cs` — depends on
  `ProgressiveDeliveryOpenTelemetryModule`; configures `ProgressiveDeliveryOptions` (ApplicationName `DomainTests`).
- `test/CommunityAbp.ProgressiveDelivery.Application.Tests/Inspection/ProgressiveDeliveryInspectionAppService_Tests.cs`
  — app-service test pattern (`GetRequiredService<IFeatureAssignmentAppService>()`, `OverrideAsync`, assertions on DTOs). Its `InspectAll_Covers_Every_Track` asserts the three host tracks above.
  `ProgressiveDeliveryApplicationTestModule` registers a fake user lookup and tenants `TenantA` ("acme-clinic") /
  `TenantB` ("beta-hospital") in `AbpDefaultTenantStoreOptions`.
- `test/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.Tests/Repositories/FeatureTrackRepository_Tests.cs` —
  repository test pattern. Its `GetCountAsync("Test.")` assertion is 3: do **not** add tracks starting with `Test.`
  to the shared seed.
- `test/CommunityAbp.ProgressiveDelivery.Web.Tests/Pages_Tests.cs` — `GetPageAsync(url)` returns HTML; assert on ids
  and CSS class names. The test principal is a host user with all permissions.
- `test/CommunityAbp.ProgressiveDelivery.TestBase/ProgressiveDeliveryTestData.cs` — `UserId`, `OtherUserId`,
  `HexUserId`, `TenantA`, `TenantB`, `ClaimsTrack` (levels 0..3, official 1), `SearchTrack` (0..2, official 0),
  `DisabledTrack`, `CodeDefinedTrack` (`Code.Checkout` — seeded only by `CodeDefinedTrack_Tests` in its own per-test hook, **not** by the Application test module; the Application test host has exactly three tracks: `Test.Claims.Loading`, `Test.Disabled`, `Test.PatientSearch`).

Docs: `README.md` §"## Telemetry" (metrics list, line ~354), §"## Admin and support UI" (table + "Finding subjects"
subsection, lines ~406–462), §"## Support inspection"; `docs/database.md` §"## Tables"; ADRs in `docs/adr/000N-*.md`
with `## Status / ## Context / ## Decision / ## Consequences` (see `0006` and `0007`).

Conventions to match:

- Logging uses message templates with named holes. Business-rule violations throw
  `new BusinessException(ProgressiveDeliveryErrorCodes.X).WithData(...)` (see `FeatureTrackAppService.cs:149`).
  The repo has no precedent for request-shape validation errors; this plan uses
  `new Volo.Abp.Validation.AbpValidationException("...")` (the `(string message)` constructor exists in
  Volo.Abp.Validation.Abstractions 10.6.1, reachable from the Application project) rather than inventing an error code.
- Domain entity mutators return `this`. Options are XML-documented. Repository methods take `CancellationToken cancellationToken = default` last and wrap it with `GetCancellationToken(cancellationToken)` in EF.
- 4-space indent, file-scoped namespaces, `var`, LF line endings (`.editorconfig`).
- JS: jQuery + ABP helpers, `l('Key')` for localisation, always `esc()` user data before injecting HTML.

## Commands you will need

Run from the repo root. Do not pass `-nologo` or other unknown args to `dotnet test` (MTP runner forwards them to the
test app and fails). **Do not use `dotnet test --solution` / `dotnet build <slnx>`:** the sample AppHost currently
fails restore with `NU1902` (transitive `MessagePack` 2.5.302 advisory, warnings-as-errors). Build and test per
project instead.

| Purpose | Command | Expected on success |
|---|---|---|
| Build libraries | `dotnet build src/CommunityAbp.ProgressiveDelivery.Web/CommunityAbp.ProgressiveDelivery.Web.csproj` and `dotnet build src/CommunityAbp.ProgressiveDelivery.HttpApi.Client/CommunityAbp.ProgressiveDelivery.HttpApi.Client.csproj` | `Build succeeded.` `0 Warning(s)` `0 Error(s)` (Web pulls in Domain, EF, Application, HttpApi; HttpApi.Client covers the rest; OpenTelemetry builds through the Domain tests) |
| Domain tests | `dotnet test --project test/CommunityAbp.ProgressiveDelivery.Domain.Tests/CommunityAbp.ProgressiveDelivery.Domain.Tests.csproj` | `failed: 0` (baseline total: 71) |
| Application tests | `dotnet test --project test/CommunityAbp.ProgressiveDelivery.Application.Tests/CommunityAbp.ProgressiveDelivery.Application.Tests.csproj` | `failed: 0` (baseline: 40) |
| EF tests | `dotnet test --project test/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.Tests/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.Tests.csproj` | `failed: 0` (baseline: 6) |
| AspNetCore tests | `dotnet test --project test/CommunityAbp.ProgressiveDelivery.AspNetCore.Tests/CommunityAbp.ProgressiveDelivery.AspNetCore.Tests.csproj` | `failed: 0` (baseline: 14) |
| Web tests | `dotnet test --project test/CommunityAbp.ProgressiveDelivery.Web.Tests/CommunityAbp.ProgressiveDelivery.Web.Tests.csproj` | `failed: 0` (baseline: 15) |
| Filter (MTP/TUnit) | append `--treenode-filter "/*/*/<ClassName>/*"` to a `--project` command | only that class runs |

**Test totals include shared tests.** Every test project references
`test/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.Tests` as a `ProjectReference`, so the EF tests run and
are counted inside Domain, Application, AspNetCore and Web as well (that is why the baselines above are 6 higher
than each project's own `[Test]` count). Any EF test you add raises every project's total by the same number; the
expected totals in this plan already account for that.

If a test project fails to compile with `CS0009: Metadata file ... ref\...dll could not be opened`, a stale `obj`
from an interrupted build is the cause: run `dotnet build <that src project> --no-incremental` once and retry.

## Suggested executor toolkit

- If available, the `css-dotnet` and `css-testing` skills (repo conventions for .NET code and tests).

## Scope

**In scope** (the only files you should modify or create):

- `src/CommunityAbp.ProgressiveDelivery.Abstractions/Resolution/FeatureLevelResolutionOptions.cs`
- `src/CommunityAbp.ProgressiveDelivery.Abstractions/Telemetry/ProgressiveDeliveryStateSnapshot.cs` (create)
- `src/CommunityAbp.ProgressiveDelivery.Abstractions/Telemetry/IProgressiveDeliveryStateSnapshotProvider.cs` (create)
- `src/CommunityAbp.ProgressiveDelivery.Abstractions/ProgressiveDeliveryTagNames.cs`
- `src/CommunityAbp.ProgressiveDelivery.Domain/Assignments/FeatureAssignment.cs`
- `src/CommunityAbp.ProgressiveDelivery.Domain/Assignments/FeatureAssignmentFilter.cs` (create)
- `src/CommunityAbp.ProgressiveDelivery.Domain/Assignments/IFeatureAssignmentRepository.cs`
- `src/CommunityAbp.ProgressiveDelivery.Domain/Caching/FeatureAssignmentCache.cs`
- `src/CommunityAbp.ProgressiveDelivery.Domain/Resolution/FeatureLevelResolver.cs`
- `src/CommunityAbp.ProgressiveDelivery.Domain/ProgressiveDeliveryOptions.cs`
- `src/CommunityAbp.ProgressiveDelivery.Domain/Telemetry/ProgressiveDeliveryStateSnapshotProvider.cs` (create)
- `src/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore/EntityFrameworkCore/Repositories/EfCoreFeatureAssignmentRepository.cs`
- `src/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore/EntityFrameworkCore/ProgressiveDeliveryDbContextModelCreatingExtensions.cs`
- `src/CommunityAbp.ProgressiveDelivery.Application.Contracts/Assignments/FeatureAssignmentContracts.cs`
- `src/CommunityAbp.ProgressiveDelivery.Application/Assignments/FeatureAssignmentAppService.cs`
- `src/CommunityAbp.ProgressiveDelivery.Application/Inspection/ProgressiveDeliveryInspectionAppService.cs` (one line)
- `src/CommunityAbp.ProgressiveDelivery.HttpApi/Controllers/FeatureAssignmentController.cs`
- `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryInstrumentation.cs`
- `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryOpenTelemetryOptions.cs`
- `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryOpenTelemetryExtensions.cs`
- `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryOpenTelemetryModule.cs`
- `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryStateMetrics.cs` (create)
- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/Tracks/Detail.cshtml`
- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/Tracks/detail.js`
- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/Tracks/Index.cshtml`
- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/Tracks/Index.cshtml.cs`
- `src/CommunityAbp.ProgressiveDelivery.Web/Pages/ProgressiveDelivery/progressive-delivery.css`
- `src/CommunityAbp.ProgressiveDelivery.Domain.Shared/Localization/ProgressiveDelivery/en.json`
- `test/CommunityAbp.ProgressiveDelivery.Domain.Tests/Assignments/AssignmentLastSeen_Tests.cs` (create)
- `test/CommunityAbp.ProgressiveDelivery.Domain.Tests/Telemetry/StateMetrics_Tests.cs` (create)
- `test/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.Tests/Repositories/FeatureAssignmentRepository_Tests.cs` (create)
- `test/CommunityAbp.ProgressiveDelivery.Application.Tests/Assignments/FeatureAssignmentAppService_Tests.cs` (create)
- `test/CommunityAbp.ProgressiveDelivery.Web.Tests/Pages_Tests.cs`
- `README.md` (§"Telemetry", §"Admin and support UI", §"Support inspection" only)
- `docs/database.md` (§"Tables" only)
- `docs/adr/0009-throttled-last-seen-not-request-telemetry.md` (create)

**Out of scope** (do NOT touch, even though they look related):

- `FeatureAssignmentManager.cs` — `AssignAsync`/`ResetAsync` stay as they are; touching goes around the manager by design.
- `FeatureTransition*`, `FeatureTransitionAppService` — history is unchanged.
- `ProgressiveDeliveryMappers.cs` — Mapperly maps `LastSeenAt` automatically.
- `IProgressiveDeliveryTelemetry` and `OpenTelemetryProgressiveDeliveryTelemetry.cs` — no new per-execution
  instruments or interface members in this plan (a `resolution.count` counter was considered and deferred; see
  Maintenance notes).
- `IRolloutPolicy`, `RolloutObservations`, `ManualRolloutPolicy` — the performance-aware policy is a separate roadmap item.
- `sample/**` — the sample's `NU1902` restore failure is pre-existing and unrelated; do not "fix" it here.
- `Inspection/Index.cshtml`, `Transitions/Index.cshtml`, the override modal — unchanged.
- Any EF migration files — the library ships none; hosts add their own.
- `Directory.Packages.props` — no new packages.

## Git workflow

- Work on the branch the dispatcher gives you (worktree branch). Do NOT push or open a PR.
- Commit after each Part below (A–E), plain imperative sentence-case subjects matching `git log`, e.g.
  `Add throttled LastSeenAt to feature assignments`, `Add level filters, level counts and host-wide listing to the assignments API`,
  `Export assignment, rollout and official-level gauges from the OpenTelemetry package`,
  `Show per-level subject counts and experimental users on the track detail page`,
  `Document rollout monitoring and add ADR 0009`.
- All parts commit to the same branch; the split is for review granularity, not isolation.

## Steps

### Part A — Domain + EF: `LastSeenAt`, throttled touch, filters and counts

#### Step A1: Entity and mapping

In `FeatureAssignment.cs` add after `AssignmentReason`:

```csharp
/// <summary>
/// Last time the runtime resolved this assignment for the subject, throttled to
/// <c>ProgressiveDeliveryOptions.AssignmentLastSeenInterval</c>. Written with a set-based update, so it never
/// changes <see cref="AuditedAggregateRoot{TKey}.LastModificationTime"/> or the concurrency stamp. <c>null</c> until first seen.
/// </summary>
public DateTime? LastSeenAt { get; private set; }
```

No mutator on the entity (the repository writes it set-based). In
`ProgressiveDeliveryDbContextModelCreatingExtensions.cs`, inside the `FeatureAssignment` block after the
`AssignmentReason` line, add `b.Property(x => x.LastSeenAt);` and an index that serves the seen-since filter and the
count query: `b.HasIndex(x => new { x.FeatureTrackId, x.AssignedLevel, x.LastSeenAt });`.

**Verify**: `dotnet build src/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.csproj` → `0 Warning(s)`, `0 Error(s)`.

#### Step A2: Filter record and repository contract

Create `src/CommunityAbp.ProgressiveDelivery.Domain/Assignments/FeatureAssignmentFilter.cs`:

```csharp
namespace CommunityAbp.ProgressiveDelivery.Assignments;

/// <summary>Query filter for assignment listings and counts. All members are optional and combine with AND.</summary>
public sealed record FeatureAssignmentFilter
{
    public Guid? FeatureTrackId { get; init; }

    public string? SubjectType { get; init; }

    public string? SubjectId { get; init; }

    /// <summary>Exact assigned level.</summary>
    public int? AssignedLevel { get; init; }

    /// <summary>Inclusive lower bound on the assigned level (e.g. <c>OfficialLevel + 1</c> for "experimental only").</summary>
    public int? MinAssignedLevel { get; init; }

    /// <summary>Only assignments whose <c>LastSeenAt</c> is at or after this instant.</summary>
    public DateTime? SeenSince { get; init; }

    /// <summary>
    /// Disable the multi-tenant data filter for this query. Callers must only set this for host callers;
    /// the repository does not check.
    /// </summary>
    public bool IncludeAllTenants { get; init; }
}

/// <summary>One group of the level-count query.</summary>
public sealed record FeatureAssignmentLevelCount(Guid FeatureTrackId, string SubjectType, int AssignedLevel, long Count);
```

In `IFeatureAssignmentRepository.cs` add (keep the existing members untouched):

```csharp
Task<List<FeatureAssignment>> GetListAsync(
    FeatureAssignmentFilter filter,
    string? sorting = null,
    int maxResultCount = int.MaxValue,
    int skipCount = 0,
    CancellationToken cancellationToken = default);

Task<long> GetCountAsync(FeatureAssignmentFilter filter, CancellationToken cancellationToken = default);

/// <summary>Subject counts grouped by track, subject type and assigned level.</summary>
Task<List<FeatureAssignmentLevelCount>> GetLevelCountsAsync(FeatureAssignmentFilter filter, CancellationToken cancellationToken = default);

/// <summary>
/// Sets <see cref="FeatureAssignment.LastSeenAt"/> with a set-based update (no change tracking, no audit, no
/// concurrency stamp, no entity-changed events). Runs under the ambient tenant filter: callers establish
/// <c>CurrentTenant.Change(subject.TenantId)</c> first. Returns <c>false</c> when no row matched.
/// </summary>
Task<bool> TouchAsync(Guid featureTrackId, string subjectType, string subjectId, DateTime seenAt, CancellationToken cancellationToken = default);
```

**Verify**: build the Domain project → compiles (EF project will fail until A3; that is expected at this step only).

#### Step A3: EF implementation

In `EfCoreFeatureAssignmentRepository.cs`:

1. Replace the private `ApplyFilter(query, featureTrackId, subjectType, subjectId)` with
   `ApplyFilter(IQueryable<FeatureAssignment> query, FeatureAssignmentFilter filter)` that applies, in order:
   `FeatureTrackId`, normalised `SubjectType`, normalised `SubjectId`, `AssignedLevel == x`, `AssignedLevel >= MinAssignedLevel`,
   `LastSeenAt != null && LastSeenAt >= SeenSince`. Make the old `GetListAsync`/`GetCountAsync` overloads delegate to
   the new ones by building a `FeatureAssignmentFilter` from their arguments (behaviour unchanged).
2. Tenant filter: wrap the query execution of the three filter-based methods in
   `using (filter.IncludeAllTenants ? DataFilter.Disable<IMultiTenant>() : null)` (`Volo.Abp.Data.IDataFilter`,
   `Volo.Abp.MultiTenancy.IMultiTenant`). `DataFilter` is an inherited lazy property (declared on ABP's
   `BasicRepositoryBase<TEntity>`, which `EfCoreRepository` derives from; verified in Volo.Abp.Ddd.Domain 10.6.1), so
   no constructor change is needed. The `cond ? X.Disable<T>() : null` inside `using` is the same shape the repo
   already uses at `ProgressiveDeliveryWriteScheduler.cs:91`. The `using` must enclose the
   `await ... ToListAsync/LongCountAsync` call, not just the query construction, because the filter is evaluated when the
   query runs.
3. `GetLevelCountsAsync`: group in the database, project to an anonymous type (EF translates that reliably; do not
   call the record constructor inside the query), then map in memory:

   ```csharp
   var groups = await ApplyFilter(await GetQueryableAsync(), filter)
       .GroupBy(a => new { a.FeatureTrackId, a.SubjectType, a.AssignedLevel })
       .Select(g => new { g.Key.FeatureTrackId, g.Key.SubjectType, g.Key.AssignedLevel, Count = g.LongCount() })
       .OrderBy(g => g.FeatureTrackId).ThenBy(g => g.SubjectType).ThenBy(g => g.AssignedLevel)
       .ToListAsync(GetCancellationToken(cancellationToken));

   return groups.Select(g => new FeatureAssignmentLevelCount(g.FeatureTrackId, g.SubjectType, g.AssignedLevel, g.Count)).ToList();
   ```

   (The `using (... DataFilter.Disable<IMultiTenant>() ...)` from point 2 must enclose the `await ... ToListAsync` here too.)
4. `TouchAsync`:

   ```csharp
   subjectType = FeatureSubject.NormalizeType(subjectType);
   subjectId = FeatureSubject.NormalizeId(subjectId);
   var affected = await (await GetQueryableAsync())
       .Where(a => a.FeatureTrackId == featureTrackId && a.SubjectType == subjectType && a.SubjectId == subjectId)
       .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastSeenAt, seenAt), GetCancellationToken(cancellationToken));
   return affected > 0;
   ```

   `GetQueryableAsync()` carries ABP's global query filters, so the tenant filter applies to the update as well.
   EF Core version is 10.0.9 (pinned by ABP 10.6.1): `ExecuteUpdateAsync` is in `Microsoft.EntityFrameworkCore`
   (`EntityFrameworkQueryableExtensions`, core assembly) and takes an `Action<UpdateSettersBuilder<T>>`; the lambda
   above compiles against that overload. The pre-EF-10 `Expression<Func<SetPropertyCalls<T>, ...>>` overload no longer
   exists — do not look for it.

**Verify**: `dotnet build src/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.csproj` → `0 Warning(s)`, `0 Error(s)`.

#### Step A4: Cache item and `MarkSeenAsync`

In `FeatureAssignmentCache.cs`:

- Add `public DateTime? LastSeenAt { get; set; }` to `FeatureAssignmentCacheItem`; populate it from
  `assignment.LastSeenAt` in the `GetOrAddAsync` factory.
- Add to `IFeatureAssignmentCache`:

  ```csharp
  /// <summary>Records that the subject was just seen, in the cache only (the database write is scheduled separately).</summary>
  Task MarkSeenAsync(Guid featureTrackId, FeatureSubject subject, DateTime seenAt, CancellationToken cancellationToken = default);
  ```

- Implement in `FeatureAssignmentCache`: inside `using (_currentTenant.Change(subject.TenantId))`, `var item = await _cache.GetAsync(key, token: cancellationToken);`
  if `item is null || item.Level is null` return; set `item.LastSeenAt = seenAt`; `await _cache.SetAsync(key, item, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = _options.AssignmentCacheDuration }, token: cancellationToken);`.
  (Re-setting restarts the absolute expiry; that is acceptable — the entry is still invalidated explicitly on every change.)

**Verify**: build Domain → `0 Warning(s)`, `0 Error(s)`.

#### Step A5: Options and resolution option

- `ProgressiveDeliveryOptions.cs`, after `AssignmentCacheDuration`:

  ```csharp
  /// <summary>
  /// Minimum time between two <c>LastSeenAt</c> updates for the same subject and track. The runtime records the
  /// first resolution after this interval elapses (one set-based write per subject per interval, deferred past the
  /// caller's unit of work). <c>null</c> turns last-seen tracking off. Default 15 minutes.
  /// </summary>
  public TimeSpan? AssignmentLastSeenInterval { get; set; } = TimeSpan.FromMinutes(15);
  ```

- `FeatureLevelResolutionOptions.cs`, after `PersistCohortAssignment`:

  ```csharp
  /// <summary>Record the subject as seen on its assignment (throttled). Turn off for read-only inspection paths.</summary>
  public bool RecordLastSeen { get; init; } = true;
  ```

- `ProgressiveDeliveryInspectionAppService.cs:13` becomes
  `new() { PersistCohortAssignment = false, RecordLastSeen = false }`.

**Verify**: build Application project → `0 Warning(s)`, `0 Error(s)`.

#### Step A6: Resolver touch

In `FeatureLevelResolver.cs`:

1. Inject `Volo.Abp.Timing.IClock clock` (field `_clock`).
2. Right after `assigned = cached.Level;` add:

   ```csharp
   if (assigned is not null && options.RecordLastSeen && _options.AssignmentLastSeenInterval is { } interval)
   {
       var now = _clock.Now;
       if (cached.LastSeenAt is null || now - cached.LastSeenAt.Value >= interval)
       {
           await _assignmentCache.MarkSeenAsync(definition.Id, subject, now, cancellationToken);
           await ScheduleLastSeenAsync(definition, subject, now, cancellationToken);
       }
   }
   ```

3. Add next to `PersistCohortAssignmentAsync`:

   ```csharp
   /// <summary>Persists <c>LastSeenAt</c> through the write scheduler. Set-based, so no cache invalidation follows.</summary>
   protected virtual Task ScheduleLastSeenAsync(FeatureTrackDefinitionCacheItem definition, FeatureSubject subject, DateTime seenAt, CancellationToken cancellationToken)
   {
       var trackId = definition.Id;
       return _writeScheduler.ScheduleAsync(
           $"last seen for {subject} on {definition.Name}",
           async (provider, ct) =>
           {
               using (provider.GetRequiredService<ICurrentTenant>().Change(subject.TenantId))
               {
                   await provider.GetRequiredService<IFeatureAssignmentRepository>().TouchAsync(trackId, subject.Type, subject.Id, seenAt, ct);
               }
           },
           cancellationToken);
   }
   ```

4. In `PersistCohortAssignmentAsync`, after `AssignAsync(...)`, add a touch so a brand-new cohort member is "seen" at
   inclusion time (same `provider`, same unit of work; the manager already ran inside the subject's tenant, so wrap the
   touch in `using (provider.GetRequiredService<ICurrentTenant>().Change(subject.TenantId))` as well):
   `await provider.GetRequiredService<IFeatureAssignmentRepository>().TouchAsync(trackId, subject.Type, subject.Id, provider.GetRequiredService<IClock>().Now, ct);`

Update the class XML summary list to mention "throttled last-seen touch (cache first, deferred set-based write)".

**Verify**: Domain tests → `failed: 0`, total still 71 (nothing new yet; existing cohort tests must still pass —
the extra touch runs inside the same scheduled write, so `DeferredWrites.Scheduled` counts are unchanged).

#### Step A7: Snapshot provider (Abstractions contract + Domain implementation)

Create `src/CommunityAbp.ProgressiveDelivery.Abstractions/Telemetry/ProgressiveDeliveryStateSnapshot.cs`:

```csharp
namespace CommunityAbp.ProgressiveDelivery.Telemetry;

/// <summary>Point-in-time state of every track: levels, rollouts and how many subjects sit on each level.</summary>
public sealed record ProgressiveDeliveryStateSnapshot(DateTimeOffset TakenAt, IReadOnlyList<TrackStateSnapshot> Tracks)
{
    public static readonly ProgressiveDeliveryStateSnapshot Empty = new(DateTimeOffset.MinValue, []);
}

public sealed record TrackStateSnapshot(
    string Name,
    int OfficialLevel,
    int HighestAvailableLevel,
    bool IsEnabled,
    IReadOnlyList<RolloutStateSnapshot> Rollouts,
    IReadOnlyList<AssignmentCountSnapshot> Assignments);

/// <summary><paramref name="Status"/> is the <c>FeatureRolloutStatus</c> name (Active, Paused, Completed, Suspended).</summary>
public sealed record RolloutStateSnapshot(int TargetLevel, int PercentageBasisPoints, string Status);

public sealed record AssignmentCountSnapshot(int Level, string SubjectType, long Count);
```

Create `IProgressiveDeliveryStateSnapshotProvider.cs` in the same folder:

```csharp
namespace CommunityAbp.ProgressiveDelivery.Telemetry;

/// <summary>
/// Supplies <see cref="ProgressiveDeliveryStateSnapshot"/> for state gauges. Implemented by the domain layer
/// (host-wide, across all tenants); telemetry packages resolve it from a new service scope and tolerate its absence.
/// </summary>
public interface IProgressiveDeliveryStateSnapshotProvider
{
    Task<ProgressiveDeliveryStateSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}
```

Create `src/CommunityAbp.ProgressiveDelivery.Domain/Telemetry/ProgressiveDeliveryStateSnapshotProvider.cs`
(`ITransientDependency`, injects `IFeatureTrackRepository`, `IFeatureAssignmentRepository`, `ICurrentTenant`,
`IUnitOfWorkManager`). Body: open `using var uow = _unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = false }, requiresNew: true);`
inside `using (_currentTenant.Change(null))`; load `tracks = await _trackRepository.GetListAsync(includeDetails: true, cancellationToken: ct)`;
load `counts = await _assignmentRepository.GetLevelCountsAsync(new FeatureAssignmentFilter { IncludeAllTenants = true }, ct)`;
group counts by `FeatureTrackId`; build one `TrackStateSnapshot` per track (rollouts `r.Status.ToString()`,
assignments ordered by level then subject type); `await uow.CompleteAsync(ct)`; return
`new ProgressiveDeliveryStateSnapshot(DateTimeOffset.UtcNow, list)`. `TakenAt` is only compared against
`DateTimeOffset.UtcNow` for staleness, so do not use `IClock` for it (drop `IClock` from this class's constructor).

**Verify**: build Domain → `0 Warning(s)`, `0 Error(s)`.

#### Step A8: Tests for Part A

Create `test/CommunityAbp.ProgressiveDelivery.Domain.Tests/Assignments/AssignmentLastSeen_Tests.cs`
(`ProgressiveDeliveryDomainTestBase`), tests:

1. `Resolving_An_Assigned_Subject_Records_Last_Seen_Once_Per_Interval`: `AssignAsync(ClaimsTrack, User(UserId), 3)`;
   read `before = await FindAssignmentAsync(...)` and keep `before.LastModificationTime` / `before.ConcurrencyStamp`;
   `scheduledBefore = DeferredWrites.Scheduled`; under `ChangeUser(UserId)` call `ProgressiveDelivery.ResolveAsync(ClaimsTrack)`
   twice; `DeferredWrites.Scheduled.ShouldBe(scheduledBefore + 1)`; `await DeferredWrites.WaitForIdleAsync()`;
   `after = await FindAssignmentAsync(...)`; `after.LastSeenAt.ShouldNotBeNull()`;
   `after.LastModificationTime.ShouldBe(before.LastModificationTime)`; `after.ConcurrencyStamp.ShouldBe(before.ConcurrencyStamp)`.
2. `Last_Seen_Is_Not_Recorded_When_Disabled`: set `GetRequiredService<IOptions<ProgressiveDeliveryOptions>>().Value.AssignmentLastSeenInterval = null`
   **before** the first `ProgressiveDelivery` access in the test. This works because `IOptions<T>.Value` is a singleton
   instance and `FeatureLevelResolver` is transient, copying `options.Value` in its constructor on every resolution.
   Then `AssignAsync(...)`, resolve under `ChangeUser(UserId)`, assert `DeferredWrites.Scheduled` unchanged and
   `LastSeenAt` null after `WaitForIdleAsync()`.
3. `Read_Only_Resolution_Does_Not_Record_Last_Seen`: call `GetRequiredService<IFeatureLevelResolver>().ResolveForSubjectAsync(ClaimsTrack, subject, new FeatureLevelResolutionOptions { RecordLastSeen = false })`;
   assert no scheduled write.
4. `Cohort_Inclusion_Sets_Last_Seen`: copy the start of `Rollout_Cohort_Members_Get_Sticky_Assignment` (rollout to level 2 at 10 000 bp),
   resolve once, `WaitForIdleAsync`, assert `LastSeenAt` not null.
5. `Unassigned_Subjects_Do_Not_Schedule_Writes`: resolve `OtherUserId` on `ClaimsTrack` (no rollout) → `Scheduled` unchanged.

Create `test/CommunityAbp.ProgressiveDelivery.EntityFrameworkCore.Tests/Repositories/FeatureAssignmentRepository_Tests.cs`
(`ProgressiveDeliveryEntityFrameworkCoreTestBase`). Seed inside `WithUnitOfWorkAsync` using
`GetRequiredService<FeatureAssignmentManager>().AssignAsync(track, subject, level, FeatureTransitionType.ManualOverride)`
for: host user `UserId` level 3, host user `OtherUserId` level 1, tenant-A user `HexUserId` (`FeatureSubject.User(HexUserId, TenantA)`) level 2 — all on `ClaimsTrack`. Tests:

1. `Filter_By_Min_Level_And_Exact_Level`: `MinAssignedLevel = 2` → host-only query returns 1 (level 3); `AssignedLevel = 1` → 1.
2. `Host_Query_Includes_Other_Tenants_Only_When_Asked`: without `IncludeAllTenants` count is 2; with it, 3.
3. `Level_Counts_Group_By_Track_Type_And_Level`: `GetLevelCountsAsync(new { FeatureTrackId = track.Id, IncludeAllTenants = true })`
   returns three groups with counts 1/1/1 and the expected levels.
4. `Touch_Sets_LastSeenAt_Without_Changing_Audit_Fields`: `TouchAsync(track.Id, FeatureSubjectTypes.User, ProgressiveDeliveryTestData.UserId.ToString("D"), now)`
   (the subject id parameter is a `string`; `UserId` is a `Guid`) returns `true`. **Re-read in a separate
   `WithUnitOfWorkAsync` call** (a new `DbContext`): `ExecuteUpdateAsync` bypasses the change tracker, so a `FindAsync`
   inside the unit of work that seeded or previously loaded the row returns the stale tracked entity with
   `LastSeenAt == null` and looks like a tenant-filter failure. Then: `LastSeenAt` within a second of `now`,
   `LastModificationTime` unchanged; `GetCountAsync(new FeatureAssignmentFilter { FeatureTrackId = track.Id, SeenSince = now.AddMinutes(-1) })`
   returns 1; touching an unknown subject id returns `false`.
5. `Touch_Respects_Tenant_Filter`: touching tenant-A's row while the current tenant is `null` returns `false`; inside
   `GetRequiredService<ICurrentTenant>().Change(TenantA)` returns `true`.

**Verify**: Domain tests `failed: 0`, total 81 (5 new here + the 5 new EF tests, which also run inside the Domain test host); EF tests `failed: 0`, total 11.

Commit Part A.

### Part B — Contracts, application service, HTTP API

#### Step B1: DTOs

In `FeatureAssignmentContracts.cs`:

- `FeatureAssignmentDto`: add `public DateTime? LastSeenAt { get; set; }` with the XML summary "Last time the runtime
  resolved this assignment (throttled); null if never".
- `GetFeatureAssignmentsInput`: add

  ```csharp
  /// <summary>Exact assigned level.</summary>
  [Range(0, int.MaxValue)]
  public int? AssignedLevel { get; set; }

  /// <summary>Only assignments above the track's official level. Requires <see cref="FeatureTrackId"/>.</summary>
  public bool ExperimentalOnly { get; set; }

  /// <summary>Only assignments seen at or after this instant.</summary>
  public DateTime? SeenSince { get; set; }

  /// <summary>Host callers only: include every tenant's assignments. Ignored for tenant callers.</summary>
  public bool IncludeAllTenants { get; set; }
  ```

- New input + result types:

  ```csharp
  public class GetFeatureAssignmentLevelCountsInput
  {
      /// <summary>Limit to one track; omit for every track.</summary>
      public Guid? FeatureTrackId { get; set; }

      [StringLength(ProgressiveDeliveryConsts.MaxSubjectTypeLength)]
      public string? SubjectType { get; set; }

      public DateTime? SeenSince { get; set; }

      public bool IncludeAllTenants { get; set; }
  }

  public class FeatureTrackAssignmentCountsDto
  {
      public Guid FeatureTrackId { get; set; }
      public string TrackName { get; set; } = default!;
      public string? TrackDisplayName { get; set; }
      public int OfficialLevel { get; set; }
      public int HighestAvailableLevel { get; set; }
      /// <summary>Subjects with any assignment on this track (after filters).</summary>
      public long TotalSubjects { get; set; }
      /// <summary>Subjects assigned above the official level (after filters).</summary>
      public long ExperimentalSubjects { get; set; }
      /// <summary>One entry per level 0..HighestAvailableLevel, zero counts included.</summary>
      public List<FeatureAssignmentLevelCountDto> Levels { get; set; } = [];
  }

  public class FeatureAssignmentLevelCountDto
  {
      public int Level { get; set; }
      public string? Description { get; set; }
      public bool IsExperimental { get; set; }
      public long SubjectCount { get; set; }
  }
  ```

- `IFeatureAssignmentAppService`: add `Task<List<FeatureTrackAssignmentCountsDto>> GetLevelCountsAsync(GetFeatureAssignmentLevelCountsInput input);`
  and extend the interface summary: "level counts require `Assignments.View`".

#### Step B2: App service

In `FeatureAssignmentAppService.cs`:

- Inject `IFeatureTrackRepository _trackRepository` (constructor; keep existing parameters).
- Add `protected virtual async Task<FeatureAssignmentFilter> BuildFilterAsync(GetFeatureAssignmentsInput input)`:
  `MinAssignedLevel` = `track.OfficialLevel + 1` when `input.ExperimentalOnly` (`track = await _trackRepository.GetAsync(input.FeatureTrackId.Value, includeDetails: false)`;
  when `FeatureTrackId` is null throw `new AbpValidationException("FeatureTrackId is required when ExperimentalOnly is set.")`);
  `IncludeAllTenants = input.IncludeAllTenants && CurrentTenant.Id is null`; copy the rest.
- `GetListAsync` uses the filter overloads. Keep the display-name fill.
- `GetLevelCountsAsync`:
  1. `includeAll = input.IncludeAllTenants && CurrentTenant.Id is null`.
  2. Tracks: `input.FeatureTrackId is { } id ? [await _trackRepository.GetAsync(id, includeDetails: true)] : await _trackRepository.GetListAsync(sorting: nameof(FeatureTrack.Name), includeDetails: true)`.
  3. `counts = await _assignmentRepository.GetLevelCountsAsync(new FeatureAssignmentFilter { FeatureTrackId = input.FeatureTrackId, SubjectType = input.SubjectType, SeenSince = input.SeenSince, IncludeAllTenants = includeAll })`.
  4. For each track build the DTO: `Levels` for `0..Math.Max(HighestAvailableLevel, OfficialLevel)` with `Description`
     from `track.Levels`, `IsExperimental = level > OfficialLevel`, `SubjectCount` = sum of matching groups (all subject types);
     `TotalSubjects` = sum; `ExperimentalSubjects` = sum where level > official.

#### Step B3: Controller

In `FeatureAssignmentController.cs` add
`[HttpGet("level-counts")] public Task<List<FeatureTrackAssignmentCountsDto>> GetLevelCountsAsync(GetFeatureAssignmentLevelCountsInput input) => _service.GetLevelCountsAsync(input);`

**Verify**: build HttpApi.Client and Web projects → `0 Warning(s)`, `0 Error(s)`.

#### Step B4: Tests for Part B

Create `test/CommunityAbp.ProgressiveDelivery.Application.Tests/Assignments/FeatureAssignmentAppService_Tests.cs`
(`ProgressiveDeliveryApplicationTestBase`). Use `OverrideAsync` to seed: `UserId` → level 3 (host), `OtherUserId` → level 0 (host),
`HexUserId` in `TenantA` → level 2 (`TenantId = TenantA, UseCurrentTenant = false`). Tests:

1. `Experimental_Only_Hides_Assignments_At_Or_Below_Official`: `GetListAsync(new { FeatureTrackId, ExperimentalOnly = true })` → 1 item, `AssignedLevel == 3`, `SubjectDisplayName` not null (the fake user lookup knows `UserId`).
2. `Experimental_Only_Requires_A_Track`: `Should.ThrowAsync<AbpValidationException>`.
3. `Host_Sees_Other_Tenants_Only_With_IncludeAllTenants`: count 2 without, 3 with; the tenant row carries `TenantId == TenantA`.
4. `Tenant_Caller_Cannot_Include_All_Tenants`: inside `using (GetRequiredService<ICurrentTenant>().Change(ProgressiveDeliveryTestData.TenantA))`
   call `GetListAsync` with `IncludeAllTenants = true` → exactly one item, and it is the TenantA row. No principal change
   is needed: tests run with `AddAlwaysAllowAuthorization()` (`ProgressiveDeliveryTestBaseModule`), and `CurrentTenant.Id`
   is what the app service checks.
5. `Level_Counts_Include_Zero_Levels_And_Experimental_Total`: `GetLevelCountsAsync(new { FeatureTrackId, IncludeAllTenants = true })`
   → one DTO, `Levels.Count == 4`, level 3 count 1, level 2 count 1, level 0 count 1, level 1 count 0, `ExperimentalSubjects == 2`, `TotalSubjects == 3`, `Levels[2].Description == "Caching"`.
6. `Level_Counts_For_All_Tracks_Returns_Every_Track`: no `FeatureTrackId` → exactly 3 DTOs, `TrackName` in this order: `Test.Claims.Loading`, `Test.Disabled`, `Test.PatientSearch` (the Application test host seeds only these; `Code.Checkout` exists only inside `CodeDefinedTrack_Tests`, which seeds it per test).
7. `Seen_Since_Filters_Unseen_Assignments`: `GetListAsync(new { FeatureTrackId, SeenSince = DateTime.Now.AddDays(-1) })` → 0 (overrides are never "seen").

**Verify**: Application tests `failed: 0`, total 52 (7 new here + the 5 new EF tests). Commit Part B.

### Part C — OpenTelemetry state gauges

#### Step C1: Tag names and options

- `ProgressiveDeliveryTagNames.cs`: add `public const string RolloutStatus = Prefix + "rollout_status";` and `public const string TrackEnabled = Prefix + "track_enabled";`.
- `ProgressiveDeliveryOpenTelemetryOptions.cs`: add

  ```csharp
  /// <summary>
  /// How often the state gauges (<c>progressive_delivery.assignment.subjects</c>, <c>progressive_delivery.rollout.percentage</c>,
  /// <c>progressive_delivery.track.official_level</c>) refresh their snapshot from the database. Refresh runs in the
  /// background after a collection finds the snapshot stale; the first collection after startup reports nothing.
  /// <c>null</c> disables the gauges. Default 60 seconds.
  /// </summary>
  public TimeSpan? StateMetricsRefreshInterval { get; set; } = TimeSpan.FromSeconds(60);
  ```

#### Step C2: `ProgressiveDeliveryStateMetrics`

Create `src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryStateMetrics.cs` — a `public sealed class
ProgressiveDeliveryStateMetrics : IDisposable` registered as a singleton. Constructor:
`(IServiceScopeFactory scopeFactory, IOptions<ProgressiveDeliveryOpenTelemetryOptions> options, ILogger<ProgressiveDeliveryStateMetrics> logger)`.

**Own a `Meter` per instance — do not use the static `ProgressiveDeliveryInstrumentation.Meter`.** Observable
instruments cannot be removed from a `Meter` individually, and every ABP application (each test builds a fresh one)
would otherwise pile three more gauges onto the process-wide static meter: callbacks from disposed containers would
keep firing, and tests would see other tests' snapshots. Create
`Meter = new Meter(ProgressiveDeliveryInstrumentation.MeterName, ProgressiveDeliveryInstrumentation.Version)` in the
constructor (same name, so `AddMeter(MeterName)` on the host's `MeterProviderBuilder` exports it exactly like the
counters), expose it as `public Meter Meter { get; }`, and `Dispose()` it in `Dispose()` (which the DI container calls
when the application shuts down). Expose the instruments as public read-only properties
(`AssignmentSubjects`, `RolloutPercentage`, `OfficialLevel`; `null` when disabled) so tests can filter by reference.

Behaviour:

- Field `private volatile ProgressiveDeliveryStateSnapshot _snapshot = ProgressiveDeliveryStateSnapshot.Empty;`, `private int _refreshing;`, `private bool _providerMissingLogged;`, `private bool _disposed;`.
- If `options.StateMetricsRefreshInterval is null`, create no instruments (`Enabled => false`).
- Otherwise create three observable gauges on the instance's `Meter` (`Meter.CreateObservableGauge<long>(name, observeValues, unit, description)` where `observeValues` is `Func<IEnumerable<Measurement<long>>>`):
  - `progressive_delivery.assignment.subjects` (`ObservableGauge<long>`, unit `{subject}`, description "Subjects with a sticky assignment, per track, level and subject type (all tenants).") — one `Measurement<long>` per `AssignmentCountSnapshot` with tags `Track`, `Level`, `OfficialLevel`, `Experimental` (`level > official`), `SubjectType`.
  - `progressive_delivery.rollout.percentage` (`ObservableGauge<double>`, unit `%`) — one measurement per rollout, value `PercentageBasisPoints / 100.0`, tags `Track`, `Level` (= target level), `RolloutStatus`.
  - `progressive_delivery.track.official_level` (`ObservableGauge<long>`, unit `{level}`) — one per track, tags `Track`, `TrackEnabled`, `HighestAvailableLevel`.
- Each observe callback first calls `EnsureFresh()`: if `!_disposed` and `DateTimeOffset.UtcNow - _snapshot.TakenAt >= interval` and `Interlocked.CompareExchange(ref _refreshing, 1, 0) == 0`, start `_ = Task.Run(RefreshAsync)`. Then it enumerates the **current** `_snapshot` (never awaits). After `Dispose()` the callbacks return nothing and never schedule a refresh.
- Build measurements as `new Measurement<long>(value, new KeyValuePair<string, object?>(ProgressiveDeliveryTagNames.Track, track.Name), ...)` (the `params` tag overload).
- `public async Task RefreshAsync(CancellationToken cancellationToken = default)`: `using var scope = _scopeFactory.CreateScope(); var provider = scope.ServiceProvider.GetService<IProgressiveDeliveryStateSnapshotProvider>();` if null → log a warning once ("State gauges are registered but no IProgressiveDeliveryStateSnapshotProvider is available; add the Domain module.") and return; else `_snapshot = await provider.GetSnapshotAsync(cancellationToken)`; wrap in try/catch logging `LogError(ex, "Refreshing progressive delivery state metrics failed.")`; `finally { Volatile.Write(ref _refreshing, 0); }`.
  `RefreshAsync` is public so tests (and hosts that want a warm first collection) can call it directly.

#### Step C3: Registration

- `ProgressiveDeliveryOpenTelemetryExtensions.AddProgressiveDeliveryOpenTelemetry`: add `services.TryAddSingleton<ProgressiveDeliveryStateMetrics>();`
  and update the XML doc: "Resolve `ProgressiveDeliveryStateMetrics` once at startup (the ABP module does this) so the state gauges are created before the first collection."
- `ProgressiveDeliveryOpenTelemetryModule`: add
  `public override void OnApplicationInitialization(ApplicationInitializationContext context) => context.ServiceProvider.GetRequiredService<ProgressiveDeliveryStateMetrics>();`
  (creates the instruments eagerly; the first refresh happens on the first collection).
- `ProgressiveDeliveryInstrumentation.cs`: add the three instrument **name** constants
  (`AssignmentSubjectsGaugeName`, `RolloutPercentageGaugeName`, `OfficialLevelGaugeName`) so tests and docs reference constants.

**Verify**: build Domain tests project (`dotnet build test/CommunityAbp.ProgressiveDelivery.Domain.Tests/CommunityAbp.ProgressiveDelivery.Domain.Tests.csproj`) → `0 Warning(s)`, `0 Error(s)`.

#### Step C4: Tests for Part C

Create `test/CommunityAbp.ProgressiveDelivery.Domain.Tests/Telemetry/StateMetrics_Tests.cs` (`ProgressiveDeliveryDomainTestBase`):

Listener setup for both tests — **filter by instrument reference, not by meter name.** Tests run in parallel and
every test's ABP application owns its own `ProgressiveDeliveryStateMetrics` with its own `Meter` of the same name, so
a name-based `InstrumentPublished` filter would also enable other tests' gauges:

```csharp
var metrics = GetRequiredService<ProgressiveDeliveryStateMetrics>();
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
```

(`Record` collects `(instrument.Name, value, tags-as-dictionary)` exactly as `OpenTelemetry_Tests.Record` does — copy it.)

1. `Gauges_Report_Assignments_Rollouts_And_Official_Levels_Across_Tenants`: assign `UserId` → 3 and `FeatureSubject.User(HexUserId, TenantA)` → 2 on `ClaimsTrack`; start a rollout to level 2 at 2 500 bp (`TrackManager.StartRolloutAsync` inside `WithUnitOfWorkAsync`);
   `await metrics.RefreshAsync();` then the listener block above;
   assert: a `progressive_delivery.assignment.subjects` measurement with `Track == ClaimsTrack`, `Level == 3`, `SubjectType == "User"`, value 1 and `Experimental == true`; another with `Level == 2`, value 1 (the tenant-A row — proves the snapshot crosses tenants);
   a `progressive_delivery.rollout.percentage` measurement for level 2 with value `25.0` and `RolloutStatus == "Active"`;
   a `progressive_delivery.track.official_level` measurement for `ClaimsTrack` with value 1.
2. `Gauges_Report_Nothing_Before_First_Refresh`: the listener block above **without** calling `RefreshAsync` → zero recorded measurements (the callback schedules a background refresh but enumerates the empty snapshot). Do not add a delay; the assertion is about the synchronous enumeration only.

**Verify**: Domain tests `failed: 0`, total 83. Commit Part C.

### Part D — Admin UI

#### Step D1: Localisation

Add to `en.json` (anywhere inside `texts`, keep valid JSON):

```json
"RolloutStatus": "Rollout status",
"LevelCountsIntro": "Subjects with a sticky assignment per level. Counts respect the filters below.",
"SubjectsOnLevel": "{0} subjects",
"ExperimentalSubjects": "Experimental subjects",
"KpiExperimentalSubjects": "subjects assigned above official, across all tracks",
"LastSeen": "Last seen",
"Never": "never",
"LevelFilter": "Level",
"AllLevels": "All levels",
"ExperimentalOnly": "Experimental only",
"SeenWithin": "Seen within",
"AnyTime": "Any time",
"Last15Minutes": "15 minutes",
"LastHour": "1 hour",
"Last24Hours": "24 hours",
"Last7Days": "7 days",
"AllTenants": "All tenants"
```

#### Step D2: `Detail.cshtml`

Replace the assignments tab body with: the intro row (unchanged), then a **filter bar** and a **level-count strip**, then the table:

```cshtml
<div class="d-flex flex-wrap gap-2 align-items-center mb-3" id="AssignmentFilters">
    <label class="small text-muted mb-0" for="AssignmentLevelFilter">@L["LevelFilter"]</label>
    <select id="AssignmentLevelFilter" class="form-select form-select-sm" style="width: auto">
        <option value="experimental" selected>@L["ExperimentalOnly"]</option>
        <option value="">@L["AllLevels"]</option>
        @for (var level = 0; level <= Math.Max(track.HighestAvailableLevel, track.OfficialLevel); level++)
        {
            <option value="@level">@L["Level"] @level</option>
        }
    </select>
    <label class="small text-muted mb-0" for="AssignmentSeenFilter">@L["SeenWithin"]</label>
    <select id="AssignmentSeenFilter" class="form-select form-select-sm" style="width: auto">
        <option value="" selected>@L["AnyTime"]</option>
        <option value="15">@L["Last15Minutes"]</option>
        <option value="60">@L["LastHour"]</option>
        <option value="1440">@L["Last24Hours"]</option>
        <option value="10080">@L["Last7Days"]</option>
    </select>
    @if (CurrentTenant.Id is null)
    {
        <div class="form-check form-check-inline mb-0">
            <input class="form-check-input" type="checkbox" id="AssignmentAllTenants" checked />
            <label class="form-check-label small" for="AssignmentAllTenants">@L["AllTenants"]</label>
        </div>
    }
</div>
<p class="text-muted small mb-2">@L["LevelCountsIntro"]</p>
<div id="AssignmentLevelCounts" class="pd-level-counts mb-3"></div>
<abp-table striped-rows="true" id="AssignmentsTable"></abp-table>
```

`CurrentTenant`: `Pages/_ViewImports.cshtml` injects only `L`, `PageLayout` and `AuthorizationService`, so add
`@inject Volo.Abp.MultiTenancy.ICurrentTenant CurrentTenant` at the top of `Detail.cshtml` (after `@model`).

#### Step D3: `detail.js`

Inside the `if ($('#AssignmentsTable').length)` block:

- Add `function assignmentFilter() { ... }` returning `{ featureTrackId: trackId, experimentalOnly, assignedLevel, seenSince, includeAllTenants }` from the controls: level select value `'experimental'` → `experimentalOnly: true`; numeric → `assignedLevel`; empty → neither. Seen select minutes → `seenSince: luxon.DateTime.now().minus({ minutes: n }).toISO()` or omitted. `includeAllTenants: $('#AssignmentAllTenants').is(':checked')` (false when the checkbox is absent).
- Change the DataTable ajax data function to `return assignmentFilter();`.
- Add a column after `AssignedLevel`: `{ title: l('LastSeen'), data: 'lastSeenAt', render: function (d) { return d ? relative(d) : '<span class="text-muted">' + l('Never') + '</span>'; } }`.
- Add `function renderLevelCounts()` calling `assignmentService.getLevelCounts({ featureTrackId: trackId, seenSince: f.seenSince, includeAllTenants: f.includeAllTenants })` and rendering, for the single returned track, one `<div class="pd-level-count">` per level:
  `<span class="pd-pill pd-pill-{tone}">{level}</span><div class="pd-kpi-value">{subjectCount}</div><div class="pd-kpi-meta">{esc(description)}</div>` where tone is `official` / `experimental` / `muted` exactly as the level column computes it; add class `pd-level-count-active` when the level filter selects that level. Clicking a level card sets `#AssignmentLevelFilter` to that level and triggers `change`.
- On `change` of any filter control: `renderLevelCounts(); assignmentsTable.ajax.reload();`. Call `renderLevelCounts()` once on load.
- `overrideModal.onResult` and the reset action: also call `renderLevelCounts()` after `assignmentsTable.ajax.reload()`.

#### Step D4: CSS

Append to `progressive-delivery.css`:

```css
.pd-level-counts { display: flex; flex-wrap: wrap; gap: .75rem; }
.pd-level-count { min-width: 7.5rem; padding: .6rem .8rem; border: 1px solid var(--bs-border-color); border-radius: var(--bs-border-radius); cursor: pointer; }
.pd-level-count:hover, .pd-level-count-active { border-color: var(--bs-primary); }
.pd-level-count .pd-kpi-value { font-size: 1.4rem; }
```

#### Step D5: Overview KPI

- `Index.cshtml.cs`: inject `IFeatureAssignmentAppService`. `ProgressiveDeliveryPageModel` derives from ABP's
  `AbpPageModel`, which already exposes `AuthorizationService` and `CurrentTenant` — use those, inject nothing else.
  Add `public long? ExperimentalSubjectCount { get; private set; }`; in `OnGetAsync`, when
  `await AuthorizationService.IsGrantedAsync(ProgressiveDeliveryPermissions.Assignments.View)` is true, call
  `GetLevelCountsAsync(new GetFeatureAssignmentLevelCountsInput { IncludeAllTenants = CurrentTenant.Id is null })` and sum `ExperimentalSubjects`.
- `Index.cshtml`: add a fourth `<abp-column size-md="_3">` card after the "Experimental levels" card, rendered only when
  `Model.ExperimentalSubjectCount is not null`: label `@L["ExperimentalSubjects"]`, value `@Model.ExperimentalSubjectCount`, meta `@L["KpiExperimentalSubjects"]`, and give the value element `id="ExperimentalSubjectsKpi"`.

#### Step D6: Web tests

In `Pages_Tests.cs`:

- Extend `Track_Detail_Renders_Level_Line_Levels_And_Tabs` with `html.ShouldContain("AssignmentLevelFilter"); html.ShouldContain("AssignmentSeenFilter"); html.ShouldContain("AssignmentLevelCounts"); html.ShouldContain("AssignmentAllTenants");`
  (the test principal is host).
- Extend `Tracks_Index_Renders_Kpis_And_Table` with `html.ShouldContain("ExperimentalSubjectsKpi");`.
- New test `Tracks_Index_Counts_Experimental_Subjects`: override `UserId` to level 3 on `ClaimsTrack` through `IFeatureAssignmentAppService`, fetch the index page, assert the HTML contains `id="ExperimentalSubjectsKpi">1<` (adjust to the exact markup you emit; the point is the number 1 appears inside that element).

**Verify**: Web tests `failed: 0`, total 21 (1 new here + the 5 new EF tests). AspNetCore tests `failed: 0`, total 19 (the 5 EF tests only). Commit Part D.

### Part E — Documentation and ADR

- `README.md` §"Telemetry": after the metrics list add a paragraph "State gauges" naming the three gauges, their tags,
  `StateMetricsRefreshInterval`, and that they are host-wide (all tenants) snapshots refreshed in the background.
- `README.md` §"Admin and support UI": in the table row for Track detail, mention "rollout status (per-level subject counts, experimental users by name, last seen)";
  after "Finding subjects without pasting ids" add a subsection "### Monitoring a rollout" with: the default experimental-only
  listing, the "Seen within" filter and what `LastSeenAt` means (throttled by `AssignmentLastSeenInterval`, never changes "last change"),
  the host-only "All tenants" switch, the two API calls (`GET api/progressive-delivery/assignments?featureTrackId=…&experimentalOnly=true&seenSince=…&includeAllTenants=true`
  and `GET api/progressive-delivery/assignments/level-counts?featureTrackId=…`), and the caveat that hosts with `PersistRolloutAssignments = false` see nothing here.
- `docs/database.md` §"Tables": add the `(FeatureTrackId, AssignedLevel, LastSeenAt)` index to the `PdFeatureAssignments` row and a paragraph:
  "`PdFeatureAssignments.LastSeenAt` (nullable datetime) records the throttled last resolution; **upgrading hosts must add a migration** (e.g. `dotnet ef migrations add AddFeatureAssignmentLastSeenAt`). It is written with a set-based `UPDATE`, so it never bumps `LastModificationTime` or `ConcurrencyStamp`."
- Create `docs/adr/0009-throttled-last-seen-not-request-telemetry.md`: Status Accepted; Context (operators need "currently using", ADR 0006 forbids per-execution rows);
  Decision (one nullable column on the assignment, throttled by interval via the distributed cache, set-based write through the write scheduler, excluded for inspection, state gauges fed by background snapshots rather than hot-path instruments);
  Consequences (resolution precision equals the interval; a touch can be lost if the deferred write fails — the next interval repairs it; concurrent nodes may both touch once per interval, harmless; disabling via `AssignmentLastSeenInterval = null`).

**Verify**: `git diff --stat` shows only in-scope files. Commit Part E.

## Test plan

Summarised from the parts above (all TUnit, `using TUnit.Core;`, Shouldly assertions):

Notation: where a test description writes `new { FeatureTrackId, ExperimentalOnly = true }` it is shorthand for the
concrete input type of the method being called (`FeatureAssignmentFilter` for repository calls,
`GetFeatureAssignmentsInput` for `GetListAsync`, `GetFeatureAssignmentLevelCountsInput` for `GetLevelCountsAsync`).

- Domain: `AssignmentLastSeen_Tests` (5), `StateMetrics_Tests` (2), plus the 5 EF tests below → Domain total 83.
- EF: `FeatureAssignmentRepository_Tests` (5) → EF total 11. **The EF test assembly is referenced by every other test project, so these 5 also run (and count) in Domain, Application, AspNetCore and Web.**
- Application: `FeatureAssignmentAppService_Tests` (7) + 5 EF → Application total 52.
- Web: 1 new + 2 extended + 5 EF → Web total 21.
- AspNetCore: no new tests of its own; 5 EF → total 19.

## Done criteria

Machine-checkable. ALL must hold:

- [ ] `dotnet build src/CommunityAbp.ProgressiveDelivery.Web/CommunityAbp.ProgressiveDelivery.Web.csproj` and `dotnet build src/CommunityAbp.ProgressiveDelivery.HttpApi.Client/CommunityAbp.ProgressiveDelivery.HttpApi.Client.csproj` → `0 Warning(s)`, `0 Error(s)`
- [ ] Domain tests: `failed: 0`, `total: 83`
- [ ] EF tests: `failed: 0`, `total: 11`
- [ ] Application tests: `failed: 0`, `total: 52`
- [ ] AspNetCore tests: `failed: 0`, `total: 19`
- [ ] Web tests: `failed: 0`, `total: 21`
- [ ] `grep -n "LastSeenAt" src/CommunityAbp.ProgressiveDelivery.Domain/Assignments/FeatureAssignment.cs` → 1 property, **no** public setter or `SetLastSeen` method
- [ ] `grep -rn "ExecuteUpdateAsync" src/ --include=*.cs` → exactly one match in code, in `EfCoreFeatureAssignmentRepository.cs` (do not mention the method name in XML comments elsewhere; say "set-based update")
- [ ] `grep -rn "SubjectId" src/CommunityAbp.ProgressiveDelivery.OpenTelemetry/ProgressiveDeliveryStateMetrics.cs` → no matches (gauges never tag subject ids)
- [ ] `grep -n "RecordLastSeen = false" src/CommunityAbp.ProgressiveDelivery.Application/Inspection/ProgressiveDeliveryInspectionAppService.cs` → 1 match
- [ ] `grep -n "level-counts" src/CommunityAbp.ProgressiveDelivery.HttpApi/Controllers/FeatureAssignmentController.cs` → 1 match
- [ ] `docs/adr/0009-throttled-last-seen-not-request-telemetry.md` exists; `docs/database.md` mentions `AddFeatureAssignmentLastSeenAt`
- [ ] No files outside the in-scope list are modified (`git status`)
- [ ] `plans/README.md` status row updated

## STOP conditions

Stop and report back (do not improvise) if:

- The code at the locations in "Current state" doesn't match the excerpts (drift since `6ef7151`).
- `ExecuteUpdateAsync` is rejected by the SQLite provider in tests or does not honour the tenant query filter (test `Touch_Respects_Tenant_Filter` fails after one honest fix attempt) — the design depends on both.
- `IDistributedCache<FeatureAssignmentCacheItem, string>.SetAsync` is not available with the expected signature.
- `MeterListener.RecordObservableInstruments()` in `StateMetrics_Tests` does not invoke the gauge callbacks even though `InstrumentPublished` enabled the three instruments by reference (would indicate the listener was started before the instruments existed, or that `ProgressiveDeliveryStateMetrics` was resolved from a different container than the test's).
- `StateMetrics_Tests` is flaky when the whole Domain test project runs in parallel but passes alone: report it rather than adding `[NotInParallel]` — the per-instance `Meter` and reference filtering are supposed to make parallel runs safe, so flakiness means the design was not implemented as specified.
- The assignments DataTable cannot pass extra query parameters through `abp.libs.datatables.createAjax` (it can today — the data function already returns `{ featureTrackId }`; stop only if `experimentalOnly`/`seenSince` do not reach the server in the Web test host).
- A step's verification fails twice after a reasonable fix attempt.
- The fix appears to require touching an out-of-scope file.

## Maintenance notes

- **Hosts must migrate**: one nullable column plus one index on `PdFeatureAssignments`. Release notes must say so (as `IsDefinedInCode` did).
- The touch path is the only writer of `LastSeenAt`. If someone later adds an entity mutator, the audit fields will start moving on every interval and the UI's "Last change" column becomes meaningless — reviewers should reject that.
- `MarkSeenAsync` re-sets the cache entry with a fresh absolute expiry. If `AssignmentCacheDuration` is ever made shorter than `AssignmentLastSeenInterval`, touches become more frequent (bounded by cache lifetime, still never per request).
- Observable gauges report the last snapshot; with the default 60 s interval the numbers lag by up to two collection cycles. If a host wants exact-at-collection numbers, call `ProgressiveDeliveryStateMetrics.RefreshAsync()` from its own scheduler.
- The snapshot query is `GROUP BY (FeatureTrackId, SubjectType, AssignedLevel)` over all tenants on the new index; at millions of assignments consider raising `StateMetricsRefreshInterval`.
- **Deferred, on purpose**: a `progressive_delivery.resolution.count` counter (with a `source` tag official/assigned/cohort/constrained) would need a new `IProgressiveDeliveryTelemetry` member; the execution counters already carry level tags for every execution, so it was left out. The performance-aware `IRolloutPolicy` (feeding `RolloutObservations` from these metrics) remains a roadmap item and is a natural follow-up: the level-count snapshot gives it the "subjects per level" input it lacks today.
- Reviewer focus: tenant handling in `FeatureAssignmentAppService.BuildFilterAsync` and `GetLevelCountsAsync` (the only place the host check lives), and that `TouchAsync` is always called inside `CurrentTenant.Change(subject.TenantId)`.
