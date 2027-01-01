using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FitnessApp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPersonalGoalReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PersonalGoalRemindersEnabled",
                table: "UserSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AlterColumn<DateOnly>(
                name: "DueDate",
                table: "PersonalGoals",
                type: "TEXT",
                nullable: true,
                oldClrType: typeof(DateOnly),
                oldType: "TEXT");

            migrationBuilder.AddColumn<DateOnly>(
                name: "PersonalGoalDueDate",
                table: "InAppNotifications",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "__PersonalGoalRemindersRollbackGuard" (
                    "CanRollBack" INTEGER NOT NULL
                        CONSTRAINT "NoUndatedPersonalGoals" CHECK ("CanRollBack" = 1)
                );
                INSERT INTO temp."__PersonalGoalRemindersRollbackGuard" ("CanRollBack")
                SELECT CASE WHEN EXISTS (SELECT 1 FROM "PersonalGoals" WHERE "DueDate" IS NULL) THEN 0 ELSE 1 END;
                DROP TABLE temp."__PersonalGoalRemindersRollbackGuard";
                """);

            migrationBuilder.DropColumn(
                name: "PersonalGoalRemindersEnabled",
                table: "UserSettings");

            migrationBuilder.DropColumn(
                name: "PersonalGoalDueDate",
                table: "InAppNotifications");

            migrationBuilder.AlterColumn<DateOnly>(
                name: "DueDate",
                table: "PersonalGoals",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1),
                oldClrType: typeof(DateOnly),
                oldType: "TEXT",
                oldNullable: true);
        }
    }
}
