using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddPhaseG44PersonalDataExports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PersonalDataExportRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    SchemaVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RequestedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LeaseOwner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    LeaseExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    StorageKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ArchiveSizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    ArchiveSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonalDataExportRequests", x => x.Id);
                    table.CheckConstraint("CK_PersonalDataExportRequests_AttemptCount", "\"AttemptCount\" >= 0");
                    table.CheckConstraint("CK_PersonalDataExportRequests_SchemaVersion", "length(trim(\"SchemaVersion\")) > 0");
                    table.CheckConstraint("CK_PersonalDataExportRequests_Status", "\"Status\" IN ('Pending', 'Processing', 'Ready', 'Failed', 'Expired', 'Cancelled')");
                    table.ForeignKey(
                        name: "FK_PersonalDataExportRequests_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PersonalDataExportAuditEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ExportRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorUserId = table.Column<int>(type: "integer", nullable: false),
                    EventType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DetailCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonalDataExportAuditEvents", x => x.Id);
                    table.CheckConstraint("CK_PersonalDataExportAuditEvents_EventType", "\"EventType\" IN ('requested', 'processing_started', 'completed', 'failed', 'download_authorized', 'download_denied', 'expired', 'cancelled')");
                    table.ForeignKey(
                        name: "FK_PersonalDataExportAuditEvents_PersonalDataExportRequests_Ex~",
                        column: x => x.ExportRequestId,
                        principalTable: "PersonalDataExportRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PersonalDataExportAuditEvents_Users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDataExportAuditEvents_Actor_Occurred_Id",
                table: "PersonalDataExportAuditEvents",
                columns: new[] { "ActorUserId", "OccurredAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDataExportAuditEvents_Request_Occurred_Id",
                table: "PersonalDataExportAuditEvents",
                columns: new[] { "ExportRequestId", "OccurredAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDataExportRequests_Status_Next_Lease",
                table: "PersonalDataExportRequests",
                columns: new[] { "Status", "NextAttemptAtUtc", "LeaseExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PersonalDataExportRequests_User_Requested_Id",
                table: "PersonalDataExportRequests",
                columns: new[] { "UserId", "RequestedAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "UX_PersonalDataExportRequests_ActiveUser",
                table: "PersonalDataExportRequests",
                column: "UserId",
                unique: true,
                filter: "\"Status\" IN ('Pending', 'Processing')");

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION reject_personal_data_export_audit_change() RETURNS trigger
                LANGUAGE plpgsql
                SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    RAISE EXCEPTION 'Personal data export audit events are append-only.' USING ERRCODE = '55000';
                END;
                $$;

                CREATE TRIGGER "TR_PersonalDataExportAuditEvents_AppendOnly"
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "PersonalDataExportAuditEvents"
                FOR EACH STATEMENT
                EXECUTE FUNCTION reject_personal_data_export_audit_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_PersonalDataExportAuditEvents_AppendOnly" ON "PersonalDataExportAuditEvents";
                DROP FUNCTION IF EXISTS reject_personal_data_export_audit_change();
                """);

            migrationBuilder.DropTable(
                name: "PersonalDataExportAuditEvents");

            migrationBuilder.DropTable(
                name: "PersonalDataExportRequests");
        }
    }
}
