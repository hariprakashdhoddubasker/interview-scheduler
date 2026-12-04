using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InterviewScheduler.Persistence.Migrations
{
    /// <summary>
    /// Adds interview durations, per-booking candidate contact details, the interviewer schedule version used to
    /// serialise concurrent bookings, and idempotency records. Existing interviews are backfilled (see Up).
    /// </summary>
    public partial class BookingIdempotencyDurationAndContactHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ScheduleVersion",
                table: "Users",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "CandidateEmail",
                table: "Interviews",
                type: "nvarchar(320)",
                maxLength: 320,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CandidatePhone",
                table: "Interviews",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            // Interviews booked before durations existed are taken to be the default 60 minutes.
            migrationBuilder.AddColumn<int>(
                name: "DurationMinutes",
                table: "Interviews",
                type: "int",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<DateTime>(
                name: "EndsAtUtc",
                table: "Interviews",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            // Backfill existing interviews. Contact details were not recorded per booking before this migration, so
            // the candidate's current details are the best available. Every booking set them, so none are missing.
            migrationBuilder.Sql("""
                UPDATE i
                SET i.CandidateEmail = COALESCE(c.Email, N''),
                    i.CandidatePhone = COALESCE(c.Phone, N'')
                FROM Interviews AS i
                INNER JOIN Candidates AS c ON c.OrgId = i.OrgId AND c.Id = i.CandidateId;

                UPDATE Interviews
                SET EndsAtUtc = DATEADD(minute, DurationMinutes, ScheduledAtUtc);
                """);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Interviews_OrgId_Id",
                table: "Interviews",
                columns: new[] { "OrgId", "Id" });

            migrationBuilder.CreateTable(
                name: "IdempotencyRecords",
                columns: table => new
                {
                    OrgId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    RequestHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    InterviewId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ResponseJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IdempotencyRecords", x => new { x.OrgId, x.Key });
                    table.ForeignKey(
                        name: "FK_IdempotencyRecords_Interviews_OrgId_InterviewId",
                        columns: x => new { x.OrgId, x.InterviewId },
                        principalTable: "Interviews",
                        principalColumns: new[] { "OrgId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_IdempotencyRecords_Organisations_OrgId",
                        column: x => x.OrgId,
                        principalTable: "Organisations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_IdempotencyRecords_CreatedAtUtc",
                table: "IdempotencyRecords",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_IdempotencyRecords_OrgId_InterviewId",
                table: "IdempotencyRecords",
                columns: new[] { "OrgId", "InterviewId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "IdempotencyRecords");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Interviews_OrgId_Id",
                table: "Interviews");

            migrationBuilder.DropColumn(
                name: "ScheduleVersion",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "CandidateEmail",
                table: "Interviews");

            migrationBuilder.DropColumn(
                name: "CandidatePhone",
                table: "Interviews");

            migrationBuilder.DropColumn(
                name: "DurationMinutes",
                table: "Interviews");

            migrationBuilder.DropColumn(
                name: "EndsAtUtc",
                table: "Interviews");
        }
    }
}
