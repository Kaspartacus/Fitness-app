using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FitnessApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRunningPlanWeekPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PreferredEasyDay",
                table: "RunningPlans",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PreferredLongDay",
                table: "RunningPlans",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PreferredQualityDay",
                table: "RunningPlans",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "UsesPeriodization",
                table: "RunningPlans",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "__RunningPlanPeriodizationRollbackGuard" (
                    "CanRollBack" INTEGER NOT NULL
                        CONSTRAINT "NoPeriodizedRunningPlans" CHECK ("CanRollBack" = 1)
                );
                INSERT INTO temp."__RunningPlanPeriodizationRollbackGuard" ("CanRollBack")
                SELECT CASE WHEN EXISTS (
                    SELECT 1 FROM "RunningPlans"
                    WHERE "UsesPeriodization" <> 0 OR "PreferredEasyDay" IS NOT NULL
                        OR "PreferredLongDay" IS NOT NULL OR "PreferredQualityDay" IS NOT NULL
                ) THEN 0 ELSE 1 END;
                DROP TABLE temp."__RunningPlanPeriodizationRollbackGuard";
                """);

            migrationBuilder.Sql("""
                ALTER TABLE "RunningPlans" DROP COLUMN "PreferredEasyDay";
                ALTER TABLE "RunningPlans" DROP COLUMN "PreferredLongDay";
                ALTER TABLE "RunningPlans" DROP COLUMN "PreferredQualityDay";
                ALTER TABLE "RunningPlans" DROP COLUMN "UsesPeriodization";
                """);
        }
    }
}
