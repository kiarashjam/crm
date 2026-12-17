using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ACI.Infrastructure.Migrations
{
    /// <summary>
    /// A workspace can ask that a lead be converted only once its signature and its deposit
    /// are recorded (Organization.ConvertNeedsDeposit). One column, off for every workspace
    /// there is, so each converts as it always has; the release before this one still runs
    /// on the database.
    /// </summary>
    public partial class AddConvertNeedsDeposit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ConvertNeedsDeposit",
                table: "Organizations",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ConvertNeedsDeposit",
                table: "Organizations");
        }
    }
}
