using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EvalQueue.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkerLeaseGuardAndRetryAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_job_attempts_job_id_attempt_number",
                table: "job_attempts");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "retry_at",
                table: "job_attempts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_job_attempts_job_id_attempt_number",
                table: "job_attempts",
                columns: new[] { "job_id", "attempt_number" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_job_attempts_job_id_attempt_number",
                table: "job_attempts");

            migrationBuilder.DropColumn(
                name: "retry_at",
                table: "job_attempts");

            migrationBuilder.CreateIndex(
                name: "ix_job_attempts_job_id_attempt_number",
                table: "job_attempts",
                columns: new[] { "job_id", "attempt_number" },
                unique: true);
        }
    }
}
