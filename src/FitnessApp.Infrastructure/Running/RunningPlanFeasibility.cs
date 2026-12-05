using FitnessApp.Application.Running;
using FitnessApp.Domain.Running;

namespace FitnessApp.Infrastructure.Running;

internal static class RunningPlanFeasibility
{
    public static RunningPlanInput WithPaceEstimate(RunningPlanInput input)
    {
        var estimate = (input.RecentResultDistanceKm, input.RecentResultDurationSeconds) switch
        {
            (decimal distance, int seconds) => distance * 1800m / seconds,
            _ when input.ThirtyMinuteDistanceKm > 0 => input.ThirtyMinuteDistanceKm,
            _ => input.Level switch
            {
                RunningLevel.NewToRunning => 2m,
                RunningLevel.Beginner => 2.5m,
                RunningLevel.Recreational => 3.5m,
                _ => 4m
            }
        };
        return input with
        {
            ThirtyMinuteDistanceKm = decimal.Round(
                Math.Clamp(estimate, RunningRules.MinThirtyMinuteDistanceKm, RunningRules.MaxThirtyMinuteDistanceKm), 2)
        };
    }

    public static decimal StartingLongRunKm(RunningPlanInput input)
    {
        if (!HasRecentTrainingBase(input))
        {
            // Existing plans regenerate with the original generator input.
            return input.ThirtyMinuteDistanceKm;
        }

        var recentLongest = input.RecentLongestRunKm ?? decimal.Min(input.ThirtyMinuteDistanceKm, 5m);
        var recentWeekly = input.RecentWeeklyDistanceKm ?? 2m * recentLongest;
        var confidence = input.TrainingBaseUncertain is true ? 0.8m : 1m;
        // All other sessions are at most 70% of the longest session's capacity.
        var weeklyMultiplier = LongRunWeekMultiplier(input.WeeklyFrequency);
        return decimal.Max(0.5m, decimal.Round(confidence * decimal.Min(recentLongest, recentWeekly / weeklyMultiplier),
            2, MidpointRounding.ToZero));
    }

    public static decimal LongRunWeekMultiplier(int frequency) => 1m + 0.7m * (frequency - 1);

    public static RunningPlanAssessment Evaluate(RunningPlanInput input, DateOnly today)
    {
        var hasPaceInput = input.ThirtyMinuteDistanceKm > 0m || input.RecentResultDistanceKm.HasValue;
        input = WithPaceEstimate(input);
        var openingLong = StartingLongRunKm(input);
        var recentWeekly = input.RecentWeeklyDistanceKm ?? 2m * openingLong;
        if (input.TrainingBaseUncertain is true)
        {
            recentWeekly *= 0.8m;
        }

        // These are product planning margins, independent of a personal performance or medical prediction.
        var horizon = today.AddYears(RunningRules.MaxPlanLengthYears);
        var growth = ProgressionFactor(input.WeeklyFrequency);
        var buildWeeks = Math.Max(WeeksToReach(openingLong, input.TargetDistanceKm, growth),
            WeeksToReach(recentWeekly, input.TargetDistanceKm, growth));
        var marginWeeks = input.Level is RunningLevel.NewToRunning or RunningLevel.Beginner ? 2 : 1;
        if (hasPaceInput && input.GoalDurationSeconds is { } goalSeconds)
        {
            var referencePace = (input.RecentResultDistanceKm, input.RecentResultDurationSeconds) switch
            {
                (decimal distance, int seconds) => seconds / distance,
                _ => 1800m / input.ThirtyMinuteDistanceKm
            };
            var fasterBy = 1m - goalSeconds / input.TargetDistanceKm / referencePace;
            if (fasterBy > 0)
            {
                marginWeeks += fasterBy >= 0.35m ? (horizon.DayNumber - today.DayNumber) / 7 + 1
                    : 2 * (int)decimal.Ceiling(fasterBy / 0.05m);
            }
        }

        var earliest = today.AddDays(Math.Max(RunningRules.MinPlanLengthDays, (buildWeeks + marginWeeks) * 7));
        var requiresStagedBase = input.TargetDistanceKm >= 80m &&
            ((input.RecentLongestRunKm ?? input.ThirtyMinuteDistanceKm) <= 3m || recentWeekly < 15m);
        if (requiresStagedBase)
        {
            // The low-base ultra case uses the product's conservative 18-month planning boundary.
            var stagedBoundary = today.AddMonths(18);
            if (earliest < stagedBoundary)
            {
                earliest = stagedBoundary;
            }
        }

        int? minimumWeeklyFrequency = input.TargetDistanceKm >= 42m && input.WeeklyFrequency < 3 ? 3 : null;
        var noSupportedPreparation = false;
        if (!requiresStagedBase && earliest <= horizon && !minimumWeeklyFrequency.HasValue)
        {
            earliest = EarliestPreparedDate(input, today, earliest, horizon);
            noSupportedPreparation = earliest > horizon;
        }

        var feasible = !requiresStagedBase && !minimumWeeklyFrequency.HasValue &&
            earliest <= horizon && input.TargetDate >= earliest;
        if (feasible && input.TargetDate != earliest && !RunningPlanPeriodization.HasTrainingExposure(input, today))
        {
            // A goal on a different weekday can shift the final build and taper. Validate its exact date as well.
            earliest = EarliestPreparedDate(input, today, input.TargetDate.AddDays(1), horizon);
            noSupportedPreparation = earliest > horizon;
            feasible = false;
        }

        return new(feasible, earliest, requiresStagedBase || earliest > horizon, input.GoalDurationSeconds.HasValue && !hasPaceInput,
            minimumWeeklyFrequency, noSupportedPreparation);
    }

    private static DateOnly EarliestPreparedDate(RunningPlanInput input, DateOnly today, DateOnly first, DateOnly horizon)
    {
        for (var candidate = first; candidate <= horizon; candidate = candidate.AddDays(1))
        {
            if (RunningPlanPeriodization.HasTrainingExposure(input with { TargetDate = candidate }, today))
            {
                return candidate;
            }
        }

        return horizon.AddDays(1);
    }

    public static decimal CapacityAfterWeeks(RunningPlanInput input, decimal startingLongRun, int completedWeeks)
    {
        var growth = HasRecentTrainingBase(input) ? ProgressionFactor(input.WeeklyFrequency) : 1.10m;
        var capacity = startingLongRun;
        for (var week = 0; week < completedWeeks; week++)
        {
            capacity = GrowCapacity(capacity, growth);
        }

        return capacity;
    }

    private static bool HasRecentTrainingBase(RunningPlanInput input) =>
        input.RecentLongestRunKm.HasValue || input.RecentWeeklyDistanceKm.HasValue ||
        input.TrainingBaseUncertain.HasValue || input.RecentResultDistanceKm.HasValue;

    private static decimal ProgressionFactor(int frequency) => frequency switch { 1 => 1.05m, 2 => 1.075m, _ => 1.10m };

    private static decimal GrowCapacity(decimal capacity, decimal growth) =>
        decimal.Round(capacity * growth, 2, MidpointRounding.ToZero);

    private static int WeeksToReach(decimal start, decimal target, decimal growth)
    {
        var weeks = 0;
        var capacity = decimal.Max(0.5m, start);
        while (capacity < target)
        {
            capacity = GrowCapacity(capacity, growth);
            weeks++;
        }

        return weeks;
    }
}
