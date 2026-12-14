namespace FitnessApp.Contracts.Diary;

public sealed record DiaryStatusResponse(bool Initialized, bool Protected, bool Unlocked, DateOnly Today, string TimeZoneId)
{
    public DateOnly MinimumNewEntryDate { get; init; }
    public bool DictationAvailable { get; init; }
}
public sealed record DiaryDateResponse(DateOnly Date, Guid Version);
public sealed record DiaryEntryResponse(DateOnly Date, string Text, Guid Version)
{
    public Guid? DeletionVersion { get; init; }
    public IReadOnlyList<string> TrainingReflections { get; init; } = [];
}
public sealed record SaveDiaryRequest(string? Text, Guid? Version);
public sealed record DiaryCodeRequest(string? Code);
public sealed record ConfigureDiaryRequest(string? CurrentCode, string? NewCode, string? Confirmation);
public sealed record RecoverDiaryRequest(string? AccountPassword);
public sealed record DiaryUnlockResponse(string? Grant);
public sealed record DiaryErrorResponse(string Title);
public sealed record DiaryDictationResponse(string Text);
public enum DiaryTrainingActivityType { Strength = 1, Running = 2 }
public sealed record SaveTrainingReflectionRequest(DiaryTrainingActivityType Activity, Guid ActivityId, int Energy, int Experience);
