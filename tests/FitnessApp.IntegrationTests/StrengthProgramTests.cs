using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FitnessApp.Application.Authentication;
using FitnessApp.Contracts.Authentication;
using FitnessApp.Contracts.Calendar;
using FitnessApp.Contracts.Strength;
using FitnessApp.Domain.Strength;
using FitnessApp.Domain.Users;
using FitnessApp.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace FitnessApp.IntegrationTests;

public sealed class StrengthProgramTests
{
    private const string Programs = "/api/strength/programs";
    private const string FlatExerciseMigration = "20260910180425_AddExerciseDetails";
    private const string StarterCatalogMigration = "20261127060716_AddStrengthExerciseCatalog";
    private const string ExpandedCatalogMigration = "20261128110000_ExpandStrengthExerciseCatalog";
    private const string StrengthExercisePhotosMigration = "20261128232522_AddStrengthExercisePhotos";
    private const int ExpandedCatalogSize = 255;

    [Fact]
    public void WarmUpBooleanIsRemovedFromTheStrengthModel()
    {
        Assert.Null(typeof(ProgramExercise).GetProperty("IsWarmUp"));
        Assert.Null(typeof(ExerciseRequest).GetProperty("IsWarmUp"));
        Assert.Null(typeof(ExerciseResponse).GetProperty("IsWarmUp"));
    }

    [Fact]
    public async Task MigrationPreservesFlatProgramsByGivingThemOneDefaultWorkout()
    {
        using var storage = new TestAppStorage();
        var programId = Guid.NewGuid();
        var userId = Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<FitnessDbContext>()
            .UseSqlite($"Data Source={storage.DatabasePath}")
            .Options;
        await using (var legacy = new FitnessDbContext(options))
        {
            await legacy.GetService<IMigrator>().MigrateAsync(FlatExerciseMigration);
            legacy.Users.Add(new ApplicationUser
            {
                Id = userId,
                DisplayName = "Eksisterende bruger",
                ApprovalStatus = AccountApprovalStatus.Approved,
                UserName = "existing@example.test",
                NormalizedUserName = "EXISTING@EXAMPLE.TEST",
                Email = "existing@example.test",
                NormalizedEmail = "EXISTING@EXAMPLE.TEST",
                EmailConfirmed = true,
                SecurityStamp = "security-stamp",
                ConcurrencyStamp = "concurrency-stamp"
            });
            await legacy.SaveChangesAsync();
            await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO StrengthPrograms (Id, UserId, Name, Version, CreatedAt)
                VALUES ({programId}, {userId}, {"Gammelt program"}, {Guid.NewGuid()}, {DateTime.UtcNow});
                INSERT INTO ProgramExercises (Id, ProgramId, Name, Weight, Sets, Repetitions, Note, Position)
                VALUES ({Guid.NewGuid()}, {programId}, {"Squat"}, {80m}, {3}, {10}, {"Roligt tempo"}, {0}),
                       ({Guid.NewGuid()}, {programId}, {"Lunges"}, {20m}, {3}, {12}, {null}, {0});
                """);
        }

        await using var upgraded = new FitnessDbContext(options);
        await upgraded.Database.MigrateAsync();
        var migrated = await upgraded.StrengthPrograms
            .Include(program => program.Workouts).ThenInclude(workout => workout.Exercises)
            .SingleAsync(program => program.Id == programId);
        var workout = Assert.Single(migrated.Workouts);
        Assert.Equal("Træning 1", workout.Name);
        Assert.Equal(["Lunges", "Squat"], workout.Exercises.Select(exercise => exercise.Name).Order());
        Assert.Equal([0, 1], workout.Exercises.OrderBy(exercise => exercise.Position).Select(exercise => exercise.Position));
        Assert.Equal("Roligt tempo", workout.Exercises.Single(exercise => exercise.Name == "Squat").Note);
        Assert.All(workout.Exercises, exercise =>
        {
            Assert.Null(exercise.CatalogExerciseId);
            Assert.Null(exercise.DurationSeconds);
        });
        Assert.Equal(80m, workout.Exercises.Single(exercise => exercise.Name == "Squat").Weight);
        Assert.Equal(ExpandedCatalogSize, await upgraded.StrengthCatalog.CountAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("template")]
    [InlineData("history")]
    public async Task CatalogExpansionPreservesTrainingAndRollsBackOnlyWhenNewEntriesAreUnused(string? reference)
    {
        using var storage = new TestAppStorage();
        var options = new DbContextOptionsBuilder<FitnessDbContext>()
            .UseSqlite($"Data Source={storage.DatabasePath}").Options;
        var userId = Guid.NewGuid().ToString("N");
        var programId = Guid.NewGuid();
        var workoutId = Guid.NewGuid();
        var exerciseId = Guid.NewGuid();
        var completionId = Guid.NewGuid();
        CatalogExercise[] starter;

        await using (var prior = new FitnessDbContext(options))
        {
            await prior.GetService<IMigrator>().MigrateAsync(StarterCatalogMigration);
            starter = await prior.StrengthCatalog.AsNoTracking().OrderBy(exercise => exercise.Id).ToArrayAsync();
            Assert.Equal(12, starter.Length);
            prior.Users.Add(new ApplicationUser
            {
                Id = userId, UserName = "catalog-history@example.test", DisplayName = "Kataloghistorik"
            });
            prior.StrengthPrograms.Add(new StrengthProgram
            {
                Id = programId, UserId = userId, Name = "Originalt program", Version = Guid.NewGuid(),
                CreatedAt = DateTime.UtcNow, Workouts =
                [
                    new ProgramWorkout
                    {
                        Id = workoutId, ProgramId = programId, Name = "Originalt pas"
                    }
                ]
            });
            prior.CompletedWorkouts.Add(new CompletedWorkout
            {
                Id = completionId, CompletionId = Guid.NewGuid(), UserId = userId, ProgramId = programId,
                WorkoutId = workoutId, WorkoutName = "Originalt pas", CompletedAt = DateTime.UtcNow
            });
            await prior.SaveChangesAsync();
            await prior.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ProgramExercises (Id, WorkoutId, Name, Weight, Sets, Repetitions, Note, Position, CatalogExerciseId, DurationSeconds)
                VALUES ({exerciseId}, {workoutId}, {"Plank"}, {0m}, {2}, {1}, {"Original note"}, {0}, {"plank"}, {45});
                INSERT INTO CompletedWorkoutExercises (Id, CompletedWorkoutId, ProgramExerciseId, Name, Weight,
                    Sets, Repetitions, IsCompleted, CatalogExerciseId, DurationSeconds, Position)
                VALUES ({Guid.NewGuid()}, {completionId}, {exerciseId}, {"Plank"}, {0m}, {2}, {1}, {true}, {"plank"}, {37}, {0});
                """);
        }

