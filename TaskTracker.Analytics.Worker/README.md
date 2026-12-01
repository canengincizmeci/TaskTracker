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

## Creation-time delay dataset

`creation_delay_v1` produces one JSON row per eligible task. Run it as a trusted operator with the source and Analytics connection settings above. The operator supplies a real, active requester ID. The command applies that user's current task/workspace access and the existing owner and collaborative consent rules. Keep the command and both database credentials away from untrusted callers. Use a separate source credential with the existing provenance reads, plus the PostgreSQL privileges needed to take row locks on `Users`, `Workspaces`, and `TaskRequests`. The dataset command acquires those locks without updating domain fields. Use a read credential for the target events, object links and receipts.

Set `TASKTRACKER_DATASET_KEY` to a base64-encoded secret of at least 32 bytes dedicated to this source database. Set `TASKTRACKER_DATASET_GIT_SHA` to the full Git SHA of the build. Keep the key out of the manifest and model inputs. Key rotation invalidates references and changes task keys. Build the worker before piping its JSON output.

```powershell
dotnet run --no-build --project TaskTracker.Analytics.Worker -- creation-delay build 1 - - 2026-11-30T00:00:00Z > .\creation-delay.reference.json
Get-Content -Raw .\creation-delay.reference.json | dotnet run --no-build --project TaskTracker.Analytics.Worker -- creation-delay read 1 - -
```

The positional identifiers are requester, workspace, and task. Use `-` for an omitted workspace or task. The build cutoff is an inclusive UTC timestamp with up to microsecond precision. One request can inspect 250 tasks and up to 50,000 lifecycle events per database. Use a narrower workspace or individual task if the limit is exceeded. A source lock timeout or unavailable dependency fails the command before releasing any rows.

`build` emits a signed reference, with the dataset and eligibility policy versions, Git SHA, event schema version, cutoff, exclusion counts, lineage and a checkpoint digest. Store the reference as restricted metadata because lineage contains source task IDs, event IDs and consent epoch fingerprints. The checkpoint identifies the exact verified evidence and output values for included tasks. It is not a source sequence watermark. `read` consumes the reference from stdin, verifies the signature and scope, then revalidates the pinned rows. It refuses the entire reference if any included row's scope, consent epoch, proof or values changed. It never appends new rows to an old reference. Late-arriving events at or before the cutoff can make a new build eligible. Events after the cutoff cannot change labels for that reference. A currently deleted task, lost access or withdrawn consent still blocks use of its earlier history.

Each row uses the initial Analytics snapshot, proven by the source snapshot and the correlated creation activity. The source history checks for missing Analytical lifecycle events and validates submission/review references. Direct completion and approval after the active submission produce `is_late = completed_at_utc > original_due_at_utc`. Equality is on time. Creation-time values use the captured UTC offset and ignore subsequent revisions. Missing initial snapshot/deadline, incomplete or mismatched evidence, unfinished work, cancellation and tasks reopened on or before the cutoff do not produce binary rows. They are counted by reason inside the authorized cohort. Unauthorized cases are omitted. Old payloads with missing required fields are skipped without reconstructing features from the source. In emitted rows, `has_initial_due_date` is true and `eligibility_reason` is null.

Treat `task_key`, `snapshot_event_id`, all label and outcome fields, cutoff and version fields as metadata or labels. The predictor inputs are the initial planning fields, local creation hour and weekday, and other creation-time values. Build the model matrix with an allowlist. The signed reference is the managed artifact. Always use the guarded read at the point of use. JSON already sent to a consumer or saved to a file cannot be automatically deleted. The dataset's consent, complete delivery and single-episode filters select a narrower cohort than the task population. The legacy CSV uses current source status, while this dataset evaluates the specified historical cutoff using verified Analytics evidence.

## Point-in-time event prefixes

Apply [002_knowledge_checkpoints.sql](Sql/002_knowledge_checkpoints.sql) to the Analytics database after `001` using a schema owner. This change requires no source migration. Run the command with the same trusted-operator and source-lock privileges as the creation-time dataset. The Analytics role needs schema usage and reads on events, receipts, object links and the three new tables. Grant `INSERT` on the three new tables to the capture role. Guarded reads can use a target read-only role.

```powershell
dotnet run --no-build --project TaskTracker.Analytics.Worker -- event-prefix capture 1 42 -
dotnet run --no-build --project TaskTracker.Analytics.Worker -- event-prefix read 1 42 - CHECKPOINT_ID
dotnet run --no-build --project TaskTracker.Analytics.Worker -- event-prefix read 1 42 - CHECKPOINT_ID 2026-12-01T12:00:00Z
```

Arguments are requester, task, and optional explicit workspace (`-` to omit). Reads require the same scope as capture. Omit the prediction timestamp to use the checkpoint's knowledge cutoff. Use a checkpoint captured for the prediction to reproduce the online input offline. A previous checkpoint may be read with a later prediction timestamp using its frozen membership. A timestamp before the checkpoint's cutoff is rejected. Timestamps are UTC with up to microsecond precision.

