using FitnessApp.Application.Running;
using FitnessApp.Domain.Calendar;
using FitnessApp.Domain.Running;
using FitnessApp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FitnessApp.Infrastructure.Running;

public sealed class RunningService(FitnessDbContext db, TimeProvider timeProvider) : IRunningService
{
    private static readonly TimeZoneInfo CopenhagenTimeZone = FindCopenhagenTimeZone();
    private static readonly DateOnly EarliestResultDate = new(2000, 1, 1);
    private static readonly DayOfWeek[] WeekdayOrder =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday
    ];

    public async Task<RunningOverviewData> GetOverviewAsync(string userId, CancellationToken cancellationToken)
    {
        var activePlan = await QueryPlans().Where(plan => plan.UserId == userId && plan.IsActive)
            .OrderByDescending(plan => plan.CreatedAtUtc).ThenBy(plan => plan.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var activePlanData = activePlan is null ? null : await MapPlanAsync(activePlan, cancellationToken);
        var resultEntities = await db.RunningResults.AsNoTracking().Where(result => result.UserId == userId)
            .OrderByDescending(result => result.Date).ThenByDescending(result => result.UpdatedAtUtc).ThenByDescending(result => result.Id)
            .ToListAsync(cancellationToken);
        var results = resultEntities.Select(Map).ToArray();
        var today = Today();
        var upcoming = activePlanData?.Sessions
            .Where(session => session.State != RunningSessionState.Completed &&
                (session.Date >= today || session.StartedAtUtc is not null))
            .OrderBy(session => session.Date).ThenBy(session => session.Id).ToArray() ?? [];
        return new RunningOverviewData(activePlanData, upcoming, results);
    }

    public async Task<RunningWeekBadgeData> GetWeekBadgeAsync(string userId, CancellationToken cancellationToken)
    {
        var today = Today();
        var currentMonday = WeekStart(today);
        var currentSunday = currentMonday.AddDays(6);
        // A deleted plan keeps completed results but no longer has the planned sessions needed to verify a full week.
        var sessions = await (from plan in db.RunningPlans.AsNoTracking()
                              join session in db.RunningSessions.AsNoTracking() on plan.Id equals session.PlanId
                              where plan.UserId == userId && (plan.IsActive || plan.ReplacedAtUtc != null)
                              let scheduledDate = db.CalendarOccurrenceMoves
                                  .Where(move => move.UserId == userId && move.Kind == CalendarOccurrenceKind.Running &&
                                      move.ScopeId == plan.Id && move.SourceId == session.Id && move.OriginalDate == session.Date)
                                  .Select(move => (DateOnly?)move.TargetDate).FirstOrDefault() ?? session.Date
                              where scheduledDate <= currentSunday
                              let resultDate = db.RunningResults.Where(result => result.UserId == userId &&
                                      result.SessionId == session.Id && result.Date <= today)
                                  .Select(result => (DateOnly?)result.Date).FirstOrDefault()
                              select new { plan.Id, plan.IsActive, ScheduledDate = scheduledDate, ResultDate = resultDate })
            .ToListAsync(cancellationToken);

        var weeks = sessions.GroupBy(session => (session.Id, session.IsActive, Monday: WeekStart(session.ScheduledDate)));
        DateOnly? earned = null;
        var planned = 0;
        var completed = 0;
        foreach (var week in weeks)
        {
            var sunday = week.Key.Monday.AddDays(6);
            var completions = week.Where(session => session.ResultDate >= week.Key.Monday && session.ResultDate <= sunday)
                .ToArray();
            if (week.Key.IsActive && week.Key.Monday == currentMonday)
            {
                planned = week.Count();
                completed = completions.Length;
            }

            if (completions.Length == week.Count())
            {
                var earnedOn = completions.Max(session => session.ResultDate)!.Value;
                if (earned is null || earnedOn < earned)
                {
                    earned = earnedOn;
                }
            }
        }

        return new RunningWeekBadgeData(currentMonday, planned, completed, earned);
    }

    public async Task<RunningPlanData?> GetPlanAsync(string userId, Guid planId, CancellationToken cancellationToken)
    {
        var plan = await QueryPlans().SingleOrDefaultAsync(plan => plan.Id == planId && plan.UserId == userId &&
            (plan.IsActive || plan.ReplacedAtUtc != null), cancellationToken);
        return plan is null ? null : await MapPlanAsync(plan, cancellationToken);
    }

    public async Task<IReadOnlyList<RunningProgressionPoint>> GetProgressionAsync(string userId, int days,
        CancellationToken cancellationToken)
    {
        var today = Today();
        var from = today.AddDays(1 - days);
        var runs = await db.RunningResults.AsNoTracking()
            .Where(run => run.UserId == userId && run.Date >= from && run.Date <= today)
            .OrderBy(run => run.Date).ThenBy(run => run.CreatedAtUtc).ThenBy(run => run.Id)
            .Select(run => new { run.Date, run.DistanceKm, run.DurationSeconds, run.AverageHeartRate })
            .ToListAsync(cancellationToken);

        return runs.Select(run => new RunningProgressionPoint(run.Date, run.DistanceKm, run.DurationSeconds,
            run.AverageHeartRate, Pace(run.DistanceKm, run.DurationSeconds))).ToArray();
    }

    public async Task<RunningYearProgressionData> GetYearProgressionAsync(string userId, int year,
        CancellationToken cancellationToken)
    {
        var start = new DateOnly(year, 1, 1);
        var end = start.AddYears(1);
        var distances = await db.RunningResults.AsNoTracking()
            .Where(run => run.UserId == userId && run.Date >= start && run.Date < end)
            .Select(run => run.DistanceKm)
            .ToArrayAsync(cancellationToken);
        return new RunningYearProgressionData(distances.Length, distances.Sum() ?? 0m);
    }

    public RunningPlanAssessment? AssessPlan(string userId, RunningPlanInput input)
    {
        var today = Today();
        return IsValidPlanInput(userId, input, today, allowMissingDate: true)
            ? RunningPlanFeasibility.Evaluate(input, today)
            : null;
    }

    public async Task<RunningPlanResult> CreatePlanAsync(string userId, RunningPlanInput input,
        CancellationToken cancellationToken)
    {
        var today = Today();
        if (!IsValidPlanInput(userId, input, today))
        {
            return new RunningPlanResult(RunningStatus.Invalid);
        }

        var assessment = RunningPlanFeasibility.Evaluate(input, today);
        if (!assessment.IsFeasible)
        {
            return new RunningPlanResult(RunningStatus.Infeasible, Assessment: assessment);
        }

        if (await ActivePlanExistsAsync(userId, cancellationToken))
        {
            return new RunningPlanResult(RunningStatus.ReplacementRequired);
        }

        var plan = new RunningPlanGenerator().Generate(userId, RunningPlanFeasibility.WithPaceEstimate(input), today,
            UtcNow());
        if (plan is null)
        {
            return new RunningPlanResult(RunningStatus.Infeasible);
        }

        db.RunningPlans.Add(plan);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new RunningPlanResult(RunningStatus.Saved, await MapPlanAsync(plan, cancellationToken));
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return new RunningPlanResult(await ActivePlanExistsAsync(userId, cancellationToken)
                ? RunningStatus.ReplacementRequired
                : RunningStatus.Conflict);
        }
    }

    public async Task<RunningPlanResult> ReplacePlanAsync(string userId, Guid activePlanId,
        RunningPlanReplacementInput input, CancellationToken cancellationToken)
    {
        if (input is null || !input.ReplaceActivePlan)
        {
            return new RunningPlanResult(RunningStatus.ReplacementRequired);
        }

        var today = Today();
        if (input.Version == Guid.Empty || !IsValidPlanInput(userId, input.Plan, today))
        {
            return new RunningPlanResult(RunningStatus.Invalid);
        }

        var activePlan = await db.RunningPlans.AsNoTracking().SingleOrDefaultAsync(plan =>
            plan.Id == activePlanId && plan.UserId == userId, cancellationToken);
        if (activePlan is null)
        {
            return new RunningPlanResult(RunningStatus.NotFound);
        }

        if (!activePlan.IsActive || activePlan.Version != input.Version)
        {
            return new RunningPlanResult(RunningStatus.Conflict);
        }

        var hasStartedSession = await db.RunningSessions.AsNoTracking().Where(session =>
                session.PlanId == activePlanId && session.StartedAtUtc != null)
            .AnyAsync(session => !db.RunningResults.Any(result => result.UserId == userId && result.SessionId == session.Id),
                cancellationToken);
        if (hasStartedSession)
        {
            return new RunningPlanResult(RunningStatus.Conflict);
        }

        var assessment = RunningPlanFeasibility.Evaluate(input.Plan, today);
        if (!assessment.IsFeasible)
        {
            return new RunningPlanResult(RunningStatus.Infeasible, Assessment: assessment);
        }

        var replacement = new RunningPlanGenerator().Generate(userId, RunningPlanFeasibility.WithPaceEstimate(input.Plan),
            today, UtcNow());
        if (replacement is null)
        {
            return new RunningPlanResult(RunningStatus.Infeasible);
        }

        var now = UtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var affected = await db.RunningPlans.Where(plan => plan.Id == activePlanId && plan.UserId == userId &&
                plan.IsActive && plan.Version == input.Version &&
                !db.RunningSessions.Any(session => session.PlanId == plan.Id && session.StartedAtUtc != null &&
                    !db.RunningResults.Any(result => result.UserId == userId && result.SessionId == session.Id)))
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(plan => plan.IsActive, false)
                .SetProperty(plan => plan.ReplacedAtUtc, now), cancellationToken);
        if (affected == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningPlanResult(RunningStatus.Conflict);
        }

        db.RunningPlans.Add(replacement);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new RunningPlanResult(RunningStatus.Saved, await MapPlanAsync(replacement, cancellationToken));
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return new RunningPlanResult(RunningStatus.Conflict);
        }
    }

    public async Task<RunningStatus> DeletePlanAsync(string userId, Guid planId, Guid version,
        CancellationToken cancellationToken)
    {
        if (version == Guid.Empty)
        {
            return RunningStatus.Invalid;
        }

        var ownedPlan = db.RunningPlans.Where(plan => plan.Id == planId && plan.UserId == userId);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var updated = await ownedPlan.Where(plan => plan.IsActive && plan.Version == version)
            .ExecuteUpdateAsync(updates => updates.SetProperty(plan => plan.IsActive, false), cancellationToken);
        if (updated == 0)
        {
            var current = await ownedPlan.Select(plan => new { plan.IsActive, plan.ReplacedAtUtc })
                .SingleOrDefaultAsync(cancellationToken);
            return current switch
            {
                null => RunningStatus.NotFound,
                { IsActive: false, ReplacedAtUtc: null } => RunningStatus.Saved,
                _ => RunningStatus.Conflict
            };
        }

        var unfinishedSessions = db.RunningSessions.Where(session => session.PlanId == planId &&
            !db.RunningResults.Any(result => result.SessionId == session.Id));
        if (await unfinishedSessions.AnyAsync(session => session.StartedAtUtc != null, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return RunningStatus.SessionInProgress;
        }

        await db.CalendarOccurrenceMoves.Where(move => move.UserId == userId && move.Kind == CalendarOccurrenceKind.Running &&
                move.ScopeId == planId && unfinishedSessions.Any(session => session.Id == move.SourceId))
            .ExecuteDeleteAsync(cancellationToken);
        await unfinishedSessions.ExecuteDeleteAsync(cancellationToken);
        await db.RunningPlanDays.Where(day => day.PlanId == planId).ExecuteDeleteAsync(cancellationToken);
        // The inactive plan without a replacement remains only as the owner of the retained completed sessions.
        await transaction.CommitAsync(cancellationToken);
        return RunningStatus.Saved;
    }

    public async Task<RunningPlanResult> UpdatePlanScheduleAsync(string userId, Guid planId,
        UpdateRunningPlanScheduleInput input, CancellationToken cancellationToken)
    {
        if (input is null || input.Version == Guid.Empty || string.IsNullOrWhiteSpace(userId))
        {
            return new RunningPlanResult(RunningStatus.Invalid);
        }

        var plan = await QueryPlans().SingleOrDefaultAsync(candidate => candidate.Id == planId && candidate.UserId == userId,
            cancellationToken);
        if (plan is null)
        {
            return new RunningPlanResult(RunningStatus.NotFound);
        }

        if (!plan.IsActive || plan.Version != input.Version)
        {
            return new RunningPlanResult(RunningStatus.Conflict);
        }

        if (!IsValidSelectedDays(input.SelectedDays, plan.WeeklyFrequency))
        {
            return new RunningPlanResult(RunningStatus.Invalid);
        }

        var today = Today();
        var planStartDate = CopenhagenDate(plan.CreatedAtUtc);
        var easyDay = RetainedPreference(input.SelectedDays!, plan.PreferredEasyDay);
        var longDay = RetainedPreference(input.SelectedDays!, plan.PreferredLongDay);
        var qualityDay = RetainedPreference(input.SelectedDays!, plan.PreferredQualityDay);
        var regeneratedSchedule = new RunningPlanGenerator().Generate(userId, new RunningPlanInput(
            plan.Level,
            plan.ThirtyMinuteDistanceKm,
            plan.TargetDistanceKm,
            plan.TargetDate,
            plan.WeeklyFrequency,
            input.SelectedDays, plan.RecentWeeklyDistanceKm, plan.RecentLongestRunKm, plan.TrainingBaseUncertain,
            plan.RecentResultDistanceKm, plan.RecentResultDurationSeconds, plan.GoalDurationSeconds,
            easyDay, longDay, qualityDay), planStartDate, UtcNow(), plan.UsesPeriodization);
        if (regeneratedSchedule is null)
        {
            return new RunningPlanResult(RunningStatus.Infeasible);
        }

        var nextVersion = Guid.NewGuid();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Obtain the same SQLite write lock that session start, completion and plan replacement use without
        // advancing the version until the proposed schedule has been checked.
        var lockedPlan = await db.RunningPlans.Where(candidate => candidate.Id == planId && candidate.UserId == userId &&
                candidate.IsActive && candidate.Version == input.Version &&
                !db.RunningSessions.Any(session => session.PlanId == candidate.Id && session.StartedAtUtc != null &&
                    !db.RunningResults.Any(result => result.SessionId == session.Id)))
            .ExecuteUpdateAsync(updates => updates.SetProperty(candidate => candidate.Version, candidate => candidate.Version),
                cancellationToken);
        if (lockedPlan == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningPlanResult(RunningStatus.Conflict);
        }

        var currentSessions = await db.RunningSessions.AsNoTracking().Where(session => session.PlanId == planId)
            .Select(session => new
            {
                session.Id,
                session.Date,
                session.Position,
                session.Kind,
                session.StartedAtUtc,
                session.PlannedDistanceKm,
                ResultDate = db.RunningResults.Where(result => result.SessionId == session.Id)
                    .Select(result => (DateOnly?)result.Date).FirstOrDefault(),
                ResultDistance = db.RunningResults.Where(result => result.SessionId == session.Id)
                    .Select(result => result.DistanceKm).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        var movedSessions = await db.CalendarOccurrenceMoves.AsNoTracking()
            .Where(move => move.UserId == userId && move.Kind == CalendarOccurrenceKind.Running &&
                           move.ScopeId == planId)
            .Select(move => new { move.SourceId, move.OriginalDate, move.TargetDate })
            .ToListAsync(cancellationToken);
        var movedSessionIds = movedSessions.Select(move => move.SourceId).Distinct().ToArray();
        var movedSessionIdSet = movedSessionIds.ToHashSet();

        // A scheduled date is immutable once it has arrived, a run was started, a result was associated with it,
        // or the calendar has moved that one occurrence. In particular, an early result can live on a future
        // scheduled date and must never be detached or deleted.
        var preservedSessions = currentSessions.Where(session => session.Date <= today || session.StartedAtUtc is not null ||
                session.Kind == RunningSessionKind.Goal || session.ResultDate.HasValue || movedSessionIdSet.Contains(session.Id))
            .ToArray();
        var preservedDates = preservedSessions.Select(session => session.Date).ToHashSet();
        var preservedLoadDates = new HashSet<DateOnly>();
        var preservedPreparation = false;
        if (plan.UsesPeriodization)
        {
            var movesByOccurrence = movedSessions.ToDictionary(move => (move.SourceId, move.OriginalDate), move => move.TargetDate);
            foreach (var preserved in preservedSessions)
            {
                var effectiveDate = movesByOccurrence.GetValueOrDefault((preserved.Id, preserved.Date), preserved.Date);
                preservedDates.Add(effectiveDate);
                if (RunningPlanPeriodization.IsDemanding(preserved.Kind))
                {
                    preservedLoadDates.Add(preserved.ResultDate ?? effectiveDate);
                }
                preservedPreparation |= preserved.Kind != RunningSessionKind.Goal &&
                    RunningPlanPeriodization.IsPreparationExposure(plan.TargetDistanceKm, plan.TargetDate,
                        preserved.ResultDate ?? effectiveDate, preserved.ResultDistance ?? preserved.PlannedDistanceKm);
            }
        }

        var proposedSessions = regeneratedSchedule.Sessions.Where(session => session.Date > today &&
            !preservedDates.Contains(session.Date)).OrderBy(session => session.Date).ThenBy(session => session.Position).ToArray();
        if (plan.UsesPeriodization)
        {
            foreach (var proposed in proposedSessions.Where(session => RunningPlanPeriodization.IsDemanding(session.Kind)))
            {
                if (preservedLoadDates.Contains(proposed.Date.AddDays(-1)) || preservedLoadDates.Contains(proposed.Date.AddDays(1)))
                {
                    proposed.Kind = RunningSessionKind.Easy;
                    proposed.PlannedDistanceKm = decimal.Max(0.2m,
                        decimal.Round(proposed.PlannedDistanceKm * 0.65m, 2, MidpointRounding.ToZero));
                    (proposed.PaceMinSecondsPerKm, proposed.PaceMaxSecondsPerKm) =
                        RunningPlanGenerator.PaceFor(RunningSessionKind.Easy, plan.Level, plan.ThirtyMinuteDistanceKm, 15);
                    proposed.Structure = "Restitution: Løb kort og roligt i samtaletempo omkring det bevarede pas.";
                }
            }

            if (!preservedPreparation && !proposedSessions.Any(session => session.Kind != RunningSessionKind.Goal &&
                    RunningPlanPeriodization.IsPreparationExposure(plan.TargetDistanceKm, plan.TargetDate, session.Date,
                        session.PlannedDistanceKm)))
            {
                await transaction.RollbackAsync(cancellationToken);
                return new RunningPlanResult(RunningStatus.Infeasible);
            }
        }

        await db.RunningPlans.Where(candidate => candidate.Id == planId)
            .ExecuteUpdateAsync(updates => updates.SetProperty(candidate => candidate.Version, nextVersion)
                .SetProperty(candidate => candidate.PreferredEasyDay, easyDay)
                .SetProperty(candidate => candidate.PreferredLongDay, longDay)
                .SetProperty(candidate => candidate.PreferredQualityDay, qualityDay), cancellationToken);
        var removableSessions = db.RunningSessions.Where(session => session.PlanId == planId && session.Date > today &&
            session.Kind != RunningSessionKind.Goal && session.StartedAtUtc == null &&
            !db.RunningResults.Any(result => result.SessionId == session.Id));
        if (movedSessionIds.Length > 0)
        {
            removableSessions = removableSessions.Where(session => !movedSessionIds.Contains(session.Id));
        }
        await removableSessions.ExecuteDeleteAsync(cancellationToken);
        await db.RunningPlanDays.Where(day => day.PlanId == planId).ExecuteDeleteAsync(cancellationToken);

        var selectedDays = input.SelectedDays!.OrderBy(day => Array.IndexOf(WeekdayOrder, day)).ToArray();
        db.RunningPlanDays.AddRange(selectedDays.Select(day => new RunningPlanDay
        {
            Id = Guid.NewGuid(),
            PlanId = planId,
            DayOfWeek = day
        }));

        // Keep the positions of preserved history untouched. Newly generated sessions receive positions after that
        // history, which also avoids unique (PlanId, Position) collisions after a partial regeneration.
        var nextPosition = preservedSessions.Length == 0 ? 0 : preservedSessions.Max(session => session.Position) + 1;
        foreach (var generatedSession in proposedSessions)
        {
            db.RunningSessions.Add(new RunningSession
            {
                Id = Guid.NewGuid(),
                PlanId = planId,
                Date = generatedSession.Date,
                Position = nextPosition++,
                Kind = generatedSession.Kind,
                PlannedDistanceKm = generatedSession.PlannedDistanceKm,
                PaceMinSecondsPerKm = generatedSession.PaceMinSecondsPerKm,
                PaceMaxSecondsPerKm = generatedSession.PaceMaxSecondsPerKm,
                Structure = generatedSession.Structure
            });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return new RunningPlanResult(RunningStatus.Conflict);
        }

        var updatedPlan = await GetPlanAsync(userId, planId, cancellationToken);
        return updatedPlan is null
            ? new RunningPlanResult(RunningStatus.Conflict)
            : new RunningPlanResult(RunningStatus.Saved, updatedPlan);
    }

    public async Task<RunningSessionListResult> ListSessionsAsync(string userId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        if (from > to || to.DayNumber - from.DayNumber + 1 > RunningRules.MaxCalendarRangeDays)
        {
            return new RunningSessionListResult(RunningStatus.Invalid, []);
        }

        var activePlan = await QueryPlans().Where(plan => plan.UserId == userId && plan.IsActive)
            .OrderByDescending(plan => plan.CreatedAtUtc).ThenBy(plan => plan.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (activePlan is null)
        {
            return new RunningSessionListResult(RunningStatus.Saved, []);
        }

        var movedDatesBySession = await OccurrenceMovesBySessionAsync(userId, activePlan.Id, activePlan.Sessions,
            cancellationToken);
        var sessions = activePlan.Sessions.Where(session =>
            {
                var effectiveDate = EffectiveSessionDate(session, movedDatesBySession);
                return effectiveDate >= from && effectiveDate <= to;
            })
            .OrderBy(session => EffectiveSessionDate(session, movedDatesBySession)).ThenBy(session => session.Position)
            .ToArray();
        var resultBySession = await ResultsBySessionAsync(userId, sessions.Select(session => session.Id), cancellationToken);
        return new RunningSessionListResult(RunningStatus.Saved,
            sessions.Select(session => Map(session, resultBySession.GetValueOrDefault(session.Id),
                EffectiveSessionDate(session, movedDatesBySession))).ToArray());
    }

    public async Task<RunningSessionData?> GetSessionAsync(string userId, Guid sessionId, CancellationToken cancellationToken)
    {
        var session = await FindOwnedSessionAsync(userId, sessionId, cancellationToken);
        if (session is null)
        {
            return null;
        }

        var result = await db.RunningResults.AsNoTracking().SingleOrDefaultAsync(candidate =>
            candidate.UserId == userId && candidate.SessionId == sessionId, cancellationToken);
        return Map(session, result, await EffectiveSessionDateAsync(userId, session, cancellationToken));
    }

    public async Task<RunningSessionResult> StartSessionAsync(string userId, Guid sessionId,
        CancellationToken cancellationToken)
    {
        var session = await FindOwnedSessionAsync(userId, sessionId, cancellationToken);
        if (session is null)
        {
            return new RunningSessionResult(RunningStatus.NotFound);
        }

        var planId = session.PlanId;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await LockActivePlanAsync(userId, planId, cancellationToken) == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningSessionResult(RunningStatus.Conflict);
        }

        session = await FindOwnedSessionAsync(userId, sessionId, cancellationToken);
        if (session is null || session.PlanId != planId)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningSessionResult(RunningStatus.NotFound);
        }

        var effectiveDate = await EffectiveSessionDateAsync(userId, session, cancellationToken);
        if (effectiveDate > Today())
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningSessionResult(RunningStatus.Invalid);
        }

        var completed = await db.RunningResults.AsNoTracking().SingleOrDefaultAsync(candidate =>
            candidate.UserId == userId && candidate.SessionId == sessionId, cancellationToken);
        if (completed is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningSessionResult(RunningStatus.Conflict, Map(session, completed, effectiveDate));
        }

        var activeSession = await db.RunningSessions.AsNoTracking().Where(candidate =>
                candidate.PlanId == session.PlanId && candidate.StartedAtUtc != null &&
                !db.RunningResults.Any(result => result.UserId == userId && result.SessionId == candidate.Id))
            .OrderBy(candidate => candidate.StartedAtUtc).ThenBy(candidate => candidate.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (activeSession is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            var activeSessionDate = activeSession.Id == sessionId
                ? effectiveDate
                : await EffectiveSessionDateAsync(userId, activeSession, cancellationToken);
            return activeSession.Id == sessionId
                ? new RunningSessionResult(RunningStatus.Saved, Map(activeSession, effectiveDate: activeSessionDate))
                : new RunningSessionResult(RunningStatus.Conflict, Map(activeSession, effectiveDate: activeSessionDate));
        }

        var now = UtcNow();
        var affected = await db.RunningSessions.Where(candidate => candidate.Id == sessionId &&
                candidate.PlanId == session.PlanId && candidate.StartedAtUtc == null &&
                !db.RunningResults.Any(result => result.UserId == userId && result.SessionId == candidate.Id))
            .ExecuteUpdateAsync(updates => updates.SetProperty(candidate => candidate.StartedAtUtc, now), cancellationToken);
        if (affected == 1)
        {
            session.StartedAtUtc = now;
            await transaction.CommitAsync(cancellationToken);
            return new RunningSessionResult(RunningStatus.Saved, Map(session, effectiveDate: effectiveDate));
        }

        await transaction.RollbackAsync(cancellationToken);
        return await CurrentSessionResultAsync(userId, sessionId, cancellationToken);
    }

    public async Task<RunningSessionResult> CancelSessionAsync(string userId, Guid sessionId,
        CancellationToken cancellationToken)
    {
        var session = await FindOwnedSessionAsync(userId, sessionId, cancellationToken);
        if (session is null)
        {
            return new RunningSessionResult(RunningStatus.NotFound);
        }

        var effectiveDate = await EffectiveSessionDateAsync(userId, session, cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await LockActivePlanAsync(userId, session.PlanId, cancellationToken) == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningSessionResult(RunningStatus.Conflict);
        }

        var completed = await db.RunningResults.AsNoTracking().SingleOrDefaultAsync(candidate =>
            candidate.UserId == userId && candidate.SessionId == sessionId, cancellationToken);
        if (completed is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningSessionResult(RunningStatus.Conflict, Map(session, completed, effectiveDate));
        }

        var affected = await db.RunningSessions.Where(candidate => candidate.Id == sessionId &&
                candidate.StartedAtUtc != null &&
                candidate.PlanId == session.PlanId &&
                !db.RunningResults.Any(result => result.UserId == userId && result.SessionId == candidate.Id))
            .ExecuteUpdateAsync(updates => updates.SetProperty(candidate => candidate.StartedAtUtc, (DateTime?)null), cancellationToken);
        if (affected == 1)
        {
            session.StartedAtUtc = null;
            await transaction.CommitAsync(cancellationToken);
            return new RunningSessionResult(RunningStatus.Saved, Map(session, effectiveDate: effectiveDate));
        }

        var current = await GetSessionAsync(userId, sessionId, cancellationToken);
        await transaction.RollbackAsync(cancellationToken);
        if (current is null)
        {
            return new RunningSessionResult(RunningStatus.NotFound);
        }

        return current.State == RunningSessionState.Completed
            ? new RunningSessionResult(RunningStatus.Conflict, current)
            : new RunningSessionResult(RunningStatus.Saved, current);
    }

    public async Task<RunningResultOperationResult> CreateManualResultAsync(string userId,
        ManualRunningResultInput input, CancellationToken cancellationToken)
    {
        if (input is null || input.CompletionId == Guid.Empty ||
            !IsValidResult(input.Date, input.DistanceKm, input.DurationSeconds, input.AverageHeartRate, input.Note,
                requireDistanceAndDuration: true))
        {
            return new RunningResultOperationResult(RunningStatus.Invalid);
        }

        var existing = await FindCompletionAsync(userId, input.CompletionId, cancellationToken);
        if (existing is not null)
        {
            return new RunningResultOperationResult(MatchesManualResult(existing, input)
                ? RunningStatus.Saved
                : RunningStatus.Conflict, Map(existing));
        }

        var now = UtcNow();
        var result = new RunningResult
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CompletionId = input.CompletionId,
            Date = input.Date,
            DistanceKm = input.DistanceKm,
            DurationSeconds = input.DurationSeconds,
            AverageHeartRate = input.AverageHeartRate,
            Note = NormalizeNote(input.Note),
            Version = Guid.NewGuid(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.RunningResults.Add(result);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new RunningResultOperationResult(RunningStatus.Saved, Map(result));
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            existing = await FindCompletionAsync(userId, input.CompletionId, cancellationToken);
            return new RunningResultOperationResult(existing is not null && MatchesManualResult(existing, input)
                ? RunningStatus.Saved
                : RunningStatus.Conflict, existing is null ? null : Map(existing));
        }
    }

    public async Task<RunningResultOperationResult> CompleteSessionAsync(string userId, Guid sessionId,
        CompleteRunningSessionInput input, CancellationToken cancellationToken)
    {
        if (input is null || input.CompletionId == Guid.Empty)
        {
            return new RunningResultOperationResult(RunningStatus.Invalid);
        }

        var existing = await FindCompletionAsync(userId, input.CompletionId, cancellationToken);
        if (existing is not null)
        {
            return new RunningResultOperationResult(MatchesSessionCompletion(existing, sessionId, input)
                ? RunningStatus.Saved
                : RunningStatus.Conflict, Map(existing));
        }

        var session = await FindOwnedSessionAsync(userId, sessionId, cancellationToken);
        if (session is null)
        {
            return new RunningResultOperationResult(RunningStatus.NotFound);
        }

        var resultDate = input.Date ?? Today();
        if (!IsValidResult(resultDate, input.DistanceKm, input.DurationSeconds, input.AverageHeartRate, input.Note,
                requireDistanceAndDuration: false))
        {
            return new RunningResultOperationResult(RunningStatus.Invalid);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var lockedActivePlan = await db.RunningPlans.Where(plan => plan.Id == session.PlanId && plan.UserId == userId &&
                plan.IsActive)
            .ExecuteUpdateAsync(updates => updates.SetProperty(plan => plan.Version, plan => plan.Version), cancellationToken);
        if (lockedActivePlan == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningResultOperationResult(RunningStatus.Conflict);
        }

        var existingSessionResult = await db.RunningResults.AsNoTracking().SingleOrDefaultAsync(candidate =>
            candidate.UserId == userId && candidate.SessionId == sessionId, cancellationToken);
        if (existingSessionResult is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new RunningResultOperationResult(RunningStatus.Conflict, Map(existingSessionResult));
        }

        var now = UtcNow();
        var result = new RunningResult
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CompletionId = input.CompletionId,
            SessionId = sessionId,
            Date = resultDate,
            DistanceKm = input.DistanceKm,
            DurationSeconds = input.DurationSeconds,
            AverageHeartRate = input.AverageHeartRate,
            Note = NormalizeNote(input.Note),
            Version = Guid.NewGuid(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.RunningResults.Add(result);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new RunningResultOperationResult(RunningStatus.Saved, Map(result));
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            existing = await FindCompletionAsync(userId, input.CompletionId, cancellationToken);
            if (existing is not null && MatchesSessionCompletion(existing, sessionId, input))
            {
                return new RunningResultOperationResult(RunningStatus.Saved, Map(existing));
            }

            existingSessionResult = await db.RunningResults.AsNoTracking().SingleOrDefaultAsync(candidate =>
                candidate.UserId == userId && candidate.SessionId == sessionId, cancellationToken);
            return new RunningResultOperationResult(RunningStatus.Conflict,
                existingSessionResult is null ? null : Map(existingSessionResult));
        }
    }

    public async Task<RunningResultData?> GetResultAsync(string userId, Guid resultId, CancellationToken cancellationToken)
    {
        var result = await db.RunningResults.AsNoTracking().SingleOrDefaultAsync(candidate =>
            candidate.Id == resultId && candidate.UserId == userId, cancellationToken);
        return result is null ? null : Map(result);
    }

    public async Task<RunningResultOperationResult> UpdateResultAsync(string userId, Guid resultId,
        UpdateRunningResultInput input, CancellationToken cancellationToken)
    {
        if (input is null || input.Version == Guid.Empty ||
            !IsValidResult(input.Date, input.DistanceKm, input.DurationSeconds, input.AverageHeartRate, input.Note,
                requireDistanceAndDuration: false))
        {
            return new RunningResultOperationResult(RunningStatus.Invalid);
        }

        var result = await db.RunningResults.AsNoTracking().SingleOrDefaultAsync(candidate =>
            candidate.Id == resultId && candidate.UserId == userId, cancellationToken);
        if (result is null)
        {
            return new RunningResultOperationResult(RunningStatus.NotFound);
        }

        if (result.Version != input.Version)
        {
            return new RunningResultOperationResult(RunningStatus.Conflict, Map(result));
        }

        if (result.SessionId is null && (input.DistanceKm is null || input.DurationSeconds is null))
        {
            return new RunningResultOperationResult(RunningStatus.Invalid);
        }

        var nextVersion = Guid.NewGuid();
        var now = UtcNow();
        var note = NormalizeNote(input.Note);
        var affected = await db.RunningResults.Where(candidate => candidate.Id == resultId && candidate.UserId == userId &&
                candidate.Version == input.Version)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(candidate => candidate.Date, input.Date)
                .SetProperty(candidate => candidate.DistanceKm, input.DistanceKm)
                .SetProperty(candidate => candidate.DurationSeconds, input.DurationSeconds)
                .SetProperty(candidate => candidate.AverageHeartRate, input.AverageHeartRate)
                .SetProperty(candidate => candidate.Note, note)
                .SetProperty(candidate => candidate.Version, nextVersion)
                .SetProperty(candidate => candidate.UpdatedAtUtc, now), cancellationToken);
        if (affected == 0)
        {
            var current = await db.RunningResults.AsNoTracking().SingleOrDefaultAsync(candidate =>
                candidate.Id == resultId && candidate.UserId == userId, cancellationToken);
            return new RunningResultOperationResult(current is null ? RunningStatus.NotFound : RunningStatus.Conflict,
                current is null ? null : Map(current));
        }

        return new RunningResultOperationResult(RunningStatus.Saved, new RunningResultData(resultId, result.SessionId,
            input.Date, input.DistanceKm, input.DurationSeconds, input.AverageHeartRate,
            Pace(input.DistanceKm, input.DurationSeconds), note, nextVersion, result.CreatedAtUtc, now));
    }

    private IQueryable<RunningPlan> QueryPlans() => db.RunningPlans.AsNoTracking()
        .Include(plan => plan.SelectedDays)
        .Include(plan => plan.Sessions);

    private async Task<RunningPlanData> MapPlanAsync(RunningPlan plan, CancellationToken cancellationToken)
    {
        var results = await ResultsBySessionAsync(plan.UserId, plan.Sessions.Select(session => session.Id), cancellationToken);
        var movedDatesBySession = await OccurrenceMovesBySessionAsync(plan.UserId, plan.Id, plan.Sessions,
            cancellationToken);
        return new RunningPlanData(plan.Id, plan.Version, plan.IsActive, plan.CreatedAtUtc, plan.ReplacedAtUtc,
            plan.Level, plan.ThirtyMinuteDistanceKm, plan.TargetDistanceKm, plan.TargetDate, plan.WeeklyFrequency,
            plan.SelectedDays.OrderBy(day => Array.IndexOf(WeekdayOrder, day.DayOfWeek)).Select(day => day.DayOfWeek).ToArray(),
            plan.Sessions.OrderBy(session => EffectiveSessionDate(session, movedDatesBySession)).ThenBy(session => session.Position)
                .Select(session => Map(session, results.GetValueOrDefault(session.Id),
                    EffectiveSessionDate(session, movedDatesBySession))).ToArray(), plan.RecentWeeklyDistanceKm,
            plan.RecentLongestRunKm, plan.TrainingBaseUncertain, plan.RecentResultDistanceKm,
            plan.RecentResultDurationSeconds, plan.GoalDurationSeconds, plan.PreferredEasyDay, plan.PreferredLongDay,
            plan.PreferredQualityDay, plan.UsesPeriodization);
    }

    private async Task<Dictionary<Guid, RunningResult>> ResultsBySessionAsync(string userId,
        IEnumerable<Guid> sessionIds, CancellationToken cancellationToken)
    {
        var ids = sessionIds.ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        return (await db.RunningResults.AsNoTracking().Where(result => result.UserId == userId &&
                result.SessionId != null && ids.Contains(result.SessionId.Value))
            .ToListAsync(cancellationToken)).ToDictionary(result => result.SessionId!.Value);
    }

    private Task<RunningSession?> FindOwnedSessionAsync(string userId, Guid sessionId, CancellationToken cancellationToken) =>
        (from session in db.RunningSessions.AsNoTracking()
         join plan in db.RunningPlans.AsNoTracking() on session.PlanId equals plan.Id
         where session.Id == sessionId && plan.UserId == userId
         select session).SingleOrDefaultAsync(cancellationToken);

    private async Task<DateOnly> EffectiveSessionDateAsync(string userId, RunningSession session,
        CancellationToken cancellationToken)
    {
        var movedDate = await db.CalendarOccurrenceMoves.AsNoTracking()
            .Where(move => move.UserId == userId && move.Kind == CalendarOccurrenceKind.Running &&
                           move.ScopeId == session.PlanId && move.SourceId == session.Id &&
                           move.OriginalDate == session.Date)
            .Select(move => (DateOnly?)move.TargetDate)
            .SingleOrDefaultAsync(cancellationToken);
        return movedDate ?? session.Date;
    }

    private async Task<Dictionary<Guid, CalendarOccurrenceMove>> OccurrenceMovesBySessionAsync(string userId,
        Guid planId, IEnumerable<RunningSession> sessions, CancellationToken cancellationToken)
    {
        var sessionIds = sessions.Select(session => session.Id).Distinct().ToArray();
        if (sessionIds.Length == 0)
        {
            return [];
        }

        return (await db.CalendarOccurrenceMoves.AsNoTracking().Where(move =>
                move.UserId == userId && move.Kind == CalendarOccurrenceKind.Running && move.ScopeId == planId &&
                sessionIds.Contains(move.SourceId))
            .ToListAsync(cancellationToken)).ToDictionary(move => move.SourceId);
    }

    private static DateOnly EffectiveSessionDate(RunningSession session,
        IReadOnlyDictionary<Guid, CalendarOccurrenceMove> movedDatesBySession) =>
        movedDatesBySession.TryGetValue(session.Id, out var move) && move.OriginalDate == session.Date
            ? move.TargetDate
            : session.Date;

    private Task<RunningResult?> FindCompletionAsync(string userId, Guid completionId, CancellationToken cancellationToken) =>
        db.RunningResults.AsNoTracking().SingleOrDefaultAsync(result => result.UserId == userId &&
            result.CompletionId == completionId, cancellationToken);

    private Task<bool> ActivePlanExistsAsync(string userId, CancellationToken cancellationToken) =>
        db.RunningPlans.AsNoTracking().AnyAsync(plan => plan.UserId == userId && plan.IsActive, cancellationToken);

    private Task<bool> IsActivePlanAsync(string userId, Guid planId, CancellationToken cancellationToken) =>
        db.RunningPlans.AsNoTracking().AnyAsync(plan => plan.Id == planId && plan.UserId == userId && plan.IsActive,
            cancellationToken);

    // The no-op update deliberately obtains the SQLite write lock shared by plan and session state changes.
    private Task<int> LockActivePlanAsync(string userId, Guid planId, CancellationToken cancellationToken) =>
        db.RunningPlans.Where(plan => plan.Id == planId && plan.UserId == userId && plan.IsActive)
            .ExecuteUpdateAsync(updates => updates.SetProperty(plan => plan.Version, plan => plan.Version), cancellationToken);

    private async Task<RunningSessionResult> CurrentSessionResultAsync(string userId, Guid sessionId,
        CancellationToken cancellationToken)
    {
        var current = await GetSessionAsync(userId, sessionId, cancellationToken);
        if (current is null)
        {
            return new RunningSessionResult(RunningStatus.NotFound);
        }

        return current.State == RunningSessionState.Completed
            ? new RunningSessionResult(RunningStatus.Conflict, current)
            : new RunningSessionResult(RunningStatus.Saved, current);
    }

    private static bool IsValidPlanInput(string userId, RunningPlanInput? input, DateOnly today, bool allowMissingDate = false)
    {
        if (string.IsNullOrWhiteSpace(userId) || input is null ||
            !Enum.IsDefined(typeof(RunningLevel), input.Level) ||
            (input.ThirtyMinuteDistanceKm != 0m && !RunningRules.IsValidThirtyMinuteDistance(input.ThirtyMinuteDistanceKm)) ||
            !RunningRules.IsValidTargetDistance(input.TargetDistanceKm) || input.WeeklyFrequency is < 1 or > 7 ||
            ((!allowMissingDate || input.TargetDate != default) &&
                (input.TargetDate < today.AddDays(RunningRules.MinPlanLengthDays) ||
                 input.TargetDate > today.AddYears(RunningRules.MaxPlanLengthYears))) ||
            !IsValidSelectedDays(input.SelectedDays, input.WeeklyFrequency) ||
            !IsValidPreferences(input))
        {
            return false;
        }

        return input.RecentWeeklyDistanceKm is not (< 0m or > RunningRules.MaxRecentWeeklyDistanceKm) &&
            input.RecentLongestRunKm is not (< 0m or > RunningRules.MaxResultDistanceKm) &&
            RunningRules.IsValidResultDistance(input.RecentResultDistanceKm) &&
            RunningRules.IsValidDuration(input.RecentResultDurationSeconds) &&
            (input.RecentResultDistanceKm.HasValue == input.RecentResultDurationSeconds.HasValue) &&
            (input.RecentResultDistanceKm is null ||
                input.RecentResultDurationSeconds!.Value / input.RecentResultDistanceKm.Value >= RunningRules.MinPaceSecondsPerKm) &&
            (input.GoalDurationSeconds is null || RunningRules.IsValidDuration(input.GoalDurationSeconds) &&
                input.GoalDurationSeconds.Value / input.TargetDistanceKm >= RunningRules.MinPaceSecondsPerKm) &&
            (input.ThirtyMinuteDistanceKm != 0m || input.TrainingBaseUncertain is true ||
                input.RecentWeeklyDistanceKm.HasValue && input.RecentLongestRunKm.HasValue ||
                input.RecentResultDistanceKm.HasValue);
    }

    private static bool IsValidSelectedDays(IReadOnlyList<DayOfWeek>? selectedDays, int weeklyFrequency) =>
        weeklyFrequency is >= 1 and <= 7 && selectedDays is not null && selectedDays.Count == weeklyFrequency &&
        selectedDays.Distinct().Count() == selectedDays.Count &&
        selectedDays.All(day => day is >= DayOfWeek.Sunday and <= DayOfWeek.Saturday);

    private static bool IsValidPreferences(RunningPlanInput input)
    {
        DayOfWeek?[] preferences = [input.PreferredEasyDay, input.PreferredLongDay, input.PreferredQualityDay];
        var chosen = preferences.OfType<DayOfWeek>().ToArray();
        return chosen.Distinct().Count() == chosen.Length && chosen.All(input.SelectedDays!.Contains);
    }

    private static DayOfWeek? RetainedPreference(IReadOnlyList<DayOfWeek> selectedDays, DayOfWeek? previous) =>
        previous is { } day && selectedDays.Contains(day) ? day : null;

    private bool IsValidResult(DateOnly date, decimal? distanceKm, int? durationSeconds, int? averageHeartRate,
        string? note, bool requireDistanceAndDuration)
    {
        var hasDistance = distanceKm is not null;
        var hasDuration = durationSeconds is not null;
        return date >= EarliestResultDate && date <= Today() && RunningRules.IsValidResultDistance(distanceKm) &&
            RunningRules.IsValidDuration(durationSeconds) && RunningRules.IsValidHeartRate(averageHeartRate) &&
            RunningRules.IsValidNote(note) && hasDistance == hasDuration &&
            (!requireDistanceAndDuration || hasDistance);
    }

    private static DateOnly WeekStart(DateOnly date) => date.AddDays(-((int)date.DayOfWeek + 6) % 7);

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), CopenhagenTimeZone).DateTime);

    private static DateOnly CopenhagenDate(DateTime utc) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), CopenhagenTimeZone));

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

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    private static RunningSessionData Map(RunningSession session, RunningResult? result = null,
        DateOnly? effectiveDate = null) => new(session.Id,
        session.PlanId, effectiveDate ?? session.Date, session.Kind, session.PlannedDistanceKm, session.PaceMinSecondsPerKm,
        session.PaceMaxSecondsPerKm, session.Structure, session.StartedAtUtc,
        result is not null ? RunningSessionState.Completed : session.StartedAtUtc is null
            ? RunningSessionState.Planned
            : RunningSessionState.Started,
        result is null ? null : Map(result));

    private static RunningResultData Map(RunningResult result) => new(result.Id, result.SessionId, result.Date,
        result.DistanceKm, result.DurationSeconds, result.AverageHeartRate, Pace(result.DistanceKm, result.DurationSeconds),
        result.Note, result.Version, result.CreatedAtUtc, result.UpdatedAtUtc);

    private static int? Pace(decimal? distanceKm, int? durationSeconds) =>
        distanceKm is > 0m && durationSeconds is > 0
            ? (int?)decimal.Round(durationSeconds.Value / distanceKm.Value, 0, MidpointRounding.AwayFromZero)
            : null;

    private static string? NormalizeNote(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    private static bool MatchesManualResult(RunningResult result, ManualRunningResultInput input) =>
        result.SessionId is null && result.Date == input.Date && result.DistanceKm == input.DistanceKm &&
        result.DurationSeconds == input.DurationSeconds && result.AverageHeartRate == input.AverageHeartRate &&
        result.Note == NormalizeNote(input.Note);

    private static bool MatchesSessionCompletion(RunningResult result, Guid sessionId, CompleteRunningSessionInput input) =>
        result.SessionId == sessionId && (input.Date is null || result.Date == input.Date) &&
        result.DistanceKm == input.DistanceKm && result.DurationSeconds == input.DurationSeconds &&
        result.AverageHeartRate == input.AverageHeartRate && result.Note == NormalizeNote(input.Note);
}
