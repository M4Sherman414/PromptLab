using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PromptLab.Migrations
{
    /// <inheritdoc />
    public partial class AddTournaments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RoundNumber",
                table: "Comparisons",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TournamentId",
                table: "Comparisons",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Tournaments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    SystemPrompt = table.Column<string>(type: "text", nullable: true),
                    UserPrompt = table.Column<string>(type: "text", nullable: false),
                    Temperature = table.Column<double>(type: "double precision", nullable: true),
                    MaxTokens = table.Column<int>(type: "integer", nullable: true),
                    IsBlind = table.Column<bool>(type: "boolean", nullable: false),
                    UseRandomModels = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ChampionModelId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tournaments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Tournaments_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Tournaments_ModelCatalogs_ChampionModelId",
                        column: x => x.ChampionModelId,
                        principalTable: "ModelCatalogs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TournamentCandidates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TournamentId = table.Column<int>(type: "integer", nullable: false),
                    ModelId = table.Column<int>(type: "integer", nullable: false),
                    SeedOrder = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    EliminatedRound = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TournamentCandidates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TournamentCandidates_ModelCatalogs_ModelId",
                        column: x => x.ModelId,
                        principalTable: "ModelCatalogs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TournamentCandidates_Tournaments_TournamentId",
                        column: x => x.TournamentId,
                        principalTable: "Tournaments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Comparisons_TournamentId_RoundNumber",
                table: "Comparisons",
                columns: new[] { "TournamentId", "RoundNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_TournamentCandidates_ModelId",
                table: "TournamentCandidates",
                column: "ModelId");

            migrationBuilder.CreateIndex(
                name: "IX_TournamentCandidates_TournamentId_ModelId",
                table: "TournamentCandidates",
                columns: new[] { "TournamentId", "ModelId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TournamentCandidates_TournamentId_SeedOrder",
                table: "TournamentCandidates",
                columns: new[] { "TournamentId", "SeedOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tournaments_ChampionModelId",
                table: "Tournaments",
                column: "ChampionModelId");

            migrationBuilder.CreateIndex(
                name: "IX_Tournaments_UserId_CreatedAt",
                table: "Tournaments",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_Comparisons_Tournaments_TournamentId",
                table: "Comparisons",
                column: "TournamentId",
                principalTable: "Tournaments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Comparisons_Tournaments_TournamentId",
                table: "Comparisons");

            migrationBuilder.DropTable(
                name: "TournamentCandidates");

            migrationBuilder.DropTable(
                name: "Tournaments");

            migrationBuilder.DropIndex(
                name: "IX_Comparisons_TournamentId_RoundNumber",
                table: "Comparisons");

            migrationBuilder.DropColumn(
                name: "RoundNumber",
                table: "Comparisons");

            migrationBuilder.DropColumn(
                name: "TournamentId",
                table: "Comparisons");
        }
    }
}
