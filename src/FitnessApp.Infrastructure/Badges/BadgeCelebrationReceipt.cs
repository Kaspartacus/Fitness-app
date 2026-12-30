using FitnessApp.Domain.Badges;

namespace FitnessApp.Infrastructure.Badges;

public sealed class BadgeCelebrationReceipt
{
    public const BadgeFamily Introduction = 0;

    public required string UserId { get; init; }
    public BadgeFamily Family { get; init; }
    public int Level { get; init; }
    public required Guid DisplayId { get; init; }
    public Guid? ClaimId { get; set; }
    public DateTime? ClaimExpiresAtUtc { get; set; }
}
