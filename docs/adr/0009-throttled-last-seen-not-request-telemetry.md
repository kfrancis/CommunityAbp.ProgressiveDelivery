# ADR 0009: Throttled last-seen on assignments, not request telemetry in SQL

## Status
Accepted

## Context
Operators running a rollout need to know which subjects are on the experimental levels and whether they are still
using them. A sticky assignment proves a subject was placed on a level, not that it is currently active. ADR 0006
rules out per-execution rows in SQL, so "currently using" cannot be answered by recording every resolution.

## Decision
- Add one nullable `LastSeenAt` column to `FeatureAssignment`, one row per subject and track.
- Throttle writes by `ProgressiveDeliveryOptions.AssignmentLastSeenInterval` (default 15 minutes; `null` disables).
  The throttle uses the distributed assignment cache: the cache entry is updated first, so concurrent requests for
  the same subject do not each schedule a write.
- Persist with a set-based update through `IProgressiveDeliveryWriteScheduler` (ADR 0007), outside the caller's unit
  of work. The update bypasses the change tracker, so it does not touch `LastModificationTime`, the concurrency
  stamp, audit logging or entity-changed events (and therefore does not invalidate the cache on other nodes).
- Read-only inspection never records last-seen (`FeatureLevelResolutionOptions.RecordLastSeen = false`).
- State ("how many subjects per level", "rollout percentage") is exported as observable OpenTelemetry gauges fed by a
  background-refreshed snapshot, not by hot-path instruments or new SQL on the execution path.

## Consequences
- Last-seen precision equals the interval; it answers "active recently", not "when exactly".
- A touch can be lost if the deferred write fails; the next interval repairs it.
- Several nodes may each touch once per interval for the same subject. This is harmless.
- Hosts must add a migration for the new column and index.
- The execution hot path gains no SQL: at most one deferred write per subject per interval.
- Tag cardinality of the gauges is bounded by tracks, levels and subject types; subject ids are never tags.
