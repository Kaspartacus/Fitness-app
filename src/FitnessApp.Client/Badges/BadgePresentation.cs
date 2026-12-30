using System.Globalization;
using FitnessApp.Contracts.Badges;

namespace FitnessApp.Client.Badges;

internal sealed record BadgeDescription(string Name, int Medal, string Unit, string Explanation, string Reason,
    bool OneTime = false);

internal sealed record BadgeCategory(string Slug, string Name, BadgeFamily[] Families);

internal static class BadgePresentation
{
    private static readonly NumberFormatInfo DanishNumbers = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };
    private static readonly string[] Tiers = ["Bronze", "Sølv", "Guld", "Platin", "Diamant", "Mester"];

    public static IReadOnlyList<BadgeCategory> Categories { get; } =
    [
        new("loeb", "Løb", [BadgeFamily.Runs, BadgeFamily.RunningDistance, BadgeFamily.DistanceMarks, BadgeFamily.RunningRecords, BadgeFamily.RunningWeek]),
        new("styrke", "Styrke", [BadgeFamily.StrengthWorkouts, BadgeFamily.StrengthVolume, BadgeFamily.StrengthRecords, BadgeFamily.StrengthStreak]),
        new("kost", "Kost", [BadgeFamily.NutritionDays, BadgeFamily.NutritionStreak]),
        new("maal", "Mål", [BadgeFamily.CompletedGoals])
    ];

    public static BadgeDescription Describe(BadgeFamily family) => family switch
    {
        BadgeFamily.Runs => new("Tur for tur", 0, "ture", "Hver gemt, afsluttet løbetur tæller, også uden distance.", "Du har gennemført {0} løbeture."),
        BadgeFamily.RunningDistance => new("Kilometerjæger", 1, "km", "Vi lægger distancerne fra alle dine afsluttede ture sammen.", "Du har løbet {0} km i alt."),
        BadgeFamily.DistanceMarks => new("Distancemærker", 2, "km", "En afsluttet tur kan give et separat mærke for hver distance, turen når.", "Du nåede {0} på én løbetur."),
        BadgeFamily.RunningRecords => new("Egen bedste tid", 3, "rekorddage",
            "En rekorddag kræver mindst ét sekunds forbedring fra en tidligere dag ved samme måldistance. Vi omregner dit tempo fra ture inden for 2 % af 1, 3, 5, 10, 21,0975, 42,195, 50 eller 100 km.",
            "Du har forbedret din løbetid på {0} dage."),
        BadgeFamily.RunningWeek => new("Gennemført løbeplanuge", 7, "planlagte ture",
            "Gennemfør alle de planlagte ture i samme uge fra mandag til søndag. Ugen skal indeholde mindst én planlagt tur.",
            "Du gennemførte alle ugens planlagte ture.", OneTime: true),
        BadgeFamily.StrengthWorkouts => new("Pas for pas", 4, "styrkepas",
            "Et gemt styrkepas tæller, når mindst én øvelse er gennemført.", "Du har gennemført {0} styrkepas."),
        BadgeFamily.StrengthVolume => new("Ton for ton", 5, "kg",
            "For hver gennemført vægtøvelse ganger vi vægt, sæt og gentagelser og lægger resultaterne sammen.",
            "Du har løftet {0} kg i alt."),
        BadgeFamily.StrengthRecords => new("Egen styrkerekord", 6, "rekorddage",
            "Overgå en tidligere dags bedste løft ved samme antal gentagelser, lav flere gentagelser ved samme vægt, eller hold en tidsøvelse længere. Dit gyldige tidligere rekordbadge giver første trin.",
            "Du har forbedret din styrke på {0} dage."),
        BadgeFamily.StrengthStreak => new("Tre på stribe", 8, "træningsdage i træk",
            "Gennemfør mindst én øvelse om dagen tre dage i træk. Hver kalenderdag tæller én gang.",
            "Du styrketrænede tre dage i træk.", OneTime: true),
        BadgeFamily.NutritionDays => new("Kostdagbog", 9, "registreringsdage",
            "En dag med mindst én gemt fødevare eller ét måltid i kostloggen tæller. Dage i fremtiden tæller, når datoen er nået.",
            "Du har registreret kost på {0} dage."),
        BadgeFamily.NutritionStreak => new("På stribe", 10, "kostdage i træk",
            "Vi bruger din længste serie af dage med mindst én gemt kostregistrering om dagen.",
            "Du registrerede kost {0} dage i træk."),
        BadgeFamily.CompletedGoals => new("Målmester", 11, "mål",
            "Hvert gemt mål tæller én gang, når du markerer det som gennemført.", "Du har gennemført {0} mål."),
        _ => throw new ArgumentOutOfRangeException(nameof(family))
    };

    public static string Number(decimal value) => value.ToString("#,0.####", DanishNumbers);

    public static string Level(BadgeFamily family, int level, decimal milestone) => family switch
    {
        BadgeFamily.DistanceMarks => Distance(milestone),
        BadgeFamily.RunningWeek or BadgeFamily.StrengthStreak => "Engangsbadge",
        _ => Tiers[level - 1]
    };

    public static string Milestone(BadgeFamily family, decimal milestone) => family switch
    {
        BadgeFamily.DistanceMarks => Distance(milestone),
        BadgeFamily.RunningWeek => "1 gennemført uge",
        _ => $"{Number(milestone)} {Describe(family).Unit}"
    };

    public static string Reason(BadgeAwardResponse award) => (award.Family, award.Level) switch
    {
        (BadgeFamily.Runs, 1) => "Du har gennemført din første løbetur.",
        (BadgeFamily.StrengthWorkouts, 1) => "Du har gennemført dit første styrkepas.",
        (BadgeFamily.RunningRecords, 1) => "Du har forbedret din egen løbetid.",
        (BadgeFamily.StrengthRecords, 1) => "Du har slået din egen styrkerekord.",
        (BadgeFamily.NutritionDays, 1) => "Du har registreret din første kostdag.",
        (BadgeFamily.CompletedGoals, 1) => "Du har gennemført dit første mål.",
        (BadgeFamily.CompletedGoals, 2) => "Du har gennemført dit femte mål.",
        (BadgeFamily.CompletedGoals, 3) => "Du har gennemført dit tiende mål.",
        (BadgeFamily.DistanceMarks, _) => $"Du nåede {Distance(award.Milestone).ToLowerInvariant()} på én løbetur.",
        _ => string.Format(DanishNumbers, Describe(award.Family).Reason, Number(award.Milestone))
    };

    private static string Distance(decimal distance) => distance switch
    {
        21.0975m => "Halvmaraton",
        42.195m => "Maraton",
        _ => $"{Number(distance)} km"
    };
}
