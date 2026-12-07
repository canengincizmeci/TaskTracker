using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddPhaseG423ParticipationConsentOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AnalyticsOutboxMessages_Retention",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_Retention",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "ProcessedAtUtc", "SequenceNo" },
                filter: "\"ProcessingStatus\" IN ('delivered', 'suppressed') AND \"ProcessedAtUtc\" IS NOT NULL\nAND \"SourceType\" NOT IN ('TaskMlConsentEvents', 'TaskCollaborativeMlConsentEvents', 'WorkspaceMembers', 'SubTaskParticipationConsentEvents', 'TaskWorkingAccessEpochs')\nAND \"EventType\" NOT IN ('task.activity.TaskDeleted', 'task.activity.ParticipantRemoved', 'task.activity.InvitationAccepted', 'task.activity.InvitationRejected', 'task.activity.InvitationCancelled', 'task.ml_consent.granted', 'task.ml_consent.revoked', 'task.collaborative_ml_consent.granted', 'task.collaborative_ml_consent.revoked', 'task.consent_scope.invalidated', 'subtask.participation_consent.granted', 'subtask.participation_consent.revoked', 'task.working_access.epoch_reset', 'task.working_access.epoch_opened')");

            migrationBuilder.Sql(UpdatedRecordOutboxEvent);
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_AnalyticsOutbox_SubTaskParticipationConsent"
                AFTER INSERT ON "SubTaskParticipationConsentEvents"
                FOR EACH ROW
                EXECUTE FUNCTION record_analytics_outbox_event();

                CREATE TRIGGER "TR_AnalyticsOutbox_TaskWorkingAccessEpochs"
                AFTER INSERT ON "TaskWorkingAccessEpochs"
                FOR EACH ROW
                WHEN (NEW."TransitionType" IN ('permission_downgraded', 'permission_upgraded'))
                EXECUTE FUNCTION record_analytics_outbox_event();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_AnalyticsOutbox_TaskWorkingAccessEpochs" ON "TaskWorkingAccessEpochs";
                DROP TRIGGER IF EXISTS "TR_AnalyticsOutbox_SubTaskParticipationConsent" ON "SubTaskParticipationConsentEvents";
                """);
            migrationBuilder.Sql(PreviousRecordOutboxEvent);

            migrationBuilder.DropIndex(
                name: "IX_AnalyticsOutboxMessages_Retention",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_Retention",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "ProcessedAtUtc", "SequenceNo" },
                filter: "\"ProcessingStatus\" IN ('delivered', 'suppressed') AND \"ProcessedAtUtc\" IS NOT NULL\nAND \"SourceType\" NOT IN ('TaskMlConsentEvents', 'TaskCollaborativeMlConsentEvents', 'WorkspaceMembers')\nAND \"EventType\" NOT IN ('task.activity.TaskDeleted', 'task.activity.ParticipantRemoved', 'task.activity.InvitationAccepted', 'task.activity.InvitationRejected', 'task.activity.InvitationCancelled', 'task.ml_consent.granted', 'task.ml_consent.revoked', 'task.collaborative_ml_consent.granted', 'task.collaborative_ml_consent.revoked', 'task.consent_scope.invalidated')");
        }

        private const string GetCommandId = """
            command_id := NULLIF(current_setting('tasktracker.analytics_command_id', true), '')::uuid;
            IF command_id IS NULL THEN
                command_id := gen_random_uuid();
                PERFORM set_config('tasktracker.analytics_command_id', command_id::text, true);
            END IF;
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
                        'assignmentId', NEW."AssignmentId",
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
                        'policyVersion', NULLIF(BTRIM(NEW."PolicyVersion"), ''));
                WHEN 'SubTaskParticipationConsentEvents' THEN
                    event_type := 'subtask.participation_consent.' || CASE WHEN NEW."Granted" THEN 'granted' ELSE 'revoked' END;
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := NEW."OccurredAtUtc";
                    source_key := NEW."Id"::text;
                    is_priority := true;
                    wake_task := true;
                    payload := jsonb_build_object('taskId', aggregate_id, 'subTaskId', NEW."SubTaskId",
                        'assignmentId', NEW."SubTaskAssignmentId", 'consentEventId', NEW."Id",
                        'workingAccessEpochId', NEW."WorkingAccessEpochId",
                        'policyVersion', NULLIF(BTRIM(NEW."PolicyVersion"), ''));
                WHEN 'TaskWorkingAccessEpochs' THEN
                    event_type := CASE WHEN NEW."AccessEndedAtUtc" IS NOT NULL THEN 'task.working_access.epoch_reset'
                        ELSE 'task.working_access.epoch_opened' END;
                    aggregate_type := 'task';
                    aggregate_id := NEW."TaskRequestId";
                    occurred_at := COALESCE(NEW."AccessEndedAtUtc", NEW."AccessStartedAtUtc");
                    source_key := NEW."Id"::text;
                    is_priority := true;
                    wake_task := true;
                    payload := jsonb_build_object('taskId', aggregate_id, 'workingAccessEpochId', NEW."Id",
                        'epochSequence', NEW."EpochSequence", 'transitionType', NEW."TransitionType");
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

        private static string PreviousRecordOutboxEvent => $$"""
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
                        'policyVersion', NULLIF(BTRIM(NEW."PolicyVersion"), ''));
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
    }
}