        await using var upgraded = new FitnessDbContext(options);
        await upgraded.Database.MigrateAsync();
        var allEntries = await upgraded.StrengthCatalog.AsNoTracking().OrderBy(exercise => exercise.Id).ToArrayAsync();
        var starterIds = starter.Select(exercise => exercise.Id).ToHashSet();
        Assert.Equal(ExpandedCatalogSize, allEntries.Length);
        Assert.Equal(starter, allEntries.Where(exercise => starterIds.Contains(exercise.Id)));
        var template = await upgraded.ProgramExercises.SingleAsync(exercise => exercise.Id == exerciseId);
        Assert.Equal("plank", template.CatalogExerciseId);
        Assert.Equal(45, template.DurationSeconds);
        Assert.Equal("Original note", template.Note);
        var history = await upgraded.CompletedWorkoutExercises.SingleAsync(exercise => exercise.CompletedWorkoutId == completionId);
        Assert.Equal(exerciseId, history.ProgramExerciseId);
        Assert.Equal("plank", history.CatalogExerciseId);
        Assert.Equal(37, history.DurationSeconds);
        Assert.True(history.IsCompleted);
        Assert.Null(history.Note);

        if (reference is null)
        {
            await upgraded.GetService<IMigrator>().MigrateAsync(StarterCatalogMigration);

            Assert.Equal(starter, await upgraded.StrengthCatalog.AsNoTracking().OrderBy(exercise => exercise.Id).ToArrayAsync());
            Assert.DoesNotContain(ExpandedCatalogMigration, await upgraded.Database.GetAppliedMigrationsAsync());
        }
        else
        {
            if (reference == "template")
            {
                template.CatalogExerciseId = "wall-sit";
            }
            else
            {
                history.CatalogExerciseId = "wall-sit";
            }
            await upgraded.SaveChangesAsync();

            // Remove the later migrations before exercising the catalog rollback itself.
            await upgraded.GetService<IMigrator>().MigrateAsync(ExpandedCatalogMigration);
            var failure = await Assert.ThrowsAsync<SqliteException>(
                () => upgraded.GetService<IMigrator>().MigrateAsync(StarterCatalogMigration));
            Assert.Contains("ExpansionEntriesHaveNoTrainingReferences", failure.Message);

            Assert.Equal(allEntries, await upgraded.StrengthCatalog.AsNoTracking().OrderBy(exercise => exercise.Id).ToArrayAsync());
            Assert.Contains(ExpandedCatalogMigration, await upgraded.Database.GetAppliedMigrationsAsync());
        }

