using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PromptLab.Migrations
{
    /// <inheritdoc />
    public partial class AddVoteEloChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "EloChangeA",
                table: "Votes",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "EloChangeB",
                table: "Votes",
                type: "double precision",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EloChangeA",
                table: "Votes");

            migrationBuilder.DropColumn(
                name: "EloChangeB",
                table: "Votes");
        }
    }
}
