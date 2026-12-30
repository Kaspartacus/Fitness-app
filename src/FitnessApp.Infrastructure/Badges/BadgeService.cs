using FitnessApp.Application.Badges;
using FitnessApp.Application.Running;
using FitnessApp.Domain.Badges;
using FitnessApp.Infrastructure.Persistence;
using FitnessApp.Infrastructure.Strength;
using Microsoft.EntityFrameworkCore;

namespace FitnessApp.Infrastructure.Badges;

public sealed class BadgeService(FitnessDbContext db, IRunningService running, TimeProvider timeProvider) : IBadgeService
{
    private const int LeaseSeconds = 8;
    private static readonly TimeZoneInfo CopenhagenTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    public async Task<IReadOnlyList<BadgeProgress>> GetCollectionAsync(string userId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var today = CopenhagenDate(now);
        var runs = await db.RunningResults.AsNoTracking().Where(run => run.UserId == userId && run.Date <= today)
            .Select(run => new BadgeRun(run.Date, run.DistanceKm, run.DurationSeconds))
            .ToListAsync(cancellationToken);
        var runningWeek = await running.GetWeekBadgeAsync(userId, cancellationToken);
        var exercises = await (from workout in db.CompletedWorkouts.AsNoTracking()
                               where workout.UserId == userId && workout.CompletedAt <= now
                               from exercise in workout.Exercises
                               where exercise.IsCompleted
                               select new
                               {
                                   WorkoutId = workout.Id, workout.CompletedAt, exercise.CatalogExerciseId,
                                   ManualId = exercise.ProgramExerciseId ?? exercise.Id, exercise.DurationSeconds,
                                   exercise.Weight, exercise.Sets, exercise.Repetitions
                               }).ToListAsync(cancellationToken);
        var lifts = exercises.Select(exercise => new BadgeLift(CopenhagenDate(exercise.CompletedAt),
            exercise.CatalogExerciseId, exercise.ManualId, exercise.DurationSeconds, exercise.Weight, exercise.Repetitions))
            .ToArray();
        var strengthRecords = BadgeRules.StrengthRecordDays(lifts);
        // Preserve the original badge only if workouts completed before rollout had already earned it.
        if (strengthRecords == 0 && lifts.Length > 0)
        {
            var rollout = await db.BadgeRollouts.Select(release => release.StartedAtUtc).SingleAsync(cancellationToken);
            if (await StrengthProgramService.HasLegacyRecordAsync(db, userId, now, rollout, cancellationToken))
                strengthRecords = 1;
        }

        var foodDays = await db.NutritionMeals.AsNoTracking()
            .Where(meal => meal.UserId == userId && meal.Date <= today && meal.Entries.Any())
            .Select(meal => meal.Date).Distinct().ToListAsync(cancellationToken);
        var goalCount = await db.PersonalGoals.Where(goal => goal.UserId == userId && goal.CompletedAtUtc != null)
            .CountAsync(cancellationToken);

        return
        [
            BadgeRules.Progress(BadgeFamily.Runs, runs.Count),
            BadgeRules.Progress(BadgeFamily.RunningDistance, runs.Sum(run => run.DistanceKm) ?? 0),
            BadgeRules.Progress(BadgeFamily.DistanceMarks, runs.Select(run => run.DistanceKm).DefaultIfEmpty().Max() ?? 0),
            BadgeRules.Progress(BadgeFamily.RunningRecords, BadgeRules.RunningRecordDays(runs)),
            runningWeek.EarnedOn is not null
                ? BadgeRules.Progress(BadgeFamily.RunningWeek, 1)
                : new BadgeProgress(BadgeFamily.RunningWeek, runningWeek.Completed, 0, runningWeek.Planned),
            BadgeRules.Progress(BadgeFamily.StrengthWorkouts, exercises.Select(exercise => exercise.WorkoutId).Distinct().Count()),
            BadgeRules.Progress(BadgeFamily.StrengthVolume, exercises.Where(exercise => exercise.DurationSeconds is null)
                .Sum(exercise => exercise.Weight * exercise.Sets * exercise.Repetitions)),
            BadgeRules.Progress(BadgeFamily.StrengthRecords, strengthRecords),
            BadgeRules.Progress(BadgeFamily.StrengthStreak, ActivityStreak.Calculate(lifts.Select(lift => lift.Date), today, 3).LongestDays),
            BadgeRules.Progress(BadgeFamily.NutritionDays, foodDays.Count),
            BadgeRules.Progress(BadgeFamily.NutritionStreak, ActivityStreak.Calculate(foodDays, today, 3).LongestDays),
            BadgeRules.Progress(BadgeFamily.CompletedGoals, goalCount)
        ];
    }

    public async Task<BadgeCelebration> ClaimCelebrationAsync(string userId, CancellationToken cancellationToken)
    {
        // SQLite's write transaction serializes claims with one another and with corrections to source history.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var receipts = await db.BadgeCelebrationReceipts.Where(receipt => receipt.UserId == userId)
            .ToDictionaryAsync(receipt => (receipt.Family, receipt.Level), cancellationToken);
        var activeLease = receipts.Values.Select(receipt => receipt.ClaimExpiresAtUtc).Max();
        if (activeLease is { } expires && expires > now)
            return new BadgeCelebration(null, null, [], (int)Math.Ceiling((expires - now).TotalSeconds));

        var introductionKey = (BadgeCelebrationReceipt.Introduction, 0);
        var isIntroduction = !receipts.TryGetValue(introductionKey, out var introduction) || introduction.ClaimId is not null;
        var progress = await GetCollectionAsync(userId, cancellationToken);
        var pending = progress.SelectMany(badge => Enumerable.Range(1, badge.EarnedLevels)
                .Where(level => !receipts.TryGetValue((badge.Family, level), out var receipt) || receipt.ClaimId is not null)
                .Select(level => (badge.Family, Level: level)))
            .ToArray();

        Guid? claimId = pending.Length > 0 ? Guid.NewGuid() : null;
        DateTime? claimExpires = claimId.HasValue ? timeProvider.GetUtcNow().UtcDateTime.AddSeconds(LeaseSeconds) : null;
        Guid? introductionDisplayId = isIntroduction ? SetLease(introductionKey) : null;
        var awards = pending.Select(key => new BadgeAward(key.Family, key.Level, SetLease(key))).ToArray();

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new BadgeCelebration(claimId, claimId.HasValue ? introductionDisplayId : null, awards,
            claimId.HasValue ? LeaseSeconds : 0);

        Guid SetLease((BadgeFamily Family, int Level) key)
        {
            if (!receipts.TryGetValue(key, out var receipt))
            {
                receipt = new BadgeCelebrationReceipt
                {
                    UserId = userId, Family = key.Family, Level = key.Level, DisplayId = Guid.NewGuid()
                };
                db.BadgeCelebrationReceipts.Add(receipt);
            }

            receipt.ClaimId = claimId;
            receipt.ClaimExpiresAtUtc = claimExpires;
            return receipt.DisplayId;
        }
    }

    public async Task AcknowledgeCelebrationAsync(string userId, Guid claimId, CancellationToken cancellationToken)
    {
        await db.BadgeCelebrationReceipts.Where(receipt => receipt.UserId == userId && receipt.ClaimId == claimId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(receipt => receipt.ClaimId, (Guid?)null)
                .SetProperty(receipt => receipt.ClaimExpiresAtUtc, (DateTime?)null), cancellationToken);
    }

    private static DateOnly CopenhagenDate(DateTime utc) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), CopenhagenTimeZone));
}
