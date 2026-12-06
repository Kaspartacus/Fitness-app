using FitnessApp.Application.Running;
using FitnessApp.Domain.Running;

namespace FitnessApp.Infrastructure.Running;

internal static class RunningPlanPeriodization
{
    private static readonly EventProfile[] EventProfiles =
    [
        new(1m, 5m, 0.9m, 0.7m, 35m, 10m, 60m),
        new(5m, 16m, 4.5m, 3.5m, 55m, 18m, 90m),
        new(10m, 21m, 9m, 7m, 65m, 18m, 100m),
        new(21.1m, 45m, 17.3m, 14.56m, 75m, 22m, 120m),
        new(42.2m, 70m, 31.2m, 25.32m, 95m, 35m, 195m),
        new(50m, 83m, 34m, 27.5m, 112.05m, 40m, 240m),
        new(100m, 115m, 48m, 40m, 155.25m, 52m, 270m)
    ];

    public static List<RunningSession> CreateSessions(Guid planId, RunningPlanInput input, DateOnly start)
    {
        var sessions = new List<RunningSession>();
        foreach (var workout in ProjectTraining(input, start))
        {
            var paceAdjustment = workout.Kind switch
            {
                RunningSessionKind.Intervals => 12 * (IntervalMinutesFor(input.TargetDistanceKm) - 1),
                RunningSessionKind.Tempo => 25,
                _ => workout.Taper || workout.Recovery ? 15 : 0
            };
            var (paceMin, paceMax) = RunningPlanGenerator.PaceFor(workout.Kind, input.Level,
                input.ThirtyMinuteDistanceKm, paceAdjustment);
            var structure = StructureFor(workout.Kind, workout.Minutes, input.TargetDistanceKm,
                workout.Taper, workout.Recovery, workout.WalkRun);
            sessions.Add(Session(planId, workout.Date, sessions.Count, workout.Kind, workout.Distance, paceMin, paceMax, structure));
        }

        var (goalPaceMin, goalPaceMax) = RunningPlanGenerator.PaceFor(RunningSessionKind.LongRun, input.Level,
            input.ThirtyMinuteDistanceKm);
        var goalStructure = "Måldag: Gennemfør din måldistance med et kontrolleret udlæg, og tilpas indsatsen til formen på dagen.";
        if (input.GoalDurationSeconds is { } goalSeconds)
        {
            goalPaceMin = goalPaceMax = (int)decimal.Round(goalSeconds / input.TargetDistanceKm, 0, MidpointRounding.AwayFromZero);
            goalStructure = "Måldag: Det ønskede tempo svarer til din valgte sluttid. Tilpas indsatsen til formen på dagen.";
        }

        sessions.Add(Session(planId, input.TargetDate, sessions.Count, RunningSessionKind.Goal, input.TargetDistanceKm,
            goalPaceMin, goalPaceMax, goalStructure));
        return sessions;
    }

    public static bool HasTrainingExposure(RunningPlanInput input, DateOnly start)
    {
        var buildUntil = input.TargetDate.AddDays(-TaperDays(input.TargetDistanceKm));
        return ProjectTraining(input, start).TakeWhile(workout => workout.Date < buildUntil)
            .Any(workout => IsPreparationExposure(input.TargetDistanceKm, input.TargetDate, workout.Date, workout.Distance));
    }

    public static bool IsPreparationExposure(decimal targetDistance, DateOnly goalDate, DateOnly trainingDate,
        decimal trainingDistance) => trainingDate < goalDate.AddDays(-TaperDays(targetDistance)) &&
        trainingDistance >= EventLimits(targetDistance).Preparation;

