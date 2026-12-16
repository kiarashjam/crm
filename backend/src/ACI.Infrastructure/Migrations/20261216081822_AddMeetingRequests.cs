using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ACI.Infrastructure.Migrations
{
    /// <summary>
    /// A meeting asked for on the website is a request the team approves or declines: each
    /// meeting keeps how the person asked to meet, the place they named, and when and by whom
    /// it was answered. And the Leads page's invitation letter is saved with the workspace
    /// (OnboardingSettings), so its pictures and words are set once. Columns only, all
    /// nullable: the release before this one still runs on the database.
    /// </summary>
    public partial class AddMeetingRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "NewsletterLetterJson",
                table: "OnboardingSettings",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NewsletterLetterUpdatedAtUtc",
                table: "OnboardingSettings",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DecidedAtUtc",
                table: "MeetingBookings",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DecidedByUserId",
                table: "MeetingBookings",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MeetingType",
                table: "MeetingBookings",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Place",
                table: "MeetingBookings",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NewsletterLetterJson",
                table: "OnboardingSettings");

            migrationBuilder.DropColumn(
                name: "NewsletterLetterUpdatedAtUtc",
                table: "OnboardingSettings");

            migrationBuilder.DropColumn(
                name: "DecidedAtUtc",
                table: "MeetingBookings");

            migrationBuilder.DropColumn(
                name: "DecidedByUserId",
                table: "MeetingBookings");

            migrationBuilder.DropColumn(
                name: "MeetingType",
                table: "MeetingBookings");

            migrationBuilder.DropColumn(
                name: "Place",
                table: "MeetingBookings");
        }
    }
}
