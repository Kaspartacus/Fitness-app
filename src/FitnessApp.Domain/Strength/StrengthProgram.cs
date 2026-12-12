namespace FitnessApp.Domain.Strength;

public sealed class StrengthProgram
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public Guid Version { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<ProgramWorkout> Workouts { get; set; } = [];
    public List<ProgramScheduleEntry> Schedule { get; set; } = [];
}

public sealed class ProgramWorkout
{
    public Guid Id { get; set; }
    public Guid ProgramId { get; set; }
    public string Name { get; set; } = "";
    public int Position { get; set; }
    public List<ProgramExercise> Exercises { get; set; } = [];
}

public sealed class ProgramExercise
{
    public Guid Id { get; set; }
    public Guid WorkoutId { get; set; }
    public string Name { get; set; } = "";
    public decimal Weight { get; set; }
    public int Sets { get; set; }
    public int Repetitions { get; set; }
    public string? Note { get; set; }
    public string? CatalogExerciseId { get; set; }
    public int? DurationSeconds { get; set; }
    public bool HasPhoto { get; set; }
    public int Position { get; set; }
}

public sealed class ProgramScheduleEntry
{
    public Guid Id { get; set; }
    public Guid ProgramId { get; set; }
    public DayOfWeek DayOfWeek { get; set; }
    public Guid? WorkoutId { get; set; }
}

public sealed class CompletedWorkout
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public Guid CompletionId { get; set; }
    public Guid ProgramId { get; set; }
    public Guid WorkoutId { get; set; }
    /// <summary>
    /// The original scheduled day for a calendar-started workout. Null preserves legacy and standalone history.
    /// </summary>
    public DateOnly? ScheduledOccurrenceDate { get; set; }
    public string WorkoutName { get; set; } = "";
    public DateTime CompletedAt { get; set; }
    public List<CompletedWorkoutExercise> Exercises { get; set; } = [];
}

public sealed class CompletedWorkoutExercise
{
    public Guid Id { get; set; }
    public Guid CompletedWorkoutId { get; set; }
    public Guid? ProgramExerciseId { get; set; }
    public string Name { get; set; } = "";
    public decimal Weight { get; set; }
    public int Sets { get; set; }
    public int Repetitions { get; set; }
    public bool IsCompleted { get; set; }
    public string? Note { get; set; }
    public string? CatalogExerciseId { get; set; }
    public bool WasSubstituted { get; set; }
    public int? DurationSeconds { get; set; }
    public int Position { get; set; }
}

public sealed record CatalogExercise(string Id, string Name, string Category, string SearchAliases,
    string ImageAlt, bool IsTimed);

public static class StrengthRules
{
    public const int MaxWorkouts = 12;
    public const int MaxExercises = 50;
    public const int MaxNoteLength = 250;
    public const int MaxDurationSeconds = 3599;

    public static bool IsValidName(string? value) => value?.Trim().Length is >= 1 and <= 100;

    public static bool IsValidExercise(string? name, decimal weight, int sets, int repetitions, string? note) =>
        IsValidName(name) && weight is >= 0 and <= 1000 && sets is >= 1 and <= 10 &&
        repetitions is >= 1 and <= 30 && note?.Trim().Length is not > MaxNoteLength;

    public static bool IsValidMeasurement(string? name, decimal weight, int sets, int repetitions, string? note,
        bool isTimed, int? durationSeconds) =>
        IsValidExercise(name, weight, sets, repetitions, note) &&
        (isTimed ? weight == 0 && repetitions == 1 && durationSeconds is >= 1 and <= MaxDurationSeconds
            : durationSeconds is null);
}
