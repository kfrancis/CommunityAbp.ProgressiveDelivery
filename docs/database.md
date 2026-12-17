# Database setup

ABP modules do not ship EF Core migrations; the host application owns its database and generates migrations that
include module entities. Follow the standard ABP pattern:

1. Reference `CommunityAbp.ProgressiveDelivery.EntityFrameworkCore` from your `*.EntityFrameworkCore` project and add
   `[DependsOn(typeof(ProgressiveDeliveryEntityFrameworkCoreModule))]` to its module.
2. In your host `DbContext`:

   ```csharp
   protected override void OnModelCreating(ModelBuilder builder)
   {
       base.OnModelCreating(builder);
       builder.ConfigureProgressiveDelivery();
   }
   ```

   If the host `DbContext` should also serve the module's repositories (single database), register it as the
   implementation of `IProgressiveDeliveryDbContext`:

   ```csharp
   context.Services.AddAbpDbContext<MyDbContext>(options =>
   {
       options.ReplaceDbContext<IProgressiveDeliveryDbContext>();
   });
   ```

3. Add a migration in the host: `dotnet ef migrations add AddProgressiveDelivery`.

## Tables

Prefix and schema come from `ProgressiveDeliveryDbProperties.DbTablePrefix` (`Pd`) and `DbSchema` (`null`).

| Table                  | Key indexes / constraints |
|------------------------|---------------------------|
| `PdFeatureTracks`      | unique `Name` |
| `PdFeatureLevels`      | unique `(FeatureTrackId, Level)`; cascade delete from track |
| `PdFeatureRollouts`    | unique `(FeatureTrackId, TargetLevel)`; cascade delete from track |
| `PdFeatureAssignments` | unique `(TenantId, FeatureTrackId, SubjectType, SubjectId)`; `(TenantId, SubjectType, SubjectId)`; `(FeatureTrackId, AssignedLevel, LastSeenAt)` |
| `PdFeatureTransitions` | `(FeatureTrackId, CreationTime)`, `(TenantId, SubjectType, SubjectId, CreationTime)`, `(TenantId, TrackName, CreationTime)`; no FK to track so history survives deletion |

`PdFeatureTracks.IsDefinedInCode` (`bit`/`bool`, not null, default `false`) marks tracks whose definition comes from
`ProgressiveDeliveryOptions.Tracks`; **upgrading hosts must add a migration**
(e.g. `dotnet ef migrations add AddFeatureTrackIsDefinedInCode`); existing rows become admin-managed until the next
seed adopts the ones still defined in code.

`PdFeatureAssignments.LastSeenAt` (nullable `datetime`) records the throttled last resolution of an assignment;
**upgrading hosts must add a migration** (e.g. `dotnet ef migrations add AddFeatureAssignmentLastSeenAt`), which also
creates the `(FeatureTrackId, AssignedLevel, LastSeenAt)` index. It is written with a set-based `UPDATE`, so it never
bumps `LastModificationTime` or `ConcurrencyStamp`. See [ADR 0009](adr/0009-throttled-last-seen-not-request-telemetry.md).

### Subject type and id casing

`SubjectType` and `SubjectId` are compared ordinally by the library (repository lookups, cache keys, rollout
hashing), so the stored value must not depend on how a caller typed it. Every value is canonicalised by
`FeatureSubject.NormalizeType` / `FeatureSubject.NormalizeId` before it is written or queried:

- surrounding whitespace is trimmed;
- well-known types (`User`, `Tenant`, `Client`, `Anonymous`) are matched case-insensitively and stored as the constant;
- GUID ids (`D`, `B` or `P` format, any casing) are stored as lower-case `D` format, the same as
  `FeatureSubject.User(Guid)`. Other ids, and custom types, are opaque and case-sensitive.

Rows written by versions before this rule (for example an admin override entered with an upper-case GUID) are not
rewritten automatically. On a case-sensitive database they are invisible to the runtime; on SQL Server's default
case-insensitive collation they still match. To repair them, lower-case GUID subject ids in `PdFeatureAssignments`
and `PdFeatureTransitions` (deleting any assignment row that would then duplicate an existing lower-case one).

## Connection string

The module uses the `ProgressiveDelivery` connection string name and falls back to `Default`.

## Seeding

`ProgressiveDeliveryOptions.Tracks` definitions are applied by `ProgressiveDeliveryDataSeedContributor` whenever
`IDataSeeder.SeedAsync()` runs (the ABP `DbMigrator` does this). Definitions are validated at startup (duplicate,
non-contiguous or negative level numbers, or an out-of-range `InitialOfficialLevel`, throw before anything is
written). A missing track is created; an existing, unmarked track with the same name is adopted
(`IsDefinedInCode = true`). Re-seeding upserts the definition — display name, description, and level fields — and
only writes and notifies when something actually changed (the cached definition is dropped on every seed, so a
restart never keeps a stale cache entry); missing higher levels are appended; a level present in the
database but absent from code is kept, with a warning. Operational state (official level, enabled, rollouts,
assignments) is never changed after creation. Tracks previously defined in code but removed from `options.Tracks`
are retired (`IsDefinedInCode = false`, with a warning), never deleted; an empty `options.Tracks` retires nothing.
Seeding is host-only (tenant seeding is a no-op).