- `occurred_at_utc` is the domain time carried by the event. `available_at_utc` is the first persisted observation of that authorized, committed Analytics event. Capture takes the task delivery/purge lock, observes one MVCC snapshot, and samples `clock_timestamp()` after establishing that snapshot. This is a conservative upper bound on when the event became visible. Events already present at rollout receive their first observed time at capture. Source sequences and transaction-start timestamps do not establish availability.
- Capture commits availability observations, the checkpoint UUID, creation time, cutoff, scope and epoch, versions, event count, sorted EventId digest, content digest and membership in one Analytics transaction. Receipts verify delivery identity and links verify task/subtask scope. Membership stores references to Analytics events. A read checks the scope, current authorization, epoch, versions, membership and content. Purge removes membership through cascading foreign keys. A changed epoch, missing member or unavailable database causes the read to fail.
- The prefix uses pinned events with both timestamps at or before prediction. It groups visible members by correlation ID. A transaction may contain additional events outside the observed prefix because delivery is batched. Disjoint transaction time ranges are ordered chronologically. Within overlapping ranges and equal-time event groups, comparable revisions, versions and domain transitions establish partial order. The initial snapshot follows the matching creation activity within the command even when their timestamps differ. Unproven order is marked ambiguous. GUIDs stabilize rendering only. The prefix reports legacy and incomplete starts without filling them from current task state.
- Each request has a 10,000-event limit, a 30-second database operation budget and a two-second lock wait. Membership grows with the sum of events pinned across checkpoints. Restrict checkpoint metadata and exports to authorized consumers. Files already exported cannot be withdrawn by a database purge.

To roll back, stop the prefix commands and apply [002_knowledge_checkpoints.down.sql](Sql/002_knowledge_checkpoints.down.sql) to the Analytics database. This removes observations, checkpoints and memberships. The original events, receipts, links and source data are retained. Reapplying `002` starts fresh observations and prior IDs remain invalid.

## Task and subtask process projection

`process_projection_v1` reduces the guarded point-in-time event prefix on demand. Use the standard source provenance permissions, a read-only Analytics credential, and the existing `002` checkpoint tables.

```powershell
dotnet run --no-build --project TaskTracker.Analytics.Worker -- event-prefix capture 1 42 -
dotnet run --no-build --project TaskTracker.Analytics.Worker -- process-projection read 1 42 - CHECKPOINT_ID
```

The final optional argument is a UTC prediction time. By default the command uses the checkpoint cutoff. Record the checkpoint ID and prediction timestamp together to reproduce a prediction. A read uses membership, consent and scope validation on each call. An old projection that references a deleted subtask is rejected if its deletion is outside the verified prefix. A visible deletion excludes that subtask's episodes and marks it as deleted.

- An episode starts at a verified creation or after a verified terminal-to-pending reopen. Completion and cancellation are terminal. Episode and stage IDs derive from the entering event and the projection version. Assignment epochs count responsibility changes for each subject and continue across reopens. Submissions retain their verified domain revision and are linked to review decisions via immutable source activity relationships for the pinned events. Identifiers in the output are lineage metadata. The output carries no user IDs or raw source payloads.
- `unassigned_pending` and `awaiting_first_action` represent pending work with different responsibility. After work starts, personal work is `in_progress` and delegated work is `awaiting_submission`. Both lead to a single stage interval at a time. Delegated submissions enter `in_review` and changes requested enter `rework` until resubmission or another domain transition. Stage elapsed seconds use the observed exit or the prediction timestamp for a verified active stage. An indeterminate active stage has null activity and elapsed values.
- The parent's `blocked_by_open_subtasks` is an observed condition on direct completion or approval at prediction time. It does not add a stage interval. An open, visible subtask establishes a blocker. A visible subtask with indeterminate history can make the result unknown. The accompanying `observed_subtasks_only` flag identifies the coverage limit, including subtasks with no visible events.
- Correlated assignment activities produce one epoch and at most one stage change. The reducer checks creation witnesses, existing responsibility, reset transitions, subtask assignment plan revisions and submission/review links. A missing witness or unresolved order stops the affected timeline at its last verified boundary. Existing checkpoints have no durable manifest of every event in a source command. `command_atomicity_unverified` marks this limit even when the visible events form a valid transition. A visible workspace subtask unassignment whose cause cannot be proven from its members is marked `workspace_unassignment_cause_unverified`. Workspace member removal that changes the consent scope invalidates prior checkpoints.

## Temporal features

`temporal_features_v1` joins deadline and workflow features from the same guarded prefix. The JSON contains a checkpoint reference, prediction time and one row per visible subject. Each row includes consent scope and epoch, feature availability, quality flags and independently versioned eligibility for remaining-time and bottleneck use. Use the same credentials and positional identifiers as `process-projection read`.

```powershell
dotnet run --no-build --project TaskTracker.Analytics.Worker -- temporal-features read 1 42 - CHECKPOINT_ID
dotnet run --no-build --project TaskTracker.Analytics.Worker -- temporal-features read 1 42 - CHECKPOINT_ID 2026-12-01T12:00:00Z
```

- Deadline reconstruction uses the paired creation snapshot, Task revision numbers and Subtask version plus before/after dates. A details activity and its correlated planning revision contribute at most one date change. A removal or re-addition counts as a change. A known later calendar date can survive an earlier history gap, while the complete change count remains unknown. Date availability distinguishes `unknown`, `no_deadline`, `calendar_date_only` and `utc_instant`.
- The Task creation event provides an exact original UTC instant where recorded. Revised Task dates and Subtask dates in the existing outbox have no recorded deadline instant or applicable UTC offset. Their calendar dates and proven revision counts remain available. The UTC deadline, extension, slack and overdue fields require proof of the relevant instants. A return to the original date after a revision does not restore the original instant.
- Workflow seconds sum disjoint verified stage intervals, including the active stage only through prediction. A review cycle begins at submission and a rework cycle begins at changes requested. Completed episode counts exclude cancellations. Assignment changes exclude initial responsibility. A truncated workflow leaves complete totals and current ages null. Zero represents a verified empty count or duration.
- Model B eligibility requires a verified open episode. Model C eligibility requires a verified active stage with measurable age. Deadline availability is independent of eligibility. The parent blocker describes visible subtasks only, and `incomplete_task_scope` signals that the prefix is not a complete child inventory. Treat scope, epoch and identifiers as lineage rather than predictor inputs. The guard and deleted-subtask handling are the same as for process projection.
