using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddMlInferenceConsent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UserMlInferenceConsentEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    Scope = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Granted = table.Column<bool>(type: "boolean", nullable: false),
                    PolicyVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserMlInferenceConsentEvents", x => x.Id);
                    table.CheckConstraint("CK_UserMlInferenceConsentEvents_PolicyVersion", "length(trim(\"PolicyVersion\")) > 0");
                    table.CheckConstraint("CK_UserMlInferenceConsentEvents_Scope", "\"Scope\" IN ('experimental_task_prediction')");
                    table.CheckConstraint("CK_UserMlInferenceConsentEvents_Source", "\"Source\" IN ('privacy_center', 'api')");
                    table.ForeignKey(
                        name: "FK_UserMlInferenceConsentEvents_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserMlInferenceConsentEvents_User_Scope_Occurred_Id",
                table: "UserMlInferenceConsentEvents",
                columns: new[] { "UserId", "Scope", "OccurredAtUtc", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserMlInferenceConsentEvents");
        }
    }
}
