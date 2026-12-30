namespace FitnessApp.Domain.Badges;

// Values are persisted in celebration receipts. Keep each family and level's identity stable.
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

public sealed record BadgeProgress(BadgeFamily Family, decimal Value, int EarnedLevels, decimal? Target);

public sealed record BadgeRun(DateOnly Date, decimal? DistanceKm, int? DurationSeconds);

public sealed record BadgeLift(DateOnly Date, string? CatalogId, Guid ManualId, int? DurationSeconds,
    decimal Weight, int Repetitions);

public static class BadgeRules
{
    private static readonly decimal[] ComparableDistances = [1, 3, 5, 10, 21.0975m, 42.195m, 50, 100];

    public static IReadOnlyDictionary<BadgeFamily, IReadOnlyList<decimal>> Milestones { get; } =
        new Dictionary<BadgeFamily, IReadOnlyList<decimal>>
        {
            [BadgeFamily.Runs] = [1, 5, 15, 50, 100, 250],
            [BadgeFamily.RunningDistance] = [5, 25, 100, 250, 500, 1000],
            [BadgeFamily.DistanceMarks] = [1, 5, 10, 21.0975m, 42.195m, 50, 100],
            [BadgeFamily.RunningRecords] = [1, 3, 10, 25, 50],
            [BadgeFamily.RunningWeek] = [1],
            [BadgeFamily.StrengthWorkouts] = [1, 5, 15, 50, 100, 250],
            [BadgeFamily.StrengthVolume] = [1000, 5000, 20000, 100000, 250000],
            [BadgeFamily.StrengthRecords] = [1, 3, 10, 25, 50],
            [BadgeFamily.StrengthStreak] = [3],
            [BadgeFamily.NutritionDays] = [1, 7, 30, 100, 250, 365],
            [BadgeFamily.NutritionStreak] = [3, 7, 14, 30, 90],
            [BadgeFamily.CompletedGoals] = [1, 5, 10, 25, 50, 100]
        };

    public static BadgeProgress Progress(BadgeFamily family, decimal value)
    {
        var milestones = Milestones[family];
        var earned = milestones.Count(milestone => value >= milestone);
        return new BadgeProgress(family, value, earned, earned < milestones.Count ? milestones[earned] : null);
    }

    public static int RunningRecordDays(IEnumerable<BadgeRun> runs)
    {
        var records = 0;
        var bestTimes = new Dictionary<decimal, decimal>();
        foreach (var day in runs.GroupBy(run => run.Date).OrderBy(day => day.Key))
        {
            var dayTimes = new Dictionary<decimal, decimal>();
            foreach (var run in day)
            {
                if (run.DistanceKm is not > 0 || run.DurationSeconds is not > 0)
                    continue;

                var distance = run.DistanceKm.Value;
                foreach (var target in ComparableDistances)
                {
                    if (Math.Abs(distance - target) > target * 0.02m)
                        continue;

                    var normalizedTime = run.DurationSeconds.Value * target / distance;
                    if (!dayTimes.TryGetValue(target, out var current) || normalizedTime < current)
                        dayTimes[target] = normalizedTime;
                }
            }

            if (dayTimes.Any(time => bestTimes.TryGetValue(time.Key, out var best) && best - time.Value >= 1))
                records++;

            foreach (var (target, time) in dayTimes)
            {
                if (!bestTimes.TryGetValue(target, out var current) || time < current)
                    bestTimes[target] = time;
            }
        }

        return records;
    }

    public static int StrengthRecordDays(IEnumerable<BadgeLift> lifts)
    {
        var recordDays = new HashSet<DateOnly>();
        var exercises = lifts.GroupBy(lift =>
            (lift.CatalogId, ManualId: lift.CatalogId is null ? lift.ManualId : (Guid?)null, Timed: lift.DurationSeconds.HasValue));

        foreach (var exercise in exercises)
        {
            var bestDuration = 0;
            var bestWeights = new Dictionary<int, decimal>();
            var bestRepetitions = new Dictionary<decimal, int>();

            foreach (var day in exercise.GroupBy(lift => lift.Date).OrderBy(day => day.Key))
            {
                if (exercise.Key.Timed)
                {
                    var longest = day.Max(lift => lift.DurationSeconds!.Value);
                    if (bestDuration > 0 && longest > bestDuration)
                        recordDays.Add(day.Key);
                    bestDuration = Math.Max(bestDuration, longest);
                    continue;
                }

                if (day.Any(lift =>
                    (bestWeights.TryGetValue(lift.Repetitions, out var weight) && lift.Weight > weight) ||
                    (bestRepetitions.TryGetValue(lift.Weight, out var repetitions) && lift.Repetitions > repetitions)))
                {
                    recordDays.Add(day.Key);
                }

                foreach (var lift in day)
                {
                    if (!bestWeights.TryGetValue(lift.Repetitions, out var weight) || lift.Weight > weight)
                        bestWeights[lift.Repetitions] = lift.Weight;
                    if (!bestRepetitions.TryGetValue(lift.Weight, out var repetitions) || lift.Repetitions > repetitions)
                        bestRepetitions[lift.Weight] = lift.Repetitions;
                }
            }
        }

        return recordDays.Count;
    }
}
