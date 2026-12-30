namespace FitnessApp.Contracts.Badges;

public enum BadgeFamily
{
    Runs = 1,
    RunningDistance = 2,
    DistanceMarks = 3,
    RunningRecords = 4,
    RunningWeek = 5,
    StrengthWorkouts = 6,
    StrengthVolume = 7,
    StrengthRecords = 8,
    StrengthStreak = 9,
    NutritionDays = 10,
    NutritionStreak = 11,
    CompletedGoals = 12
}

public sealed record BadgeProgressResponse(BadgeFamily Family, decimal Value, int EarnedLevels,
    decimal? Target, IReadOnlyList<decimal> Milestones);

public sealed record BadgeAwardResponse(BadgeFamily Family, int Level, decimal Milestone, Guid DisplayId);

public sealed record BadgeCelebrationResponse(Guid? ClaimId, Guid? IntroductionDisplayId, IReadOnlyList<BadgeAwardResponse> Awards,
    int RetryAfterSeconds);
