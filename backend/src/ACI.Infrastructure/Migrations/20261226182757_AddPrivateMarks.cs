using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ACI.Infrastructure.Migrations
{
    /// <summary>
    /// What a deleted private deal leaves behind stays as private as the deal was: its tasks,
    /// activities and contracts keep a mark, and each line of the history keeps whether its
    /// record was private when it was written. Three columns are off for every row there is and
    /// the fourth is empty, not known, for every line there is, so nothing is filled in, and the
    /// release before this one still runs on the database.
    /// </summary>
    public partial class AddPrivateMarks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsPrivate",
                table: "TaskItems",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPrivate",
                table: "Contracts",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPrivate",
                table: "AuditEvents",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsPrivate",
                table: "Activities",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsPrivate",
                table: "TaskItems");

            migrationBuilder.DropColumn(
                name: "IsPrivate",
                table: "Contracts");

            migrationBuilder.DropColumn(
                name: "IsPrivate",
                table: "AuditEvents");

            migrationBuilder.DropColumn(
                name: "IsPrivate",
                table: "Activities");
        }
    }
}
