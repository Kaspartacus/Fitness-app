using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FitnessApp.Contracts.Authentication;
using FitnessApp.Contracts.Running;
using FitnessApp.Contracts.Strength;
using FitnessApp.Domain.Running;
using FitnessApp.Domain.Strength;
using FitnessApp.Domain.Users;
using FitnessApp.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace FitnessApp.IntegrationTests;

public sealed class AnnualProgressionTests
{
    [Fact]
    public async Task AnnualRunningProgressionCountsEachOwnedResultByItsActualDate()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        var owner = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        var other = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var client = await LoginAsync(factory, owner.Email!);
        using var anonymous = factory.CreateHttpsClient();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
            db.RunningResults.AddRange(
                Run(owner.Id, new DateOnly(2024, 12, 31), 20m),
                Run(owner.Id, new DateOnly(2025, 1, 1), 5.2m),
                Run(owner.Id, new DateOnly(2025, 1, 1), null),
                Run(owner.Id, new DateOnly(2025, 12, 31), 7.3m),
                Run(owner.Id, new DateOnly(2026, 1, 1), 30m),
                Run(other.Id, new DateOnly(2025, 1, 1), 80m));
            await db.SaveChangesAsync();
        }

        const string url = "/api/running/progression/year?year=";
        using var response = await client.GetAsync(url + "2025");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(new RunningYearProgressionResponse(3, 12.5m),
            await response.Content.ReadFromJsonAsync<RunningYearProgressionResponse>());
        Assert.Equal(new RunningYearProgressionResponse(0, 0m),
            await client.GetFromJsonAsync<RunningYearProgressionResponse>(url + "2027"));
        using var invalid = await client.GetAsync(url + "9999");
        using var denied = await anonymous.GetAsync(url + "2025");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task AnnualStrengthProgressionKeepsWeightAndRepetitionsTogetherAcrossPrograms()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        var owner = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        var other = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var client = await LoginAsync(factory, owner.Email!);
        using var anonymous = factory.CreateHttpsClient();
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        var start = TimeZoneInfo.ConvertTimeToUtc(new DateTime(2025, 1, 1), zone);
        var next = TimeZoneInfo.ConvertTimeToUtc(new DateTime(2026, 1, 1), zone);
        var firstProgram = Guid.NewGuid();
        var otherProgram = Guid.NewGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
            db.CompletedWorkouts.AddRange(
                Workout(owner.Id, firstProgram, start.AddTicks(-1), 100m, 12, 110),
                Workout(owner.Id, firstProgram, start, 50m, 20, 85),
                Workout(owner.Id, otherProgram, start.AddHours(1), 75m, 6, 60),
                Workout(owner.Id, otherProgram, start.AddHours(2), 75m, 5, 82),
                Workout(owner.Id, otherProgram, start.AddHours(3), 150m, 21, 70, completed: false),
                Workout(owner.Id, firstProgram, start.AddDays(1), 80m, 4, 92),
                Workout(other.Id, firstProgram, start.AddHours(4), 170m, 25, 100),
                Workout(owner.Id, firstProgram, next, 200m, 30, 120));
            await db.SaveChangesAsync();
        }

        const string url = "/api/strength/progression/year?year=";
        using var response = await client.GetAsync(url + "2025");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var summary = (await response.Content.ReadFromJsonAsync<StrengthYearProgressionResponse>())!;
        Assert.Equal(5, summary.WorkoutCount);
        var squat = Assert.Single(summary.Exercises, exercise => exercise.Key == "catalog:squat:weight");
        Assert.Equal("squat", squat.CatalogExerciseId);
        Assert.Equal(new StrengthYearMeasurementResponse(new DateOnly(2025, 1, 1), 75m, 6, null), squat.Days[0]);
        Assert.Equal(new StrengthYearMeasurementResponse(new DateOnly(2025, 1, 2), 80m, 4, null), squat.Days[1]);
        Assert.Equal(2, squat.Days.Count);
        var timed = Assert.Single(summary.Exercises, exercise => exercise.IsTimed);
        Assert.Equal(new StrengthYearMeasurementResponse(new DateOnly(2025, 1, 1), null, null, 85), timed.Days[0]);
        var empty = (await client.GetFromJsonAsync<StrengthYearProgressionResponse>(url + "2027"))!;
        Assert.Equal(0, empty.WorkoutCount);
        Assert.Empty(empty.Exercises);
        using var invalid = await client.GetAsync(url + "1");
        using var denied = await anonymous.GetAsync(url + "2025");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    private static RunningResult Run(string owner, DateOnly date, decimal? distance) => new()
    {
        Id = Guid.NewGuid(), UserId = owner, CompletionId = Guid.NewGuid(), Version = Guid.NewGuid(),
        Date = date, DistanceKm = distance, DurationSeconds = distance is null ? null : 1800
    };

    private static CompletedWorkout Workout(string owner, Guid program, DateTime instant, decimal weight,
        int repetitions, int duration, bool completed = true) => new()
    {
        Id = Guid.NewGuid(), UserId = owner, CompletionId = Guid.NewGuid(), ProgramId = program,
        WorkoutId = Guid.NewGuid(), WorkoutName = "Testpas", CompletedAt = instant,
        Exercises =
        [
            new CompletedWorkoutExercise
            {
                Id = Guid.NewGuid(), ProgramExerciseId = Guid.NewGuid(), Name = "Squat",
                CatalogExerciseId = "squat", IsCompleted = completed, Weight = weight, Sets = 2,
                Repetitions = repetitions
            },
            new CompletedWorkoutExercise
            {
                Id = Guid.NewGuid(), ProgramExerciseId = Guid.NewGuid(), Name = "Plank",
                CatalogExerciseId = "plank", IsCompleted = true, Sets = 2, Repetitions = 1,
                DurationSeconds = duration, Position = 1
            }
        ]
    };

    private static async Task<HttpClient> LoginAsync(AuthWebApplicationFactory factory, string email)
    {
        var client = factory.CreateHttpsClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Email = email, Password = factory.ValidPassword });
        response.EnsureSuccessStatusCode();
        var session = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }
}
