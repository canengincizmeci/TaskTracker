using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddSubTaskPlanningHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SubTaskPlanningRevisions",
                columns: table => new
                {
                    SubTaskId = table.Column<int>(type: "integer", nullable: false),
                    SubTaskVersion = table.Column<long>(type: "bigint", nullable: false),
                    TaskRequestId = table.Column<int>(type: "integer", nullable: false),
                    ChangedByUserId = table.Column<int>(type: "integer", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    After_AssigneeUserId = table.Column<int>(type: "integer", nullable: true),
                    After_Description = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    After_DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    After_Priority = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    After_Title = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Before_AssigneeUserId = table.Column<int>(type: "integer", nullable: true),
                    Before_Description = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    Before_DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Before_Priority = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Before_Title = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubTaskPlanningRevisions", x => new { x.SubTaskId, x.SubTaskVersion });
                    table.CheckConstraint("CK_SubTaskPlanningRevisions_SubTaskVersion", "\"SubTaskVersion\" > 0");
                    table.ForeignKey(
                        name: "FK_SubTaskPlanningRevisions_SubTasks_SubTaskId_TaskRequestId",
                        columns: x => new { x.SubTaskId, x.TaskRequestId },
                        principalTable: "SubTasks",
                        principalColumns: new[] { "Id", "TaskRequestId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubTaskPlanningRevisions_Users_ChangedByUserId",
                        column: x => x.ChangedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SubTaskPlanningSnapshots",
                columns: table => new
                {
                    SubTaskId = table.Column<int>(type: "integer", nullable: false),
                    TaskRequestId = table.Column<int>(type: "integer", nullable: false),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    InitialUtcOffsetMinutes = table.Column<int>(type: "integer", nullable: false),
                    InitialPlan_AssigneeUserId = table.Column<int>(type: "integer", nullable: true),
                    InitialPlan_Description = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    InitialPlan_DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    InitialPlan_Priority = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    InitialPlan_Title = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubTaskPlanningSnapshots", x => x.SubTaskId);
                    table.CheckConstraint("CK_SubTaskPlanningSnapshots_UtcOffsetMinutes", "\"InitialUtcOffsetMinutes\" BETWEEN -720 AND 840");
                    table.ForeignKey(
                        name: "FK_SubTaskPlanningSnapshots_SubTasks_SubTaskId_TaskRequestId",
                        columns: x => new { x.SubTaskId, x.TaskRequestId },
                        principalTable: "SubTasks",
                        principalColumns: new[] { "Id", "TaskRequestId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SubTaskPlanningSnapshots_Users_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskPlanningRevisions_ChangedByUserId",
                table: "SubTaskPlanningRevisions",
                column: "ChangedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskPlanningRevisions_SubTaskId_ChangedAtUtc_SubTaskVers~",
                table: "SubTaskPlanningRevisions",
                columns: new[] { "SubTaskId", "ChangedAtUtc", "SubTaskVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskPlanningRevisions_SubTaskId_TaskRequestId",
                table: "SubTaskPlanningRevisions",
                columns: new[] { "SubTaskId", "TaskRequestId" });

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskPlanningSnapshots_CreatedByUserId",
                table: "SubTaskPlanningSnapshots",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskPlanningSnapshots_SubTaskId_TaskRequestId",
                table: "SubTaskPlanningSnapshots",
                columns: new[] { "SubTaskId", "TaskRequestId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SubTaskPlanningRevisions");

            migrationBuilder.DropTable(
                name: "SubTaskPlanningSnapshots");
        }
    }
}