    private static IEnumerable<TrainingWorkout> ProjectTraining(RunningPlanInput input, DateOnly start)
    {
        var confidence = input.TrainingBaseUncertain is true ? 0.8m : 1m;
        var recentLongest = input.RecentLongestRunKm ?? decimal.Min(input.ThirtyMinuteDistanceKm, 8m);
        var openingWeek = confidence * (input.RecentWeeklyDistanceKm ?? 2m * recentLongest);
        var openingLong = confidence * recentLongest;
        var profile = EventLimits(input.TargetDistanceKm);
        var weeklyLimit = profile.Weekly;
        var extendedLongLimit = profile.Long;
        var daysPerWeek = input.WeeklyFrequency;
        var novice = input.Level is RunningLevel.NewToRunning or RunningLevel.Beginner;
        var walkRun = novice && recentLongest < 3m;
        if (walkRun && openingLong == 0m && openingWeek == 0m)
        {
            // From zero, the opening distance is a short walk with optional gentle running.
            openingLong = 1.2m;
            openingWeek = openingLong * Math.Min(daysPerWeek, 3);
        }

        if ((input.Level is RunningLevel.Trained or RunningLevel.Experienced) && input.TrainingBaseUncertain is not true)
        {
            // A known long run can support a higher eventual peak. Keep the opening load conservative when weekly mileage is unknown.
            var supportedWeek = input.RecentWeeklyDistanceKm ??
                (input.RecentLongestRunKm ?? 0m) * RunningPlanFeasibility.LongRunWeekMultiplier(daysPerWeek);
            var weeklyCeiling = input.RecentWeeklyDistanceKm.HasValue ? supportedWeek * 0.9m : supportedWeek;
            weeklyLimit = decimal.Clamp(weeklyCeiling, profile.Weekly, profile.EstablishedWeekly);
            if (supportedWeek >= profile.Weekly * 0.95m &&
                input.RecentLongestRunKm is { } knownLongest && knownLongest >= profile.Long * 0.88m)
            {
                var (_, slowerPace) = RunningPlanGenerator.PaceFor(RunningSessionKind.LongRun, input.Level,
                    input.ThirtyMinuteDistanceKm);
                var distanceWithinTimeBudget = profile.EstablishedLongMinutes * 60m / slowerPace;
                extendedLongLimit = decimal.Clamp(decimal.Min(knownLongest * 1.15m, distanceWithinTimeBudget),
                    profile.Long, profile.EstablishedLong);
            }
        }
        var taperDays = TaperDays(input.TargetDistanceKm);
        var peakBlockStart = input.TargetDate.AddDays(-taperDays - 14);
        var regularSessionLimit = taperDays < 14 ? extendedLongLimit : profile.Long;
        var referencePace = 1800m / input.ThirtyMinuteDistanceKm;
        var trainingDates = Enumerable.Range(0, input.TargetDate.DayNumber - start.DayNumber)
            .Select(start.AddDays).Where(date => input.SelectedDays!.Contains(date.DayOfWeek));
        DateOnly? previousLoad = null;

        foreach (var week in trainingDates.GroupBy(date => (date.DayNumber - start.DayNumber) / 7))
        {
            var dates = week.ToArray();
            var recoveryWeek = week.Key % 4 == 3;
            var buildWeeks = week.Key - week.Key / 4;
            var growth = Growth(daysPerWeek, buildWeeks);
            var weeklyBudget = decimal.Min(weeklyLimit, decimal.Max(0.5m * daysPerWeek, openingWeek) * growth);
            var progressedLong = decimal.Max(0.5m, openingLong) * growth;
            var regularSessionBudget = decimal.Min(regularSessionLimit, progressedLong);
            var types = ChooseTypes(input, dates, week.Key, recoveryWeek, taperDays, referencePace, weeklyBudget, previousLoad);
            var weights = types.Sum(Weight) + daysPerWeek - dates.Length;
            var longIndex = Array.IndexOf(types, RunningSessionKind.LongRun);
            var longWeight = longIndex >= 0 ? Weight(RunningSessionKind.LongRun) : 0m;
            // Reserve the largest endurance-event outings for the final build before taper.
            var longRunBudget = longIndex >= 0 && (taperDays < 14 || dates[longIndex] >= peakBlockStart)
                ? decimal.Min(extendedLongLimit, progressedLong) : regularSessionBudget;
            var minimumLongShare = input.TargetDistanceKm >= 80m ? 0.38m : input.TargetDistanceKm >= 25m ? 0.37m : 0.35m;
            var reservedLong = longWeight == 0m ? 0m :
                decimal.Min(longRunBudget, weeklyBudget * decimal.Max(longWeight / weights, minimumLongShare));

            for (var index = 0; index < dates.Length; index++)
            {
                var date = dates[index];
                var kind = types[index];
                var daysToGoal = input.TargetDate.DayNumber - date.DayNumber;
                var taper = TaperFactor(daysToGoal, taperDays);
                var lighterWeek = recoveryWeek && taper == 1m;
                var sessionShare = kind == RunningSessionKind.LongRun ? reservedLong :
                    decimal.Min(regularSessionBudget, (weeklyBudget - reservedLong) * Weight(kind) / (weights - longWeight));
                var shortRun = kind == RunningSessionKind.Easy &&
                    (date.DayOfWeek == input.PreferredEasyDay || daysPerWeek == 1);
                var distance = sessionShare * (shortRun ? 0.7m : 1m) *
                    taper * (lighterWeek ? 0.75m : 1m);
                // A short final block should feel short even for runners who maintain a high weekly volume.
                if (daysToGoal < 7 || (daysToGoal == 7 && taperDays == 7))
                {
                    distance = decimal.Min(distance, decimal.Min(novice ? 5m : 8m, input.TargetDistanceKm * 0.6m));
                }

                distance = decimal.Max(0.2m, decimal.Round(distance, 2, MidpointRounding.ToZero));
                var minutes = (int)decimal.Floor(distance * (referencePace + 25m) / 60m);
                if (IsQuality(kind) && minutes < 22)
                {
                    kind = RunningSessionKind.Easy;
                }

                yield return new TrainingWorkout(date, kind, distance, minutes, taper < 1m, lighterWeek, walkRun);
                if (IsDemanding(kind))
                {
                    previousLoad = date;
                }
            }
        }

    }

