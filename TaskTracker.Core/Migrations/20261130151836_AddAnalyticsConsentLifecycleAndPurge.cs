using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddAnalyticsConsentLifecycleAndPurge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AnalyticsOutboxMessages_ProcessingStatus",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_Aggregate_SequenceNo",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "AggregateType", "AggregateId", "SequenceNo" });

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_AwaitingConsent",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "NextAttemptAtUtc", "SequenceNo" },
                filter: "\"ProcessingStatus\" = 'awaiting_consent'");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_Failed",
                table: "AnalyticsOutboxMessages",
                column: "SequenceNo",
                filter: "\"ProcessingStatus\" = 'failed'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AnalyticsOutboxMessages_ProcessingStatus",
                table: "AnalyticsOutboxMessages",
                sql: "\"ProcessingStatus\" IN ('pending', 'processing', 'awaiting_consent', 'delivered', 'suppressed', 'failed') AND \"AttemptCount\" >= 0");

            migrationBuilder.Sql(WakeAwaitingConsentFunction);
            migrationBuilder.Sql(UpdatedRecordTaskActivityEvents);
            migrationBuilder.Sql(UpdatedRecordOutboxEvent);
            migrationBuilder.Sql("""
                UPDATE public."AnalyticsOutboxMessages" o
                SET "Payload" = o."Payload" || jsonb_build_object(
                    'originalDueAtUtc', s."OriginalDueAtUtc", 'initialUtcOffsetMinutes', s."InitialUtcOffsetMinutes",
                    'initialPlannedCalendarDays', s."InitialPlannedCalendarDays",
                    'initialPlannedDurationSeconds', s."InitialPlannedDurationSeconds",
                    'initialVisibility', s."InitialVisibility", 'initialTitleLength', s."InitialTitleLength",
                    'initialDescriptionLength', s."InitialDescriptionLength")
                FROM public."TaskPlanningSnapshots" s
                WHERE o."SourceType" = 'TaskPlanningSnapshots' AND o."EventType" = 'task.plan.snapshot'
                  AND o."SourceKey" = s."Id"::text AND o."AggregateId" = s."TaskRequestId";
                """);
            migrationBuilder.Sql(RecordWorkspaceMemberRemovalEvents);
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_AnalyticsOutbox_MemberRemoved"
                AFTER UPDATE OF "IsActive" ON "WorkspaceMembers"
                FOR EACH ROW WHEN (OLD."IsActive" AND NOT NEW."IsActive")
                EXECUTE FUNCTION record_analytics_workspace_member_removal_events();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_AnalyticsOutbox_MemberRemoved" ON "WorkspaceMembers";
                DROP FUNCTION IF EXISTS record_analytics_workspace_member_removal_events();
                UPDATE public."AnalyticsOutboxMessages"
                SET "ProcessingStatus" = 'pending',
                    "NextAttemptAtUtc" = CURRENT_TIMESTAMP
                WHERE "ProcessingStatus" = 'awaiting_consent';
                UPDATE public."AnalyticsOutboxMessages"
                SET "Payload" = "Payload" - ARRAY['originalDueAtUtc', 'initialUtcOffsetMinutes',
                    'initialPlannedCalendarDays', 'initialPlannedDurationSeconds', 'initialVisibility',
                    'initialTitleLength', 'initialDescriptionLength']
                WHERE "SourceType" = 'TaskPlanningSnapshots' AND "EventType" = 'task.plan.snapshot';
                """);
            migrationBuilder.Sql(OriginalRecordTaskActivityEvents);
            migrationBuilder.Sql(OriginalRecordOutboxEvent);
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS public.wake_analytics_awaiting_consent(integer);");

            migrationBuilder.DropIndex(
                name: "IX_AnalyticsOutboxMessages_Aggregate_SequenceNo",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropIndex(
                name: "IX_AnalyticsOutboxMessages_AwaitingConsent",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropIndex(
                name: "IX_AnalyticsOutboxMessages_Failed",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AnalyticsOutboxMessages_ProcessingStatus",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AnalyticsOutboxMessages_ProcessingStatus",
                table: "AnalyticsOutboxMessages",
                sql: "\"ProcessingStatus\" IN ('pending', 'processing', 'delivered', 'suppressed', 'failed') AND \"AttemptCount\" >= 0");
        }

        private const string GetCommandId = """
            command_id := NULLIF(current_setting('tasktracker.analytics_command_id', true), '')::uuid;
            IF command_id IS NULL THEN
                command_id := gen_random_uuid();
                PERFORM set_config('tasktracker.analytics_command_id', command_id::text, true);
            END IF;
            """;

        private const string WakeAwaitingConsentFunction = """
            CREATE OR REPLACE FUNCTION public.wake_analytics_awaiting_consent(target_task_id integer) RETURNS void
            LANGUAGE plpgsql
            SET search_path = pg_catalog, pg_temp
            AS $outbox$
            BEGIN
                IF target_task_id IS NULL OR target_task_id <= 0 THEN
                    RETURN;
                END IF;

                PERFORM pg_advisory_xact_lock(1413567554, target_task_id);
                UPDATE public."AnalyticsOutboxMessages"
                SET "ProcessingStatus" = 'pending',
                    "AttemptCount" = 0,
                    "NextAttemptAtUtc" = CURRENT_TIMESTAMP
                WHERE "ProcessingStatus" = 'awaiting_consent'
                  AND (("AggregateType" = 'task' AND "AggregateId" = target_task_id)
                       OR ("AggregateType" = 'subtask' AND ("Payload" -> 'taskId') = to_jsonb(target_task_id)));
            END;
            $outbox$;
            """;

        private static string UpdatedRecordTaskActivityEvents => $$"""
            CREATE OR REPLACE FUNCTION record_analytics_task_activity_events() RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, pg_temp
            AS $outbox$
            DECLARE
                command_id uuid;
                changed_task_id integer;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM inserted_task_activities) THEN
                    RETURN NULL;
                END IF;
                {{GetCommandId}}

                EXECUTE format($insert$
                    INSERT INTO %I."AnalyticsOutboxMessages" ("EventId", "EventType", "SchemaVersion", "AggregateType",
                        "AggregateId", "OccurredAtUtc", "CorrelationId", "CausationId", "IsPriority", "SourceType", "SourceKey", "Payload")
                    SELECT gen_random_uuid(), 'task.activity.' || activity."ActivityType", 1, 'task', activity."TaskRequestId",
                        activity."CreatedAt", $1, $1,
                        activity."ActivityType" IN ('TaskDeleted', 'ParticipantRemoved'),
                        'TaskActivities', activity."Id"::text,
                        jsonb_build_object('taskId', activity."TaskRequestId", 'activityId', activity."Id",
                            'invitationId', activity."InvitationId", 'submissionId', activity."SubmissionId",
                            'reviewId', activity."ReviewId", 'fromStatus', activity."FromStatus", 'toStatus', activity."ToStatus")
                    FROM inserted_task_activities activity
                    ON CONFLICT ("SourceType", "SourceKey", "EventType") DO NOTHING
                    $insert$, TG_TABLE_SCHEMA)
                    USING command_id;

                FOR changed_task_id IN
                    SELECT DISTINCT activity."TaskRequestId"
                    FROM inserted_task_activities activity
                    WHERE activity."ActivityType" IN ('InvitationAccepted', 'InvitationRejected', 'InvitationCancelled', 'ParticipantRemoved', 'TaskDeleted')
                    ORDER BY activity."TaskRequestId"
                LOOP
                    PERFORM public.wake_analytics_awaiting_consent(changed_task_id);
                END LOOP;

                RETURN NULL;
            END;
            $outbox$;
            """;

        private static string UpdatedRecordOutboxEvent => $$"""
            CREATE OR REPLACE FUNCTION record_analytics_outbox_event() RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, pg_temp
            AS $outbox$
            DECLARE
                command_id uuid;
                event_type text;
                aggregate_type text;
                aggregate_id integer;
                occurred_at timestamptz;
                source_key text;
                is_priority boolean := false;
                wake_task boolean := false;
                payload jsonb;
            BEGIN
                CASE TG_TABLE_NAME
                WHEN 'TaskPlanningSnapshots' THEN
                    event_type := 'task.plan.snapshot';
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := NEW."CreatedAtUtc";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', aggregate_id, 'priority', NEW."InitialPriority",
                        'dueDate', NEW."InitialDueDate", 'assignmentState', NEW."InitialAssignmentState",
                        'isWorkspaceTask', NEW."IsWorkspaceTask", 'originalDueAtUtc', NEW."OriginalDueAtUtc",
                        'initialUtcOffsetMinutes', NEW."InitialUtcOffsetMinutes",
                        'initialPlannedCalendarDays', NEW."InitialPlannedCalendarDays",
                        'initialPlannedDurationSeconds', NEW."InitialPlannedDurationSeconds",
                        'initialVisibility', NEW."InitialVisibility", 'initialTitleLength', NEW."InitialTitleLength",
                        'initialDescriptionLength', NEW."InitialDescriptionLength");
                WHEN 'TaskPlanningRevisions' THEN
                    event_type := 'task.plan.revision';
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := NEW."ChangedAt";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', aggregate_id, 'revisionId', NEW."Id",
                        'revisionNumber', NEW."RevisionNumber", 'priority', NEW."Priority", 'dueDate', NEW."DueDate");
                WHEN 'SubTaskActivities' THEN
                    event_type := 'subtask.activity.' || NEW."ActivityType";
                    aggregate_type := 'subtask';
                    aggregate_id := NEW."SubTaskId";
                    occurred_at := NEW."CreatedAt";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', NEW."TaskRequestId", 'subTaskId', aggregate_id,
                        'activityId', NEW."Id", 'submissionId', NEW."SubmissionId", 'reviewId', NEW."ReviewId",
                        'fromStatus', NEW."FromStatus", 'toStatus', NEW."ToStatus");
                WHEN 'SubTaskPlanningSnapshots' THEN
                    event_type := 'subtask.plan.snapshot';
                    aggregate_type := 'subtask';
                    aggregate_id := NEW."SubTaskId";
                    occurred_at := NEW."CreatedAtUtc";
                    source_key := aggregate_id::text;
                    payload := jsonb_build_object('taskId', NEW."TaskRequestId", 'subTaskId', aggregate_id,
                        'priority', NEW."InitialPlan_Priority", 'dueDate', NEW."InitialPlan_DueDate",
                        'isAssigned', NEW."InitialPlan_AssigneeUserId" IS NOT NULL);
                WHEN 'SubTaskPlanningRevisions' THEN
                    event_type := 'subtask.plan.revision';
                    aggregate_type := 'subtask';
                    aggregate_id := NEW."SubTaskId";
                    occurred_at := NEW."ChangedAtUtc";
                    source_key := aggregate_id::text || ':' || NEW."SubTaskVersion"::text;
                    payload := jsonb_build_object('taskId', NEW."TaskRequestId", 'subTaskId', aggregate_id,
                        'subTaskVersion', NEW."SubTaskVersion", 'previousPriority', NEW."Before_Priority",
                        'priority', NEW."After_Priority", 'previousDueDate', NEW."Before_DueDate", 'dueDate', NEW."After_DueDate",
                        'assignmentChanged', NEW."Before_AssigneeUserId" IS DISTINCT FROM NEW."After_AssigneeUserId");
                WHEN 'WorkspaceActivities' THEN
                    event_type := 'workspace.activity.' || NEW."ActivityType";
                    aggregate_type := 'workspace';
                    aggregate_id := NEW."WorkspaceId";
                    occurred_at := NEW."CreatedAt";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('workspaceId', aggregate_id, 'activityId', NEW."Id",
                        'fromRole', NEW."FromRole", 'toRole', NEW."ToRole");
                WHEN 'TaskMlConsentEvents', 'TaskCollaborativeMlConsentEvents' THEN
                    event_type := CASE TG_TABLE_NAME WHEN 'TaskMlConsentEvents' THEN 'task.ml_consent.'
                        ELSE 'task.collaborative_ml_consent.' END || CASE WHEN NEW."Granted" THEN 'granted' ELSE 'revoked' END;
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := NEW."OccurredAtUtc";
                    source_key := NEW."Id"::text;
                    is_priority := true;
                    wake_task := true;
                    payload := jsonb_build_object('taskId', aggregate_id, 'consentEventId', NEW."Id",
                        'policyVersion', CASE WHEN NEW."PolicyVersion" IN ('1.0', 'collaborative-1.0') THEN NEW."PolicyVersion" END);
                WHEN 'TaskMessages' THEN
                    event_type := 'task.discussion.message_created';
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := NEW."CreatedAt";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', aggregate_id, 'messageId', NEW."Id",
                        'attachmentCount', NEW."DeliveryFileCount");
                WHEN 'TaskAttachments' THEN
                    event_type := CASE TG_OP WHEN 'INSERT' THEN 'task.attachment.added' ELSE 'task.attachment.deleted' END;
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := CASE TG_OP WHEN 'INSERT' THEN NEW."CreatedAt"
                        ELSE COALESCE(NEW."DeletedAt", statement_timestamp()) END;
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', aggregate_id, 'attachmentId', NEW."Id", 'kind', NEW."Kind",
                        'messageId', NEW."TaskMessageId", 'submissionId', NEW."TaskSubmissionId",
                        'subTaskSubmissionId', NEW."SubTaskSubmissionId", 'sizeBytes', NEW."SizeBytes");
                ELSE
                    RAISE EXCEPTION 'Unexpected analytics outbox source: %', TG_TABLE_NAME;
                END CASE;

                {{GetCommandId}}

                EXECUTE format($insert$
                    INSERT INTO %I."AnalyticsOutboxMessages" ("EventId", "EventType", "SchemaVersion", "AggregateType",
                        "AggregateId", "OccurredAtUtc", "CorrelationId", "CausationId", "IsPriority", "SourceType", "SourceKey", "Payload")
                    VALUES (gen_random_uuid(), $1, 1, $2, $3, $4, $5, $5, $6, $7, $8, $9)
                    ON CONFLICT ("SourceType", "SourceKey", "EventType") DO NOTHING
                    $insert$, TG_TABLE_SCHEMA)
                    USING event_type, aggregate_type, aggregate_id, occurred_at, command_id, is_priority,
                        TG_TABLE_NAME, source_key, payload;

                IF wake_task THEN
                    PERFORM public.wake_analytics_awaiting_consent(aggregate_id);
                END IF;

                RETURN NEW;
            END;
            $outbox$;
            """;

        private static string RecordWorkspaceMemberRemovalEvents => $$"""
            CREATE OR REPLACE FUNCTION record_analytics_workspace_member_removal_events() RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, pg_temp
            AS $outbox$
            DECLARE
                command_id uuid;
                occurred_at timestamptz;
                affected_task_id integer;
            BEGIN
                {{GetCommandId}}
                occurred_at := COALESCE(NEW."RemovedAt", statement_timestamp());

                FOR affected_task_id IN
                    SELECT t."Id"
                    FROM public."TaskRequests" t
                    WHERE t."WorkspaceId" = NEW."WorkspaceId"
                      AND (
                          t."OwnerId" = NEW."UserId"
                          OR t."AssigneeUserId" = NEW."UserId"
                          OR EXISTS (SELECT 1 FROM public."TaskCollaborativeMlConsentEvents" c WHERE c."TaskRequestId" = t."Id" AND c."ActorUserId" = NEW."UserId")
                          OR EXISTS (SELECT 1 FROM public."TaskPlanningRevisions" r WHERE r."TaskRequestId" = t."Id" AND r."ChangedByUserId" = NEW."UserId")
                          OR EXISTS (SELECT 1 FROM public."TaskActivities" a WHERE a."TaskRequestId" = t."Id"
                              AND ((a."ActorUserId" = NEW."UserId"
                                    AND a."ActivityType" NOT IN ('UserInvited', 'InvitationAccepted', 'InvitationRejected', 'InvitationCancelled')
                                    AND (a."ToStatus" IS NOT NULL OR a."ActivityType" IN ('TaskCreated', 'TaskReopened', 'TaskCancelled', 'TaskDeleted', 'TaskDetailsUpdated', 'UserAssigned', 'UserUnassigned')))
                                   OR (a."TargetUserId" = NEW."UserId" AND a."ActivityType" IN ('UserAssigned', 'UserUnassigned'))))
                          OR EXISTS (SELECT 1 FROM public."TaskMessages" m WHERE m."TaskRequestId" = t."Id" AND m."SenderUserId" = NEW."UserId")
                          OR EXISTS (SELECT 1 FROM public."TaskAttachments" f WHERE f."TaskRequestId" = t."Id" AND f."UploaderUserId" = NEW."UserId")
                          OR EXISTS (SELECT 1 FROM public."TaskSubmissions" s WHERE s."TaskRequestId" = t."Id" AND s."SubmittedByUserId" = NEW."UserId")
                          OR EXISTS (SELECT 1 FROM public."TaskSubmissionReviews" rv JOIN public."TaskSubmissions" ts ON ts."Id" = rv."TaskSubmissionId" WHERE ts."TaskRequestId" = t."Id" AND rv."ReviewerUserId" = NEW."UserId")
                          OR EXISTS (SELECT 1 FROM public."SubTasks" st WHERE st."TaskRequestId" = t."Id" AND (st."CreatedByUserId" = NEW."UserId" OR st."AssigneeUserId" = NEW."UserId"))
                          OR EXISTS (SELECT 1 FROM public."SubTaskActivities" sa WHERE sa."TaskRequestId" = t."Id"
                              AND (sa."ActorUserId" = NEW."UserId" OR (sa."TargetUserId" = NEW."UserId" AND sa."ActivityType" IN ('UserAssigned', 'UserUnassigned'))))
                          OR EXISTS (SELECT 1 FROM public."SubTaskSubmissions" ss WHERE ss."TaskRequestId" = t."Id" AND ss."SubmittedByUserId" = NEW."UserId")
                          OR EXISTS (SELECT 1 FROM public."SubTaskSubmissionReviews" srv JOIN public."SubTaskSubmissions" sts ON sts."Id" = srv."SubTaskSubmissionId" WHERE sts."TaskRequestId" = t."Id" AND srv."ReviewerUserId" = NEW."UserId")
                          OR EXISTS (SELECT 1 FROM public."SubTaskPlanningSnapshots" sps WHERE sps."TaskRequestId" = t."Id" AND (sps."CreatedByUserId" = NEW."UserId" OR sps."InitialPlan_AssigneeUserId" = NEW."UserId"))
                          OR EXISTS (SELECT 1 FROM public."SubTaskPlanningRevisions" spr WHERE spr."TaskRequestId" = t."Id" AND (spr."ChangedByUserId" = NEW."UserId" OR spr."Before_AssigneeUserId" = NEW."UserId" OR spr."After_AssigneeUserId" = NEW."UserId"))
                      )
                    ORDER BY t."Id"
                LOOP
                    EXECUTE format($insert$
                        INSERT INTO %I."AnalyticsOutboxMessages" ("EventId", "EventType", "SchemaVersion", "AggregateType",
                            "AggregateId", "OccurredAtUtc", "CorrelationId", "CausationId", "IsPriority", "SourceType", "SourceKey", "Payload")
                        VALUES (gen_random_uuid(), 'task.consent_scope.invalidated', 1, 'task', $1, $2, $3, $3, TRUE,
                            'WorkspaceMembers', $4, $5)
                        ON CONFLICT ("SourceType", "SourceKey", "EventType") DO NOTHING
                        $insert$, TG_TABLE_SCHEMA)
                        USING affected_task_id, occurred_at, command_id,
                            NEW."Id"::text || ':' || NEW."Version"::text || ':' || affected_task_id::text,
                            jsonb_build_object('taskId', affected_task_id, 'workspaceId', NEW."WorkspaceId");

                    PERFORM public.wake_analytics_awaiting_consent(affected_task_id);
                END LOOP;

                RETURN NEW;
            END;
            $outbox$;
            """;

        private static string OriginalRecordTaskActivityEvents => $$"""
            CREATE OR REPLACE FUNCTION record_analytics_task_activity_events() RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, pg_temp
            AS $outbox$
            DECLARE
                command_id uuid;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM inserted_task_activities) THEN
                    RETURN NULL;
                END IF;
                {{GetCommandId}}

                EXECUTE format($insert$
                    INSERT INTO %I."AnalyticsOutboxMessages" ("EventId", "EventType", "SchemaVersion", "AggregateType",
                        "AggregateId", "OccurredAtUtc", "CorrelationId", "CausationId", "IsPriority", "SourceType", "SourceKey", "Payload")
                    SELECT gen_random_uuid(), 'task.activity.' || activity."ActivityType", 1, 'task', activity."TaskRequestId",
                        activity."CreatedAt", $1, $1, FALSE, 'TaskActivities', activity."Id"::text,
                        jsonb_build_object('taskId', activity."TaskRequestId", 'activityId', activity."Id",
                            'invitationId', activity."InvitationId", 'submissionId', activity."SubmissionId",
                            'reviewId', activity."ReviewId", 'fromStatus', activity."FromStatus", 'toStatus', activity."ToStatus")
                    FROM inserted_task_activities activity
                    ON CONFLICT ("SourceType", "SourceKey", "EventType") DO NOTHING
                    $insert$, TG_TABLE_SCHEMA)
                    USING command_id;
                RETURN NULL;
            END;
            $outbox$;
            """;

        private static string OriginalRecordOutboxEvent => $$"""
            CREATE OR REPLACE FUNCTION record_analytics_outbox_event() RETURNS trigger
            LANGUAGE plpgsql
            SET search_path = pg_catalog, pg_temp
            AS $outbox$
            DECLARE
                command_id uuid;
                event_type text;
                aggregate_type text;
                aggregate_id integer;
                occurred_at timestamptz;
                source_key text;
                is_priority boolean := false;
                payload jsonb;
            BEGIN
                CASE TG_TABLE_NAME
                WHEN 'TaskPlanningSnapshots' THEN
                    event_type := 'task.plan.snapshot';
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := NEW."CreatedAtUtc";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', aggregate_id, 'priority', NEW."InitialPriority",
                        'dueDate', NEW."InitialDueDate", 'assignmentState', NEW."InitialAssignmentState",
                        'isWorkspaceTask', NEW."IsWorkspaceTask");
                WHEN 'TaskPlanningRevisions' THEN
                    event_type := 'task.plan.revision';
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := NEW."ChangedAt";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', aggregate_id, 'revisionId', NEW."Id",
                        'revisionNumber', NEW."RevisionNumber", 'priority', NEW."Priority", 'dueDate', NEW."DueDate");
                WHEN 'SubTaskActivities' THEN
                    event_type := 'subtask.activity.' || NEW."ActivityType";
                    aggregate_type := 'subtask';
                    aggregate_id := NEW."SubTaskId";
                    occurred_at := NEW."CreatedAt";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', NEW."TaskRequestId", 'subTaskId', aggregate_id,
                        'activityId', NEW."Id", 'submissionId', NEW."SubmissionId", 'reviewId', NEW."ReviewId",
                        'fromStatus', NEW."FromStatus", 'toStatus', NEW."ToStatus");
                WHEN 'SubTaskPlanningSnapshots' THEN
                    event_type := 'subtask.plan.snapshot';
                    aggregate_type := 'subtask';
                    aggregate_id := NEW."SubTaskId";
                    occurred_at := NEW."CreatedAtUtc";
                    source_key := aggregate_id::text;
                    payload := jsonb_build_object('taskId', NEW."TaskRequestId", 'subTaskId', aggregate_id,
                        'priority', NEW."InitialPlan_Priority", 'dueDate', NEW."InitialPlan_DueDate",
                        'isAssigned', NEW."InitialPlan_AssigneeUserId" IS NOT NULL);
                WHEN 'SubTaskPlanningRevisions' THEN
                    event_type := 'subtask.plan.revision';
                    aggregate_type := 'subtask';
                    aggregate_id := NEW."SubTaskId";
                    occurred_at := NEW."ChangedAtUtc";
                    source_key := aggregate_id::text || ':' || NEW."SubTaskVersion"::text;
                    payload := jsonb_build_object('taskId', NEW."TaskRequestId", 'subTaskId', aggregate_id,
                        'subTaskVersion', NEW."SubTaskVersion", 'previousPriority', NEW."Before_Priority",
                        'priority', NEW."After_Priority", 'previousDueDate', NEW."Before_DueDate", 'dueDate', NEW."After_DueDate",
                        'assignmentChanged', NEW."Before_AssigneeUserId" IS DISTINCT FROM NEW."After_AssigneeUserId");
                WHEN 'WorkspaceActivities' THEN
                    event_type := 'workspace.activity.' || NEW."ActivityType";
                    aggregate_type := 'workspace';
                    aggregate_id := NEW."WorkspaceId";
                    occurred_at := NEW."CreatedAt";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('workspaceId', aggregate_id, 'activityId', NEW."Id",
                        'fromRole', NEW."FromRole", 'toRole', NEW."ToRole");
                WHEN 'TaskMlConsentEvents', 'TaskCollaborativeMlConsentEvents' THEN
                    event_type := CASE TG_TABLE_NAME WHEN 'TaskMlConsentEvents' THEN 'task.ml_consent.'
                        ELSE 'task.collaborative_ml_consent.' END || CASE WHEN NEW."Granted" THEN 'granted' ELSE 'revoked' END;
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := NEW."OccurredAtUtc";
                    source_key := NEW."Id"::text;
                    is_priority := true;
                    payload := jsonb_build_object('taskId', aggregate_id, 'consentEventId', NEW."Id",
                        'policyVersion', CASE WHEN NEW."PolicyVersion" IN ('1.0', 'collaborative-1.0') THEN NEW."PolicyVersion" END);
                WHEN 'TaskMessages' THEN
                    event_type := 'task.discussion.message_created';
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := NEW."CreatedAt";
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', aggregate_id, 'messageId', NEW."Id",
                        'attachmentCount', NEW."DeliveryFileCount");
                WHEN 'TaskAttachments' THEN
                    event_type := CASE TG_OP WHEN 'INSERT' THEN 'task.attachment.added' ELSE 'task.attachment.deleted' END;
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := CASE TG_OP WHEN 'INSERT' THEN NEW."CreatedAt"
                        ELSE COALESCE(NEW."DeletedAt", statement_timestamp()) END;
                    source_key := NEW."Id"::text;
                    payload := jsonb_build_object('taskId', aggregate_id, 'attachmentId', NEW."Id", 'kind', NEW."Kind",
                        'messageId', NEW."TaskMessageId", 'submissionId', NEW."TaskSubmissionId",
                        'subTaskSubmissionId', NEW."SubTaskSubmissionId", 'sizeBytes', NEW."SizeBytes");
                ELSE
                    RAISE EXCEPTION 'Unexpected analytics outbox source: %', TG_TABLE_NAME;
                END CASE;

                {{GetCommandId}}

                EXECUTE format($insert$
                    INSERT INTO %I."AnalyticsOutboxMessages" ("EventId", "EventType", "SchemaVersion", "AggregateType",
                        "AggregateId", "OccurredAtUtc", "CorrelationId", "CausationId", "IsPriority", "SourceType", "SourceKey", "Payload")
                    VALUES (gen_random_uuid(), $1, 1, $2, $3, $4, $5, $5, $6, $7, $8, $9)
                    ON CONFLICT ("SourceType", "SourceKey", "EventType") DO NOTHING
                    $insert$, TG_TABLE_SCHEMA)
                    USING event_type, aggregate_type, aggregate_id, occurred_at, command_id, is_priority,
                        TG_TABLE_NAME, source_key, payload;
                RETURN NEW;
            END;
            $outbox$;
            """;
    }
}
