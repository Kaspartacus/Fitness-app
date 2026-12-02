using System.Globalization;

namespace FitnessApp.Client.Settings;

public static class SettingsDecimalInput
{
    private static readonly NumberFormatInfo DanishNumbers = new() { NumberDecimalSeparator = "," };
    private const NumberStyles DecimalInputStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    public static string Format(decimal value) => value.ToString("G", DanishNumbers);

    public static bool TryParseOptional(string? value, out decimal? result)
    {
        result = null;
        var input = value?.Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            return true;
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

        var format = commaIndex >= 0 ? DanishNumbers : NumberFormatInfo.InvariantInfo;
        if (!decimal.TryParse(input, DecimalInputStyle, format, out var parsed))
        {
            return false;
        }

        result = parsed;
        return true;
    }
}
