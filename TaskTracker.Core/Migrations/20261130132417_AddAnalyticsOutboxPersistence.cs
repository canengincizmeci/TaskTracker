using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddAnalyticsOutboxPersistence : Migration
    {
        private static readonly string[] InsertSources =
        [
            "TaskPlanningSnapshots", "TaskPlanningRevisions", "SubTaskActivities",
            "SubTaskPlanningSnapshots", "SubTaskPlanningRevisions", "WorkspaceActivities", "TaskMlConsentEvents",
            "TaskCollaborativeMlConsentEvents", "TaskMessages"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AnalyticsOutboxMessages",
                columns: table => new
                {
                    SequenceNo = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventType = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    SchemaVersion = table.Column<int>(type: "integer", nullable: false),
                    AggregateType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    AggregateId = table.Column<int>(type: "integer", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CorrelationId = table.Column<Guid>(type: "uuid", nullable: false),
                    CausationId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsPriority = table.Column<bool>(type: "boolean", nullable: false),
                    SourceType = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    SourceKey = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalyticsOutboxMessages", x => x.SequenceNo);
                    table.CheckConstraint("CK_AnalyticsOutboxMessages_AggregateId", "\"AggregateId\" > 0");
                    table.CheckConstraint("CK_AnalyticsOutboxMessages_SchemaVersion", "\"SchemaVersion\" > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_EventId",
                table: "AnalyticsOutboxMessages",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_IsPriority_SequenceNo",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "IsPriority", "SequenceNo" },
                descending: new[] { true, false });

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_Source_EventType",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "SourceType", "SourceKey", "EventType" },
                unique: true);

            migrationBuilder.Sql(RecordOutboxEvent);
            migrationBuilder.Sql(RecordTaskActivityEvents);
            foreach (var source in InsertSources)
                migrationBuilder.Sql($"""
                    CREATE TRIGGER "TR_AnalyticsOutbox_Insert" AFTER INSERT ON "{source}"
                    FOR EACH ROW EXECUTE FUNCTION record_analytics_outbox_event();
                    """);

            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_AnalyticsOutbox_Insert" AFTER INSERT ON "TaskActivities"
                REFERENCING NEW TABLE AS inserted_task_activities
                FOR EACH STATEMENT EXECUTE FUNCTION record_analytics_task_activity_events();

                CREATE TRIGGER "TR_AnalyticsOutbox_Insert" AFTER INSERT ON "TaskAttachments"
                FOR EACH ROW WHEN (NOT NEW."IsDeleted") EXECUTE FUNCTION record_analytics_outbox_event();

                CREATE TRIGGER "TR_AnalyticsOutbox_DeleteAttachment" AFTER UPDATE OF "IsDeleted" ON "TaskAttachments"
                FOR EACH ROW WHEN (NOT OLD."IsDeleted" AND NEW."IsDeleted")
                EXECUTE FUNCTION record_analytics_outbox_event();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var source in InsertSources)
                migrationBuilder.Sql($"""DROP TRIGGER "TR_AnalyticsOutbox_Insert" ON "{source}";""");
            migrationBuilder.Sql("""
                DROP TRIGGER "TR_AnalyticsOutbox_Insert" ON "TaskActivities";
                DROP TRIGGER "TR_AnalyticsOutbox_Insert" ON "TaskAttachments";
                DROP TRIGGER "TR_AnalyticsOutbox_DeleteAttachment" ON "TaskAttachments";
                DROP FUNCTION record_analytics_task_activity_events();
                DROP FUNCTION record_analytics_outbox_event();
                """);
            migrationBuilder.DropTable(
                name: "AnalyticsOutboxMessages");
        }

        // The transaction supplies both IDs. The local setting expires even when the connection is reused.
        private const string GetCommandId = """
            command_id := NULLIF(current_setting('tasktracker.analytics_command_id', true), '')::uuid;
            IF command_id IS NULL THEN
                command_id := gen_random_uuid();
                PERFORM set_config('tasktracker.analytics_command_id', command_id::text, true);
            END IF;
            """;

        // A transition table lets a bulk insert generate all TaskActivity events with one insert plan.
        private static string RecordTaskActivityEvents => $$"""
            CREATE FUNCTION record_analytics_task_activity_events() RETURNS trigger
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

        // Build each payload from an explicit list of structured values. Never serialize an entire source row.
        private static string RecordOutboxEvent => $$"""
            CREATE FUNCTION record_analytics_outbox_event() RETURNS trigger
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
