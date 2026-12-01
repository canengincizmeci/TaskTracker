# Independent Analytics Worker

The worker is a standalone .NET process. Supply `ConnectionStrings__AnalyticsSource` and `ConnectionStrings__AnalyticsTarget` through the runtime's secret store or environment. Dedicate one analytics database to each source. The source role needs to read the outbox and consent provenance and update the outbox processing columns. When retention is enabled, it also needs `DELETE` on the outbox and `SELECT ("EventId")` on `AnalyticsOutboxIdentities`. The target role needs access to the `analytics` schema and DML on its tables.

Apply the source EF migration as part of the operational schema setup. Apply [001_analytics_events.sql](Sql/001_analytics_events.sql) to the separate analytics database using a schema owner. Start the worker with `dotnet run --project TaskTracker.Analytics.Worker`. Schema changes are managed explicitly.

Set worker options with the `AnalyticsWorker__` prefix.

| Option | Default | Behavior |
|---|---:|---|
| `BatchSize` | 32 | Maximum events claimed in one poll. |
| `Concurrency` | 4 | Maximum groups active at a time. Events for a task run in chunks of up to eight. |
| `LeaseSeconds`, `ProcessingTimeoutSeconds` | 90, 30 | The processing deadline must be shorter than the lease. The worker renews queued and active leases roughly every third of a lease interval. |
| `SourcePoolSize`, `TargetPoolSize` | 12, 12 | Leave at least three source and two target connections above concurrency for housekeeping and health checks. |
| `RecoveryIntervalSeconds` | 5 | Initial target probe interval, with exponential backoff and jitter up to the retry cap or initial interval, whichever is higher. |
| `BaseRetrySeconds`, `MaxRetrySeconds`, `MaxAttempts` | 2, 300, 8 | Retry settings for event-level transient failures and backoff for source polling failures. |
| `PollMilliseconds` | 1000 | Idle poll and circuit probe resolution. |
| `ShutdownGraceSeconds` | 20 | Grace period for active groups. Target commits have a separate, bounded source settlement window. |
| `ConsentWaitHours` | 168 | Maximum initial collaborative consent wait. |
| `DeliveredRetentionDays`, `SuppressedRetentionDays` | 30, 30 | Age since settlement. Set either to zero to disable that category. |
| `CleanupBatchSize`, `CleanupIntervalSeconds` | 250, 60 | Maximum rows and interval for a retention pass. |

- `/health/live` checks that the process is serving, independently of database availability. `/health/ready` reports source and target readiness and whether a failed withdrawal needs attention. `/metrics` reports pending, held, processing and failed counts, oldest pending age, delivery rate and lag, retry count, circuit state and cleanup totals and timestamp. The default address is `http://127.0.0.1:9187` and can be changed with `AnalyticsWorker__HealthUrl`.
- The target circuit runs a single half-open probe after startup or a cooldown. An open circuit pauses new claims. In-flight target connection failures release owned rows to pending and refund the claim attempt. Uncertain settlements recover by lease expiry. Source connection failures use independent polling backoff. A target schema or permission error requires operator repair and pauses claims when detected. Malformed events and permanent row-level data errors go to `failed`.
- Each normal group uses a fresh source snapshot under the target task lock. The target writes eligible receipts, payloads and links in one parameterized statement. The source settles completed claims in bulk and uses the per-task wake-up lock for holds. Purges are processed first within a claim. SIGTERM stops claims and drains active groups up to the grace period. Unfinished leases can be recovered on restart.
- Claims use PostgreSQL time, `FOR UPDATE SKIP LOCKED`, and a per-claim token. The source transaction ends before delivery. Explicit data delivery failures receive capped exponential backoff and end in the source outbox's `failed` state. An expired lease has an uncertain outcome and remains eligible for replay. Transient withdrawal, task-deletion, participant-removal, and workspace-scope invalidation failures continue with capped backoff. Invalid provenance or an unsupported schema requires operator review.
- The worker and API export use the same contributor rules. An invitation alone adds no contributor. Events involving a non-contributing invitee are evaluated individually, so rejection or cancellation preserves the task's consented history.
- Once the owner has granted `1.0` consent, events awaiting first-time collaborative grants stay in the source outbox as `awaiting_consent`. This applies to the whole task when a contributor's grant is missing and to the affected invitation events when only an invitee's grant is missing. A consent change, invitation response, participant or member removal, or task deletion wakes held rows. If consent is still missing when a row is checked at its `ConsentWaitHours` deadline, the worker settles the row as `suppressed`.
- Delivery and purge for a task are serialized by a transaction-scoped lock in Analytics. Withdrawal, task soft-deletion, contributor removal, and workspace scope invalidation create a purge receipt and remove payloads and object links through that event's source sequence. A delayed purge therefore preserves events from a restored consent period. Payload and receipt insertion are atomic, and receipts survive purges for idempotent replay.
- The first owner grant covers same-command creation events. Initial collaborative grants can release held events while their originating consent period is valid. A withdrawal ends that period. After re-grant, the worker checks the current grant's source sequence and timestamp and excludes events recorded before it, including during the revoked interval. Membership and contributor removals also end the previous access period. Source consent is evaluated from a consistent snapshot, and consent wake-ups and lease settlement share a per-task source lock.
- Task planning events include the original UTC deadline, the captured offset in minutes, planned calendar days and duration, visibility and text lengths. The source migration fills those fields for existing snapshot events from the immutable snapshots.

## Outbox retention

The source worker deletes aged `delivered` and `suppressed` payload rows in small, indexed transactions with `SKIP LOCKED`. Pending, processing, awaiting-consent and failed rows stay in the outbox. Consent grants and withdrawals, scope changes, participant removals, task deletion and invitation responses are retained because delivery eligibility and wake-up checks read those rows. Domain provenance remains in the source domain tables.

The `AddAnalyticsWorkerRetention` migration creates a source identity registry. Outbox inserts reserve their domain key and `EventId` in the same transaction. The worker only removes payload rows with a registered identity. The registry stores keys and IDs, while target receipts retain delivered IDs and revocation fences. These minimal records have no automatic expiry. Target data is removed by consent purges under the same task lock used for delivery.

The migration backfills existing identities while blocking concurrent outbox writes. For a large outbox, measure the backfill and index creation in a rehearsal database before scheduling the migration. After retention has removed rows, this migration's downgrade is blocked to preserve replay protection. To keep the option of a schema downgrade during rollout, disable both retention categories before starting the worker. Before any downgrade, stop the workers.

## Failed events and schema rollback

Inspect failed events by `EventId`, `EventType`, `AttemptCount`, and `LastErrorCode` in the source outbox. After resolving a failure, a scoped operator update can requeue the selected event with the predicate `WHERE "EventId" = @eventId AND "ProcessingStatus" = 'failed'`. Set `ProcessingStatus` to `pending`, reset `AttemptCount` to `0`, set `NextAttemptAtUtc` to `CURRENT_TIMESTAMP`, and clear `ProcessedAtUtc` and `LastErrorCode`. Requeue runs the current consent and epoch checks again.

Stop workers before rolling back the source schema. Rolling back the consent lifecycle migration releases held rows to pending and restores the Phase 3A trigger payload shape. Rolling back the processing migration removes delivery state and preserves outbox rows and event IDs. A later upgrade makes those rows pending again. Retain Analytics receipts when replay or rollback can cause old events to be seen again.
