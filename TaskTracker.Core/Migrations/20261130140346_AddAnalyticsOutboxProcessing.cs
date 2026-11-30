using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaskTracker.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddAnalyticsOutboxProcessing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                table: "AnalyticsOutboxMessages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LastErrorCode",
                table: "AnalyticsOutboxMessages",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LeaseExpiresAtUtc",
                table: "AnalyticsOutboxMessages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LeaseOwner",
                table: "AnalyticsOutboxMessages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LeaseToken",
                table: "AnalyticsOutboxMessages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextAttemptAtUtc",
                table: "AnalyticsOutboxMessages",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "CURRENT_TIMESTAMP");

            migrationBuilder.AddColumn<DateTime>(
                name: "ProcessedAtUtc",
                table: "AnalyticsOutboxMessages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProcessingStatus",
                table: "AnalyticsOutboxMessages",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "pending");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_Pending",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "NextAttemptAtUtc", "SequenceNo" },
                filter: "\"ProcessingStatus\" = 'pending'");

            migrationBuilder.CreateIndex(
                name: "IX_AnalyticsOutboxMessages_Processing",
                table: "AnalyticsOutboxMessages",
                columns: new[] { "LeaseExpiresAtUtc", "SequenceNo" },
                filter: "\"ProcessingStatus\" = 'processing'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AnalyticsOutboxMessages_Lease",
                table: "AnalyticsOutboxMessages",
                sql: "(\"ProcessingStatus\" = 'processing' AND \"LeaseOwner\" IS NOT NULL AND \"LeaseToken\" IS NOT NULL AND \"LeaseExpiresAtUtc\" IS NOT NULL) OR (\"ProcessingStatus\" <> 'processing' AND \"LeaseOwner\" IS NULL AND \"LeaseToken\" IS NULL AND \"LeaseExpiresAtUtc\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AnalyticsOutboxMessages_ProcessingStatus",
                table: "AnalyticsOutboxMessages",
                sql: "\"ProcessingStatus\" IN ('pending', 'processing', 'delivered', 'suppressed', 'failed') AND \"AttemptCount\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AnalyticsOutboxMessages_Pending",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropIndex(
                name: "IX_AnalyticsOutboxMessages_Processing",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AnalyticsOutboxMessages_Lease",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AnalyticsOutboxMessages_ProcessingStatus",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropColumn(
                name: "LastErrorCode",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropColumn(
                name: "LeaseExpiresAtUtc",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropColumn(
                name: "LeaseOwner",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropColumn(
                name: "LeaseToken",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropColumn(
                name: "NextAttemptAtUtc",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropColumn(
                name: "ProcessedAtUtc",
                table: "AnalyticsOutboxMessages");

            migrationBuilder.DropColumn(
                name: "ProcessingStatus",
                table: "AnalyticsOutboxMessages");
        }
    }
}
