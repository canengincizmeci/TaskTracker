using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class LinkSubTaskAssignmentActivity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AssignmentId",
                table: "SubTaskActivities",
                type: "integer",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_SubTaskAssignments_Id_SubTaskId",
                table: "SubTaskAssignments",
                columns: new[] { "Id", "SubTaskId" });

            migrationBuilder.CreateIndex(
                name: "IX_SubTaskActivities_AssignmentId_SubTaskId",
                table: "SubTaskActivities",
                columns: new[] { "AssignmentId", "SubTaskId" });

            migrationBuilder.AddForeignKey(
                name: "FK_SubTaskActivities_SubTaskAssignments_AssignmentId_SubTaskId",
                table: "SubTaskActivities",
                columns: new[] { "AssignmentId", "SubTaskId" },
                principalTable: "SubTaskAssignments",
                principalColumns: new[] { "Id", "SubTaskId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SubTaskActivities_SubTaskAssignments_AssignmentId_SubTaskId",
                table: "SubTaskActivities");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_SubTaskAssignments_Id_SubTaskId",
                table: "SubTaskAssignments");

            migrationBuilder.DropIndex(
                name: "IX_SubTaskActivities_AssignmentId_SubTaskId",
                table: "SubTaskActivities");

            migrationBuilder.DropColumn(
                name: "AssignmentId",
                table: "SubTaskActivities");
        }
    }
}
