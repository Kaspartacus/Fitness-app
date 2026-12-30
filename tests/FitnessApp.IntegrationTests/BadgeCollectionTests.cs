using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FitnessApp.Contracts.Authentication;
using FitnessApp.Contracts.Badges;
using FitnessApp.Contracts.Goals;
using FitnessApp.Contracts.Running;
using FitnessApp.Domain.Nutrition;
using FitnessApp.Domain.Strength;
using FitnessApp.Domain.Users;
using FitnessApp.Infrastructure.Nutrition;
using FitnessApp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FitnessApp.IntegrationTests;

public sealed class BadgeCollectionTests
{
    private const string Collection = "/api/badges";
    private const string Claim = Collection + "/celebrations/claim";

    [Fact]
    public async Task RunningBadgesUsePriorCopenhagenDaysExactDistancesAndCurrentSavedResults()
    {
        var clock = new BadgeClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var owner = await LoginAsync(factory, user);
        var otherUser = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var other = await LoginAsync(factory, otherUser);
        using var anonymous = factory.CreateHttpsClient();

        var today = clock.Today;
        await SaveRunAsync(owner, today.AddDays(-5), 5m, 1500);
        await SaveRunAsync(owner, today.AddDays(-5), 5m, 1400);
        await SaveRunAsync(owner, today.AddDays(-4), 5.1m, 1428); // Same pace as the previous day's best.
        await SaveRunAsync(owner, today.AddDays(-3), 4.9m, 1371);
        await SaveRunAsync(owner, today.AddDays(-3), 5m, 1395);
        await SaveRunAsync(owner, today.AddDays(-2), 5.101m, 900); // Just outside the comparable window.
        await SaveRunAsync(owner, today.AddDays(-2), 5m, 1394);
        var longest = await SaveRunAsync(owner, today.AddDays(-1), 21.0974m, 6600);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
            db.RunningResults.Add(new FitnessApp.Domain.Running.RunningResult
            {
                Id = Guid.NewGuid(), UserId = user.Id, CompletionId = Guid.NewGuid(), Date = today,
                Version = Guid.NewGuid(), CreatedAtUtc = clock.GetUtcNow().UtcDateTime, UpdatedAtUtc = clock.GetUtcNow().UtcDateTime
            });
            await db.SaveChangesAsync();
        }
        await SaveRunAsync(other, today, 50m, 15000);

