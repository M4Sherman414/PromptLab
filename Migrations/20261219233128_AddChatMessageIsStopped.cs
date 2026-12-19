using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PromptLab.Migrations
{
    /// <inheritdoc />
    public partial class AddChatMessageIsStopped : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsStopped",
                table: "ChatMessages",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsStopped",
                table: "ChatMessages");
        }
    }
}
