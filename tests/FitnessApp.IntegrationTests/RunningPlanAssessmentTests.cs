using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FitnessApp.Contracts.Authentication;
using FitnessApp.Contracts.Calendar;
using FitnessApp.Contracts.Running;
using FitnessApp.Domain.Users;
using FitnessApp.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using CalendarApp = FitnessApp.Application.Calendar;
using CalendarDomain = FitnessApp.Domain.Calendar;
using RunningApp = FitnessApp.Application.Running;
using RunningDomain = FitnessApp.Domain.Running;

namespace FitnessApp.IntegrationTests;

public sealed class RunningPlanAssessmentTests
{
    private const string Plans = "/api/running/plans";
    private const string Assessment = Plans + "/assessment";
    private const string Progression = "/api/running/progression";
    private const string WeekBadge = "/api/running/week-badge";

    [Fact]
    public async Task WeekBadgeCountsOwnedSessionsOnEffectiveDatesAndRecomputesAfterCorrectionsAndDeletion()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var owner = await LoginAsync(factory, user.Email!);
        using var other = await LoginAsync(factory);
        using var guest = factory.CreateHttpsClient();
        var monday = clock.Today.AddDays(-(((int)clock.Today.DayOfWeek + 6) % 7));
        var lastMonday = monday.AddDays(-7);
        var planId = Guid.NewGuid();
        var version = Guid.NewGuid();
        var now = clock.GetUtcNow().UtcDateTime;
        var plan = new RunningDomain.RunningPlan
        {
            Id = planId, UserId = user.Id, Version = version, IsActive = true, CreatedAtUtc = now.AddDays(-15),
            WeeklyFrequency = 2, TargetDate = monday.AddDays(35), TargetDistanceKm = 5m,
            ThirtyMinuteDistanceKm = 5m, Level = RunningDomain.RunningLevel.Trained
        };
        var dates = new[] { lastMonday, lastMonday.AddDays(6), monday, monday.AddDays(8) };
        plan.Sessions.AddRange(dates.Select((day, index) => new RunningDomain.RunningSession
        {
            Id = Guid.NewGuid(), PlanId = planId, Position = index, Date = day, Kind = RunningDomain.RunningSessionKind.Easy,
            PlannedDistanceKm = 5m, PaceMinSecondsPerKm = 300, PaceMaxSecondsPerKm = 350
        }));
        var savedResults = plan.Sessions.Take(3).Select(session => new RunningDomain.RunningResult
        {
            Id = Guid.NewGuid(), UserId = user.Id, CompletionId = Guid.NewGuid(), SessionId = session.Id,
            Date = session.Date, DistanceKm = 5m, DurationSeconds = 1500, Version = Guid.NewGuid(),
            CreatedAtUtc = now, UpdatedAtUtc = now
        }).ToArray();
        var earlierSunday = savedResults[1];
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
            db.RunningPlans.Add(plan);
            db.RunningResults.AddRange(savedResults);
            var moved = plan.Sessions[3];
            db.CalendarOccurrenceMoves.Add(new CalendarDomain.CalendarOccurrenceMove
            {
                Id = Guid.NewGuid(), UserId = user.Id, Kind = CalendarDomain.CalendarOccurrenceKind.Running,
                ScopeId = planId, SourceId = moved.Id, OriginalDate = moved.Date, TargetDate = monday.AddDays(4),
                CreatedAtUtc = now, UpdatedAtUtc = now
            });
            await db.SaveChangesAsync();
        }

        using var denied = await guest.GetAsync(WeekBadge);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(new RunningWeekBadgeResponse(monday, 0, 0, null),
            await other.GetFromJsonAsync<RunningWeekBadgeResponse>(WeekBadge));
        using var initial = await owner.GetAsync(WeekBadge);
        Assert.True(initial.Headers.CacheControl?.NoStore);
        Assert.Equal(new RunningWeekBadgeResponse(monday, 2, 1, lastMonday.AddDays(6)),
            await initial.Content.ReadFromJsonAsync<RunningWeekBadgeResponse>());

        using var changed = await owner.PutAsJsonAsync($"/api/running/results/{earlierSunday.Id}",
            new UpdateRunningResultRequest
            {
                Version = earlierSunday.Version, Date = lastMonday.AddDays(-1), DistanceKm = 5m, DurationSeconds = 1500
            });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(new RunningWeekBadgeResponse(monday, 2, 1, null),
            await owner.GetFromJsonAsync<RunningWeekBadgeResponse>(WeekBadge));

        var completeUrl = $"/api/running/sessions/{plan.Sessions[3].Id}/complete";
        var completion = new CompleteRunningSessionRequest
        {
            CompletionId = Guid.NewGuid(), Date = clock.Today, DistanceKm = 3m, DurationSeconds = 900
        };
        using var first = await owner.PostAsJsonAsync(completeUrl, completion);
        using var retry = await owner.PostAsJsonAsync(completeUrl, completion);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(new RunningWeekBadgeResponse(monday, 2, 2, clock.Today),
            await owner.GetFromJsonAsync<RunningWeekBadgeResponse>(WeekBadge));

        using var deleted = await owner.DeleteAsync($"{Plans}/{planId}?version={version}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(new RunningWeekBadgeResponse(monday, 0, 0, null),
            await owner.GetFromJsonAsync<RunningWeekBadgeResponse>(WeekBadge));
        Assert.NotNull(await owner.GetFromJsonAsync<RunningResultResponse>($"/api/running/results/{earlierSunday.Id}"));
    }

    [Fact]
    public async Task RunningProgressionUsesTheOwnersDatedResultsAndKeepsMissingMeasurementsNull()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        using var other = await LoginAsync(factory);
        using var guest = factory.CreateHttpsClient();

        async Task RecordAsync(HttpClient client, int age, decimal distance, int seconds, int? heartRate)
        {
            using var response = await client.PostAsJsonAsync("/api/running/results/manual", new ManualRunningResultRequest
            {
                CompletionId = Guid.NewGuid(), Date = clock.Today.AddDays(-age), DistanceKm = distance,
                DurationSeconds = seconds, AverageHeartRate = heartRate, Note = "Synthetic private test note"
            });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        await RecordAsync(owner, 30, 10m, 3300, 144);
        await RecordAsync(owner, 29, 5m, 1500, 138);
        await RecordAsync(owner, 0, 5m, 1440, null);
        await RecordAsync(other, 0, 25m, 7200, 150);

        using var denied = await guest.GetAsync($"{Progression}?days=30");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var invalid = await owner.GetAsync($"{Progression}?days=366");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using var shortPeriod = await owner.GetAsync($"{Progression}?days=30");
        Assert.True(shortPeriod.Headers.CacheControl?.NoStore);
        var points = (await shortPeriod.Content.ReadFromJsonAsync<List<RunningProgressionPointResponse>>())!;
        Assert.Equal(new[]
        {
            new RunningProgressionPointResponse(clock.Today.AddDays(-29), 5m, 1500, 138, 300),
            new RunningProgressionPointResponse(clock.Today, 5m, 1440, null, 288)
        }, points);
        Assert.DoesNotContain("Synthetic private test note", await shortPeriod.Content.ReadAsStringAsync());

        var longPeriod = (await owner.GetFromJsonAsync<List<RunningProgressionPointResponse>>($"{Progression}?days=90"))!;
        Assert.Equal(20m, longPeriod.Sum(run => run.DistanceKm));
        Assert.Equal(6240, longPeriod.Sum(run => run.DurationSeconds));
        var otherRuns = (await other.GetFromJsonAsync<List<RunningProgressionPointResponse>>($"{Progression}?days=90"))!;
        Assert.Equal(25m, Assert.Single(otherRuns).DistanceKm);
    }

    [Fact]
    public async Task NextCalendarActivityFindsARescheduledFarFutureRunAndKeepsItPrivate()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var owner = await LoginAsync(factory, user.Email!);
        using var other = await LoginAsync(factory);
        using var guest = factory.CreateHttpsClient();
        const string nextPath = "/api/calendar/next";
        using var anonymous = await guest.GetAsync(nextPath);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var planId = Guid.NewGuid();
        var farDate = clock.Today.AddDays(110);
        var farRun = new RunningDomain.RunningSession
        {
            Id = Guid.NewGuid(), PlanId = planId, Date = farDate, Kind = RunningDomain.RunningSessionKind.LongRun,
            PlannedDistanceKm = 7m, PaceMinSecondsPerKm = 300, PaceMaxSecondsPerKm = 350
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
            db.RunningPlans.Add(new RunningDomain.RunningPlan
            {
                Id = planId, UserId = user.Id, Version = Guid.NewGuid(), IsActive = true,
                CreatedAtUtc = clock.GetUtcNow().UtcDateTime, WeeklyFrequency = 2,
                TargetDate = farDate.AddDays(25), TargetDistanceKm = 10m, ThirtyMinuteDistanceKm = 5m,
                Level = RunningDomain.RunningLevel.Trained, Sessions = [farRun]
            });
            await db.SaveChangesAsync();
        }

        var movedDate = farDate.AddDays(3);
        using var moved = await owner.PutAsJsonAsync($"/api/calendar/running/{farRun.Id}/move",
            new MoveCalendarOccurrenceRequest(farDate, movedDate));
        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        using var response = await owner.GetAsync(nextPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var next = (await response.Content.ReadFromJsonAsync<NextCalendarActivityResponse>())?.Activity;
        Assert.NotNull(next);
        Assert.Equal(farRun.Id, next.RunningSessionId);
        Assert.Equal(movedDate, next.Date);
        Assert.Equal(CalendarActivityType.Running, next.Type);
        Assert.Null((await other.GetFromJsonAsync<NextCalendarActivityResponse>(nextPath))?.Activity);
    }

    [Fact]
    public async Task DeletingOnlyTheOwnedCurrentPlanPreservesCompletedResultsAndClearsPlannedCalendarEntries()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        using var other = await LoginAsync(factory);
        using var guest = factory.CreateHttpsClient();
        var request = TimedPlan(clock.Today.AddDays(90));
        request.SelectedDays = new[] { 1, 3, 5 }.Select(offset => clock.Today.AddDays(offset).DayOfWeek).ToList();
        using var created = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var plan = (await created.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        var completedSession = plan.Sessions[0];
        var plannedSession = plan.Sessions[1];
        var movedDate = clock.Today.AddDays(2);
        using var movedCompleted = await owner.PutAsJsonAsync($"/api/calendar/running/{completedSession.Id}/move",
            new MoveCalendarOccurrenceRequest(completedSession.Date, clock.Today));
        using var movedPlanned = await owner.PutAsJsonAsync($"/api/calendar/running/{plannedSession.Id}/move",
            new MoveCalendarOccurrenceRequest(plannedSession.Date, movedDate));
        Assert.Equal(HttpStatusCode.NoContent, movedCompleted.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, movedPlanned.StatusCode);

        using var started = await owner.PostAsync($"/api/running/sessions/{completedSession.Id}/start", null);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var completion = new CompleteRunningSessionRequest
        {
            CompletionId = Guid.NewGuid(), Date = clock.Today, DistanceKm = 5.2m, DurationSeconds = 1800,
            AverageHeartRate = 140, Note = "Syntetisk testtur"
        };
        using var completed = await owner.PostAsJsonAsync($"/api/running/sessions/{completedSession.Id}/complete", completion);
        Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
        var result = (await completed.Content.ReadFromJsonAsync<RunningResultResponse>())!;

        var deleteUrl = $"{Plans}/{plan.Id}?version={plan.Version}";
        using var unauthenticated = await guest.DeleteAsync(deleteUrl);
        using var foreign = await other.DeleteAsync(deleteUrl);
        using var missingVersion = await owner.DeleteAsync($"{Plans}/{plan.Id}");
        using var stale = await owner.DeleteAsync($"{Plans}/{plan.Id}?version={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingVersion.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var calendarUrl = $"/api/calendar?from={clock.Today:yyyy-MM-dd}&to={plan.TargetDate:yyyy-MM-dd}";
        var before = (await owner.GetFromJsonAsync<CalendarRangeResponse>(calendarUrl))!;
        Assert.Contains(before.Activities, activity => activity.RunningSessionId == plannedSession.Id &&
            activity.State == CalendarActivityState.Planned && activity.Date == movedDate);
        var upcoming = (await owner.GetFromJsonAsync<NextCalendarActivityResponse>("/api/calendar/next"))?.Activity;
        Assert.NotNull(upcoming);
        Assert.Equal(plannedSession.Id, upcoming.RunningSessionId);
        Assert.Equal(movedDate, upcoming.Date);

        var responses = await Task.WhenAll(owner.DeleteAsync(deleteUrl), owner.DeleteAsync(deleteUrl));
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            }
        }

        var overview = (await owner.GetFromJsonAsync<RunningOverviewResponse>("/api/running/overview"))!;
        Assert.Null(overview.ActivePlan);
        Assert.Empty(overview.UpcomingSessions);
        Assert.Equal(result, Assert.Single(overview.Results));
        var progression = (await owner.GetFromJsonAsync<List<RunningProgressionPointResponse>>($"{Progression}?days=30"))!;
        Assert.Equal(result.DistanceKm, Assert.Single(progression).DistanceKm);
        using var deletedPlan = await owner.GetAsync($"{Plans}/{plan.Id}");
        using var deletedSession = await owner.GetAsync($"/api/running/sessions/{plannedSession.Id}");
        Assert.Equal(HttpStatusCode.NotFound, deletedPlan.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deletedSession.StatusCode);
        var savedResult = await owner.GetFromJsonAsync<RunningResultResponse>($"/api/running/results/{result.Id}");
        var savedSession = (await owner.GetFromJsonAsync<RunningSessionResponse>($"/api/running/sessions/{completedSession.Id}"))!;
        Assert.Equal(result, savedResult);
        Assert.Equal(result, savedSession.Result);
        Assert.Equal(clock.Today, savedSession.Date);

        var after = (await owner.GetFromJsonAsync<CalendarRangeResponse>(calendarUrl))!;
        var activity = Assert.Single(after.Activities);
        Assert.Equal(CalendarActivityState.Completed, activity.State);
        Assert.Equal(result.Id, activity.RunningResultId);
        Assert.Equal(completedSession.Id, activity.RunningSessionId);

        using var next = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        var nextPlan = (await next.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        using var retry = await owner.DeleteAsync(deleteUrl);
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        Assert.Equal(nextPlan.Id, (await owner.GetFromJsonAsync<RunningOverviewResponse>("/api/running/overview"))!.ActivePlan!.Id);
    }

    [Fact]
    public async Task DeletingAPlanWithARunInProgressReturnsAConflictAndLeavesItActive()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = TimedPlan(clock.Today.AddDays(90));
        request.SelectedDays = new[] { 0, 2, 4 }.Select(offset => clock.Today.AddDays(offset).DayOfWeek).ToList();
        using var created = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var plan = (await created.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        var session = Assert.Single(plan.Sessions, activity => activity.Date == clock.Today);
        using var started = await owner.PostAsync($"/api/running/sessions/{session.Id}/start", null);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);

        var deleteUrl = $"{Plans}/{plan.Id}?version={plan.Version}";
        using var rejected = await owner.DeleteAsync(deleteUrl);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("Afslut eller annullér turen", problem.GetProperty("title").GetString());
        var unchanged = (await owner.GetFromJsonAsync<RunningPlanResponse>($"{Plans}/{plan.Id}"))!;
        Assert.True(unchanged.IsActive);
        Assert.Equal(plan.Version, unchanged.Version);
        Assert.Equal(plan.Sessions.Select(activity => activity.Id), unchanged.Sessions.Select(activity => activity.Id));
        Assert.Contains(unchanged.Sessions, activity => activity.Id == session.Id && activity.State == RunningSessionState.Started);

        using var canceled = await owner.PostAsync($"/api/running/sessions/{session.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, canceled.StatusCode);
        using var deleted = await owner.DeleteAsync(deleteUrl);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task PeriodizedUltraHonorsPreferencesTapersAndKeepsTheOffWeekdayGoalWhenRescheduled()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var available = new[] { 0, 1, 3, 5 }.Select(days => clock.Today.AddDays(days).DayOfWeek).ToList();
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.Experienced,
            ThirtyMinuteDistanceKm = 6m,
            RecentWeeklyDistanceKm = 55m,
            RecentLongestRunKm = 28m,
            TargetDistanceKm = 50m,
            TargetDate = clock.Today.AddDays(198),
            WeeklyFrequency = available.Count,
            SelectedDays = available,
            PreferredEasyDay = available[0],
            PreferredQualityDay = available[2],
            PreferredLongDay = available[3]
        };
        using var saved = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        var plan = (await saved.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        Assert.True(plan.UsesPeriodization);
        Assert.Equal(request.PreferredEasyDay, plan.PreferredEasyDay);
        Assert.Equal(request.PreferredLongDay, plan.PreferredLongDay);
        Assert.Equal(request.PreferredQualityDay, plan.PreferredQualityDay);
        var goal = Assert.Single(plan.Sessions, x => x.Kind == RunningSessionKind.Goal);
        Assert.DoesNotContain(request.TargetDate.DayOfWeek, available);
        Assert.Equal(request.TargetDate, goal.Date);
        Assert.Equal(50m, goal.PlannedDistanceKm);

        var training = plan.Sessions.Where(x => x.Id != goal.Id).ToArray();
        Assert.All(training, session => Assert.Contains(session.Date.DayOfWeek, available));
        Assert.All(training, session => Assert.InRange(session.PlannedDistanceKm, 0.2m, 34m));
        Assert.All(training.Where(x => x.Date.DayOfWeek == request.PreferredEasyDay),
            session => Assert.Equal(RunningSessionKind.Easy, session.Kind));
        Assert.Contains(training, x => x.Kind == RunningSessionKind.LongRun && x.Date.DayOfWeek == request.PreferredLongDay);
        Assert.Contains(training, x => x.Kind == RunningSessionKind.Tempo && x.Date.DayOfWeek == request.PreferredQualityDay);
        var interval = training.First(x => x.Kind == RunningSessionKind.Intervals && x.Date.DayOfWeek == request.PreferredQualityDay);
        Assert.Contains("Opvarmning", interval.Structure);
        Assert.Contains("Arbejdsintervaller", interval.Structure);
        Assert.Contains("Pauser", interval.Structure);
        Assert.Contains("Nedjog", interval.Structure);
        Assert.NotEqual(training.First(x => x.Kind == RunningSessionKind.Easy).PaceMinSecondsPerKm,
            interval.PaceMinSecondsPerKm);

        var weeks = training.GroupBy(x => (x.Date.DayNumber - clock.Today.DayNumber) / 7)
            .Select(week => week.Sum(x => x.PlannedDistanceKm)).ToArray();
        Assert.InRange(weeks[0], 38m, 55m);
        Assert.InRange(weeks.Max(), 60m, 83m);
        Assert.True(weeks[3] < weeks[2]);
        var heavy = training.Where(x => x.Kind is RunningSessionKind.LongRun or RunningSessionKind.Tempo or RunningSessionKind.Intervals).ToArray();
        Assert.All(heavy.Zip(heavy.Skip(1)), pair =>
            Assert.True(pair.Second.Date.DayNumber - pair.First.Date.DayNumber > 1));
        var finalTraining = training.Where(x => x.Date >= goal.Date.AddDays(-6)).ToArray();
        Assert.NotEmpty(finalTraining);
        Assert.All(finalTraining, x =>
        {
            Assert.Equal(RunningSessionKind.Easy, x.Kind);
            Assert.Contains("Nedtrapning", x.Structure);
        });
        Assert.True(finalTraining.Sum(x => x.PlannedDistanceKm) <
            training.Where(x => x.Date >= goal.Date.AddDays(-13) && x.Date < goal.Date.AddDays(-6)).Sum(x => x.PlannedDistanceKm));

        var first = training[0];
        using var completed = await owner.PostAsJsonAsync($"/api/running/sessions/{first.Id}/complete",
            new CompleteRunningSessionRequest { CompletionId = Guid.NewGuid(), Date = clock.Today,
                DistanceKm = 5m, DurationSeconds = 1800 });
        Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
        var result = (await completed.Content.ReadFromJsonAsync<RunningResultResponse>())!;

        using var movedGoal = await owner.PutAsJsonAsync($"/api/calendar/running/{goal.Id}/move",
            new MoveCalendarOccurrenceRequest(goal.Date, goal.Date.AddDays(-1)));
        Assert.Equal(HttpStatusCode.BadRequest, movedGoal.StatusCode);
        using var movedWorkout = await owner.PutAsJsonAsync($"/api/calendar/running/{training[1].Id}/move",
            new MoveCalendarOccurrenceRequest(training[1].Date, goal.Date));
        Assert.Equal(HttpStatusCode.BadRequest, movedWorkout.StatusCode);

        using var rescheduled = await owner.PutAsJsonAsync($"/api/running/plans/{plan.Id}/schedule",
            new UpdateRunningPlanScheduleRequest
            {
                Version = plan.Version,
                SelectedDays = [available[0], available[1], available[2], clock.Today.AddDays(6).DayOfWeek]
            });
        Assert.Equal(HttpStatusCode.OK, rescheduled.StatusCode);
        var updated = (await rescheduled.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        Assert.Null(updated.PreferredLongDay);
        Assert.Equal(plan.PreferredQualityDay, updated.PreferredQualityDay);
        Assert.Equal(goal.Id, Assert.Single(updated.Sessions, x => x.Kind == RunningSessionKind.Goal).Id);
        Assert.Equal(result.Id, Assert.Single(updated.Sessions, x => x.Result is not null).Result!.Id);
        var calendar = (await owner.GetFromJsonAsync<CalendarRangeResponse>(
            $"/api/calendar?from={goal.Date:yyyy-MM-dd}&to={goal.Date:yyyy-MM-dd}"))!;
        Assert.Contains(calendar.Activities, activity => activity.RunningSessionId == goal.Id &&
            activity.RunningKind == RunningSessionKind.Goal && activity.Date == goal.Date);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ShortSchedulesVaryTrainingWithoutForcedFastWorkForBeginners(int frequency)
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.Beginner,
            RecentWeeklyDistanceKm = 16m, RecentLongestRunKm = 7m,
            TargetDistanceKm = 10m, TargetDate = clock.Today.AddDays(111),
            WeeklyFrequency = frequency,
            SelectedDays = new[] { clock.Today.DayOfWeek, clock.Today.AddDays(3).DayOfWeek }.Take(frequency).ToList()
        };
        using var response = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var plan = (await response.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        var training = plan.Sessions.Where(x => x.Kind != RunningSessionKind.Goal).ToArray();
        Assert.Contains(training, x => x.Kind == RunningSessionKind.Easy);
        Assert.Contains(training, x => x.Kind == RunningSessionKind.LongRun);
        Assert.DoesNotContain(training, x => x.Kind is RunningSessionKind.Tempo or RunningSessionKind.Intervals);
        var weekPatterns = training.GroupBy(x => (x.Date.DayNumber - clock.Today.DayNumber) / 7)
            .Where(week => week.Count() == frequency).Select(week => string.Join(",", week.Select(x => x.Kind))).Distinct();
        Assert.True(weekPatterns.Count() >= 2);
        if (frequency == 1)
        {
            Assert.True(training.First(x => x.Kind == RunningSessionKind.Easy).PlannedDistanceKm < training[0].PlannedDistanceKm);
        }
    }

    [Fact]
    public async Task EstablishedMileageCanRaiseTheMarathonProfileCeiling()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.Trained, ThirtyMinuteDistanceKm = 6m,
            RecentWeeklyDistanceKm = 95m, RecentLongestRunKm = 30m, TrainingBaseUncertain = false,
            TargetDistanceKm = 42.2m, TargetDate = clock.Today.AddDays(139), WeeklyFrequency = 4,
            SelectedDays = new[] { 0, 2, 4, 6 }.Select(day => clock.Today.AddDays(day).DayOfWeek).ToList()
        };
        using var response = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var plan = (await response.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        var openingDistance = plan.Sessions.Where(x => x.Date < clock.Today.AddDays(7)).Sum(x => x.PlannedDistanceKm);
        Assert.InRange(openingDistance, 76m, 95m);
    }

    [Theory]
    [InlineData(100, 36, 3, false, 6.25, 40)]
    [InlineData(125, 36, 4, false, 6.25, 40)]
    [InlineData(null, 36, 4, false, 6.25, 40)]
    [InlineData(null, 36, 4, true, 6.25, 34)]
    [InlineData(125, 36, 4, false, 5.5, 37)]
    [InlineData(125, 36, 4, false, 4, 34)]
    [InlineData(125, 36, 4, true, 6.25, 34)]
    [InlineData(75, 36, 4, false, 6.25, 34)]
    [InlineData(125, 28, 4, false, 6.25, 34)]
    [InlineData(55, 28, 4, false, 6.25, 34)]
    public async Task FiftyKilometerPlanOnlyExtendsLongRunsForAnEstablishedBaseBeforeTaper(
        int? recentWeekly, int recentLongest, int frequency, bool uncertain, double estimatedDistance, int expectedCeiling)
    {
        var clock = new FixedClock();
        var daysToWednesday = ((int)DayOfWeek.Wednesday - (int)clock.Today.DayOfWeek + 7) % 7;
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.Experienced, ThirtyMinuteDistanceKm = (decimal)estimatedDistance,
            RecentWeeklyDistanceKm = recentWeekly, RecentLongestRunKm = recentLongest, TrainingBaseUncertain = uncertain,
            TargetDistanceKm = 50m, TargetDate = clock.Today.AddDays(140 + daysToWednesday), WeeklyFrequency = frequency,
            SelectedDays = frequency == 3
                ? [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Sunday]
                : [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Sunday],
            PreferredQualityDay = DayOfWeek.Wednesday, PreferredLongDay = DayOfWeek.Sunday
        };

        using var response = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var plan = (await response.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        var race = Assert.Single(plan.Sessions, session => session.Kind == RunningSessionKind.Goal);
        Assert.Equal((decimal?)recentWeekly, plan.RecentWeeklyDistanceKm);
        Assert.Equal(request.TargetDate, race.Date);
        Assert.Equal(50m, race.PlannedDistanceKm);
        var training = plan.Sessions.Where(session => session.Kind != RunningSessionKind.Goal).ToArray();
        if (recentWeekly is null)
        {
            var openingWeek = training.Where(session => session.Date < clock.Today.AddDays(7));
            Assert.InRange(openingWeek.Sum(session => session.PlannedDistanceKm), 1m, 2m * recentLongest);
        }
        Assert.All(training, session => Assert.True(session.PlannedDistanceKm <= expectedCeiling));
        var extendedRuns = training.Where(session => session.PlannedDistanceKm > 34m).ToArray();
        if (expectedCeiling == 40)
        {
            Assert.Contains(extendedRuns, session => session.PlannedDistanceKm == 40m);
        }
        else if (expectedCeiling > 34)
        {
            Assert.NotEmpty(extendedRuns);
        }

        Assert.All(extendedRuns, session =>
        {
            Assert.Equal(RunningSessionKind.LongRun, session.Kind);
            Assert.Equal(DayOfWeek.Sunday, session.Date.DayOfWeek);
            Assert.InRange(race.Date.DayNumber - session.Date.DayNumber, 15, 28);
            Assert.True(session.PlannedDistanceKm * session.PaceMaxSecondsPerKm <= 4 * 60 * 60);
        });
        Assert.All(training.Where(session => race.Date.DayNumber - session.Date.DayNumber <= 14),
            session => Assert.Equal(RunningSessionKind.Easy, session.Kind));
    }

    [Theory]
    [InlineData(1, 25, 7, 3, 6.25, 6, 8.1, 7, 1)]
    [InlineData(5, 42, 10, 4, 6.25, 10, 11.5, 7, 1)]
    [InlineData(10, 52, 12, 4, 6.25, 12, 13.8, 7, 2)]
    [InlineData(15, 60, 15, 4, 6.25, 14, 17.25, 7, 3)]
    [InlineData(21.1, 65, 18, 5, 6.25, 18, 20.7, 7, 3)]
    [InlineData(42.2, 105, 31, 5, 6.25, 32, 35, 14, 4)]
    [InlineData(65, 130, 40, 4, 6.25, 39, 43, 14, 3)]
    [InlineData(100, 155, 45, 4, 6.75, 48.5, 52, 21, 3)]
    public async Task EstablishedRunningPlansUseDistanceSpecificLongRunsIntervalsAndTaper(double target,
        int recentWeekly, int recentLongest, int frequency, double paceDistance, double minLong, double maxLong,
        int taperDays, int intervalMinutes)
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        DayOfWeek[] trainingDays = [DayOfWeek.Sunday, DayOfWeek.Wednesday, DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Tuesday];
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.Experienced, ThirtyMinuteDistanceKm = (decimal)paceDistance,
            RecentWeeklyDistanceKm = recentWeekly, RecentLongestRunKm = recentLongest, TrainingBaseUncertain = false,
            TargetDistanceKm = (decimal)target, TargetDate = clock.Today.AddDays(153), WeeklyFrequency = frequency,
            SelectedDays = trainingDays.Take(frequency).ToList(),
            PreferredQualityDay = DayOfWeek.Wednesday, PreferredLongDay = DayOfWeek.Sunday
        };

        using var response = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var plan = (await response.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        var race = Assert.Single(plan.Sessions, session => session.Kind == RunningSessionKind.Goal);
        Assert.Equal(request.TargetDate, race.Date);
        Assert.Equal(request.TargetDistanceKm, race.PlannedDistanceKm);
        var training = plan.Sessions.Where(session => session.Id != race.Id).ToArray();
        var longRuns = training.Where(session => session.Kind == RunningSessionKind.LongRun).ToArray();
        Assert.InRange(longRuns.Max(session => session.PlannedDistanceKm), (decimal)minLong, (decimal)maxLong);
        var intervals = training.Where(session => session.Kind == RunningSessionKind.Intervals).ToArray();
        Assert.NotEmpty(intervals);
        var tempo = training.First(session => session.Kind == RunningSessionKind.Tempo);
        Assert.All(intervals, session =>
        {
            Assert.Contains($"× {intervalMinutes} min", session.Structure);
            Assert.True(session.PaceMinSecondsPerKm < tempo.PaceMinSecondsPerKm);
        });
        var taper = training.Where(session => session.Date >= race.Date.AddDays(-taperDays)).ToArray();
        Assert.NotEmpty(taper);
        Assert.All(taper, session =>
        {
            Assert.Equal(RunningSessionKind.Easy, session.Kind);
            Assert.Contains("Nedtrapning", session.Structure);
        });
        var fullWeeks = training.Where(session => session.Date < race.Date.AddDays(-taperDays))
            .GroupBy(session => (session.Date.DayNumber - clock.Today.DayNumber) / 7)
            .Where(week => week.Count() == frequency).Select(week => week.Sum(session => session.PlannedDistanceKm)).ToArray();
        Assert.Contains(fullWeeks.Zip(fullWeeks.Skip(1)), pair => pair.Second < pair.First * 0.9m);
        var finalWeekDistance = taper.Where(session => session.Date >= race.Date.AddDays(-7))
            .Sum(session => session.PlannedDistanceKm);
        Assert.InRange(finalWeekDistance, 0.2m, fullWeeks.Max() * 0.6m);
    }

    [Fact]
    public async Task SparseUltraAndOverlappingPreferencesAreRejectedBeforeSaving()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.Experienced,
            RecentWeeklyDistanceKm = 85m, RecentLongestRunKm = 45m,
            TargetDistanceKm = 100m, TargetDate = clock.Today.AddDays(230), WeeklyFrequency = 2,
            SelectedDays = [DayOfWeek.Tuesday, DayOfWeek.Saturday],
            PreferredEasyDay = DayOfWeek.Tuesday, PreferredLongDay = DayOfWeek.Tuesday
        };
        using var overlapping = await owner.PostAsJsonAsync(Assessment, request);
        Assert.Equal(HttpStatusCode.BadRequest, overlapping.StatusCode);
        request.PreferredLongDay = DayOfWeek.Saturday;
        var assessment = await AssessAsync(owner, request);
        Assert.False(assessment.IsFeasible);
        Assert.Equal(3, assessment.MinimumWeeklyFrequency);
        Assert.Contains("mindst 3 løbedage", assessment.Message);
        using var rejected = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Null((await owner.GetFromJsonAsync<RunningOverviewResponse>("/api/running/overview"))!.ActivePlan);
    }

    [Fact]
    public async Task AssessedBoundaryMatchesCreationAndPreservesTheTimedGoal()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        using var other = await LoginAsync(factory);
        var request = TimedPlan(clock.Today.AddDays(7));

        var tooEarly = await AssessAsync(owner, request);
        Assert.False(tooEarly.IsFeasible);
        Assert.False(tooEarly.RequiresStagedGoal);
        Assert.True(tooEarly.EarliestTargetDate > request.TargetDate);
        Assert.Contains(tooEarly.EarliestTargetDate.ToString("d. MMMM yyyy", CultureInfo.GetCultureInfo("da-DK")),
            tooEarly.Message);

        request.TargetDate = tooEarly.EarliestTargetDate.AddDays(-1);
        Assert.False((await AssessAsync(owner, request)).IsFeasible);
        using var rejected = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Null((await owner.GetFromJsonAsync<RunningOverviewResponse>("/api/running/overview"))!.ActivePlan);

        request.TargetDate = tooEarly.EarliestTargetDate;
        Assert.True((await AssessAsync(owner, request)).IsFeasible);
        using var created = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var plan = (await created.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        var reopened = (await owner.GetFromJsonAsync<RunningPlanResponse>($"{Plans}/{plan.Id}"))!;
        Assert.Equal(3000, reopened.GoalDurationSeconds);
        Assert.Equal(request.TargetDate, reopened.TargetDate);
        Assert.Equal(20m, reopened.RecentWeeklyDistanceKm);
        Assert.Equal(9m, reopened.RecentLongestRunKm);
        Assert.False(reopened.TrainingBaseUncertain);
        Assert.Equal(5m, reopened.RecentResultDistanceKm);
        Assert.Equal(1440, reopened.RecentResultDurationSeconds);
        var goal = Assert.Single(reopened.Sessions, session => session.Kind == RunningSessionKind.Goal);
        Assert.Equal(10m, goal.PlannedDistanceKm);
        Assert.Equal(300, goal.PaceMinSecondsPerKm);
        Assert.Equal(300, goal.PaceMaxSecondsPerKm);
        Assert.Contains("ønskede tempo", goal.Structure);
        Assert.True(reopened.Sessions.Where(session => session.Date < clock.Today.AddDays(7))
            .Sum(session => session.PlannedDistanceKm) <= request.RecentWeeklyDistanceKm);
        using var foreignRead = await other.GetAsync($"{Plans}/{plan.Id}");
        Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
    }

    [Fact]
    public async Task ZeroBaseStartsWithWalkingAndReachesPreparationBeforeTheSuggestedGoalDate()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.NewToRunning,
            RecentWeeklyDistanceKm = 0m,
            RecentLongestRunKm = 0m,
            TargetDistanceKm = 5m,
            WeeklyFrequency = 3,
            SelectedDays = [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday]
        };

        var assessment = await AssessAsync(owner, request);
        Assert.False(assessment.RequiresStagedGoal);
        request.TargetDate = assessment.EarliestTargetDate.AddDays(-1);
        Assert.False((await AssessAsync(owner, request)).IsFeasible);

        request.TargetDate = assessment.EarliestTargetDate;
        using var response = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var plan = (await response.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        var goal = Assert.Single(plan.Sessions, session => session.Kind == RunningSessionKind.Goal);
        Assert.Equal(assessment.EarliestTargetDate, goal.Date);
        var opening = plan.Sessions.Where(session => session.Date < clock.Today.AddDays(7)).ToArray();
        Assert.NotEmpty(opening);
        Assert.All(opening, session =>
        {
            Assert.InRange(session.PlannedDistanceKm, 0.2m, 1.2m);
            Assert.Contains("gang", session.Structure);
        });
        Assert.Contains(plan.Sessions, session => session.Date < goal.Date.AddDays(-7) && session.PlannedDistanceKm >= 3.5m);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public async Task OffWeekdayGoalUsesActualExposureAndScheduleEditCannotRemoveIt(int augustGoalDay)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero));
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        await using var scope = factory.Services.CreateAsyncScope();
        var running = scope.ServiceProvider.GetRequiredService<RunningApp.IRunningService>();
        var target = new DateOnly(2026, 8, augustGoalDay);
        var initial = new RunningApp.RunningPlanInput(RunningDomain.RunningLevel.NewToRunning, 0m, 5m, target, 3,
            [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Sunday], 0m, 0m);

        var assessment = running.AssessPlan(user.Id, initial)!;
        var earliest = new DateOnly(2026, 8, 5);
        Assert.True(assessment.IsFeasible);
        Assert.Equal(earliest, assessment.EarliestTargetDate);
        Assert.DoesNotContain(earliest.DayOfWeek, initial.SelectedDays!);
        Assert.False(running.AssessPlan(user.Id, initial with { TargetDate = earliest.AddDays(-1) })!.IsFeasible);
        var otherDays = new[] { DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Sunday };
        Assert.False(running.AssessPlan(user.Id, initial with { SelectedDays = otherDays })!.IsFeasible);

        var created = await running.CreatePlanAsync(user.Id, initial, default);
        Assert.Equal(RunningApp.RunningStatus.Saved, created.Status);
        var original = created.Plan!;
        Assert.Equal(target, Assert.Single(original.Sessions, session => session.Kind == RunningDomain.RunningSessionKind.Goal).Date);
        var longestBeforeTaper = Assert.Single(original.Sessions, session =>
            session.Date < target.AddDays(-7) && session.PlannedDistanceKm >= 3.5m);
        Assert.Equal(new DateOnly(2026, 7, 28), longestBeforeTaper.Date);

        await using var editScope = factory.Services.CreateAsyncScope();
        var edit = editScope.ServiceProvider.GetRequiredService<RunningApp.IRunningService>();
        var rejected = await edit.UpdatePlanScheduleAsync(user.Id, original.Id,
            new RunningApp.UpdateRunningPlanScheduleInput(original.Version, otherDays), default);
        Assert.Equal(RunningApp.RunningStatus.Infeasible, rejected.Status);
        var reopened = (await edit.GetPlanAsync(user.Id, original.Id, default))!;
        Assert.Equal(original.Version, reopened.Version);
        Assert.Equal(original.SelectedDays.ToArray(), reopened.SelectedDays.ToArray());
        Assert.Equal(original.Sessions.Select(session => session.Id), reopened.Sessions.Select(session => session.Id));
        Assert.Equal(target, reopened.TargetDate);
    }

    [Fact]
    public async Task ScheduleEditKeepsRecoveryAroundCompletedSundayAndMovedLongRun()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero));
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        var start = clock.Today;
        var initial = new RunningApp.RunningPlanInput(RunningDomain.RunningLevel.Trained, 6m, 21.1m,
            start.AddDays(111), 3, [DayOfWeek.Tuesday, DayOfWeek.Friday, DayOfWeek.Sunday], 45m, 17m);
        RunningApp.RunningPlanData original;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var running = scope.ServiceProvider.GetRequiredService<RunningApp.IRunningService>();
            var created = await running.CreatePlanAsync(user.Id, initial, default);
            Assert.Equal(RunningApp.RunningStatus.Saved, created.Status);
            original = created.Plan!;
        }

        var completedSunday = Assert.Single(original.Sessions, session => session.Date == start.AddDays(13));
        var movedSunday = Assert.Single(original.Sessions, session => session.Date == start.AddDays(20));
        Assert.Equal(RunningDomain.RunningSessionKind.LongRun, completedSunday.Kind);
        Assert.Equal(RunningDomain.RunningSessionKind.LongRun, movedSunday.Kind);
        clock.Advance(TimeSpan.FromDays(13));

        Guid resultId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var running = scope.ServiceProvider.GetRequiredService<RunningApp.IRunningService>();
            var completed = await running.CompleteSessionAsync(user.Id, completedSunday.Id,
                new RunningApp.CompleteRunningSessionInput(Guid.NewGuid(), clock.Today, 15m, 5400, null, null), default);
            Assert.Equal(RunningApp.RunningStatus.Saved, completed.Status);
            resultId = completed.Result!.Id;
        }

        var movedDate = start.AddDays(17);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var calendar = scope.ServiceProvider.GetRequiredService<CalendarApp.ICalendarService>();
            var moved = await calendar.MoveRunningOccurrenceAsync(user.Id, movedSunday.Id,
                new CalendarApp.MoveCalendarOccurrenceInput(movedSunday.Date, movedDate), default);
            Assert.Equal(CalendarApp.CalendarMoveStatus.Saved, moved.Status);
        }

        await using var updateScope = factory.Services.CreateAsyncScope();
        var service = updateScope.ServiceProvider.GetRequiredService<RunningApp.IRunningService>();
        var updated = await service.UpdatePlanScheduleAsync(user.Id, original.Id,
            new RunningApp.UpdateRunningPlanScheduleInput(original.Version,
                [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday]), default);
        Assert.Equal(RunningApp.RunningStatus.Saved, updated.Status);
        var sessions = updated.Plan!.Sessions;
        Assert.Equal(resultId, Assert.Single(sessions, session => session.Id == completedSunday.Id).Result!.Id);
        Assert.Equal(movedDate, Assert.Single(sessions, session => session.Id == movedSunday.Id).Date);
        foreach (var next in new[] { start.AddDays(14), start.AddDays(18) })
        {
            var recovery = Assert.Single(sessions, session => session.Date == next);
            Assert.Equal(RunningDomain.RunningSessionKind.Easy, recovery.Kind);
            Assert.StartsWith("Restitution:", recovery.Structure);
        }
    }

    [Fact]
    public async Task TimedGoalWithoutPaceInputCanSaveBasedOnDistanceAndKeepsTheTimeTarget()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = TimedPlan(clock.Today.AddDays(90));
        request.RecentResultDistanceKm = null;
        request.RecentResultDurationSeconds = null;
        var assessment = await AssessAsync(owner, request);
        Assert.True(assessment.IsFeasible);
        Assert.False(assessment.RequiresStagedGoal);
        Assert.Contains("Tilføj et nyligt resultat eller et temposkøn", assessment.Message);

        using var response = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var plan = (await response.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        Assert.Equal(3000, plan.GoalDurationSeconds);
        Assert.Equal(request.TargetDate, plan.TargetDate);
        Assert.Null(plan.RecentResultDistanceKm);
        Assert.Null(plan.RecentResultDurationSeconds);
    }

    [Fact]
    public async Task AssessmentUsesRunningBasePaceAndTrainingFrequency()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = TimedPlan(default);
        var basis = await AssessAsync(owner, request);
        Assert.False(basis.IsFeasible);

        request.RecentLongestRunKm = 5m;
        request.RecentWeeklyDistanceKm = 12.5m;
        var lessTraining = await AssessAsync(owner, request);
        Assert.True(lessTraining.EarliestTargetDate > basis.EarliestTargetDate);

        request.TrainingBaseUncertain = true;
        Assert.True((await AssessAsync(owner, request)).EarliestTargetDate > lessTraining.EarliestTargetDate);
        request.TrainingBaseUncertain = false;

        request.RecentResultDurationSeconds = 1800;
        var slower = await AssessAsync(owner, request);
        Assert.True(slower.EarliestTargetDate > lessTraining.EarliestTargetDate);

        request.GoalDurationSeconds = null;
        var untimed = await AssessAsync(owner, request);
        Assert.True(untimed.EarliestTargetDate < slower.EarliestTargetDate);

        request.WeeklyFrequency = 2;
        request.SelectedDays = [DayOfWeek.Monday, DayOfWeek.Saturday];
        var twiceWeekly = await AssessAsync(owner, request);
        Assert.True(twiceWeekly.EarliestTargetDate > untimed.EarliestTargetDate);
    }

    [Fact]
    public async Task FiftyKilometerGoalCanRequireMoreThanOneYearAndStillBeSaved()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var latestDate = clock.Today.AddYears(2);
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.Beginner,
            ThirtyMinuteDistanceKm = 3.5m,
            RecentLongestRunKm = 3.5m,
            TrainingBaseUncertain = false,
            TargetDistanceKm = 50m,
            TargetDate = clock.Today.AddYears(1),
            WeeklyFrequency = 3,
            SelectedDays = [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Saturday]
        };

        var assessment = await AssessAsync(owner, request);
        Assert.False(assessment.IsFeasible);
        Assert.False(assessment.RequiresStagedGoal);
        Assert.InRange(assessment.EarliestTargetDate, request.TargetDate.AddDays(1), latestDate);
        using var tooEarly = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooEarly.StatusCode);

        request.TargetDate = latestDate.AddDays(1);
        using var tooLate = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.BadRequest, tooLate.StatusCode);

        request.TargetDate = latestDate;
        Assert.True((await AssessAsync(owner, request)).IsFeasible);

        request.TargetDate = assessment.EarliestTargetDate;
        using var created = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var plan = (await created.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        var goal = Assert.Single(plan.Sessions, session => session.Kind == RunningSessionKind.Goal);
        Assert.Equal(assessment.EarliestTargetDate, goal.Date);
        Assert.Equal(50m, goal.PlannedDistanceKm);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LowBaseUltraRequiresStagingForBothNewAndLegacyPayloads(bool includeRecentBase)
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.NewToRunning,
            ThirtyMinuteDistanceKm = 2m,
            RecentWeeklyDistanceKm = includeRecentBase ? 4m : null,
            RecentLongestRunKm = includeRecentBase ? 2m : null,
            TrainingBaseUncertain = includeRecentBase ? false : null,
            TargetDistanceKm = 100m,
            TargetDate = clock.Today.AddYears(2),
            WeeklyFrequency = 3,
            SelectedDays = [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday]
        };

        var assessment = await AssessAsync(owner, request);
        Assert.False(assessment.IsFeasible);
        Assert.True(assessment.RequiresStagedGoal);
        Assert.True(assessment.EarliestTargetDate >= clock.Today.AddMonths(18));
        Assert.Contains("delmål", assessment.Message);
        using var rejected = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
    }

    [Fact]
    public async Task RejectedReplacementKeepsTheLegacyPlanActiveAndAcceptedReplacementArchivesIt()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        using var other = await LoginAsync(factory);
        var request = new RunningPlanRequest
        {
            Level = RunningLevel.Recreational,
            ThirtyMinuteDistanceKm = 6m,
            TargetDistanceKm = 5m,
            TargetDate = clock.Today.AddDays(35),
            WeeklyFrequency = 2,
            SelectedDays = [DayOfWeek.Tuesday, DayOfWeek.Saturday]
        };
        using var created = await owner.PostAsJsonAsync(Plans, request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var existing = (await created.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        Assert.Null(existing.GoalDurationSeconds);
        Assert.Null(existing.RecentWeeklyDistanceKm);
        var replacement = new ReplaceRunningPlanRequest
        {
            ReplaceActivePlan = true,
            Version = existing.Version,
            Level = RunningLevel.Beginner,
            RecentWeeklyDistanceKm = 4m,
            RecentLongestRunKm = 2m,
            TargetDistanceKm = 10m,
            GoalDurationSeconds = 3000,
            TargetDate = clock.Today.AddDays(8),
            WeeklyFrequency = 3,
            SelectedDays = [DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday]
        };
        using var foreignWrite = await other.PutAsJsonAsync($"{Plans}/{existing.Id}", replacement);
        Assert.Equal(HttpStatusCode.NotFound, foreignWrite.StatusCode);
        using var rejected = await owner.PutAsJsonAsync($"{Plans}/{existing.Id}", replacement);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);

        var active = (await owner.GetFromJsonAsync<RunningOverviewResponse>("/api/running/overview"))!.ActivePlan!;
        Assert.Equal(existing.Id, active.Id);
        Assert.Equal(existing.Version, active.Version);
        Assert.Equal(existing.Sessions.Select(session => session.Id), active.Sessions.Select(session => session.Id));

        replacement.RecentWeeklyDistanceKm = 20m;
        replacement.RecentLongestRunKm = 9m;
        replacement.RecentResultDistanceKm = 5m;
        replacement.RecentResultDurationSeconds = 1440;
        replacement.TargetDate = (await AssessAsync(owner, replacement)).EarliestTargetDate;
        using var replaced = await owner.PutAsJsonAsync($"{Plans}/{existing.Id}", replacement);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var current = (await replaced.Content.ReadFromJsonAsync<RunningPlanResponse>())!;
        Assert.True(current.IsActive);
        Assert.Equal(replacement.TargetDate, current.TargetDate);
        Assert.Equal(3000, current.GoalDurationSeconds);

        var archived = (await owner.GetFromJsonAsync<RunningPlanResponse>($"{Plans}/{existing.Id}"))!;
        Assert.False(archived.IsActive);
        Assert.Equal(existing.Sessions.Select(session => session.Id), archived.Sessions.Select(session => session.Id));
    }

    [Fact]
    public async Task AssessmentRejectsIncompleteResultAndRequiresAnApprovedSession()
    {
        var clock = new FixedClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        using var anonymous = factory.CreateHttpsClient();
        using var owner = await LoginAsync(factory);
        var request = TimedPlan(clock.Today.AddDays(35));
        using var unauthenticated = await anonymous.PostAsJsonAsync(Assessment, request);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        request.RecentResultDurationSeconds = null;
        using var incomplete = await owner.PostAsJsonAsync(Assessment, request);
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);

        var noKnownBase = new RunningPlanRequest
        {
            Level = RunningLevel.NewToRunning,
            TrainingBaseUncertain = true,
            TargetDistanceKm = 3m,
            WeeklyFrequency = 2,
            SelectedDays = [DayOfWeek.Tuesday, DayOfWeek.Saturday]
        };
        var estimate = await AssessAsync(owner, noKnownBase);
        Assert.False(estimate.RequiresStagedGoal);
        Assert.True(estimate.EarliestTargetDate >= clock.Today.AddDays(7));
    }

    private static RunningPlanRequest TimedPlan(DateOnly date) => new()
    {
        Level = RunningLevel.Recreational,
        RecentWeeklyDistanceKm = 20m,
        RecentLongestRunKm = 9m,
        TrainingBaseUncertain = false,
        RecentResultDistanceKm = 5m,
        RecentResultDurationSeconds = 1440,
        TargetDistanceKm = 10m,
        GoalDurationSeconds = 3000,
        TargetDate = date,
        WeeklyFrequency = 3,
        SelectedDays = [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Saturday]
    };

    private static async Task<RunningPlanAssessmentResponse> AssessAsync(HttpClient client, RunningPlanRequest request)
    {
        using var response = await client.PostAsJsonAsync(Assessment, request);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (await response.Content.ReadFromJsonAsync<RunningPlanAssessmentResponse>())!;
    }

    private static async Task<HttpClient> LoginAsync(AuthWebApplicationFactory factory)
    {
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        return await LoginAsync(factory, user.Email!);
    }

    private static async Task<HttpClient> LoginAsync(AuthWebApplicationFactory factory, string email)
    {
        var client = factory.CreateHttpsClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Email = email, Password = factory.ValidPassword });
        response.EnsureSuccessStatusCode();
        var login = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }

    private sealed class FixedClock(DateTimeOffset? instant = null) : TimeProvider
    {
        private DateTimeOffset now = instant ?? DateTimeOffset.UtcNow;
        public void Advance(TimeSpan amount) => now += amount;
        public override DateTimeOffset GetUtcNow() => now;
        public DateOnly Today => DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen")).DateTime);
    }
}
