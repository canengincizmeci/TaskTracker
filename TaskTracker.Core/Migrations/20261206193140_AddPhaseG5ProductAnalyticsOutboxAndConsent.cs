using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddPhaseG5ProductAnalyticsOutboxAndConsent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProductAnalyticsOutboxMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    Stream = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    EventType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ActorPseudonym = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SessionPseudonym = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ConsentPolicyVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    PayloadJson = table.Column<string>(type: "text", nullable: false),
                    DeliveryStatus = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    PublishedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LockedUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductAnalyticsOutboxMessages", x => x.Id);
                    table.CheckConstraint("CK_ProductAnalyticsOutboxMessages_AttemptCount", "\"AttemptCount\" >= 0");
                    table.CheckConstraint("CK_ProductAnalyticsOutboxMessages_Status", "\"DeliveryStatus\" IN ('Pending', 'Published', 'Dead')");
                    table.CheckConstraint("CK_ProductAnalyticsOutboxMessages_Stream", "\"Stream\" IN ('product_analytics', 'task_workflows', 'system_performance', 'security_audit')");
                });

            migrationBuilder.CreateTable(
                name: "UserProductAnalyticsConsentEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    Scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Granted = table.Column<bool>(type: "boolean", nullable: false),
                    PolicyVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserProductAnalyticsConsentEvents", x => x.Id);
                    table.CheckConstraint("CK_UserProductAnalyticsConsentEvents_PolicyVersion", "length(trim(\"PolicyVersion\")) > 0");
                    table.CheckConstraint("CK_UserProductAnalyticsConsentEvents_Scope", "\"Scope\" IN ('product_usage')");
                    table.CheckConstraint("CK_UserProductAnalyticsConsentEvents_Source", "\"Source\" IN ('privacy_center', 'api')");
                    table.ForeignKey(
                        name: "FK_UserProductAnalyticsConsentEvents_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProductAnalyticsOutboxMessages_Dispatch",
                table: "ProductAnalyticsOutboxMessages",
                columns: new[] { "DeliveryStatus", "NextAttemptAtUtc", "LockedUntilUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_ProductAnalyticsOutboxMessages_EventId",
                table: "ProductAnalyticsOutboxMessages",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserProductAnalyticsConsentEvents_User_Scope_Occurred_Id",
                table: "UserProductAnalyticsConsentEvents",
                columns: new[] { "UserId", "Scope", "OccurredAtUtc", "Id" });

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION reject_product_analytics_consent_change() RETURNS trigger
                LANGUAGE plpgsql
                SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    RAISE EXCEPTION 'Product analytics consent events are append-only.' USING ERRCODE = '55000';
                END;
                $$;

                CREATE TRIGGER "TR_UserProductAnalyticsConsentEvents_AppendOnly"
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "UserProductAnalyticsConsentEvents"
                FOR EACH STATEMENT
                EXECUTE FUNCTION reject_product_analytics_consent_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_UserProductAnalyticsConsentEvents_AppendOnly" ON "UserProductAnalyticsConsentEvents";
                DROP FUNCTION IF EXISTS reject_product_analytics_consent_change();
                """);

            migrationBuilder.DropTable(
                name: "ProductAnalyticsOutboxMessages");

            migrationBuilder.DropTable(
                name: "UserProductAnalyticsConsentEvents");
        }
    }
}
