using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddPhaseG421ParticipationConsentPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TaskWorkingAccessEpochs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TaskRequestId = table.Column<int>(type: "integer", nullable: false),
                    WorkspaceId = table.Column<int>(type: "integer", nullable: true),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    EpochSequence = table.Column<int>(type: "integer", nullable: false),
                    AccessStartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AccessEndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TransitionType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SourceTransitionType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SourceTransitionId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaskWorkingAccessEpochs", x => x.Id);
                    table.CheckConstraint("CK_TaskWorkingAccessEpochs_Interval", "\"AccessEndedAtUtc\" IS NULL OR \"AccessEndedAtUtc\" >= \"AccessStartedAtUtc\"");
                    table.CheckConstraint("CK_TaskWorkingAccessEpochs_Sequence", "\"EpochSequence\" > 0");
                    table.CheckConstraint("CK_TaskWorkingAccessEpochs_SourceTransitionId", "\"SourceTransitionId\" IS NULL OR \"SourceTransitionId\" > 0");
                    table.CheckConstraint("CK_TaskWorkingAccessEpochs_TransitionType", "\"TransitionType\" IN ('task_created','invitation_accepted','workspace_joined','permission_upgraded','permission_downgraded','participant_removed','workspace_member_removed')");
                    table.ForeignKey(
                        name: "FK_TaskWorkingAccessEpochs_TaskRequests_TaskRequestId",
                        column: x => x.TaskRequestId,
                        principalTable: "TaskRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TaskWorkingAccessEpochs_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TaskWorkingAccessEpochs_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SubTaskParticipationConsentEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TaskRequestId = table.Column<int>(type: "integer", nullable: false),
                    SubTaskId = table.Column<int>(type: "integer", nullable: false),
                    SubTaskAssignmentId = table.Column<int>(type: "integer", nullable: false),
                    ActorUserId = table.Column<int>(type: "integer", nullable: false),
                    WorkingAccessEpochId = table.Column<int>(type: "integer", nullable: true),
                    Granted = table.Column<bool>(type: "boolean", nullable: false),
                    EventType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    PolicyVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubTaskParticipationConsentEvents", x => x.Id);
                    table.CheckConstraint("CK_SubTaskParticipationConsentEvents_EventType", "(\"Granted\" = TRUE AND \"EventType\" = 'granted') OR (\"Granted\" = FALSE AND \"EventType\" = 'revoked')");
                    table.CheckConstraint("CK_SubTaskParticipationConsentEvents_PolicyVersion", "length(trim(\"PolicyVersion\")) > 0");
                    table.ForeignKey(
                        name: "FK_SubTaskParticipationConsentEvents_SubTaskAssignments_SubTas~",
                        columns: x => new { x.SubTaskAssignmentId, x.SubTaskId, x.ActorUserId },
                        principalTable: "SubTaskAssignments",
                        principalColumns: new[] { "Id", "SubTaskId", "UserId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubTaskParticipationConsentEvents_SubTasks_SubTaskId",
                        column: x => x.SubTaskId,
                        principalTable: "SubTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubTaskParticipationConsentEvents_TaskRequests_TaskRequestId",
                        column: x => x.TaskRequestId,
                        principalTable: "TaskRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubTaskParticipationConsentEvents_TaskWorkingAccessEpochs_W~",
                        column: x => x.WorkingAccessEpochId,
                        principalTable: "TaskWorkingAccessEpochs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubTaskParticipationConsentEvents_Users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskParticipationConsentEvents_ActorUserId",
                table: "SubTaskParticipationConsentEvents",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskParticipationConsentEvents_Assignment_Actor_Id",
                table: "SubTaskParticipationConsentEvents",
                columns: new[] { "SubTaskAssignmentId", "ActorUserId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskParticipationConsentEvents_SubTaskAssignmentId_SubTa~",
                table: "SubTaskParticipationConsentEvents",
                columns: new[] { "SubTaskAssignmentId", "SubTaskId", "ActorUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskParticipationConsentEvents_SubTaskId",
                table: "SubTaskParticipationConsentEvents",
                column: "SubTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskParticipationConsentEvents_Task_Actor_Occurred_Id",
                table: "SubTaskParticipationConsentEvents",
                columns: new[] { "TaskRequestId", "ActorUserId", "OccurredAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskParticipationConsentEvents_WorkingAccessEpochId",
                table: "SubTaskParticipationConsentEvents",
                column: "WorkingAccessEpochId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskWorkingAccessEpochs_Task_User_Sequence",
                table: "TaskWorkingAccessEpochs",
                columns: new[] { "TaskRequestId", "UserId", "EpochSequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TaskWorkingAccessEpochs_Task_User_Started_Id",
                table: "TaskWorkingAccessEpochs",
                columns: new[] { "TaskRequestId", "UserId", "AccessStartedAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_TaskWorkingAccessEpochs_UserId",
                table: "TaskWorkingAccessEpochs",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_TaskWorkingAccessEpochs_WorkspaceId",
                table: "TaskWorkingAccessEpochs",
                column: "WorkspaceId");

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION reject_task_working_access_epoch_change() RETURNS trigger
                LANGUAGE plpgsql
                SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    RAISE EXCEPTION 'Working-access epoch records are append-only.' USING ERRCODE = '55000';
                END;
                $$;

                CREATE TRIGGER "TR_TaskWorkingAccessEpochs_AppendOnly"
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "TaskWorkingAccessEpochs"
                FOR EACH STATEMENT
                EXECUTE FUNCTION reject_task_working_access_epoch_change();

                CREATE OR REPLACE FUNCTION reject_subtask_participation_consent_event_change() RETURNS trigger
                LANGUAGE plpgsql
                SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    RAISE EXCEPTION 'Subtask participation consent events are append-only.' USING ERRCODE = '55000';
                END;
                $$;

                CREATE TRIGGER "TR_SubTaskParticipationConsentEvents_AppendOnly"
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "SubTaskParticipationConsentEvents"
                FOR EACH STATEMENT
                EXECUTE FUNCTION reject_subtask_participation_consent_event_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_SubTaskParticipationConsentEvents_AppendOnly" ON "SubTaskParticipationConsentEvents";
                DROP FUNCTION IF EXISTS reject_subtask_participation_consent_event_change();
                DROP TRIGGER IF EXISTS "TR_TaskWorkingAccessEpochs_AppendOnly" ON "TaskWorkingAccessEpochs";
                DROP FUNCTION IF EXISTS reject_task_working_access_epoch_change();
                """);

            migrationBuilder.DropTable(
                name: "SubTaskParticipationConsentEvents");

            migrationBuilder.DropTable(
                name: "TaskWorkingAccessEpochs");
        }
    }
}
