using FitnessApp.Domain.Strength;

namespace FitnessApp.Application.Strength;

public sealed record ExerciseInput(Guid? Id, string? Name, decimal Weight, int Sets, int Repetitions, string? Note)
{
    public string? CatalogExerciseId { get; init; }
    public int? DurationSeconds { get; init; }
    public byte[]? PhotoChange { get; init; }
}
public sealed record WorkoutInput(Guid? Id, string? Name, IReadOnlyList<ExerciseInput>? Exercises);
public sealed record ProgramInput(string? Name, Guid? Version, IReadOnlyList<WorkoutInput>? Workouts);
public sealed record ExerciseData(Guid Id, string Name, decimal Weight, int Sets, int Repetitions, string? Note)
{
    public string? CatalogExerciseId { get; init; }
    public int? DurationSeconds { get; init; }
    public bool HasPhoto { get; init; }
}
public sealed record ActiveExerciseData(Guid Id, string Name, decimal Weight, int Sets, int Repetitions, string? Note,
    decimal? PreviousWeight, int? PreviousSets, int? PreviousRepetitions)
{
    public string? CatalogExerciseId { get; init; }
    public int? DurationSeconds { get; init; }
    public int? PreviousDurationSeconds { get; init; }
    public bool HasPhoto { get; init; }
}
public sealed record WorkoutData(Guid Id, string Name, IReadOnlyList<ExerciseData> Exercises);
public sealed record ProgramData(Guid Id, string Name, Guid Version, IReadOnlyList<WorkoutData> Workouts);
public sealed record ScheduleEntryData(DayOfWeek DayOfWeek, Guid? WorkoutId);
public sealed record ScheduleData(Guid Version, IReadOnlyList<ScheduleEntryData> Entries);
public sealed record PlannedWorkoutData(Guid ProgramId, string ProgramName, Guid WorkoutId, string WorkoutName,
    IReadOnlyList<ActiveExerciseData> Exercises);
public sealed record StrengthOverviewData(IReadOnlyList<ProgramData> Programs, PlannedWorkoutData? Today);
public sealed record CompletedExerciseInput(Guid? ProgramExerciseId, string? Name, decimal Weight, int Sets,
    int Repetitions, bool IsCompleted)
{
    public int? DurationSeconds { get; init; }
    public string? Note { get; init; }
    public string? ReplacementCatalogExerciseId { get; init; }
}
public sealed record CompletionInput(Guid CompletionId, IReadOnlyList<CompletedExerciseInput>? Exercises,
    DateOnly? ScheduledOccurrenceDate = null);
public sealed record CompletedWorkoutExerciseData(string Name, decimal Weight, int Sets, int Repetitions, bool IsCompleted)
{
    public string? CatalogExerciseId { get; init; }
    public int? DurationSeconds { get; init; }
    public string? Note { get; init; }
}
public sealed record CompletedWorkoutData(Guid Id, DateOnly Date, string WorkoutName,
    IReadOnlyList<CompletedWorkoutExerciseData> Exercises);
public sealed record StrengthProgressionDayData(DateOnly Date, decimal? MaxWeight, int? MaxRepetitions,
    decimal? VolumeKg, int? MaxDurationSeconds);
public sealed record StrengthExerciseProgressionData(string Key, string Name, bool IsTimed,
    IReadOnlyList<StrengthProgressionDayData> Days)
{
    public string? CatalogExerciseId { get; init; }
}
public sealed record StrengthWorkoutFrequencyWeekData(DateOnly From, DateOnly Through, int Workouts);
public sealed record StrengthYearMeasurementData(DateOnly Date, decimal? Weight, int? Repetitions, int? DurationSeconds);
public sealed record StrengthYearExerciseData(string Key, string Name, string? CatalogExerciseId, bool IsTimed,
    IReadOnlyList<StrengthYearMeasurementData> Days);
public sealed record StrengthYearProgressionData(int WorkoutCount, IReadOnlyList<StrengthYearExerciseData> Exercises);
public sealed record StrengthMilestonesData(decimal TotalVolumeKg, int VolumeGoalKg, DateOnly? VolumeEarnedOn,
    bool HasRecordBaseline, DateOnly? RecordEarnedOn, StrengthStreakData Streak);
public sealed record StrengthStreakData(int CurrentDays, int LongestDays, int GoalDays, DateOnly? EarnedOn);
public enum ProgramStatus { Saved, NotFound, Invalid, Conflict, InvalidPhoto }
public sealed record ProgramResult(ProgramStatus Status, ProgramData? Program = null);

public interface IStrengthProgramService
{
    Task<IReadOnlyList<CatalogExercise>> GetCatalogAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<StrengthExerciseProgressionData>> GetProgressionAsync(string userId, int days,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<StrengthWorkoutFrequencyWeekData>> GetWorkoutFrequencyAsync(string userId, int days,
        CancellationToken cancellationToken);
    Task<StrengthYearProgressionData> GetYearProgressionAsync(string userId, int year, CancellationToken cancellationToken);
    Task<StrengthMilestonesData> GetMilestonesAsync(string userId, CancellationToken cancellationToken);
    Task<StrengthOverviewData> GetOverviewAsync(string userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProgramData>> ListAsync(string userId, CancellationToken cancellationToken);
    Task<ProgramData?> GetAsync(string userId, Guid id, CancellationToken cancellationToken);
    Task<byte[]?> GetExercisePhotoAsync(string userId, Guid programId, Guid exerciseId, CancellationToken cancellationToken);
    Task<ProgramResult> SaveAsync(string userId, Guid? id, ProgramInput input, CancellationToken cancellationToken);
    Task<ProgramStatus> DeleteAsync(string userId, Guid id, Guid version, CancellationToken cancellationToken);
    Task<ScheduleData?> GetScheduleAsync(string userId, Guid programId, CancellationToken cancellationToken);
    Task<ProgramStatus> SaveScheduleAsync(string userId, Guid programId, Guid version,
        IReadOnlyList<ScheduleEntryData>? entries, CancellationToken cancellationToken);
    Task<PlannedWorkoutData?> GetWorkoutAsync(string userId, Guid programId, Guid workoutId, CancellationToken cancellationToken);
    Task<ProgramStatus> CompleteWorkoutAsync(string userId, Guid programId, Guid workoutId, CompletionInput input,
        CancellationToken cancellationToken);
    Task<CompletedWorkoutData?> GetCompletedWorkoutAsync(string userId, Guid completionId,
        CancellationToken cancellationToken);
}
