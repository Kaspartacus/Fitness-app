using FitnessApp.Application.Goals;
using FitnessApp.Domain.Goals;
using FitnessApp.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FitnessApp.Infrastructure.Goals;

internal sealed class PersonalGoalService(FitnessDbContext db, TimeProvider timeProvider) : IPersonalGoalService
{
    public async Task<IReadOnlyList<GoalData>> ListAsync(string owner, CancellationToken cancellationToken) =>
        await db.PersonalGoals.AsNoTracking().Where(goal => goal.UserId == owner)
            .OrderBy(goal => goal.DueDate == null).ThenBy(goal => goal.DueDate).ThenBy(goal => goal.Id)
            .Select(goal => new GoalData(goal.Id, goal.Title, goal.DueDate, goal.Target, goal.CompletedAtUtc, goal.Version))
            .ToListAsync(cancellationToken);

    public async Task<GoalResult> CreateAsync(string owner, Guid id, GoalDetails input, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            return new(GoalStatus.InvalidId);
        }

        input = Normalize(input);
        if (Validate(input) is { } invalid)
        {
            return new(invalid);
        }

        var existing = await OwnedGoal(owner, id).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            return ResolveCreationRetry(existing, input);
        }

        var goal = new PersonalGoal
        {
            UserId = owner,
            Id = id,
            Title = input.Title!,
            DueDate = input.DueDate,
            Target = input.Target,
            Version = Guid.NewGuid()
        };
        db.PersonalGoals.Add(goal);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new(GoalStatus.Created, Map(goal));
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteExtendedErrorCode: 1555 })
        {
            db.Entry(goal).State = EntityState.Detached;
            existing = await OwnedGoal(owner, id).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            return existing is null ? new(GoalStatus.Conflict) : ResolveCreationRetry(existing, input);
        }
    }

    public async Task<GoalResult> UpdateAsync(string owner, Guid id, Guid version, GoalDetails input,
        CancellationToken cancellationToken)
    {
        if (version == Guid.Empty)
        {
            return new(GoalStatus.InvalidVersion);
        }

        input = Normalize(input);
        if (Validate(input) is { } invalid)
        {
            return new(invalid);
        }

        var goal = await OwnedGoal(owner, id).SingleOrDefaultAsync(cancellationToken);
        if (goal is null)
        {
            return new(GoalStatus.NotFound);
        }

        if (goal.Version != version)
        {
            return new(GoalStatus.Conflict);
        }

        goal.Title = input.Title!;
        goal.DueDate = input.DueDate;
        goal.Target = input.Target;
        return await SaveUpdateAsync(goal, cancellationToken)
            ? new(GoalStatus.Saved, Map(goal))
            : new(await CurrentConflictStatusAsync(owner, id, cancellationToken));
    }

    public async Task<GoalResult> CompleteAsync(string owner, Guid id, Guid version, CancellationToken cancellationToken)
    {
        if (version == Guid.Empty)
        {
            return new(GoalStatus.InvalidVersion);
        }

        var goal = await OwnedGoal(owner, id).SingleOrDefaultAsync(cancellationToken);
        if (goal is null)
        {
            return new(GoalStatus.NotFound);
        }

        if (goal.CompletedAtUtc.HasValue)
        {
            return new(GoalStatus.Saved, Map(goal));
        }

        if (goal.Version != version)
        {
            return new(GoalStatus.Conflict);
        }

        goal.CompletedAtUtc = timeProvider.GetUtcNow().ToUniversalTime();
        if (await SaveUpdateAsync(goal, cancellationToken))
        {
            return new(GoalStatus.Saved, Map(goal));
        }

        var current = await OwnedGoal(owner, id).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return new(GoalStatus.NotFound);
        }

        return current.CompletedAtUtc.HasValue
            ? new(GoalStatus.Saved, Map(current))
            : new(GoalStatus.Conflict);
    }

    public async Task<GoalStatus> DeleteAsync(string owner, Guid id, Guid version, CancellationToken cancellationToken)
    {
        if (version == Guid.Empty)
        {
            return GoalStatus.InvalidVersion;
        }

        var deleted = await OwnedGoal(owner, id).Where(goal => goal.Version == version)
            .ExecuteDeleteAsync(cancellationToken);
        return deleted > 0 ? GoalStatus.Deleted : await CurrentConflictStatusAsync(owner, id, cancellationToken);
    }

    private IQueryable<PersonalGoal> OwnedGoal(string owner, Guid id) =>
        db.PersonalGoals.Where(goal => goal.UserId == owner && goal.Id == id);

    private async Task<GoalStatus> CurrentConflictStatusAsync(string owner, Guid id, CancellationToken cancellationToken) =>
        await OwnedGoal(owner, id).AnyAsync(cancellationToken) ? GoalStatus.Conflict : GoalStatus.NotFound;

    private async Task<bool> SaveUpdateAsync(PersonalGoal goal, CancellationToken cancellationToken)
    {
        goal.Version = Guid.NewGuid();
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(goal).State = EntityState.Detached;
            return false;
        }
    }

    private static GoalDetails Normalize(GoalDetails input) => input with
    {
        Title = input.Title?.Trim(),
        Target = string.IsNullOrWhiteSpace(input.Target) ? null : input.Target.Trim()
    };

    private static GoalStatus? Validate(GoalDetails input)
    {
        if (input.Title is not { Length: > 0 and <= PersonalGoal.TitleMaxLength })
        {
            return GoalStatus.InvalidTitle;
        }

        if (input.DueDate == DateOnly.MinValue)
        {
            return GoalStatus.InvalidDate;
        }

        return input.Target is { Length: > PersonalGoal.TargetMaxLength } ? GoalStatus.InvalidTarget : null;
    }

    private static GoalResult ResolveCreationRetry(PersonalGoal existing, GoalDetails input) =>
        existing.Title == input.Title && existing.DueDate == input.DueDate && existing.Target == input.Target
            ? new(GoalStatus.Saved, Map(existing))
            : new(GoalStatus.Conflict);

    private static GoalData Map(PersonalGoal goal) =>
        new(goal.Id, goal.Title, goal.DueDate, goal.Target, goal.CompletedAtUtc, goal.Version);
}
