using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskCollaborativeMlConsent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TaskCollaborativeMlConsentEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TaskRequestId = table.Column<int>(type: "integer", nullable: false),
                    ActorUserId = table.Column<int>(type: "integer", nullable: false),
                    Granted = table.Column<bool>(type: "boolean", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AccessStartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PolicyVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaskCollaborativeMlConsentEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TaskCollaborativeMlConsentEvents_TaskRequests_TaskRequestId",
                        column: x => x.TaskRequestId,
                        principalTable: "TaskRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TaskCollaborativeMlConsentEvents_Users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TaskCollaborativeMlConsentEvents_ActorUserId",
                table: "TaskCollaborativeMlConsentEvents",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskCollaborativeMlConsentEvents_Task_Actor_Id",
                table: "TaskCollaborativeMlConsentEvents",
                columns: new[] { "TaskRequestId", "ActorUserId", "Id" });

            migrationBuilder.Sql("""
                CREATE FUNCTION reject_task_collaborative_ml_consent_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Collaborative task ML consent history is append-only' USING ERRCODE = '55000';
                END;
                $$;

                CREATE TRIGGER "TR_TaskCollaborativeMlConsentEvents_AppendOnly"
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "TaskCollaborativeMlConsentEvents"
                FOR EACH STATEMENT EXECUTE FUNCTION reject_task_collaborative_ml_consent_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TaskCollaborativeMlConsentEvents");
            migrationBuilder.Sql("DROP FUNCTION reject_task_collaborative_ml_consent_change();");
        }
    }
}