        using var deniedList = await anonymous.GetAsync(Collection);
        using var deniedClaim = await anonymous.PostAsync(Claim, null);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedList.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedClaim.StatusCode);

        var collection = await GetCollectionAsync(owner);
        Assert.Equal(12, collection.Length);
        AssertProgress(collection, BadgeFamily.Runs, value: 9, levels: 2, next: 15);
        AssertProgress(collection, BadgeFamily.RunningDistance, value: 56.1984m, levels: 2, next: 100);
        AssertProgress(collection, BadgeFamily.DistanceMarks, value: 21.0974m, levels: 3, next: 21.0975m);
        AssertProgress(collection, BadgeFamily.RunningRecords, value: 2, levels: 1, next: 3);
        AssertProgress(await GetCollectionAsync(other), BadgeFamily.Runs, value: 1, levels: 1, next: 5);

        var update = new UpdateRunningResultRequest
        {
            Version = longest.Version, Date = longest.Date, DistanceKm = 21.0975m, DurationSeconds = longest.DurationSeconds
        };
        using var corrected = await owner.PutAsJsonAsync($"/api/running/results/{longest.Id}", update);
        corrected.EnsureSuccessStatusCode();
        AssertProgress(await GetCollectionAsync(owner), BadgeFamily.DistanceMarks, value: 21.0975m, levels: 4, next: 42.195m);

        var claimed = await ClaimAsync(owner);
        Assert.Contains(claimed.Awards, award => award is { Family: BadgeFamily.DistanceMarks, Level: 4, Milestone: 21.0975m });
        await AcknowledgeAsync(owner, claimed);

        var saved = (await corrected.Content.ReadFromJsonAsync<RunningResultResponse>())!;
        using var shortened = await owner.PutAsJsonAsync($"/api/running/results/{longest.Id}",
            new UpdateRunningResultRequest { Version = saved.Version, Date = saved.Date, DistanceKm = 9m, DurationSeconds = saved.DurationSeconds });
        shortened.EnsureSuccessStatusCode();
        AssertProgress(await GetCollectionAsync(owner), BadgeFamily.DistanceMarks, value: 9m, levels: 2, next: 10);
        var afterCorrection = (await shortened.Content.ReadFromJsonAsync<RunningResultResponse>())!;
        using var restored = await owner.PutAsJsonAsync($"/api/running/results/{longest.Id}",
            new UpdateRunningResultRequest { Version = afterCorrection.Version, Date = saved.Date, DistanceKm = 21.0975m, DurationSeconds = saved.DurationSeconds });
        restored.EnsureSuccessStatusCode();
        Assert.Empty((await ClaimAsync(owner)).Awards);
    }

    [Fact]
    public async Task StrengthAndFoodUseSavedSnapshotsStableIdentityAndQualifyingDays()
    {
        var clock = new BadgeClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var owner = await LoginAsync(factory, user);
        var legacyUser = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var legacy = await LoginAsync(factory, legacyUser);

        var manualId = Guid.NewGuid();
        var differentManual = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
        var today = clock.Today;
        db.CompletedWorkouts.AddRange(
            Workout(user.Id, today.AddDays(-5), Lift(20, 10, manualId), Timed(30)),
            Workout(user.Id, today.AddDays(-5), Lift(20, 11, manualId), Timed(34)),
            Workout(user.Id, today.AddDays(-4), Lift(20, 12, manualId), Timed(40)),
            Workout(user.Id, today.AddDays(-3), Lift(22, 12, manualId), Lift(90, 8, differentManual)),
            Workout(user.Id, today.AddDays(-2), Lift(99, 12, manualId, isCompleted: false)),
            Workout(user.Id, today.AddDays(-1), Lift(24, 12, manualId), Timed(45)),
            Workout(legacyUser.Id, today.AddDays(-4), Lift(20, 10, manualId)),
            Workout(legacyUser.Id, today.AddDays(-3), Lift(90, 8, manualId)));

        db.NutritionMeals.AddRange(
            Meal(user.Id, today.AddDays(-5)), Meal(user.Id, today.AddDays(-4)),
            Meal(user.Id, today.AddDays(-4), NutritionMealSlot.Dinner), Meal(user.Id, today.AddDays(-3)),
            Meal(user.Id, today.AddDays(-2), hasEntry: false), Meal(user.Id, today),
            Meal(user.Id, today.AddDays(1)), Meal(legacyUser.Id, today));
        await db.SaveChangesAsync();

        var collection = await GetCollectionAsync(owner);
        AssertProgress(collection, BadgeFamily.StrengthWorkouts, value: 5, levels: 2, next: 15);
        AssertProgress(collection, BadgeFamily.StrengthVolume, value: 3864, levels: 1, next: 5000);
        AssertProgress(collection, BadgeFamily.StrengthRecords, value: 3, levels: 2, next: 10);
        AssertProgress(collection, BadgeFamily.StrengthStreak, value: 3, levels: 1, next: null);
        AssertProgress(collection, BadgeFamily.NutritionDays, value: 4, levels: 1, next: 7);
        AssertProgress(collection, BadgeFamily.NutritionStreak, value: 3, levels: 1, next: 7);

        var legacyCollection = await GetCollectionAsync(legacy);
        AssertProgress(legacyCollection, BadgeFamily.StrengthRecords, value: 1, levels: 1, next: 3);
        AssertProgress(legacyCollection, BadgeFamily.StrengthVolume, value: 1840, levels: 1, next: 5000);
        AssertProgress(legacyCollection, BadgeFamily.NutritionDays, value: 1, levels: 1, next: 7);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    public async Task LegacyStrengthRecordRequiresBothWorkoutsBeforeThePersistedRollout(int millisecondsFromRollout,
        int expectedLevels)
    {
        var clock = new BadgeClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var owner = await LoginAsync(factory, user);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
        var rollout = await db.Database.SqlQueryRaw<DateTime>(
            "SELECT StartedAtUtc AS Value FROM BadgeRollouts").SingleAsync();
        clock.Advance(rollout.AddMinutes(1) - clock.GetUtcNow().UtcDateTime);

        var manualId = Guid.NewGuid();
        var baseline = Workout(user.Id, clock.Today.AddDays(-1), Lift(20, 10, manualId));
        baseline.CompletedAt = rollout.AddDays(-2);
        var heavierWithFewerRepetitions = Workout(user.Id, clock.Today, Lift(90, 8, manualId));
        heavierWithFewerRepetitions.CompletedAt = rollout.AddMilliseconds(millisecondsFromRollout);
        db.CompletedWorkouts.AddRange(baseline, heavierWithFewerRepetitions);
        await db.SaveChangesAsync();

        AssertProgress(await GetCollectionAsync(owner), BadgeFamily.StrengthRecords, expectedLevels, expectedLevels,
            next: expectedLevels == 1 ? 3 : 1);
        var claim = await ClaimAsync(owner);
        Assert.Equal(expectedLevels, claim.Awards.Count(award => award.Family == BadgeFamily.StrengthRecords));
    }

    [Fact]
    public async Task APrivateCelebrationLeaseRecoversUntilAcknowledgedAndBatchesLiveLevels()
    {
        var clock = new BadgeClock();
        using var factory = new AuthWebApplicationFactory(timeProvider: clock);
        await factory.InitializeDatabaseAsync();
        var historicalUser = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        var newUser = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var historical = await LoginAsync(factory, historicalUser);
        using var fresh = await LoginAsync(factory, newUser);
        using var openSecondDevice = await LoginAsync(factory, historicalUser);

        await SaveRunAsync(historical, clock.Today.AddDays(-1), 5, 1800);
        var empty = await ClaimAsync(fresh);
        Assert.Empty(empty.Awards);
        Assert.Null(empty.IntroductionDisplayId);

        var attempts = await Task.WhenAll(ClaimAsync(historical), ClaimAsync(openSecondDevice));
        var leased = Assert.Single(attempts, attempt => attempt.ClaimId is not null);
        Assert.NotNull(leased.IntroductionDisplayId);
        Assert.NotEqual(Guid.Empty, leased.IntroductionDisplayId.Value);
        Assert.Equal(4, leased.Awards.Count);
        Assert.All(leased.Awards, award => Assert.NotEqual(Guid.Empty, award.DisplayId));
        Assert.Equal(4, leased.Awards.Select(award => award.DisplayId).Distinct().Count());
        Assert.True(Assert.Single(attempts, attempt => attempt.ClaimId is null).RetryAfterSeconds > 0);

        await AcknowledgeAsync(fresh, leased);
        Assert.Empty((await ClaimAsync(historical)).Awards);
        clock.Advance(TimeSpan.FromSeconds(9));
        var recovered = await ClaimAsync(openSecondDevice);
        Assert.Equal(leased.IntroductionDisplayId, recovered.IntroductionDisplayId);
        Assert.NotEqual(leased.ClaimId, recovered.ClaimId);
        Assert.Equal(leased.Awards.ToArray(), recovered.Awards.ToArray());
        await AcknowledgeAsync(historical, leased);
        Assert.Empty((await ClaimAsync(historical)).Awards);
        await AcknowledgeAsync(openSecondDevice, recovered);
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Empty((await ClaimAsync(historical)).Awards);

        PersonalGoalResponse? lastGoal = null;
        for (var index = 1; index <= 5; index++)
        {
            using var draft = await fresh.PostAsJsonAsync("/api/goals",
                new CreatePersonalGoalRequest(Guid.NewGuid(), $"Syntetisk mål {index}", clock.Today, null));
            draft.EnsureSuccessStatusCode();
            var goal = (await draft.Content.ReadFromJsonAsync<PersonalGoalResponse>())!;
            if (index == 1)
                Assert.Empty((await ClaimAsync(fresh)).Awards);

            var completionUrl = $"/api/goals/{goal.Id}/complete";
            var completion = new CompletePersonalGoalRequest(goal.Version);
            using var saved = await fresh.PutAsJsonAsync(completionUrl, completion);
            using var retry = await fresh.PutAsJsonAsync(completionUrl, completion);
            saved.EnsureSuccessStatusCode();
            retry.EnsureSuccessStatusCode();
            lastGoal = (await saved.Content.ReadFromJsonAsync<PersonalGoalResponse>())!;
        }

        var live = await ClaimAsync(fresh);
        Assert.Null(live.IntroductionDisplayId);
        Assert.Collection(live.Awards,
            award => Assert.Equal((BadgeFamily.CompletedGoals, 1, 1m), (award.Family, award.Level, award.Milestone)),
            award => Assert.Equal((BadgeFamily.CompletedGoals, 2, 5m), (award.Family, award.Level, award.Milestone)));
        await AcknowledgeAsync(fresh, live);
        AssertProgress(await GetCollectionAsync(fresh), BadgeFamily.CompletedGoals, value: 5, levels: 2, next: 10);
        Assert.Empty((await ClaimAsync(fresh)).Awards);

        using var deleted = await fresh.DeleteAsync($"/api/goals/{lastGoal!.Id}?version={lastGoal.Version}");
        deleted.EnsureSuccessStatusCode();
        AssertProgress(await GetCollectionAsync(fresh), BadgeFamily.CompletedGoals, value: 4, levels: 1, next: 5);
    }

    private static void AssertProgress(BadgeProgressResponse[] badges, BadgeFamily family, decimal value, int levels, decimal? next)
    {
        var badge = Assert.Single(badges, badge => badge.Family == family);
        Assert.Equal(value, badge.Value);
        Assert.Equal(levels, badge.EarnedLevels);
        Assert.Equal(next, badge.Target);
    }

    private static async Task<BadgeProgressResponse[]> GetCollectionAsync(HttpClient client)
    {
        using var result = await client.GetAsync(Collection);
        result.EnsureSuccessStatusCode();
        Assert.True(result.Headers.CacheControl?.NoStore);
        return (await result.Content.ReadFromJsonAsync<BadgeProgressResponse[]>())!;
    }

    private static async Task<BadgeCelebrationResponse> ClaimAsync(HttpClient client)
    {
        using var result = await client.PostAsync(Claim, null);
        result.EnsureSuccessStatusCode();
        Assert.True(result.Headers.CacheControl?.NoStore);
        return (await result.Content.ReadFromJsonAsync<BadgeCelebrationResponse>())!;
    }

    private static async Task AcknowledgeAsync(HttpClient client, BadgeCelebrationResponse celebration)
    {
        Assert.NotNull(celebration.ClaimId);
        using var result = await client.PostAsync($"{Collection}/celebrations/{celebration.ClaimId}/acknowledge", null);
        Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
        Assert.True(result.Headers.CacheControl?.NoStore);
    }

    private static async Task<RunningResultResponse> SaveRunAsync(HttpClient client, DateOnly date, decimal? distance, int? duration)
    {
        var request = new ManualRunningResultRequest
        {
            CompletionId = Guid.NewGuid(), Date = date, DistanceKm = distance, DurationSeconds = duration
        };
        using var response = await client.PostAsJsonAsync("/api/running/results/manual", request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RunningResultResponse>())!;
    }

    private static CompletedWorkout Workout(string userId, DateOnly date, params CompletedWorkoutExercise[] exercises)
    {
        for (var index = 0; index < exercises.Length; index++)
            exercises[index].Position = index;

        return new CompletedWorkout
        {
            Id = Guid.NewGuid(), UserId = userId, CompletionId = Guid.NewGuid(), ProgramId = Guid.NewGuid(),
            WorkoutId = Guid.NewGuid(), WorkoutName = "Syntetisk træningspas",
            CompletedAt = date.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc), Exercises = [.. exercises]
        };
    }

    private static CompletedWorkoutExercise Lift(decimal weight, int reps, Guid exerciseId, bool isCompleted = true) => new()
    {
        Id = Guid.NewGuid(), ProgramExerciseId = exerciseId, Name = "Syntetisk løft", Weight = weight,
        Repetitions = reps, Sets = 2, IsCompleted = isCompleted
    };

    private static CompletedWorkoutExercise Timed(int seconds) => new()
    {
        Id = Guid.NewGuid(), CatalogExerciseId = "wall-sit", Name = "Syntetisk tidsøvelse", DurationSeconds = seconds,
        Sets = 1, IsCompleted = true
    };

    private static NutritionMeal Meal(string userId, DateOnly date, NutritionMealSlot slot = NutritionMealSlot.Breakfast,
        bool hasEntry = true) => new()
    {
        Id = Guid.NewGuid(), UserId = userId, Date = date, Slot = slot,
        Entries = hasEntry ? [new NutritionFoodEntry { Id = Guid.NewGuid(), Name = "Syntetisk mad", Grams = 25 }] : []
    };

    private static async Task<HttpClient> LoginAsync(AuthWebApplicationFactory factory, ApplicationUser user)
    {
        var client = factory.CreateHttpsClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Email = user.Email!, Password = factory.ValidPassword });
        response.EnsureSuccessStatusCode();
        var login = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }

    private sealed class BadgeClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen")).DateTime);
        public void Advance(TimeSpan amount) => now += amount;
    }
}
