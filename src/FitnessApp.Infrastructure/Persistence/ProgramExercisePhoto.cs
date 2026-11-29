namespace FitnessApp.Infrastructure.Persistence;

internal sealed class ProgramExercisePhoto
{
    public Guid ExerciseId { get; init; }
    public Guid ProgramId { get; init; }
    public required byte[] Content { get; init; }
}
