using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class SeparateTaskReopeningDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TaskReopeningDetails",
                columns: table => new
                {
                    TaskActivityId = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaskReopeningDetails", x => x.TaskActivityId);
                    table.ForeignKey(
                        name: "FK_TaskReopeningDetails_TaskActivities_TaskActivityId",
                        column: x => x.TaskActivityId,
                        principalTable: "TaskActivities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });
            migrationBuilder.Sql("""
                INSERT INTO "TaskReopeningDetails" ("TaskActivityId", "Reason")
                SELECT "Id", "ReopeningReason" FROM "TaskActivities" WHERE "ReopeningReason" IS NOT NULL;
                """);
            migrationBuilder.DropColumn(name: "ReopeningReason", table: "TaskActivities");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ReopeningReason",
                table: "TaskActivities",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);
            migrationBuilder.Sql("""
                UPDATE "TaskActivities" AS activity
                SET "ReopeningReason" = detail."Reason"
                FROM "TaskReopeningDetails" AS detail
                WHERE activity."Id" = detail."TaskActivityId";
                """);
            migrationBuilder.DropTable(name: "TaskReopeningDetails");
        }
    }
}
