using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FitnessApp.Application.Strength;
using FitnessApp.Contracts.Progression;
using FitnessApp.Contracts.Strength;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FitnessApp.Server.Strength;

internal static class StrengthProgramEndpoints
{
    public static void MapStrengthProgramEndpoints(this IEndpointRouteBuilder app)
    {
        // The existing JWT validator checks the persisted session and live Approved status on every request.
        var group = app.MapGroup("/api/strength").RequireAuthorization();
        group.MapGet("/exercises", async (IStrengthProgramService service, CancellationToken ct) =>
            Results.Ok((await service.GetCatalogAsync(ct)).Select(exercise => new CatalogExerciseResponse(exercise.Id,
                exercise.Name, exercise.Category, exercise.SearchAliases.Split('|'), exercise.ImageAlt, exercise.IsTimed))
                .ToArray()));
        group.MapGet("/milestones", async (ClaimsPrincipal user, IStrengthProgramService service, CancellationToken ct) =>
        {
            var milestones = await service.GetMilestonesAsync(Owner(user), ct);
            return Results.Ok(new StrengthMilestonesResponse(milestones.TotalVolumeKg, milestones.VolumeGoalKg,
                milestones.VolumeEarnedOn, milestones.HasRecordBaseline, milestones.RecordEarnedOn)
            {
                Streak = new StrengthStreakResponse(milestones.Streak.CurrentDays, milestones.Streak.LongestDays,
                    milestones.Streak.GoalDays, milestones.Streak.EarnedOn)
            });
        });
        group.MapGet("/progression", async (int days, ClaimsPrincipal user, IStrengthProgramService service,
            CancellationToken ct) =>
        {
            if (days is not (30 or 90 or 365))
            {
                return Results.BadRequest();
            }

            var progression = await service.GetProgressionAsync(Owner(user), days, ct);
            return Results.Ok(progression.Select(exercise => new StrengthExerciseProgressionResponse(exercise.Key,
                exercise.Name, exercise.IsTimed, exercise.Days.Select(day => new StrengthProgressionDayResponse(
                    day.Date, day.MaxWeight, day.MaxRepetitions, day.VolumeKg, day.MaxDurationSeconds)).ToArray())
                { CatalogExerciseId = exercise.CatalogExerciseId }).ToArray());
        });
        group.MapGet("/progression/frequency", async (int days, ClaimsPrincipal user, IStrengthProgramService service,
            CancellationToken ct) =>
        {
            if (days is not (30 or 90 or 365))
            {
                return Results.BadRequest();
            }

            var weeks = await service.GetWorkoutFrequencyAsync(Owner(user), days, ct);
            return Results.Ok(weeks.Select(week => new StrengthWorkoutFrequencyWeekResponse(week.From, week.Through,
                week.Workouts)).ToArray());
        });
        group.MapGet("/progression/year", async (int year, ClaimsPrincipal user, IStrengthProgramService service,
            CancellationToken ct) =>
        {
            if (year is < ProgressionYear.Minimum or > ProgressionYear.Maximum)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["year"] = ["Vælg et gyldigt år."] });
            }

