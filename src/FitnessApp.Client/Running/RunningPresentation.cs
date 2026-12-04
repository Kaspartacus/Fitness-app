using System.Globalization;
using FitnessApp.Contracts.Running;

namespace FitnessApp.Client.Running;

internal static class RunningPresentation
{
    private static readonly NumberFormatInfo DanishNumbers = new() { NumberDecimalSeparator = "," };
    private static readonly string[] DanishMonths =
    [
        "januar", "februar", "marts", "april", "maj", "juni",
        "juli", "august", "september", "oktober", "november", "december"
    ];
    private static readonly TimeZoneInfo CopenhagenTimeZone = FindCopenhagenTimeZone();

    public static DateOnly CopenhagenToday
    {
        get
        {
            var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, CopenhagenTimeZone).DateTime;
            return DateOnly.FromDateTime(now);
        }
    }

    public static string Distance(decimal? distance) => distance is { } value
        ? $"{value.ToString("0.#", DanishNumbers)} km"
        : "Ikke registreret";

    public static string Duration(int? seconds)
    {
        if (seconds is not > 0)
        {
            return "Ikke registreret";
        }

        var time = TimeSpan.FromSeconds(seconds.Value);
        return seconds >= 3600 ? $"{seconds.Value / 3600}:{time:mm\\:ss}" : time.ToString(@"m\:ss");
    }

    public static string Pace(int? secondsPerKilometre) => secondsPerKilometre is { } value && value > 0
        ? $"{Duration(value)} min/km"
        : "Ikke registreret";

    public static string PaceRange(int minimumSecondsPerKilometre, int maximumSecondsPerKilometre) =>
        minimumSecondsPerKilometre == maximumSecondsPerKilometre ? Pace(minimumSecondsPerKilometre) :
            $"{Duration(minimumSecondsPerKilometre)}–{Duration(maximumSecondsPerKilometre)} min/km";

    public static string KindName(RunningSessionKind kind) => kind switch
    {
        RunningSessionKind.Tempo => "Tempotur",
        RunningSessionKind.Intervals => "Intervaller",
        RunningSessionKind.LongRun => "Lang tur",
        RunningSessionKind.Goal => "Måldag",
        _ => "Rolig tur"
    };

    public static string Date(DateOnly value) => $"{Weekday(value.DayOfWeek)} {value.Day}. {DanishMonths[value.Month - 1]}";

    public static string DayMonthYear(DateOnly value) => $"{value.Day}. {Month(value)}";

    public static string ShortDate(DateOnly value) => $"{Weekday(value.DayOfWeek)[..3]} {value.Day}. {DanishMonths[value.Month - 1][..3]}";

    public static string Month(DateOnly value) => $"{DanishMonths[value.Month - 1]} {value.Year}";

    public static string Weekday(DayOfWeek value) => value switch
    {
        DayOfWeek.Monday => "Mandag",
        DayOfWeek.Tuesday => "Tirsdag",
        DayOfWeek.Wednesday => "Onsdag",
        DayOfWeek.Thursday => "Torsdag",
        DayOfWeek.Friday => "Fredag",
        DayOfWeek.Saturday => "Lørdag",
        _ => "Søndag"
    };

    public static DateOnly Monday(DateOnly value)
    {
        var offset = ((int)value.DayOfWeek + 6) % 7;
        return value.AddDays(-offset);
    }

    public static bool TryParseDistance(string? value, out decimal distance)
    {
        distance = 0;
        var input = value?.Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var commaIndex = input.IndexOf(',');
        var dotIndex = input.IndexOf('.');
        if ((commaIndex >= 0 && dotIndex >= 0) ||
            (commaIndex >= 0 && commaIndex != input.LastIndexOf(',')) ||
            (dotIndex >= 0 && dotIndex != input.LastIndexOf('.')))
        {
            return false;
        }

        var separatorIndex = Math.Max(commaIndex, dotIndex);
        if (separatorIndex == 0 || separatorIndex == input.Length - 1 ||
            (separatorIndex > 0 && input[separatorIndex - 1] is '+' or '-'))
        {
            return false;
        }

        var format = commaIndex >= 0 ? DanishNumbers : CultureInfo.InvariantCulture.NumberFormat;
        const NumberStyles decimalInput = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        return decimal.TryParse(input, decimalInput, format, out distance);
    }

    private static TimeZoneInfo FindCopenhagenTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Central European Standard Time");
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Central European Standard Time");
        }
    }
}
