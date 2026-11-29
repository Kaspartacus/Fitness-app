using System.Text;

namespace FitnessApp.Client.Strength;

internal static class StrengthCatalogSearch
{
    public static IReadOnlyDictionary<string, string> Categories { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["back"] = "Ryg",
        ["legs"] = "Ben",
        ["arms"] = "Arme",
        ["chest"] = "Bryst",
        ["shoulders"] = "Skuldre",
        ["core"] = "Mave og core",
        ["full-body"] = "Hele kroppen"
    };

    public static bool Matches(string name, IReadOnlyList<string> aliases, string normalizedQuery)
    {
        var keyboardQuery = FoldDanishKeyboard(normalizedQuery);
        return normalizedQuery.Length == 0 || MatchesSearch(name, normalizedQuery, keyboardQuery) ||
            aliases.Any(alias => MatchesSearch(alias, normalizedQuery, keyboardQuery));
    }

    private static bool MatchesSearch(string value, string query, string keyboardQuery)
    {
        var normalized = Normalize(value);
        return normalized.Contains(query, StringComparison.Ordinal) ||
            FoldDanishKeyboard(normalized).Contains(keyboardQuery, StringComparison.Ordinal);
    }

    private static string FoldDanishKeyboard(string value) => value
        .Replace("oe", "o", StringComparison.Ordinal)
        .Replace("aa", "a", StringComparison.Ordinal);

    public static string Normalize(string value)
    {
        var builder = new StringBuilder();
        foreach (var character in value.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            switch (character)
            {
                case 'æ': builder.Append("ae"); break;
                case 'ø': builder.Append('o'); break;
                default:
                    if (char.IsLetterOrDigit(character))
                    {
                        builder.Append(character);
                    }
                    break;
            }
        }
        return builder.ToString();
    }
}
