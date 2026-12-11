using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FitnessApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPersonalGoals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PersonalGoals",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    DueDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Target = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Version = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonalGoals", x => new { x.UserId, x.Id });
                    table.ForeignKey(
                        name: "FK_PersonalGoals_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PersonalGoals_UserId_DueDate",
                table: "PersonalGoals",
                columns: new[] { "UserId", "DueDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "__PersonalGoalsRollbackGuard" (
                    "CanRollBack" INTEGER NOT NULL
                        CONSTRAINT "NoPersonalGoals" CHECK ("CanRollBack" = 1)
                );
                INSERT INTO temp."__PersonalGoalsRollbackGuard" ("CanRollBack")
                SELECT CASE WHEN EXISTS (SELECT 1 FROM "PersonalGoals") THEN 0 ELSE 1 END;
                DROP TABLE temp."__PersonalGoalsRollbackGuard";
                """);

            migrationBuilder.DropTable(
                name: "PersonalGoals");
        }
    }
}
