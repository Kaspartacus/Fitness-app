using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FitnessApp.Application.Goals;
using FitnessApp.Contracts.Goals;

namespace FitnessApp.Server.Goals;

internal static class PersonalGoalEndpoints
{
    public static void MapPersonalGoalEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/goals").RequireAuthorization();

        group.MapGet("", async (ClaimsPrincipal user, IPersonalGoalService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.ListAsync(Owner(user), cancellationToken)).Select(Map).ToArray()));

        group.MapPost("", async (CreatePersonalGoalRequest request, ClaimsPrincipal user, IPersonalGoalService service,
            CancellationToken cancellationToken) =>
            Reply(await service.CreateAsync(Owner(user), request.Id, new(request.Title, request.DueDate, request.Target),
                cancellationToken)));

        group.MapPut("/{id:guid}", async (Guid id, UpdatePersonalGoalRequest request, ClaimsPrincipal user,
            IPersonalGoalService service, CancellationToken cancellationToken) =>
            Reply(await service.UpdateAsync(Owner(user), id, request.Version, new(request.Title, request.DueDate, request.Target),
                cancellationToken)));

        group.MapPut("/{id:guid}/complete", async (Guid id, CompletePersonalGoalRequest request, ClaimsPrincipal user,
            IPersonalGoalService service, CancellationToken cancellationToken) =>
            Reply(await service.CompleteAsync(Owner(user), id, request.Version, cancellationToken)));

        group.MapDelete("/{id:guid}", async (Guid id, Guid version, ClaimsPrincipal user, IPersonalGoalService service,
            CancellationToken cancellationToken) =>
            Reply(new(await service.DeleteAsync(Owner(user), id, version, cancellationToken))));
    }

    private static string Owner(ClaimsPrincipal user) => user.FindFirstValue(JwtRegisteredClaimNames.Sub)!;

    private static IResult Reply(GoalResult result) => result.Status switch
    {
        GoalStatus.Created => Results.Created((string?)null, Map(result.Goal!)),
        GoalStatus.Saved => Results.Ok(Map(result.Goal!)),
        GoalStatus.Deleted => Results.NoContent(),
        GoalStatus.NotFound => Results.NotFound(new { title = "Målet blev ikke fundet." }),
        GoalStatus.Conflict => Results.Conflict(new { title = "Målet er ændret. Hent listen igen, og prøv igen." }),
        GoalStatus.InvalidId => Validation("id", "Målet kunne ikke oprettes. Prøv igen."),
        GoalStatus.InvalidVersion => Validation("version", "Hent listen igen, før du ændrer målet."),
        GoalStatus.InvalidTitle => Validation("title", "Skriv en titel på højst 100 tegn."),
        GoalStatus.InvalidDate => Validation("dueDate", "Vælg en gyldig måldato."),
        GoalStatus.InvalidTarget => Validation("target", "Måltallet må højst være 80 tegn."),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };

    private static IResult Validation(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static PersonalGoalResponse Map(GoalData goal) =>
        new(goal.Id, goal.Title, goal.DueDate, goal.Target, goal.CompletedAtUtc, goal.Version);
}
