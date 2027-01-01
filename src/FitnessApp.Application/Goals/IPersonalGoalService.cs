namespace FitnessApp.Application.Goals;

public sealed record GoalDetails(string? Title, DateOnly? DueDate, string? Target);

public sealed record GoalData(Guid Id, string Title, DateOnly? DueDate, string? Target,
    DateTimeOffset? CompletedAtUtc, Guid Version);

public enum GoalStatus
{
    Created,
    Saved,
    Deleted,
    NotFound,
    Conflict,
    InvalidId,
    InvalidVersion,
    InvalidTitle,
    InvalidDate,
    InvalidTarget
}

public sealed record GoalResult(GoalStatus Status, GoalData? Goal = null);

public interface IPersonalGoalService
{
    Task<IReadOnlyList<GoalData>> ListAsync(string owner, CancellationToken cancellationToken);
    Task<GoalResult> CreateAsync(string owner, Guid id, GoalDetails input, CancellationToken cancellationToken);
    Task<GoalResult> UpdateAsync(string owner, Guid id, Guid version, GoalDetails input, CancellationToken cancellationToken);
    Task<GoalResult> CompleteAsync(string owner, Guid id, Guid version, CancellationToken cancellationToken);
    Task<GoalStatus> DeleteAsync(string owner, Guid id, Guid version, CancellationToken cancellationToken);
}
