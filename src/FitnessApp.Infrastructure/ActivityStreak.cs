namespace FitnessApp.Infrastructure;

internal static class ActivityStreak
{
    public static (int CurrentDays, int LongestDays, DateOnly? EarnedOn) Calculate(
        IEnumerable<DateOnly> dates, DateOnly today, int goalDays)
    {
        DateOnly? previousDay = null;
        DateOnly? earnedOn = null;
        var consecutiveDays = 0;
        var longestDays = 0;
        foreach (var date in dates.Distinct().Order())
        {
            consecutiveDays = previousDay is { } previous && date.DayNumber - previous.DayNumber == 1
                ? consecutiveDays + 1
                : 1;
            longestDays = Math.Max(longestDays, consecutiveDays);
            if (consecutiveDays == goalDays)
            {
                earnedOn ??= date;
            }
            previousDay = date;
        }

        var currentDays = previousDay is { } lastDay && today.DayNumber - lastDay.DayNumber <= 1
            ? consecutiveDays
            : 0;
        return (currentDays, longestDays, earnedOn);
    }
}