    private static RunningSessionKind[] ChooseTypes(RunningPlanInput input, DateOnly[] dates, int week,
        bool recovery, int taperDays, decimal referencePace, decimal weeklyBudget, DateOnly? previousLoad)
    {
        var types = new RunningSessionKind[dates.Length];
        if (recovery)
        {
            return types;
        }

        var shortSchedule = input.WeeklyFrequency <= 2;
        var alternateOnlyDay = input.WeeklyFrequency == 1 && week % 3 == 2;
        var candidates = Enumerable.Range(0, dates.Length).Where(index =>
            input.TargetDate.DayNumber - dates[index].DayNumber > taperDays &&
            (alternateOnlyDay || dates[index].DayOfWeek != input.PreferredEasyDay) &&
            (previousLoad is null || dates[index].DayNumber - previousLoad.Value.DayNumber > 1)).ToArray();
        if (candidates.Length == 0)
        {
            return types;
        }

        int? longIndex = null;
        if (!shortSchedule || week % 3 != 1)
        {
            longIndex = candidates.OrderByDescending(index => dates[index].DayOfWeek == input.PreferredLongDay)
                .ThenBy(index => dates[index].DayOfWeek == input.PreferredQualityDay)
                .ThenByDescending(index => dates[index]).First();
            types[longIndex.Value] = RunningSessionKind.LongRun;
        }

        var canUseQuality = (input.Level is RunningLevel.Recreational or RunningLevel.Trained or RunningLevel.Experienced)
            && week > 0 &&
            weeklyBudget / input.WeeklyFrequency * referencePace / 60m >= 24m;
        if (!canUseQuality)
        {
            return types;
        }

        var qualityIndex = candidates.Where(index =>
                (longIndex is null || Math.Abs(dates[index].DayNumber - dates[longIndex.Value].DayNumber) > 1) &&
                dates[index].DayOfWeek != input.PreferredLongDay)
            .OrderByDescending(index => dates[index].DayOfWeek == input.PreferredQualityDay)
            .ThenBy(index => dates[index]).Select(index => (int?)index).FirstOrDefault();
        if (qualityIndex.HasValue)
        {
            types[qualityIndex.Value] = week % 2 == 0 ? RunningSessionKind.Intervals : RunningSessionKind.Tempo;
        }

        return types;
    }

    private static EventProfile EventLimits(decimal goal)
    {
        // Interpolate between distance profiles so the training caps change smoothly for custom goals.
        for (var index = 1; index < EventProfiles.Length; index++)
        {
            var upper = EventProfiles[index];
            if (goal <= upper.Distance)
            {
                var lower = EventProfiles[index - 1];
                var fraction = (goal - lower.Distance) / (upper.Distance - lower.Distance);
                decimal Interpolate(decimal from, decimal to) => from + fraction * (to - from);
                return new(goal, Interpolate(lower.Weekly, upper.Weekly), Interpolate(lower.Long, upper.Long),
                    Interpolate(lower.Preparation, upper.Preparation),
                    Interpolate(lower.EstablishedWeekly, upper.EstablishedWeekly),
                    Interpolate(lower.EstablishedLong, upper.EstablishedLong),
                    Interpolate(lower.EstablishedLongMinutes, upper.EstablishedLongMinutes));
            }
        }

        return EventProfiles[^1];
    }

