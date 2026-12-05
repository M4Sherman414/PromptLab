using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PromptLab.Migrations
{
    /// <inheritdoc />
    public partial class AddComparisonUseRandomModels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "UseRandomModels",
                table: "Comparisons",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UseRandomModels",
                table: "Comparisons");
        }
    }
}