            var summary = await service.GetYearProgressionAsync(Owner(user), year, ct);
            return Results.Ok(new StrengthYearProgressionResponse(summary.WorkoutCount,
                summary.Exercises.Select(exercise => new StrengthYearExerciseResponse(exercise.Key, exercise.Name,
                    exercise.CatalogExerciseId, exercise.IsTimed,
                    exercise.Days.Select(day => new StrengthYearMeasurementResponse(
                        day.Date, day.Weight, day.Repetitions, day.DurationSeconds)).ToArray())).ToArray()));
        });
        group.MapGet("/overview", async (ClaimsPrincipal user, IStrengthProgramService service, CancellationToken ct) =>
            Results.Ok(Map(await service.GetOverviewAsync(Owner(user), ct))));
        group.MapGet("/programs", async (ClaimsPrincipal user, IStrengthProgramService service, CancellationToken ct) =>
            Results.Ok((await service.ListAsync(Owner(user), ct)).Select(Map).ToArray()));
        group.MapPost("/programs", (SaveProgramRequest request, ClaimsPrincipal user, IStrengthProgramService service,
            CancellationToken ct) => Save(null, request, user, service, ct));
        group.MapGet("/programs/{id:guid}", async Task<Results<Ok<ProgramResponse>, NotFound<object>>>
            (Guid id, ClaimsPrincipal user, IStrengthProgramService service, CancellationToken ct) =>
            (await service.GetAsync(Owner(user), id, ct)) is { } program ? TypedResults.Ok(Map(program)) : TypedResults.NotFound(Missing()));
        group.MapGet("/programs/{id:guid}/exercises/{exerciseId:guid}/photo", async (Guid id, Guid exerciseId,
            ClaimsPrincipal user, IStrengthProgramService service, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            var image = await service.GetExercisePhotoAsync(Owner(user), id, exerciseId, ct);
            return image is null ? Results.NotFound() : Results.Bytes(image, "image/png");
        });
        group.MapPut("/programs/{id:guid}", (Guid id, SaveProgramRequest request, ClaimsPrincipal user,
            IStrengthProgramService service, CancellationToken ct) => Save(id, request, user, service, ct));
        group.MapDelete("/programs/{id:guid}", async (Guid id, Guid version, ClaimsPrincipal user,
            IStrengthProgramService service, CancellationToken ct) => Status(await service.DeleteAsync(Owner(user), id, version, ct)));
        group.MapGet("/programs/{id:guid}/schedule", async Task<Results<Ok<ScheduleResponse>, NotFound<object>>>
            (Guid id, ClaimsPrincipal user, IStrengthProgramService service, CancellationToken ct) =>
            (await service.GetScheduleAsync(Owner(user), id, ct)) is { } schedule
                ? TypedResults.Ok(new ScheduleResponse(schedule.Version,
                    schedule.Entries.Select(entry => new ScheduleEntryRequest(entry.DayOfWeek, entry.WorkoutId)).ToArray()))
                : TypedResults.NotFound(Missing()));
        group.MapPut("/programs/{id:guid}/schedule", async (Guid id, ScheduleResponse request, ClaimsPrincipal user,
            IStrengthProgramService service, CancellationToken ct) => Status(await service.SaveScheduleAsync(Owner(user), id,
                request.Version, request.Entries?.Select(entry => entry is null ? null! : new ScheduleEntryData(entry.DayOfWeek,
                    entry.WorkoutId)).ToArray(), ct)));
        group.MapGet("/programs/{programId:guid}/workouts/{workoutId:guid}", async Task<Results<Ok<PlannedWorkoutResponse>, NotFound<object>>>
            (Guid programId, Guid workoutId, ClaimsPrincipal user, IStrengthProgramService service, CancellationToken ct) =>
            (await service.GetWorkoutAsync(Owner(user), programId, workoutId, ct)) is { } workout
                ? TypedResults.Ok(Map(workout)) : TypedResults.NotFound(Missing()));
        group.MapPost("/programs/{programId:guid}/workouts/{workoutId:guid}/complete", async (Guid programId, Guid workoutId,
            CompleteWorkoutRequest request, ClaimsPrincipal user, IStrengthProgramService service, CancellationToken ct) =>
            Status(await service.CompleteWorkoutAsync(Owner(user), programId, workoutId,
                new CompletionInput(request.CompletionId, request.Exercises?.Select(exercise => exercise is null ? null! : new CompletedExerciseInput(
                    exercise.ProgramExerciseId, exercise.Name, exercise.Weight, exercise.Sets, exercise.Repetitions,
                    exercise.IsCompleted)
                    {
                        DurationSeconds = exercise.DurationSeconds,
                        Note = exercise.Note,
                        ReplacementCatalogExerciseId = exercise.ReplacementCatalogExerciseId
                    }).ToArray(),
                request.ScheduledOccurrenceDate), ct)));
        group.MapGet("/completions/{completionId:guid}", async Task<Results<Ok<CompletedWorkoutResponse>, NotFound<object>>>
            (Guid completionId, ClaimsPrincipal user, IStrengthProgramService service, CancellationToken ct) =>
            (await service.GetCompletedWorkoutAsync(Owner(user), completionId, ct)) is { } completed
                ? TypedResults.Ok(Map(completed))
                : TypedResults.NotFound(MissingCompletion()));
    }

    private static async Task<IResult> Save(Guid? id, SaveProgramRequest request, ClaimsPrincipal user,
        IStrengthProgramService service, CancellationToken ct)
    {
        var result = await service.SaveAsync(Owner(user), id, new ProgramInput(request.Name, request.Version,
            request.Workouts?.Select(workout => workout is null ? null! : new WorkoutInput(workout.Id, workout.Name,
                workout.Exercises?.Select(exercise => exercise is null ? null! : new ExerciseInput(exercise.Id,
                    exercise.Name, exercise.Weight, exercise.Sets, exercise.Repetitions, exercise.Note)
                {
                    CatalogExerciseId = exercise.CatalogExerciseId,
                    DurationSeconds = exercise.DurationSeconds,
                    PhotoChange = exercise.PhotoChange
                }).ToArray())).ToArray()), ct);
        return result.Status == ProgramStatus.Saved
            ? id is null ? Results.Created($"/api/strength/programs/{result.Program!.Id}", Map(result.Program)) : Results.Ok(Map(result.Program!))
            : Status(result.Status);
    }

    private static IResult Status(ProgramStatus status) => status switch
    {
        ProgramStatus.Saved => Results.NoContent(),
        ProgramStatus.NotFound => Results.NotFound(Missing()),
        ProgramStatus.Conflict => Results.Conflict(new
        {
            title = "Programmet er ændret i en anden fane. Genindlæs for at se den nyeste version."
        }),
        ProgramStatus.InvalidPhoto => Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["PhotoChange"] = ["Billedet er ugyldigt, eller de nye billeder fylder for meget til at blive gemt på én gang."]
        }, statusCode: StatusCodes.Status422UnprocessableEntity),
        _ => Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["Program"] = ["Angiv et programnavn, gyldige træninger og gyldige øvelser. Kontrollér navn, vægt, sæt og gentagelser."]
        })
    };

    private static object Missing() => new { title = "Programmet eller træningen blev ikke fundet." };

    private static object MissingCompletion() => new { title = "Den gennemførte træning blev ikke fundet." };

    private static string Owner(ClaimsPrincipal user) => user.FindFirstValue(JwtRegisteredClaimNames.Sub)!;

    private static StrengthOverviewResponse Map(StrengthOverviewData overview) => new(overview.Programs.Select(Map).ToArray(),
        overview.Today is null ? null : Map(overview.Today));

    private static ProgramResponse Map(ProgramData program) => new(program.Id, program.Name, program.Version,
        program.Workouts.Select(Map).ToArray());

    private static WorkoutResponse Map(WorkoutData workout) => new(workout.Id, workout.Name,
        workout.Exercises.Select(Map).ToArray());

    private static ExerciseResponse Map(ExerciseData exercise) => new(exercise.Id, exercise.Name, exercise.Weight,
        exercise.Sets, exercise.Repetitions, exercise.Note)
    {
        CatalogExerciseId = exercise.CatalogExerciseId,
        DurationSeconds = exercise.DurationSeconds,
        HasPhoto = exercise.HasPhoto
    };

    private static PlannedWorkoutResponse Map(PlannedWorkoutData workout) => new(workout.ProgramId, workout.ProgramName,
        workout.WorkoutId, workout.WorkoutName, workout.Exercises.Select(Map).ToArray());

    private static ActiveExerciseResponse Map(ActiveExerciseData exercise) => new(exercise.Id, exercise.Name, exercise.Weight,
        exercise.Sets, exercise.Repetitions, exercise.Note, exercise.PreviousWeight, exercise.PreviousSets,
        exercise.PreviousRepetitions)
    {
        CatalogExerciseId = exercise.CatalogExerciseId,
        DurationSeconds = exercise.DurationSeconds,
        PreviousDurationSeconds = exercise.PreviousDurationSeconds,
        HasPhoto = exercise.HasPhoto
    };

    private static CompletedWorkoutResponse Map(CompletedWorkoutData workout) => new(workout.Id, workout.Date,
        workout.WorkoutName, workout.Exercises.Select(exercise => new CompletedWorkoutExerciseResponse(exercise.Name,
            exercise.Weight, exercise.Sets, exercise.Repetitions, exercise.IsCompleted)
        {
            CatalogExerciseId = exercise.CatalogExerciseId,
            DurationSeconds = exercise.DurationSeconds,
            Note = exercise.Note
        }).ToArray());
}
