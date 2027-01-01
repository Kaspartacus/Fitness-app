namespace FitnessApp.Domain.Goals;

public sealed class PersonalGoal
{
    public const int TitleMaxLength = 100;
    public const int TargetMaxLength = 80;

    public required string UserId { get; init; }
    public Guid Id { get; init; }
    public required string Title { get; set; }
    public DateOnly? DueDate { get; set; }
    public string? Target { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public Guid Version { get; set; }
}
