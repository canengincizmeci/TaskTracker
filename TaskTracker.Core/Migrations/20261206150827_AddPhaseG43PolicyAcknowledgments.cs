using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddPhaseG43PolicyAcknowledgments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UserPolicyAcknowledgments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    PolicyType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PolicyVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    AcknowledgedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserPolicyAcknowledgments", x => x.Id);
                    table.CheckConstraint("CK_UserPolicyAcknowledgments_PolicyType", "\"PolicyType\" IN ('terms_of_service', 'privacy_notice', 'ml_data_usage')");
                    table.CheckConstraint("CK_UserPolicyAcknowledgments_PolicyVersion", "length(trim(\"PolicyVersion\")) > 0");
                    table.CheckConstraint("CK_UserPolicyAcknowledgments_Source", "\"Source\" IN ('registration', 'privacy_center')");
                    table.ForeignKey(
                        name: "FK_UserPolicyAcknowledgments_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserPolicyAcknowledgments_User_Acknowledged_Id",
                table: "UserPolicyAcknowledgments",
                columns: new[] { "UserId", "AcknowledgedAtUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_UserPolicyAcknowledgments_User_PolicyType_Version",
                table: "UserPolicyAcknowledgments",
                columns: new[] { "UserId", "PolicyType", "PolicyVersion" },
                unique: true);

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION reject_user_policy_acknowledgment_change() RETURNS trigger
                LANGUAGE plpgsql
                SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    RAISE EXCEPTION 'User policy acknowledgment records are append-only.' USING ERRCODE = '55000';
                END;
                $$;

                CREATE TRIGGER "TR_UserPolicyAcknowledgments_AppendOnly"
                BEFORE UPDATE OR DELETE OR TRUNCATE ON "UserPolicyAcknowledgments"
                FOR EACH STATEMENT
                EXECUTE FUNCTION reject_user_policy_acknowledgment_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_UserPolicyAcknowledgments_AppendOnly" ON "UserPolicyAcknowledgments";
                DROP FUNCTION IF EXISTS reject_user_policy_acknowledgment_change();
                """);

            migrationBuilder.DropTable(
                name: "UserPolicyAcknowledgments");
        }
    }
}