        var savedTemplate = await upgraded.ProgramExercises.Where(exercise => exercise.Id == exerciseId)
            .Select(exercise => new { exercise.CatalogExerciseId, exercise.DurationSeconds }).SingleAsync();
        var savedHistory = await upgraded.CompletedWorkoutExercises.Where(exercise => exercise.CompletedWorkoutId == completionId)
            .Select(exercise => new { exercise.CatalogExerciseId, exercise.DurationSeconds }).SingleAsync();
        Assert.Equal(reference == "template" ? "wall-sit" : "plank", savedTemplate.CatalogExerciseId);
        Assert.Equal(reference == "history" ? "wall-sit" : "plank", savedHistory.CatalogExerciseId);
        Assert.Equal(45, savedTemplate.DurationSeconds);
        Assert.Equal(37, savedHistory.DurationSeconds);
    }

    [Fact]
    public async Task ManualExercisePhotoIsPrivateAndCanBeReplacedRemovedAndDeleted()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        using var other = await Login(factory, AuthenticationConstants.AdminRole);
        var firstPhoto = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGO4E+CGFTEMLQkASmRcgWmaC+sAAAAASUVORK5CYII=");
        var replacement = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMwSrmDFTEMLQkA+lVcgb/xykQAAAAASUVORK5CYII=");
        var draft = Valid();
        draft.Workouts![0].Exercises![0].PhotoChange = firstPhoto;
        var program = await Create(owner, draft);
        var workout = program.Workouts[0];
        var exercise = workout.Exercises[0];
        var photoUrl = $"{Programs}/{program.Id}/exercises/{exercise.Id}/photo";
        Assert.True(exercise.HasPhoto);
        Assert.False(workout.Exercises[1].HasPhoto);

        using var firstResponse = await owner.GetAsync(photoUrl);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal("image/png", firstResponse.Content.Headers.ContentType?.MediaType);
        Assert.True(firstResponse.Headers.CacheControl?.NoStore);
        Assert.Equal("nosniff", Assert.Single(firstResponse.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal(firstPhoto, await firstResponse.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(photoUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"{Programs}/{program.Id}", Draft(program))).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
        var blockedRollback = await Assert.ThrowsAsync<SqliteException>(
            () => db.GetService<IMigrator>().MigrateAsync(ExpandedCatalogMigration));
        Assert.Contains("NoPrivateExercisePhotos", blockedRollback.Message);

        var anotherProgram = await Create(owner);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.GetAsync($"{Programs}/{anotherProgram.Id}/exercises/{exercise.Id}/photo")).StatusCode);
        var forged = Draft(anotherProgram);
        forged.Workouts![0].Exercises![0].Id = exercise.Id;
        forged.Workouts[0].Exercises![0].PhotoChange = replacement;
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"{Programs}/{anotherProgram.Id}", forged)).StatusCode);

        var overview = await owner.GetStringAsync("/api/strength/overview");
        Assert.Contains("\"hasPhoto\":true", overview);
        Assert.DoesNotContain("photoChange", overview, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String(firstPhoto), overview);
        var active = await owner.GetFromJsonAsync<PlannedWorkoutResponse>($"{Programs}/{program.Id}/workouts/{workout.Id}");
        Assert.True(active!.Exercises[0].HasPhoto);

        var unchanged = Draft(program);
        unchanged.Name = "Opdateret navn";
        using var renameResponse = await owner.PutAsJsonAsync($"{Programs}/{program.Id}", unchanged);
        Assert.Equal(HttpStatusCode.OK, renameResponse.StatusCode);
        program = (await renameResponse.Content.ReadFromJsonAsync<ProgramResponse>())!;
        Assert.True(program.Workouts[0].Exercises[0].HasPhoto);
        Assert.Equal(firstPhoto, await owner.GetByteArrayAsync(photoUrl));

        // These IDAT chunks have correct PNG lengths and CRCs, but corrupt compressed data or invalid rows.
        var malformedPngs = new[]
        {
            "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGO4E+CGFTEMLQkASmRcgB6dO30AAAAASUVORK5CYII=", // Wrong zlib checksum.
            "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEklEQVR4nGO4E+CGFTEMLQkASmRcgQDls052AAAAAElFTkSuQmCC", // Trailing byte in IDAT.
            "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGO9E+CGFbEOLQkAW/hcqeBQuyAAAAAASUVORK5CYII=", // Invalid row filter.
            "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGO4E+CGFTEMMQkApuVcgbW6cmYAAAAASUVORK5CYII=" // Excess decompressed data.
        };
        var invalidPhotos = malformedPngs.Select(Convert.FromBase64String)
            .Concat(["<svg></svg>"u8.ToArray(), firstPhoto[..^1], new byte[1024 * 1024 + 1]]);
        foreach (var invalid in invalidPhotos)
        {
            var invalidDraft = Draft(program);
            invalidDraft.Workouts![0].Exercises![0].PhotoChange = invalid;
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PutAsJsonAsync($"{Programs}/{program.Id}", invalidDraft)).StatusCode);
        }

        var catalogDraft = Draft(program);
        catalogDraft.Workouts![0].Exercises![0].CatalogExerciseId = "squat";
        catalogDraft.Workouts[0].Exercises![0].PhotoChange = replacement;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PutAsJsonAsync($"{Programs}/{program.Id}", catalogDraft)).StatusCode);
        Assert.Equal(firstPhoto, await owner.GetByteArrayAsync(photoUrl));

        async Task<ProgramResponse> ChangePhoto(ProgramResponse current, byte[] photoChange)
        {
            var update = Draft(current);
            update.Workouts![0].Exercises![0].PhotoChange = photoChange;
            using var response = await owner.PutAsJsonAsync($"{Programs}/{current.Id}", update);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ProgramResponse>())!;
        }

        var stale = program;
        program = await ChangePhoto(program, replacement);
        Assert.Equal(replacement, await owner.GetByteArrayAsync(photoUrl));
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync($"{Programs}/{stale.Id}", Draft(stale))).StatusCode);
        program = await ChangePhoto(program, []);
        Assert.False(program.Workouts[0].Exercises[0].HasPhoto);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(photoUrl)).StatusCode);

        program = await ChangePhoto(program, firstPhoto);
        var deleteExercise = Draft(program);
        deleteExercise.Workouts![0].Exercises!.RemoveAt(0);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"{Programs}/{program.Id}", deleteExercise)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(photoUrl)).StatusCode);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM ProgramExercisePhotos").SingleAsync());
        await db.GetService<IMigrator>().MigrateAsync(ExpandedCatalogMigration);
    }

    [Fact]
    public async Task CatalogIdentityAndDurationSurviveTemplateChangesAndCompletionRetries()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        using var other = await Login(factory);

        var catalog = await owner.GetFromJsonAsync<CatalogExerciseResponse[]>("/api/strength/exercises");
        Assert.NotNull(catalog);
        Assert.Equal(ExpandedCatalogSize, catalog.Select(exercise => exercise.Id).Distinct().Count());
        var plank = Assert.Single(catalog, exercise => exercise.Id == "plank");
        Assert.Equal("Plank", plank.Name);
        Assert.Contains("planke", plank.SearchAliases);
        Assert.True(plank.IsTimed);
        var wallSit = Assert.Single(catalog, exercise => exercise.Id == "wall-sit");
        Assert.True(wallSit.IsTimed);
        Assert.Contains("vægsidning", wallSit.SearchAliases);
        var legPress = Assert.Single(catalog, exercise => exercise.Id == "leg-press");
        Assert.False(legPress.IsTimed);
        Assert.Contains("benpres", legPress.SearchAliases);
        Assert.Contains(catalog, exercise => exercise.Id == "cable-lateral-raise" && exercise.Category == "shoulders");
        Assert.DoesNotContain(catalog, exercise => exercise.Id is "one-arm-dumbbell-row" or "assisted-pull-up" or "running");
        Assert.DoesNotContain(catalog, exercise => exercise.Id == "neutral-grip-pull-up");

        var draft = new SaveProgramRequest
        {
            Name = "Core",
            Workouts =
            [
                new WorkoutRequest
                {
                    Name = "Core",
                    Exercises =
                    [
                        new ExerciseRequest { CatalogExerciseId = "plank", Name = "Et andet navn", DurationSeconds = 75, Repetitions = 1 },
                        new ExerciseRequest { CatalogExerciseId = "squat", Name = "Knæbøjning", Weight = 20 }
                    ]
                }
            ]
        };
        var input = draft.Workouts[0].Exercises![0];
        input.CatalogExerciseId = "unknown-exercise";
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(Programs, draft)).StatusCode);
        input.CatalogExerciseId = "plank";
        input.Weight = 20;
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(Programs, draft)).StatusCode);
        input.Weight = 0;
        var created = await CreateCatalogProgram(draft);
        var secondProgram = await CreateCatalogProgram(draft);
        var workout = Assert.Single(created.Workouts);
        var timed = workout.Exercises[0];
        Assert.Equal("plank", timed.CatalogExerciseId);
        Assert.Equal("Plank", timed.Name);
        Assert.Equal(75, timed.DurationSeconds);
        Assert.Equal("squat", workout.Exercises[1].CatalogExerciseId);
        Assert.Null(workout.Exercises[1].DurationSeconds);
        Assert.Equal(20m, workout.Exercises[1].Weight);
        Assert.Equal(timed.CatalogExerciseId, secondProgram.Workouts[0].Exercises[0].CatalogExerciseId);
        Assert.NotEqual(timed.Id, secondProgram.Workouts[0].Exercises[0].Id);

        var completion = Completion(workout);
        var completionPath = $"{Programs}/{created.Id}/workouts/{workout.Id}/complete";
        completion.Exercises![0].DurationSeconds = null;
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(completionPath, completion)).StatusCode);
        completion.Exercises[0].DurationSeconds = 86;
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(completionPath, completion)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(completionPath, completion)).StatusCode);
        completion.Exercises[0].DurationSeconds = 87;
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(completionPath, completion)).StatusCode);

        var updated = Draft(created);
        updated.Workouts![0].Exercises![0].DurationSeconds = 90;
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"{Programs}/{created.Id}", updated)).StatusCode);
        var active = await owner.GetFromJsonAsync<PlannedWorkoutResponse>($"{Programs}/{created.Id}/workouts/{workout.Id}");
        Assert.Equal(90, active!.Exercises[0].DurationSeconds);
        Assert.Equal(86, active.Exercises[0].PreviousDurationSeconds);

        var current = (await owner.GetFromJsonAsync<ProgramResponse>($"{Programs}/{created.Id}"))!;
        var oldClientDraft = Draft(current);
        oldClientDraft.Workouts![0].Exercises![0].CatalogExerciseId = null;
        oldClientDraft.Workouts[0].Exercises![0].DurationSeconds = null;
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"{Programs}/{created.Id}", oldClientDraft)).StatusCode);

        var replacement = Draft(current);
        replacement.Workouts![0].Exercises![0].CatalogExerciseId = "side-plank";
        var replacementResponse = await owner.PutAsJsonAsync($"{Programs}/{created.Id}", replacement);
        Assert.Equal(HttpStatusCode.OK, replacementResponse.StatusCode);
        var replaced = (await replacementResponse.Content.ReadFromJsonAsync<ProgramResponse>())!.Workouts[0].Exercises[0];
        Assert.Equal("side-plank", replaced.CatalogExerciseId);
        Assert.NotEqual(timed.Id, replaced.Id);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(completionPath, Completion(workout))).StatusCode);
        completion.Exercises[0].DurationSeconds = 86;
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(completionPath, completion)).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
        var completedId = await db.CompletedWorkouts.Select(item => item.Id).SingleAsync();
        var historyPath = $"/api/strength/completions/{completedId}";
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(historyPath)).StatusCode);
        var history = await owner.GetFromJsonAsync<CompletedWorkoutResponse>(historyPath);
        Assert.Equal("plank", history!.Exercises[0].CatalogExerciseId);
        Assert.Equal(86, history.Exercises[0].DurationSeconds);

        async Task<ProgramResponse> CreateCatalogProgram(SaveProgramRequest request)
        {
            var response = await owner.PostAsJsonAsync(Programs, request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ProgramResponse>())!;
        }
    }

    [Fact]
    public async Task ActiveSubstitutionPersistsTheCatalogExerciseAndKeepsTheTemplateAndHistory()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        using var other = await Login(factory);
        var program = await Create(owner);
        var workout = program.Workouts[0];
        var original = workout.Exercises[0];
        var path = $"{Programs}/{program.Id}/workouts/{workout.Id}/complete";
        var previous = Completion(workout);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(path, previous)).StatusCode);

        var changed = Completion(workout);
        var selected = changed.Exercises![0];
        selected.ReplacementCatalogExerciseId = "unknown-exercise";
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(path, changed)).StatusCode);
        selected.ReplacementCatalogExerciseId = "plank";
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(path, changed)).StatusCode);
        selected.Name = "Client-provided name is ignored";
        selected.Weight = 0;
        selected.Sets = 3;
        selected.Repetitions = 1;
        selected.DurationSeconds = 42;
        selected.Note = "Ny kommentar";
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(path, changed)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(path, changed)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(path, changed)).StatusCode);
        selected.ReplacementCatalogExerciseId = null;
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path, changed)).StatusCode);
        selected.ReplacementCatalogExerciseId = "side-plank";
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path, changed)).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
        var rows = await db.CompletedWorkouts.AsNoTracking().Include(item => item.Exercises).ToArrayAsync();
        Assert.Equal(2, rows.Length);
        var prior = rows.Single(item => item.CompletionId == previous.CompletionId).Exercises.Single(item => item.Position == 0);
        Assert.Equal(original.Name, prior.Name);
        Assert.False(prior.WasSubstituted);
        var completion = rows.Single(item => item.CompletionId == changed.CompletionId);
        var replacement = completion.Exercises.Single(item => item.Position == 0);
        Assert.Equal(original.Id, replacement.ProgramExerciseId);
        Assert.True(replacement.WasSubstituted);
        Assert.Equal("plank", replacement.CatalogExerciseId);
        Assert.Equal("Plank", replacement.Name);
        Assert.Equal(42, replacement.DurationSeconds);
        Assert.Equal("Ny kommentar", replacement.Note);
        var history = await owner.GetFromJsonAsync<CompletedWorkoutResponse>($"/api/strength/completions/{completion.Id}");
        Assert.Equal("Plank", history!.Exercises[0].Name);
        var planned = await owner.GetFromJsonAsync<PlannedWorkoutResponse>($"{Programs}/{program.Id}/workouts/{workout.Id}");
        Assert.Equal(original.Name, planned!.Exercises[0].Name);
        Assert.Equal(original.Weight, planned.Exercises[0].PreviousWeight);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Programs}/{program.Id}?version={program.Version}")).StatusCode);
        selected.ReplacementCatalogExerciseId = "plank";
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(path, changed)).StatusCode);
    }

    [Fact]
    public async Task CatalogHistoryUsesOnlyTheOwnersLatestCompletedMeasurementAcrossPrograms()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        using var other = await Login(factory);
        var draft = new SaveProgramRequest
        {
            Name = "Styrkepas",
            Workouts =
            [
                new WorkoutRequest
                {
                    Name = "Pas",
                    Exercises =
                    [
                        new ExerciseRequest { CatalogExerciseId = "squat", Weight = 35 },
                        new ExerciseRequest { CatalogExerciseId = "plank", DurationSeconds = 45, Repetitions = 1 },
                        new ExerciseRequest { Name = "Squat", Weight = 10 }
                    ]
                }
            ]
        };
        var first = await Create(owner, draft);
        var second = await Create(owner, draft);
        var foreign = await Create(other, draft);
        var secondWorkout = Assert.Single(second.Workouts);
        var activePath = $"{Programs}/{second.Id}/workouts/{secondWorkout.Id}";

        await Complete(owner, first, 17.5m, 60);
        await Complete(owner, first, 25.5m, 86);
        await Complete(owner, first, 50m, 100, isCompleted: false);
        await Complete(other, foreign, 90m, 150);

        var active = await owner.GetFromJsonAsync<PlannedWorkoutResponse>(activePath);
        Assert.NotNull(active);
        var squat = Assert.Single(active.Exercises, exercise => exercise.CatalogExerciseId == "squat");
        Assert.Equal(35m, squat.Weight);
        Assert.Equal(25.5m, squat.PreviousWeight);
        Assert.Equal(2, squat.PreviousSets);
        Assert.Equal(15, squat.PreviousRepetitions);
        Assert.Null(squat.PreviousDurationSeconds);
        var plank = Assert.Single(active.Exercises, exercise => exercise.CatalogExerciseId == "plank");
        Assert.Equal(86, plank.PreviousDurationSeconds);
        Assert.Equal(2, plank.PreviousSets);
        Assert.Null(plank.PreviousWeight);
        Assert.Null(plank.PreviousRepetitions);
        Assert.Null(Assert.Single(active.Exercises, exercise => exercise.CatalogExerciseId is null).PreviousWeight);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(activePath)).StatusCode);

        async Task Complete(HttpClient client, ProgramResponse program, decimal weight, int duration, bool isCompleted = true)
        {
            var workout = program.Workouts[0];
            var completion = Completion(workout);
            var exercises = completion.Exercises!;
            exercises[0].Weight = weight;
            exercises[0].Sets = 2;
            exercises[0].Repetitions = 15;
            exercises[0].IsCompleted = isCompleted;
            exercises[1].DurationSeconds = duration;
            exercises[1].Sets = 2;
            exercises[1].IsCompleted = isCompleted;
            exercises[2].IsCompleted = true;
            var response = await client.PostAsJsonAsync($"{Programs}/{program.Id}/workouts/{workout.Id}/complete", completion);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
    }

    [Fact]
    public async Task ProgressionUsesOwnerSnapshotsAndCopenhagenDaysAcrossPrograms()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        using var other = await Login(factory);
        var draft = new SaveProgramRequest
        {
            Name = "Progression",
            Workouts =
            [
                new WorkoutRequest
                {
                    Name = "Styrkepas",
                    Exercises =
                    [
                        new ExerciseRequest { CatalogExerciseId = "squat", Weight = 30 },
                        new ExerciseRequest { CatalogExerciseId = "plank", DurationSeconds = 45, Repetitions = 1 },
                        new ExerciseRequest { Name = "Squat", Weight = 10 }
                    ]
                }
            ]
        };
        var first = await Create(owner, draft);
        var second = await Create(owner, draft);
        var foreign = await Create(other, draft);
        const string path = "/api/strength/progression?days=";
        const string frequencyPath = "/api/strength/progression/frequency?days=";
        Assert.Empty((await owner.GetFromJsonAsync<StrengthExerciseProgressionResponse[]>(path + 30))!);
        Assert.All((await owner.GetFromJsonAsync<StrengthWorkoutFrequencyWeekResponse[]>(frequencyPath + 30))!,
            week => Assert.Equal(0, week.Workouts));

        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var firstDay = today.AddDays(-29);
        var boundary = TimeZoneInfo.ConvertTimeToUtc(firstDay.ToDateTime(TimeOnly.MinValue), zone);
        await Complete(owner, first, 22.5m, 8, 62, boundary);
        await Complete(owner, second, 30m, 6, 75, boundary.AddHours(2));
        var laterDay = firstDay.AddDays(3);
        await Complete(owner, second, 35m, 7, 82,
            TimeZoneInfo.ConvertTimeToUtc(laterDay.ToDateTime(new TimeOnly(12, 0)), zone));
        await Complete(owner, first, 42m, 9, 90, boundary.AddSeconds(-1));
        await Complete(owner, first, 125m, 21, 300, boundary.AddHours(3), performed: false);
        await Complete(other, foreign, 300m, 22, 240, boundary.AddHours(3));
        await Complete(owner, second, 400m, 25, 270, DateTime.UtcNow.AddHours(1));
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.DeleteAsync($"{Programs}/{first.Id}?version={first.Version}")).StatusCode);

        var recent = (await owner.GetFromJsonAsync<StrengthExerciseProgressionResponse[]>(path + 30))!;
        var squat = Assert.Single(recent, exercise => exercise.Key == "catalog:squat:weight");
        Assert.Equal("squat", squat.CatalogExerciseId);
        Assert.Equal(new StrengthProgressionDayResponse(firstDay, 30m, 8, 720m, null), squat.Days[0]);
        Assert.Equal(new StrengthProgressionDayResponse(firstDay.AddDays(3), 35m, 7, 490m, null), squat.Days[1]);
        Assert.Equal(2, squat.Days.Count);
        var plank = Assert.Single(recent, exercise => exercise.IsTimed);
        Assert.Equal(new StrengthProgressionDayResponse(firstDay, null, null, null, 75), plank.Days[0]);
        Assert.Equal(new StrengthProgressionDayResponse(firstDay.AddDays(3), null, null, null, 82), plank.Days[1]);
        var manual = recent.Where(exercise => exercise.Key.StartsWith("manual:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, manual.Length);
        Assert.Equal([1, 2], manual.Select(exercise => exercise.Days.Count).Order());
        Assert.All(manual, exercise => Assert.Null(exercise.CatalogExerciseId));

        var earlier = (await owner.GetFromJsonAsync<StrengthExerciseProgressionResponse[]>(path + 90))!
            .Single(exercise => exercise.Key == squat.Key);
        Assert.Equal(new StrengthProgressionDayResponse(firstDay.AddDays(-1), 42m, 9, 756m, null), earlier.Days[0]);
        Assert.Equal(3, earlier.Days.Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync(path + 366)).StatusCode);

        var weeks = (await owner.GetFromJsonAsync<StrengthWorkoutFrequencyWeekResponse[]>(frequencyPath + 30))!;
        Assert.Equal(firstDay, weeks[0].From);
        Assert.Equal(today, weeks[^1].Through);
        Assert.Equal(30, weeks.Sum(week => week.Through.DayNumber - week.From.DayNumber + 1));
        Assert.All(weeks.Skip(1), week => Assert.Equal(DayOfWeek.Monday, week.From.DayOfWeek));
        Assert.All(weeks, week => Assert.Equal((week == weeks[0] ? 3 : 0) +
            (week.From <= laterDay && laterDay <= week.Through ? 1 : 0), week.Workouts));
        Assert.Equal(5, (await owner.GetFromJsonAsync<StrengthWorkoutFrequencyWeekResponse[]>(frequencyPath + 90))!
            .Sum(week => week.Workouts));
        Assert.Equal(1, (await other.GetFromJsonAsync<StrengthWorkoutFrequencyWeekResponse[]>(frequencyPath + 30))!
            .Sum(week => week.Workouts));
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync(frequencyPath + 366)).StatusCode);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(frequencyPath + 30)).StatusCode);

        async Task Complete(HttpClient client, ProgramResponse program, decimal weight, int repetitions, int duration,
            DateTime completedAt, bool performed = true)
        {
            var workout = program.Workouts[0];
            var input = Completion(workout);
            var exercises = input.Exercises!;
            exercises[0].Weight = weight;
            exercises[0].Sets = 2;
            exercises[0].Repetitions = repetitions;
            exercises[0].IsCompleted = performed;
            exercises[1].DurationSeconds = duration;
            exercises[1].IsCompleted = performed;
            exercises[2].IsCompleted = performed;
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(
                $"{Programs}/{program.Id}/workouts/{workout.Id}/complete", input)).StatusCode);

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
            var saved = await db.CompletedWorkouts.SingleAsync(item => item.CompletionId == input.CompletionId);
            saved.CompletedAt = completedAt;
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task MilestonesUseLifetimeOwnerHistoryAndAwardEachBadgeOnItsFirstQualifyingDay()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        using var other = await Login(factory);
        var draft = new SaveProgramRequest
        {
            Name = "Milepæle",
            Workouts =
            [
                new WorkoutRequest
                {
                    Name = "Styrkepas",
                    Exercises =
                    [
                        new ExerciseRequest { CatalogExerciseId = "squat", Weight = 20 },
                        new ExerciseRequest { CatalogExerciseId = "plank", DurationSeconds = 45, Repetitions = 1 }
                    ]
                }
            ]
        };
        var first = await Create(owner, draft);
        var second = await Create(owner, draft);
        var foreign = await Create(other, draft);
        var firstDay = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-410);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        const string endpoint = "/api/strength/milestones";
        var empty = new StrengthMilestonesResponse(0, 1000, null, false, null) { Streak = new(0, 0, 3, null) };

        await Complete(other, foreign, firstDay, 100m, 10, 90);
        using var emptyResponse = await owner.GetAsync(endpoint);
        Assert.Equal(HttpStatusCode.OK, emptyResponse.StatusCode);
        Assert.True(emptyResponse.Headers.CacheControl?.NoStore);
        Assert.Equal(empty, await emptyResponse.Content.ReadFromJsonAsync<StrengthMilestonesResponse>());
        await Complete(owner, first, firstDay, 20m, 10, 45);
        await Complete(owner, second, firstDay, 30m, 5, 50);
        Assert.Equal(new(700m, 1000, null, true, null) { Streak = new(0, 1, 3, null) },
            await owner.GetFromJsonAsync<StrengthMilestonesResponse>(endpoint));

        var volumeDate = firstDay.AddDays(1);
        await Complete(owner, second, volumeDate, 30m, 5, 50, retry: true);
        Assert.Equal(new(1000m, 1000, volumeDate, true, null) { Streak = new(0, 2, 3, null) },
            await owner.GetFromJsonAsync<StrengthMilestonesResponse>(endpoint));

        var recordDate = firstDay.AddDays(2);
        await Complete(owner, second, recordDate, 27.5m, 4, 55);
        await Complete(owner, second, firstDay.AddDays(3), 35m, 4, 65);
        await Complete(owner, second, firstDay.AddDays(1), 100m, 10, 120, performed: false);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Programs}/{first.Id}?version={first.Version}")).StatusCode);
        Assert.Equal(new(1500m, 1000, volumeDate, true, recordDate) { Streak = new(0, 4, 3, recordDate) },
            await owner.GetFromJsonAsync<StrengthMilestonesResponse>(endpoint));
        Assert.Equal(new(2000m, 1000, firstDay, true, null) { Streak = new(0, 1, 3, null) },
            await other.GetFromJsonAsync<StrengthMilestonesResponse>(endpoint));
        await Complete(other, foreign, volumeDate, 110m, 10, 90);
        Assert.Equal(new(4200m, 1000, firstDay, true, volumeDate) { Streak = new(0, 2, 3, null) },
            await other.GetFromJsonAsync<StrengthMilestonesResponse>(endpoint));
        Assert.Equal(new(1500m, 1000, volumeDate, true, recordDate) { Streak = new(0, 4, 3, recordDate) },
            await owner.GetFromJsonAsync<StrengthMilestonesResponse>(endpoint));

        async Task Complete(HttpClient client, ProgramResponse program, DateOnly day, decimal weight,
            int repetitions, int duration, bool performed = true, bool retry = false)
        {
            var workout = Assert.Single(program.Workouts);
            var input = Completion(workout);
            var measurements = input.Exercises!;
            measurements[0].Weight = weight;
            measurements[0].Sets = 2;
            measurements[0].Repetitions = repetitions;
            measurements[0].IsCompleted = performed;
            measurements[1].DurationSeconds = duration;
            measurements[1].IsCompleted = performed;
            var url = $"{Programs}/{program.Id}/workouts/{workout.Id}/complete";
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(url, input)).StatusCode);

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
            var saved = await db.CompletedWorkouts.SingleAsync(item => item.CompletionId == input.CompletionId);
            saved.CompletedAt = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone);
            await db.SaveChangesAsync();
            if (retry)
            {
                Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(url, input)).StatusCode);
            }
        }
    }

    [Fact]
    public async Task DailyStreakUsesDistinctCopenhagenDaysAndRecalculatesFromSavedExercises()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        using var other = await Login(factory);
        using var anonymous = factory.CreateClient();
        const string endpoint = "/api/strength/milestones";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(endpoint)).StatusCode);

        var program = await Create(owner);
        var foreign = await Create(other);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, zone));
        var yesterday = today.AddDays(-1);
        var twoDaysAgo = Midnight(today.AddDays(-2));

        await Complete(owner, program, twoDaysAgo.AddSeconds(-1));
        await Complete(owner, program, twoDaysAgo, retry: true);
        await Complete(owner, program, twoDaysAgo.AddHours(4));
        await Complete(owner, program, Midnight(yesterday), performed: false);
        await Complete(other, foreign, Midnight(yesterday));
        await Complete(owner, program, now.AddHours(1));
        Assert.Equal(new StrengthStreakResponse(0, 2, 3, null), await Streak(owner));
        Assert.Equal(new StrengthStreakResponse(1, 1, 3, null), await Streak(other));

        var yesterdayWorkout = await Complete(owner, program, Midnight(yesterday));
        Assert.Equal(new StrengthStreakResponse(3, 3, 3, yesterday), await Streak(owner));
        await Complete(owner, program, Midnight(today));
        Assert.Equal(new StrengthStreakResponse(4, 4, 3, yesterday), await Streak(owner));
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.DeleteAsync($"{Programs}/{program.Id}?version={program.Version}")).StatusCode);
        Assert.Equal(new StrengthStreakResponse(4, 4, 3, yesterday), await Streak(owner));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
        db.CompletedWorkouts.Remove(await db.CompletedWorkouts.SingleAsync(item => item.CompletionId == yesterdayWorkout));
        await db.SaveChangesAsync();
        Assert.Equal(new StrengthStreakResponse(1, 2, 3, null), await Streak(owner));

        DateTime Midnight(DateOnly date) => TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone);

        async Task<StrengthStreakResponse?> Streak(HttpClient client) =>
            (await client.GetFromJsonAsync<StrengthMilestonesResponse>(endpoint))?.Streak;

        async Task<Guid> Complete(HttpClient client, ProgramResponse template, DateTime at, bool performed = true, bool retry = false)
        {
            var workout = template.Workouts[0];
            var request = Completion(workout);
            foreach (var exercise in request.Exercises!)
            {
                exercise.IsCompleted = performed;
            }
            var url = $"{Programs}/{template.Id}/workouts/{workout.Id}/complete";
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(url, request)).StatusCode);
            await using var updateScope = factory.Services.CreateAsyncScope();
            var updateDb = updateScope.ServiceProvider.GetRequiredService<FitnessDbContext>();
            var saved = await updateDb.CompletedWorkouts.SingleAsync(item => item.CompletionId == request.CompletionId);
            saved.CompletedAt = at;
            await updateDb.SaveChangesAsync();
            if (retry)
            {
                Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(url, request)).StatusCode);
            }
            return request.CompletionId;
        }
    }

    [Fact]
    public async Task ProgramPersistsMultipleOrderedWorkoutsWithExerciseNotes()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var client = await Login(factory);

        var created = await Create(client);
        Assert.Equal("4 day split", created.Name);
        Assert.Equal(["Ben", "Ryg"], created.Workouts.Select(workout => workout.Name));
        Assert.Equal(["Squat", "Lunges"], created.Workouts[0].Exercises.Select(exercise => exercise.Name));
        Assert.Equal("Kontrolleret tempo", created.Workouts[0].Exercises[0].Note);

        var draft = Draft(created);
        draft.Workouts!.Reverse();
        draft.Workouts[1].Exercises!.Reverse();
        draft.Workouts[0].Exercises!.Add(new ExerciseRequest { Name = "Cable row", Weight = 45, Sets = 3, Repetitions = 12, Note = "Langsomt træk" });
        var response = await client.PutAsJsonAsync($"{Programs}/{created.Id}", draft);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<ProgramResponse>())!;
        Assert.Equal(["Ryg", "Ben"], updated.Workouts.Select(workout => workout.Name));
        Assert.Equal(["Lunges", "Squat"], updated.Workouts[1].Exercises.Select(exercise => exercise.Name));
        Assert.Equal("Langsomt træk", updated.Workouts[0].Exercises[2].Note);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
        Assert.Equal(2, await db.ProgramWorkouts.CountAsync());
        Assert.Equal(5, await db.ProgramExercises.CountAsync());
    }

    [Fact]
    public async Task NextCalendarActivityFindsTheNextWeeklyWorkoutWhenTheFirstOneWasMovedLater()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        var program = await Create(owner);
        var workout = program.Workouts[0];
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen")).DateTime);
        var firstDate = today.AddDays(1);
        var schedule = Week();
        var index = schedule.FindIndex(entry => entry.DayOfWeek == firstDate.DayOfWeek);
        schedule[index] = new ScheduleEntryRequest(firstDate.DayOfWeek, workout.Id);
        using var scheduled = await owner.PutAsJsonAsync($"{Programs}/{program.Id}/schedule",
            new ScheduleResponse(program.Version, schedule));
        Assert.Equal(HttpStatusCode.NoContent, scheduled.StatusCode);

        using var moved = await owner.PutAsJsonAsync($"/api/calendar/strength/{program.Id}/workouts/{workout.Id}/move",
            new MoveCalendarOccurrenceRequest(firstDate, firstDate.AddDays(10)));
        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        var next = (await owner.GetFromJsonAsync<NextCalendarActivityResponse>("/api/calendar/next"))?.Activity;
        Assert.NotNull(next);
        Assert.Equal(firstDate.AddDays(7), next.Date);
        Assert.Equal(CalendarActivityType.Strength, next.Type);
        Assert.Equal(workout.Id, next.StrengthWorkoutId);
        Assert.Equal(workout.Name, next.Title);
    }

    [Fact]
    public async Task ScheduleAndCompletedWorkoutAreOwnedAndPersisted()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        using var other = await Login(factory);
        var program = await Create(owner);
        var legs = program.Workouts[0];

        var schedule = Week();
        schedule[0] = new ScheduleEntryRequest(DayOfWeek.Monday, legs.Id);
        var invalidDays = Week();
        invalidDays[0] = new ScheduleEntryRequest((DayOfWeek)7, legs.Id);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"{Programs}/{program.Id}/schedule", new ScheduleResponse(program.Version, invalidDays))).StatusCode);
        var nullEntry = Week();
        nullEntry[1] = null!;
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"{Programs}/{program.Id}/schedule", new ScheduleResponse(program.Version, nullEntry))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync($"{Programs}/{program.Id}/schedule", new ScheduleResponse(program.Version, schedule))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Programs}/{program.Id}/schedule")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"{Programs}/{program.Id}/workouts/{legs.Id}/complete", Completion(legs))).StatusCode);

        var completion = Completion(legs);
        completion.Exercises![0].Name = "Forkert navn fra klienten";
        var complete = await owner.PostAsJsonAsync($"{Programs}/{program.Id}/workouts/{legs.Id}/complete", completion);
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"{Programs}/{program.Id}/workouts/{legs.Id}/complete", completion)).StatusCode);
        var conflictingRetry = Completion(legs);
        conflictingRetry.CompletionId = completion.CompletionId;
        conflictingRetry.Exercises![0].Weight += 2.5m;
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"{Programs}/{program.Id}/workouts/{legs.Id}/complete", conflictingRetry)).StatusCode);
        using var scope = factory.Services.CreateScope();
        var history = await scope.ServiceProvider.GetRequiredService<FitnessDbContext>().CompletedWorkouts.Include(item => item.Exercises).SingleAsync();
        Assert.Equal(legs.Name, history.WorkoutName);
        Assert.Equal(legs.Exercises.Count, history.Exercises.Count);
        Assert.Contains(history.Exercises, exercise => exercise.Name == "Squat" && exercise.IsCompleted);
        Assert.DoesNotContain(history.Exercises, exercise => exercise.Name == "Forkert navn fra klienten");
        var active = (await owner.GetFromJsonAsync<PlannedWorkoutResponse>($"{Programs}/{program.Id}/workouts/{legs.Id}"))!;
        Assert.Equal(legs.Exercises[0].Weight, active.Exercises[0].PreviousWeight);
        Assert.Equal(legs.Exercises[0].Sets, active.Exercises[0].PreviousSets);

        var skipped = Completion(legs);
        skipped.Exercises![0].IsCompleted = false;
        skipped.Exercises[0].Weight += 2.5m;
        skipped.Exercises[1].IsCompleted = true;
        skipped.Exercises[1].Weight += 2.5m;
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"{Programs}/{program.Id}/workouts/{legs.Id}/complete", skipped)).StatusCode);
        var afterSkipped = (await owner.GetFromJsonAsync<PlannedWorkoutResponse>($"{Programs}/{program.Id}/workouts/{legs.Id}"))!;
        Assert.Equal(legs.Exercises[0].Weight, afterSkipped.Exercises[0].PreviousWeight);
        Assert.Equal(legs.Exercises[1].Weight + 2.5m, afterSkipped.Exercises[1].PreviousWeight);
    }

    [Fact]
    public async Task WorkoutCommentsArePrivateSnapshotsAndPartOfCompletionRetries()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await Login(factory);
        using var other = await Login(factory, AuthenticationConstants.AdminRole);
        var program = await Create(owner);
        var workout = program.Workouts[0];
        var workoutPath = $"{Programs}/{program.Id}/workouts/{workout.Id}";
        var completionPath = $"{workoutPath}/complete";
        const string editedNote = "To minutters pause\nRolig sidste gentagelse";
        var addedNote = new string('a', StrengthRules.MaxNoteLength);
        var request = Completion(workout);
        var exercises = request.Exercises!;
        exercises[0].Note = new string('a', StrengthRules.MaxNoteLength + 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(completionPath, request)).StatusCode);

        exercises[0].Note = $"  {editedNote}  ";
        exercises[1].Note = addedNote;
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(completionPath, request)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(completionPath, request)).StatusCode);
        exercises[0].Note = editedNote;
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(completionPath, request)).StatusCode);
        exercises[0].Note = "En anden kommentar";
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(completionPath, request)).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FitnessDbContext>();
        var historyId = await db.CompletedWorkouts.Select(item => item.Id).SingleAsync();
        var historyPath = $"/api/strength/completions/{historyId}";
        using var historyResponse = await owner.GetAsync(historyPath);
        Assert.True(historyResponse.Headers.CacheControl?.NoStore);
        var history = await historyResponse.Content.ReadFromJsonAsync<CompletedWorkoutResponse>();
        Assert.NotNull(history);
        Assert.Equal(editedNote, history.Exercises[0].Note);
        Assert.Equal(addedNote, history.Exercises[1].Note);
        Assert.False(history.Exercises[1].IsCompleted);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(historyPath)).StatusCode);

        var nextWorkout = await owner.GetFromJsonAsync<PlannedWorkoutResponse>(workoutPath);
        Assert.NotNull(nextWorkout);
        Assert.Equal(workout.Exercises[0].Note, nextWorkout.Exercises[0].Note);
        Assert.Null(nextWorkout.Exercises[1].Note);

        var another = Completion(workout);
        another.Exercises![0].Note = "  ";
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(completionPath, another)).StatusCode);
        another.Exercises[0].Note = null;
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(completionPath, another)).StatusCode);
        var anotherId = await db.CompletedWorkouts.Where(item => item.CompletionId == another.CompletionId)
            .Select(item => item.Id).SingleAsync();
        var anotherHistory = await owner.GetFromJsonAsync<CompletedWorkoutResponse>($"/api/strength/completions/{anotherId}");
        Assert.NotNull(anotherHistory);
        Assert.All(anotherHistory.Exercises, exercise => Assert.Null(exercise.Note));

        var draft = Draft(program);
        draft.Workouts![0].Exercises![0].Note = "Ny programkommentar";
        var updated = await owner.PutAsJsonAsync($"{Programs}/{program.Id}", draft);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedProgram = (await updated.Content.ReadFromJsonAsync<ProgramResponse>())!;
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.DeleteAsync($"{Programs}/{program.Id}?version={updatedProgram.Version}")).StatusCode);
        exercises[0].Note = editedNote;
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync(completionPath, request)).StatusCode);
        var afterDeletion = await owner.GetFromJsonAsync<CompletedWorkoutResponse>(historyPath);
        Assert.NotNull(afterDeletion);
        Assert.Equal(editedNote, afterDeletion.Exercises[0].Note);

        var rollback = await Assert.ThrowsAsync<SqliteException>(
            () => db.GetService<IMigrator>().MigrateAsync(StrengthExercisePhotosMigration));
        Assert.Contains("NoCompletedStrengthExerciseNotes", rollback.Message);
    }

    [Theory]
    [InlineData("empty-program")]
    [InlineData("empty-workout")]
    [InlineData("bad-exercise")]
    [InlineData("long-note")]
    [InlineData("too-many-workouts")]
    public async Task InvalidAggregateIsRejectedWithoutChangingTheProgram(string scenario)
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var client = await Login(factory);
        var original = await Create(client);
        var draft = Draft(original);
        switch (scenario)
        {
            case "empty-program": draft.Name = " "; break;
            case "empty-workout": draft.Workouts![0].Name = " "; break;
            case "bad-exercise": draft.Workouts![0].Exercises![0].Sets = 0; break;
            case "long-note": draft.Workouts![0].Exercises![0].Note = new string('x', 251); break;
            case "too-many-workouts": draft.Workouts = Enumerable.Range(0, 13).Select(index => new WorkoutRequest { Name = $"Træning {index}", Exercises = [] }).ToList(); break;
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Programs}/{original.Id}", draft)).StatusCode);
        var after = (await client.GetFromJsonAsync<ProgramResponse>($"{Programs}/{original.Id}"))!;
        Assert.Equal(original.Version, after.Version);
        Assert.Equal(original.Workouts.Select(item => item.Id), after.Workouts.Select(item => item.Id));
    }

    [Fact]
    public async Task ForeignAndDuplicateNestedIdsAndStaleWritesAreRejected()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var client = await Login(factory);
        var program = await Create(client);
        var duplicate = Draft(program);
        duplicate.Workouts!.Add(Copy(program.Workouts[0]));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Programs}/{program.Id}", duplicate)).StatusCode);
        var foreign = Draft(program);
        foreign.Workouts![0].Exercises!.Add(new ExerciseRequest { Id = Guid.NewGuid(), Name = "Fremmed", Weight = 1, Sets = 1, Repetitions = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Programs}/{program.Id}", foreign)).StatusCode);
        var update = Draft(program); update.Name = "Opdateret";
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Programs}/{program.Id}", update)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Programs}/{program.Id}", Draft(program))).StatusCode);
    }

    [Theory]
    [InlineData("anonymous")]
    [InlineData("pending")]
    [InlineData("rejected")]
    [InlineData("revoked")]
    public async Task AllStrengthEndpointsRequireAnApprovedLiveSession(string state)
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        using var client = factory.CreateHttpsClient();
        var login = (await (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = user.Email!, Password = factory.ValidPassword })).Content.ReadFromJsonAsync<LoginResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        var program = await Create(client);
        if (state == "anonymous") client.DefaultRequestHeaders.Authorization = null;
        if (state == "pending") await factory.SetApprovalStatusAsync(user.Id, AccountApprovalStatus.Pending);
        if (state == "rejected") await factory.SetApprovalStatusAsync(user.Id, AccountApprovalStatus.Rejected);
        if (state == "revoked") await client.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/strength/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/strength/exercises")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/strength/progression?days=90")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/strength/milestones")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{Programs}/{program.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{Programs}/{program.Id}/exercises/{program.Workouts[0].Exercises[0].Id}/photo")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync($"{Programs}/{program.Id}/schedule", new ScheduleResponse(program.Version, Week()))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync($"{Programs}/{program.Id}/workouts/{program.Workouts[0].Id}/complete", Completion(program.Workouts[0]))).StatusCode);
    }

    private static async Task<HttpClient> Login(AuthWebApplicationFactory factory, string role = AuthenticationConstants.UserRole)
    {
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved, role);
        var client = factory.CreateHttpsClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = user.Email!, Password = factory.ValidPassword });
        var login = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }

    private static async Task<ProgramResponse> Create(HttpClient client, SaveProgramRequest? draft = null)
    {
        var response = await client.PostAsJsonAsync(Programs, draft ?? Valid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProgramResponse>())!;
    }

    private static SaveProgramRequest Valid() => new()
    {
        Name = "  4 day split  ",
        Workouts =
        [
            new WorkoutRequest { Name = "Ben", Exercises = [new ExerciseRequest { Name = "Squat", Weight = 82.5m, Sets = 4, Repetitions = 8, Note = "Kontrolleret tempo" }, new ExerciseRequest { Name = "Lunges", Weight = 20m, Sets = 3, Repetitions = 10 }] },
            new WorkoutRequest { Name = "Ryg", Exercises = [new ExerciseRequest { Name = "Dødløft", Weight = 100m, Sets = 4, Repetitions = 6 }, new ExerciseRequest { Name = "Bent over row", Weight = 50m, Sets = 3, Repetitions = 10 }] }
        ]
    };

    private static SaveProgramRequest Draft(ProgramResponse program) => new() { Name = program.Name, Version = program.Version, Workouts = program.Workouts.Select(Copy).ToList() };
    private static WorkoutRequest Copy(WorkoutResponse source) => new() { Id = source.Id, Name = source.Name, Exercises = source.Exercises.Select(item => new ExerciseRequest { Id = item.Id, Name = item.Name, Weight = item.Weight, Sets = item.Sets, Repetitions = item.Repetitions, Note = item.Note, CatalogExerciseId = item.CatalogExerciseId, DurationSeconds = item.DurationSeconds }).ToList() };
    private static List<ScheduleEntryRequest> Week() => [new(DayOfWeek.Monday, null), new(DayOfWeek.Tuesday, null), new(DayOfWeek.Wednesday, null), new(DayOfWeek.Thursday, null), new(DayOfWeek.Friday, null), new(DayOfWeek.Saturday, null), new(DayOfWeek.Sunday, null)];
    private static CompleteWorkoutRequest Completion(WorkoutResponse workout) => new() { CompletionId = Guid.NewGuid(), Exercises = workout.Exercises.Select((exercise, index) => new CompletedExerciseRequest { ProgramExerciseId = exercise.Id, Name = exercise.Name, Weight = exercise.Weight, Sets = exercise.Sets, Repetitions = exercise.Repetitions, IsCompleted = index == 0, DurationSeconds = exercise.DurationSeconds }).ToList() };
}
