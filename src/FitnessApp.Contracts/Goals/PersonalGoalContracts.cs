namespace FitnessApp.Contracts.Goals;

public sealed record PersonalGoalResponse(Guid Id, string Title, DateOnly? DueDate, string? Target,
    DateTimeOffset? CompletedAtUtc, Guid Version);

public sealed record CreatePersonalGoalRequest(Guid Id, string? Title, DateOnly? DueDate, string? Target);

public sealed record UpdatePersonalGoalRequest(Guid Version, string? Title, DateOnly? DueDate, string? Target);

public sealed record CompletePersonalGoalRequest(Guid Version);