    private static decimal Growth(int daysPerWeek, int weeks)
    {
        var factor = daysPerWeek <= 2 ? 1.04m : 1.05m;
        var result = 1m;
        for (var week = 0; week < weeks; week++)
        {
            result *= factor;
        }

        return result;
    }

    private static int TaperDays(decimal distance) => distance >= 80m ? 21 : distance >= 25m ? 14 : 7;

    private static decimal TaperFactor(int remainingDays, int taperDays) => remainingDays switch
    {
        <= 2 => 0.25m,
        <= 6 => 0.45m,
        7 when taperDays == 7 => 0.65m,
        <= 14 when taperDays >= 14 => 0.65m,
        <= 21 when taperDays == 21 => 0.8m,
        _ => 1m
    };

    private static decimal Weight(RunningSessionKind kind) => kind switch
    {
        RunningSessionKind.LongRun => 1.8m,
        RunningSessionKind.Tempo or RunningSessionKind.Intervals => 1.1m,
        _ => 1m
    };

    private static bool IsQuality(RunningSessionKind kind) =>
        kind is RunningSessionKind.Tempo or RunningSessionKind.Intervals;

    public static bool IsDemanding(RunningSessionKind kind) => kind == RunningSessionKind.LongRun || IsQuality(kind);

    private static string StructureFor(RunningSessionKind kind, int minutes, decimal targetDistance, bool taper,
        bool recovery, bool walkRun)
    {
        if (taper || recovery)
        {
            return (taper ? "Nedtrapning" : "Restitutionsuge") + (walkRun
                ? ": Skift mellem rolig gang og let løb. Hold turen let i samtaletempo."
                : ": Løb kort og roligt i samtaletempo. Hold kræfter tilbage.");
        }

        var warmup = Math.Clamp(minutes / 4, 6, 12);
        return kind switch
        {
            RunningSessionKind.Intervals => IntervalStructure(minutes, warmup, targetDistance),
            RunningSessionKind.Tempo =>
                $"Opvarmning: {warmup} min roligt.|Tempo: {Math.Max(6, minutes / 3)} min kontrolleret i højere fart.|Nedjog: Mindst {warmup} min roligt. Løb resten af den planlagte distance let.",
            _ when walkRun => "Løb og gang: Start med gang. Veksle mellem korte, lette løbeafsnit og gang, eller gå hele turen, hvis det passer til dit udgangspunkt.",
            RunningSessionKind.LongRun => "Lang tur: Hold et roligt samtaletempo. Tilpas indsatsen til terrænet.",
            _ => "Rolig tur: Løb let i samtaletempo."
        };
    }

    private static string IntervalStructure(int minutes, int warmup, decimal targetDistance)
    {
        var workMinutes = IntervalMinutesFor(targetDistance);
        var recoverySeconds = workMinutes == 1 ? 90 : 120;
        var availableSeconds = (minutes - 2 * warmup) * 60;
        var repetitions = Math.Min(6, (availableSeconds + recoverySeconds) / (workMinutes * 60 + recoverySeconds));
        return $"Opvarmning: {warmup} min roligt.|Arbejdsintervaller: {repetitions} × {workMinutes} min hurtigt, men kontrolleret.|Pauser: {recoverySeconds} sek. rolig jog mellem gentagelserne.|Nedjog: Mindst {warmup} min roligt. Løb resten af den planlagte distance let.";
    }

    private static int IntervalMinutesFor(decimal distance) => distance switch
    {
        <= 5m => 1,
        <= 10m => 2,
        <= 21.1m => 3,
        <= 42.2m => 4,
        _ => 3
    };

    private static RunningSession Session(Guid planId, DateOnly date, int position, RunningSessionKind kind,
        decimal distance, int paceMin, int paceMax, string structure) => new()
    {
        Id = Guid.NewGuid(),
        PlanId = planId,
        Date = date,
        Position = position,
        Kind = kind,
        PlannedDistanceKm = distance,
        PaceMinSecondsPerKm = paceMin,
        PaceMaxSecondsPerKm = paceMax,
        Structure = structure
    };

    private readonly record struct EventProfile(decimal Distance, decimal Weekly, decimal Long, decimal Preparation,
        decimal EstablishedWeekly, decimal EstablishedLong, decimal EstablishedLongMinutes);

    private readonly record struct TrainingWorkout(DateOnly Date, RunningSessionKind Kind, decimal Distance, int Minutes,
        bool Taper, bool Recovery, bool WalkRun);
}
