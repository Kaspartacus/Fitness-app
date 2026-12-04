using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FitnessApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompletedStrengthExerciseNote : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "CompletedWorkoutExercises",
                type: "TEXT",
                maxLength: 250,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "__CompletedStrengthExerciseNoteRollbackGuard" (
                    "CanRollBack" INTEGER NOT NULL
                        CONSTRAINT "NoCompletedStrengthExerciseNotes" CHECK ("CanRollBack" = 1)
                );
                INSERT INTO temp."__CompletedStrengthExerciseNoteRollbackGuard" ("CanRollBack")
                SELECT CASE WHEN EXISTS (
                    SELECT 1 FROM "CompletedWorkoutExercises" WHERE "Note" IS NOT NULL
                ) THEN 0 ELSE 1 END;
                DROP TABLE temp."__CompletedStrengthExerciseNoteRollbackGuard";
                """);

            migrationBuilder.Sql("""ALTER TABLE "CompletedWorkoutExercises" DROP COLUMN "Note";""");
        }
    }
}
