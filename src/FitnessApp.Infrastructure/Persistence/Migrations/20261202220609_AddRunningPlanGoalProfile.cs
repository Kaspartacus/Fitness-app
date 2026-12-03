using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FitnessApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRunningPlanGoalProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GoalDurationSeconds",
                table: "RunningPlans",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RecentLongestRunKm",
                table: "RunningPlans",
                type: "TEXT",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RecentResultDistanceKm",
                table: "RunningPlans",
                type: "TEXT",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecentResultDurationSeconds",
                table: "RunningPlans",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RecentWeeklyDistanceKm",
                table: "RunningPlans",
                type: "TEXT",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TrainingBaseUncertain",
                table: "RunningPlans",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "__RunningPlanGoalProfileRollbackGuard" (
                    "CanRollBack" INTEGER NOT NULL
                        CONSTRAINT "NoRunningPlanGoalProfiles" CHECK ("CanRollBack" = 1)
                );
                INSERT INTO temp."__RunningPlanGoalProfileRollbackGuard" ("CanRollBack")
                SELECT CASE WHEN EXISTS (
                    SELECT 1 FROM "RunningPlans"
                    WHERE "GoalDurationSeconds" IS NOT NULL OR "RecentLongestRunKm" IS NOT NULL
                        OR "RecentResultDistanceKm" IS NOT NULL OR "RecentResultDurationSeconds" IS NOT NULL
                        OR "RecentWeeklyDistanceKm" IS NOT NULL OR "TrainingBaseUncertain" IS NOT NULL
                ) THEN 0 ELSE 1 END;
                DROP TABLE temp."__RunningPlanGoalProfileRollbackGuard";
                """);

            migrationBuilder.Sql("""
                ALTER TABLE "RunningPlans" DROP COLUMN "GoalDurationSeconds";
                ALTER TABLE "RunningPlans" DROP COLUMN "RecentLongestRunKm";
                ALTER TABLE "RunningPlans" DROP COLUMN "RecentResultDistanceKm";
                ALTER TABLE "RunningPlans" DROP COLUMN "RecentResultDurationSeconds";
                ALTER TABLE "RunningPlans" DROP COLUMN "RecentWeeklyDistanceKm";
                ALTER TABLE "RunningPlans" DROP COLUMN "TrainingBaseUncertain";
                """);
        }
    }
}
