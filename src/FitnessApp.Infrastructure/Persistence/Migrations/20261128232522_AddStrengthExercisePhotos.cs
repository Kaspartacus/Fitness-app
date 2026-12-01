using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FitnessApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStrengthExercisePhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HasPhoto",
                table: "ProgramExercises",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ProgramExercisePhotos",
                columns: table => new
                {
                    ExerciseId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProgramId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Content = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProgramExercisePhotos", x => x.ExerciseId);
                    table.ForeignKey(
                        name: "FK_ProgramExercisePhotos_StrengthPrograms_ProgramId",
                        column: x => x.ProgramId,
                        principalTable: "StrengthPrograms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProgramExercisePhotos_ProgramId",
                table: "ProgramExercisePhotos",
                column: "ProgramId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "__StrengthExercisePhotoRollbackGuard" (
                    "CanRollBack" INTEGER NOT NULL
                        CONSTRAINT "NoPrivateExercisePhotos" CHECK ("CanRollBack" = 1)
                );
                INSERT INTO temp."__StrengthExercisePhotoRollbackGuard" ("CanRollBack")
                SELECT CASE WHEN EXISTS (SELECT 1 FROM "ProgramExercisePhotos") THEN 0 ELSE 1 END;
                DROP TABLE temp."__StrengthExercisePhotoRollbackGuard";
                """);

            migrationBuilder.DropTable(
                name: "ProgramExercisePhotos");

            // Native DROP COLUMN works with the bundled SQLite and needs no previous EF target model.
            migrationBuilder.Sql("""ALTER TABLE "ProgramExercises" DROP COLUMN "HasPhoto";""");
        }
    }
}
