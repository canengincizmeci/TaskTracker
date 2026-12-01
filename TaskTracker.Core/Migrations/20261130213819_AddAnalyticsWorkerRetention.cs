using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddAnalyticsWorkerRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE public."AnalyticsOutboxIdentities" (
                    "SourceType" varchar(48) NOT NULL,
                    "SourceKey" varchar(48) NOT NULL,
                    "EventType" varchar(96) NOT NULL,
                    "EventId" uuid NOT NULL UNIQUE,
                    PRIMARY KEY ("SourceType", "SourceKey", "EventType")
                );

                -- Exclude concurrent writes between the backfill and activation of the guard.
                LOCK TABLE public."AnalyticsOutboxMessages" IN SHARE ROW EXCLUSIVE MODE;
                INSERT INTO public."AnalyticsOutboxIdentities" ("SourceType", "SourceKey", "EventType", "EventId")
                SELECT "SourceType", "SourceKey", "EventType", "EventId" FROM public."AnalyticsOutboxMessages";

                CREATE FUNCTION public.skip_retained_analytics_outbox_identity() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER
                SET search_path = pg_catalog, pg_temp
                AS $registry$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM public."AnalyticsOutboxIdentities" AS i
                        WHERE i."SourceType" = NEW."SourceType" AND i."SourceKey" = NEW."SourceKey"
                          AND i."EventType" = NEW."EventType"
                    ) THEN
                        RETURN NULL;
                    END IF;
                    RETURN NEW;
                END;
                $registry$;
                CREATE FUNCTION public.reserve_analytics_outbox_identities() RETURNS trigger
                LANGUAGE plpgsql SECURITY DEFINER
                SET search_path = pg_catalog, pg_temp
                AS $registry$
                DECLARE
                    inserted bigint;
                BEGIN
                    INSERT INTO public."AnalyticsOutboxIdentities" ("SourceType", "SourceKey", "EventType", "EventId")
                    SELECT "SourceType", "SourceKey", "EventType", "EventId" FROM inserted_outbox_events
                    ON CONFLICT ("SourceType", "SourceKey", "EventType") DO NOTHING;
                    GET DIAGNOSTICS inserted = ROW_COUNT;
                    IF inserted <> (SELECT count(*) FROM inserted_outbox_events) THEN
                        -- The row guard may have read a snapshot older than a concurrently registered identity.
                        -- The registry's unique key arbitrates that race before payload commit.
                        RAISE EXCEPTION USING ERRCODE = '40001', MESSAGE = 'An analytics outbox identity was concurrently retained.';
                    END IF;
                    RETURN NULL;
                END;
                $registry$;
                REVOKE ALL ON FUNCTION public.skip_retained_analytics_outbox_identity() FROM PUBLIC;
                REVOKE ALL ON FUNCTION public.reserve_analytics_outbox_identities() FROM PUBLIC;
                CREATE TRIGGER "TR_AnalyticsOutbox_SkipRetainedIdentity"
                    BEFORE INSERT ON public."AnalyticsOutboxMessages"
                    FOR EACH ROW EXECUTE FUNCTION public.skip_retained_analytics_outbox_identity();
                CREATE TRIGGER "TR_AnalyticsOutbox_ReserveIdentities"
                    AFTER INSERT ON public."AnalyticsOutboxMessages"
                    REFERENCING NEW TABLE AS inserted_outbox_events
                    FOR EACH STATEMENT EXECUTE FUNCTION public.reserve_analytics_outbox_identities();
                """);

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_Backlog",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "ProcessingStatus", "OccurredAtUtc" },
                filter: "\"ProcessingStatus\" IN ('pending', 'processing', 'awaiting_consent', 'failed')")
                .Annotation("Npgsql:IndexInclude", new[] { "EventType" });

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_Retention",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "ProcessedAtUtc", "SequenceNo" },
                filter: "\"ProcessingStatus\" IN ('delivered', 'suppressed') AND \"ProcessedAtUtc\" IS NOT NULL\nAND \"SourceType\" NOT IN ('TaskMlConsentEvents', 'TaskCollaborativeMlConsentEvents', 'WorkspaceMembers')\nAND \"EventType\" NOT IN ('task.activity.TaskDeleted', 'task.activity.ParticipantRemoved', 'task.activity.InvitationAccepted', 'task.activity.InvitationRejected', 'task.activity.InvitationCancelled', 'task.ml_consent.granted', 'task.ml_consent.revoked', 'task.collaborative_ml_consent.granted', 'task.collaborative_ml_consent.revoked', 'task.consent_scope.invalidated')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE public."AnalyticsOutboxMessages" IN SHARE ROW EXCLUSIVE MODE;
                DO $registry$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM public."AnalyticsOutboxIdentities" AS i
                        WHERE NOT EXISTS (
                            SELECT 1 FROM public."AnalyticsOutboxMessages" AS o WHERE o."EventId" = i."EventId"
                        )
                    ) THEN
                        RAISE EXCEPTION 'Analytics retention has removed source rows. Downgrade would discard their replay protection.';
                    END IF;
                END;
                $registry$;
                DROP TRIGGER "TR_AnalyticsOutbox_ReserveIdentities" ON public."AnalyticsOutboxMessages";
                DROP TRIGGER "TR_AnalyticsOutbox_SkipRetainedIdentity" ON public."AnalyticsOutboxMessages";
                DROP FUNCTION public.reserve_analytics_outbox_identities();
                DROP FUNCTION public.skip_retained_analytics_outbox_identity();
                DROP TABLE public."AnalyticsOutboxIdentities";
                """);

            migrationBuilder.DropIndex(
                name: "IX_AnalyticsOutboxMessages_Backlog",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropIndex(
                name: "IX_AnalyticsOutboxMessages_Retention",
                table: "AnalyticsOutboxMessages");
        }
    }
}
