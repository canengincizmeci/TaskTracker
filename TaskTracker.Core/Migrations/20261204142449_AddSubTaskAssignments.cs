using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddSubTaskAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AssignmentId",
                table: "SubTaskSubmissions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ParticipantRevision",
                table: "SubTaskSubmissions",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SubTaskAssignments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SubTaskId = table.Column<int>(type: "integer", nullable: false),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    AssignedByUserId = table.Column<int>(type: "integer", nullable: true),
                    AssignedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedByUserId = table.Column<int>(type: "integer", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovalReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubTaskAssignments", x => x.Id);
                    table.UniqueConstraint("AK_SubTaskAssignments_Id_SubTaskId_UserId", x => new { x.Id, x.SubTaskId, x.UserId });
                    table.CheckConstraint("CK_SubTaskAssignments_Removal", "(\"RemovedAtUtc\" IS NULL AND \"RemovedByUserId\" IS NULL AND \"RemovalReason\" IS NULL) OR (\"RemovedAtUtc\" IS NOT NULL AND (\"AssignedAtUtc\" IS NULL OR \"RemovedAtUtc\" >= \"AssignedAtUtc\") AND \"RemovedByUserId\" IS NOT NULL AND \"RemovalReason\" IS NOT NULL)");
                    table.CheckConstraint("CK_SubTaskAssignments_Status", "\"Status\" IN ('Pending','InProgress','InReview','Completed')");
                    table.ForeignKey(
                        name: "FK_SubTaskAssignments_SubTasks_SubTaskId",
                        column: x => x.SubTaskId,
                        principalTable: "SubTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubTaskAssignments_Users_AssignedByUserId",
                        column: x => x.AssignedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubTaskAssignments_Users_RemovedByUserId",
                        column: x => x.RemovedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubTaskAssignments_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskSubmissions_AssignmentId_ParticipantRevision",
                table: "SubTaskSubmissions",
                columns: new[] { "AssignmentId", "ParticipantRevision" },
                unique: true,
                filter: "\"AssignmentId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskSubmissions_AssignmentId_SubTaskId_SubmittedByUserId",
                table: "SubTaskSubmissions",
                columns: new[] { "AssignmentId", "SubTaskId", "SubmittedByUserId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_SubTaskSubmissions_ParticipantRevision",
                table: "SubTaskSubmissions",
                sql: "(\"AssignmentId\" IS NULL AND \"ParticipantRevision\" IS NULL) OR (\"AssignmentId\" IS NOT NULL AND \"ParticipantRevision\" IS NOT NULL AND \"ParticipantRevision\" > 0)");

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskAssignments_AssignedByUserId",
                table: "SubTaskAssignments",
                column: "AssignedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskAssignments_RemovedByUserId",
                table: "SubTaskAssignments",
                column: "RemovedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskAssignments_SubTaskId_UserId",
                table: "SubTaskAssignments",
                columns: new[] { "SubTaskId", "UserId" },
                unique: true,
                filter: "\"RemovedAtUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskAssignments_UserId_SubTaskId",
                table: "SubTaskAssignments",
                columns: new[] { "UserId", "SubTaskId" },
                filter: "\"RemovedAtUtc\" IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_SubTaskSubmissions_SubTaskAssignments_AssignmentId_SubTaskI~",
                table: "SubTaskSubmissions",
                columns: new[] { "AssignmentId", "SubTaskId", "SubmittedByUserId" },
                principalTable: "SubTaskAssignments",
                principalColumns: new[] { "Id", "SubTaskId", "UserId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                INSERT INTO "SubTaskAssignments" ("SubTaskId", "UserId", "AssignedByUserId", "AssignedAtUtc", "Status")
                SELECT st."Id", st."AssigneeUserId",
                    CASE WHEN observed."ActivityType" = 'UserAssigned' THEN observed."ActorUserId" END,
                    CASE WHEN observed."ActivityType" = 'UserAssigned' THEN observed."CreatedAt" END,
                    CASE WHEN st."Status" = 'Cancelled' THEN 'Pending' ELSE st."Status" END
                FROM "SubTasks" st
                LEFT JOIN LATERAL (
                    SELECT act."ActorUserId", act."CreatedAt", act."ActivityType"
                    FROM "SubTaskActivities" act
                    WHERE act."SubTaskId" = st."Id"
                      AND act."ActivityType" IN ('UserAssigned', 'UserUnassigned')
                      AND act."TargetUserId" = st."AssigneeUserId"
                    ORDER BY act."CreatedAt" DESC, act."Id" DESC LIMIT 1
                ) observed ON true
                WHERE st."AssigneeUserId" IS NOT NULL;

                WITH eligible AS (
                    SELECT s."Id", a."Id" AS assignment_id,
                        row_number() OVER (PARTITION BY a."Id" ORDER BY s."RevisionNumber") AS participant_revision
                    FROM "SubTaskSubmissions" s
                    JOIN "SubTasks" st ON st."Id" = s."SubTaskId"
                    JOIN "SubTaskAssignments" a ON a."SubTaskId" = st."Id" AND a."UserId" = s."SubmittedByUserId"
                    WHERE s."CreatedAt" >= COALESCE((
                            SELECT max(act."CreatedAt") FROM "SubTaskActivities" act
                            WHERE act."SubTaskId" = st."Id" AND act."ActivityType" = 'TaskReopened'
                        ), '-infinity'::timestamptz)
                      AND (s."CreatedAt" >= a."AssignedAtUtc" OR (
                            st."Status" = 'InReview' AND NOT EXISTS (
                                SELECT 1 FROM "SubTaskSubmissionReviews" r WHERE r."SubTaskSubmissionId" = s."Id"
                            ) AND s."RevisionNumber" = (
                                SELECT max(latest."RevisionNumber") FROM "SubTaskSubmissions" latest
                                WHERE latest."SubTaskId" = st."Id"
                            )
                        ))
                )
                UPDATE "SubTaskSubmissions" s SET
                    "AssignmentId" = eligible.assignment_id, "ParticipantRevision" = eligible.participant_revision
                FROM eligible WHERE s."Id" = eligible."Id";

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM "SubTaskAssignments" a WHERE a."Status" = 'InReview'
                        AND NOT EXISTS (
                            SELECT 1 FROM "SubTaskSubmissions" s WHERE s."AssignmentId" = a."Id"
                            AND s."RevisionNumber" = (
                                SELECT max(latest."RevisionNumber") FROM "SubTaskSubmissions" latest
                                WHERE latest."SubTaskId" = a."SubTaskId"
                            ) AND NOT EXISTS (
                                SELECT 1 FROM "SubTaskSubmissionReviews" r WHERE r."SubTaskSubmissionId" = s."Id"
                            )
                        )
                    ) THEN
                        RAISE EXCEPTION 'Legacy subtask review has no provable current assignee submission';
                    END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "SubTaskAssignments" WHERE "RemovedAtUtc" IS NOT NULL)
                       OR EXISTS (
                           SELECT "SubTaskId" FROM "SubTaskAssignments" GROUP BY "SubTaskId" HAVING count(*) > 1
                       )
                    THEN
                        RAISE EXCEPTION 'Export assignment history before reverting the participant migration';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_SubTaskSubmissions_SubTaskAssignments_AssignmentId_SubTaskI~",
                table: "SubTaskSubmissions");

            migrationBuilder.DropTable(
                name: "SubTaskAssignments");

            migrationBuilder.DropIndex(
                name: "IX_SubTaskSubmissions_AssignmentId_ParticipantRevision",
                table: "SubTaskSubmissions");

            migrationBuilder.DropIndex(
                name: "IX_SubTaskSubmissions_AssignmentId_SubTaskId_SubmittedByUserId",
                table: "SubTaskSubmissions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SubTaskSubmissions_ParticipantRevision",
                table: "SubTaskSubmissions");

            migrationBuilder.DropColumn(
                name: "AssignmentId",
                table: "SubTaskSubmissions");

            migrationBuilder.DropColumn(
                name: "ParticipantRevision",
                table: "SubTaskSubmissions");
        }
    }
}
