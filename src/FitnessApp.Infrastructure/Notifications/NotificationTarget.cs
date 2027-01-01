using System.Globalization;

namespace FitnessApp.Infrastructure.Notifications;

internal enum NotificationSection { Nutrition, Calendar, Run, Strength, Diary, Settings, Registrations, Goals }

internal sealed record NotificationTarget(NotificationSection Section, DateOnly? Date = null, Guid Id = default, Guid ProgramId = default)
{
    public const string DiaryPath = "/dagbog?iDag=true";
    public const string SettingsPath = "/indstillinger/notifikationer";
    public const string RegistrationsPath = "/administration/registreringer";
    public const string GoalsPath = "/maal";

    public static string GoalPath(Guid id) => $"{GoalsPath}?maal={id}";
    public static string StrengthPath(Guid program, Guid workout) => $"/styrke/{program}/træninger/{workout}/aktiv";
    public static string NutritionPath(DateOnly date) => FormattableString.Invariant($"/kost?dato={date:yyyy-MM-dd}");
    public static string CalendarPath(DateOnly date) => FormattableString.Invariant($"/kalender?maaned={date:yyyy-MM}&dato={date:yyyy-MM-dd}");

    public static NotificationTarget? Parse(string? path)
    {
        if (path is not { Length: > 0 and <= 300 } || path.Contains('\\') || path.Contains('%') || path.Any(char.IsControl))
            return null;

        var parts = path.Split('?', 2);
        var query = parts.Length == 2 ? parts[1] : "";
        var segments = parts[0].Split('/');
        switch (parts[0])
        {
            case "/kost":
                var meal = query.Split('&', 2);
                return ReadDate(meal[0], "dato=") is { } nutritionDate &&
                    (meal.Length == 1 || meal[1] is "maaltid=Breakfast" or "maaltid=Lunch" or "maaltid=Dinner")
                    ? new(NotificationSection.Nutrition, nutritionDate) : null;
            case "/kalender":
                var calendar = query.Split('&', 2);
                if (calendar.Length == 1 && ReadDate(calendar[0], "dato=") is { } simpleDate)
                    return new(NotificationSection.Calendar, simpleDate);
                return calendar.Length == 2 && ReadDate(calendar[1], "dato=") is { } calendarDate &&
                    calendar[0] == FormattableString.Invariant($"maaned={calendarDate:yyyy-MM}")
                    ? new(NotificationSection.Calendar, calendarDate) : null;
            case GoalsPath:
                if (path == GoalsPath) return new(NotificationSection.Goals);
                return query.StartsWith("maal=", StringComparison.Ordinal) && ReadId(query[5..], out var goal)
                    ? new(NotificationSection.Goals, Id: goal) : null;
            case "/dagbog": return path == DiaryPath ? new(NotificationSection.Diary) : null;
            case SettingsPath: return path == SettingsPath ? new(NotificationSection.Settings) : null;
            case RegistrationsPath: return path == RegistrationsPath ? new(NotificationSection.Registrations) : null;
        }

        if (segments is ["", "loeb", "plan", var runId] && parts.Length == 1 && ReadId(runId, out var run))
            return new(NotificationSection.Run, Id: run);

        if (segments is ["", "styrke", var programId, "træninger", var workoutId, "aktiv"] &&
            ReadId(programId, out var program) && ReadId(workoutId, out var workout))
        {
            var date = ReadDate(query, "planlagt=");
            if (parts.Length == 1 || date.HasValue) return new(NotificationSection.Strength, date, workout, program);
        }
        return null;
    }

    private static bool ReadId(string value, out Guid id) => Guid.TryParseExact(value, "D", out id) && id != Guid.Empty;

    private static DateOnly? ReadDate(string query, string prefix) =>
        query.StartsWith(prefix, StringComparison.Ordinal) && DateOnly.TryParseExact(query.AsSpan(prefix.Length), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
