using FitnessApp.Domain.Badges;

namespace FitnessApp.Application.Badges;

public sealed record BadgeAward(BadgeFamily Family, int Level, Guid DisplayId);

public sealed record BadgeCelebration(Guid? ClaimId, Guid? IntroductionDisplayId, IReadOnlyList<BadgeAward> Awards,
    int RetryAfterSeconds);

public interface IBadgeService
{
    Task<IReadOnlyList<BadgeProgress>> GetCollectionAsync(string userId, CancellationToken cancellationToken);
    Task<BadgeCelebration> ClaimCelebrationAsync(string userId, CancellationToken cancellationToken);
    Task AcknowledgeCelebrationAsync(string userId, Guid claimId, CancellationToken cancellationToken);
}
