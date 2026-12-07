using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskTracker.ProductAnalytics.Worker.Migrations
{
    /// <inheritdoc />
    public partial class InitialProductAnalyticsSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF to_regclass('public."TaskRequests"') IS NOT NULL
                       OR to_regclass('analytics.events') IS NOT NULL THEN
                        RAISE EXCEPTION 'Product analytics schema must reside in a separate PostgreSQL database.';
                    END IF;
                END;
                $$;
                """);

            migrationBuilder.EnsureSchema(
                name: "product_analytics");

            migrationBuilder.CreateTable(
                name: "daily_metrics",
                schema: "product_analytics",
                columns: table => new
                {
                    metric_date = table.Column<DateOnly>(type: "date", nullable: false),
                    stream = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    event_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    dimension_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, defaultValue: ""),
                    event_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    error_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    updated_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_daily_metrics", x => new { x.metric_date, x.stream, x.event_type, x.dimension_key });
                });

            migrationBuilder.CreateTable(
                name: "event_receipts",
                schema: "product_analytics",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stream = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    event_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    received_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_event_receipts", x => x.event_id);
                });

            migrationBuilder.CreateTable(
                name: "retention_runs",
                schema: "product_analytics",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    executed_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false, defaultValueSql: "NOW()"),
                    deleted_raw_events = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    notes = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retention_runs", x => x.run_id);
                });

            migrationBuilder.CreateTable(
                name: "sessions",
                schema: "product_analytics",
                columns: table => new
                {
                    session_pseudonym = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    actor_pseudonym = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    started_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    last_activity_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    ended_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    duration_seconds = table.Column<double>(type: "double precision", nullable: true),
                    page_view_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    event_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sessions", x => x.session_pseudonym);
                });

            migrationBuilder.CreateTable(
                name: "events",
                schema: "product_analytics",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stream = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    event_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    schema_version = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    received_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    actor_pseudonym = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    session_pseudonym = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    consent_policy_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    ml_eligible = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    retention_category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "product_events"),
                    retention_expires_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    properties = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_events", x => x.event_id);
                    table.CheckConstraint("CK_pa_events_stream", "stream IN ('product_analytics', 'task_workflows', 'system_performance')");
                    table.ForeignKey(
                        name: "FK_events_event_receipts_event_id",
                        column: x => x.event_id,
                        principalSchema: "product_analytics",
                        principalTable: "event_receipts",
                        principalColumn: "event_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "security_audit_events",
                schema: "product_analytics",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    schema_version = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    received_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    actor_pseudonym = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ml_eligible = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    retention_category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "security_audit"),
                    properties = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_security_audit_events", x => x.event_id);
                    table.CheckConstraint("CK_pa_security_ml_eligible_false", "ml_eligible = FALSE");
                    table.ForeignKey(
                        name: "FK_security_audit_events_event_receipts_event_id",
                        column: x => x.event_id,
                        principalSchema: "product_analytics",
                        principalTable: "event_receipts",
                        principalColumn: "event_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pa_events_actor_occurred",
                schema: "product_analytics",
                table: "events",
                columns: new[] { "actor_pseudonym", "occurred_at_utc" },
                descending: new[] { false, true },
                filter: "actor_pseudonym IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pa_events_occurred_type",
                schema: "product_analytics",
                table: "events",
                columns: new[] { "occurred_at_utc", "event_type" },
                descending: new[] { true, false });

            migrationBuilder.CreateIndex(
                name: "ix_pa_events_retention_expires",
                schema: "product_analytics",
                table: "events",
                column: "retention_expires_at_utc",
                filter: "retention_expires_at_utc IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pa_events_session_occurred",
                schema: "product_analytics",
                table: "events",
                columns: new[] { "session_pseudonym", "occurred_at_utc" },
                descending: new[] { false, true },
                filter: "session_pseudonym IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pa_events_stream_occurred",
                schema: "product_analytics",
                table: "events",
                columns: new[] { "stream", "occurred_at_utc" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_pa_security_occurred_type",
                schema: "product_analytics",
                table: "security_audit_events",
                columns: new[] { "occurred_at_utc", "event_type" },
                descending: new[] { true, false });

            migrationBuilder.CreateIndex(
                name: "ix_pa_sessions_actor",
                schema: "product_analytics",
                table: "sessions",
                columns: new[] { "actor_pseudonym", "started_at_utc" },
                descending: new[] { false, true },
                filter: "actor_pseudonym IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pa_sessions_started",
                schema: "product_analytics",
                table: "sessions",
                column: "started_at_utc",
                descending: new bool[0]);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "daily_metrics",
                schema: "product_analytics");

            migrationBuilder.DropTable(
                name: "events",
                schema: "product_analytics");

            migrationBuilder.DropTable(
                name: "retention_runs",
                schema: "product_analytics");

            migrationBuilder.DropTable(
                name: "security_audit_events",
                schema: "product_analytics");

            migrationBuilder.DropTable(
                name: "sessions",
                schema: "product_analytics");

            migrationBuilder.DropTable(
                name: "event_receipts",
                schema: "product_analytics");
        }
    }
}
