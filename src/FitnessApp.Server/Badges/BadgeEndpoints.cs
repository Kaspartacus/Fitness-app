using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FitnessApp.Application.Badges;
using FitnessApp.Contracts.Badges;
using FitnessApp.Domain.Badges;

namespace FitnessApp.Server.Badges;

internal static class BadgeEndpoints
{
    public static void MapBadgeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/badges").RequireAuthorization();

        group.MapGet("", async (ClaimsPrincipal user, IBadgeService service, CancellationToken ct) =>
        {
            var progress = await service.GetCollectionAsync(Owner(user), ct);
            return Results.Ok(progress.Select(badge => new BadgeProgressResponse(
                (Contracts.Badges.BadgeFamily)(int)badge.Family, badge.Value, badge.EarnedLevels, badge.Target,
                BadgeRules.Milestones[badge.Family])).ToArray());
        });

        group.MapPost("/celebrations/claim", async (ClaimsPrincipal user, IBadgeService service, CancellationToken ct) =>
        {
            var celebration = await service.ClaimCelebrationAsync(Owner(user), ct);
            return Results.Ok(new BadgeCelebrationResponse(celebration.ClaimId, celebration.IntroductionDisplayId, celebration.Awards.Select(award =>
                new BadgeAwardResponse((Contracts.Badges.BadgeFamily)(int)award.Family, award.Level,
                    BadgeRules.Milestones[award.Family][award.Level - 1], award.DisplayId)).ToArray(), celebration.RetryAfterSeconds));
        });

        group.MapPost("/celebrations/{claimId:guid}/acknowledge", async (Guid claimId, ClaimsPrincipal user,
            IBadgeService service, CancellationToken ct) =>
        {
            await service.AcknowledgeCelebrationAsync(Owner(user), claimId, ct);
            return Results.NoContent();
        });
    }

    private static string Owner(ClaimsPrincipal user) => user.FindFirstValue(JwtRegisteredClaimNames.Sub)!;
}
