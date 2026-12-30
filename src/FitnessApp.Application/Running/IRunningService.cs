using FitnessApp.Domain.Running;

namespace FitnessApp.Application.Running;

public sealed record RunningPlanInput(
    RunningLevel Level,
    decimal ThirtyMinuteDistanceKm,
    decimal TargetDistanceKm,
    DateOnly TargetDate,
    int WeeklyFrequency,
    IReadOnlyList<DayOfWeek>? SelectedDays,
    decimal? RecentWeeklyDistanceKm = null,
    decimal? RecentLongestRunKm = null,
    bool? TrainingBaseUncertain = null,
    decimal? RecentResultDistanceKm = null,
    int? RecentResultDurationSeconds = null,
    int? GoalDurationSeconds = null,
    DayOfWeek? PreferredEasyDay = null,
    DayOfWeek? PreferredLongDay = null,
    DayOfWeek? PreferredQualityDay = null);

public sealed record RunningPlanAssessment(bool IsFeasible, DateOnly EarliestTargetDate, bool RequiresStagedGoal,
    bool NeedsPaceInput, int? MinimumWeeklyFrequency = null, bool NoSupportedPreparation = false);

public sealed record RunningPlanReplacementInput(
    Guid Version,
    bool ReplaceActivePlan,
    RunningPlanInput Plan);

public sealed record UpdateRunningPlanScheduleInput(
    Guid Version,
    IReadOnlyList<DayOfWeek>? SelectedDays);

public sealed record ManualRunningResultInput(
    Guid CompletionId,
    DateOnly Date,
    decimal? DistanceKm,
    int? DurationSeconds,
    int? AverageHeartRate,
    string? Note);

public sealed record CompleteRunningSessionInput(
    Guid CompletionId,
    DateOnly? Date,
    decimal? DistanceKm,
    int? DurationSeconds,
    int? AverageHeartRate,
    string? Note);

public sealed record UpdateRunningResultInput(
    Guid Version,
    DateOnly Date,
    decimal? DistanceKm,
    int? DurationSeconds,
    int? AverageHeartRate,
    string? Note);

public enum RunningSessionState
{
    Planned,
    Started,
    Completed
}

public enum RunningStatus
{
    Saved,
    NotFound,
    Invalid,
    Infeasible,
    Conflict,
    ReplacementRequired,
    SessionInProgress
}

public sealed record RunningResultData(
    Guid Id,
    Guid? SessionId,
    DateOnly Date,
    decimal? DistanceKm,
    int? DurationSeconds,
    int? AverageHeartRate,
    int? PaceSecondsPerKm,
    string? Note,
    Guid Version,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record RunningProgressionPoint(
    DateOnly Date, decimal? DistanceKm, int? DurationSeconds, int? AverageHeartRate, int? PaceSecondsPerKm);

public sealed record RunningYearProgressionData(int RunCount, decimal DistanceKm);

public sealed record RunningWeekBadgeData(DateOnly WeekStart, int Planned, int Completed, DateOnly? EarnedOn);

public sealed record RunningSessionData(
    Guid Id,
    Guid PlanId,
    DateOnly Date,
    RunningSessionKind Kind,
    decimal PlannedDistanceKm,
    int PaceMinSecondsPerKm,
    int PaceMaxSecondsPerKm,
    string Structure,
    DateTime? StartedAtUtc,
    RunningSessionState State,
    RunningResultData? Result);

public sealed record RunningPlanData(
    Guid Id,
    Guid Version,
    bool IsActive,
    DateTime CreatedAtUtc,
    DateTime? ReplacedAtUtc,
    RunningLevel Level,
    decimal ThirtyMinuteDistanceKm,
    decimal TargetDistanceKm,
    DateOnly TargetDate,
    int WeeklyFrequency,
    IReadOnlyList<DayOfWeek> SelectedDays,
    IReadOnlyList<RunningSessionData> Sessions,
    decimal? RecentWeeklyDistanceKm = null,
    decimal? RecentLongestRunKm = null,
    bool? TrainingBaseUncertain = null,
    decimal? RecentResultDistanceKm = null,
    int? RecentResultDurationSeconds = null,
    int? GoalDurationSeconds = null,
    DayOfWeek? PreferredEasyDay = null,
    DayOfWeek? PreferredLongDay = null,
    DayOfWeek? PreferredQualityDay = null,
    bool UsesPeriodization = false);

public sealed record RunningOverviewData(
    RunningPlanData? ActivePlan,
    IReadOnlyList<RunningSessionData> UpcomingSessions,
    IReadOnlyList<RunningResultData> Results);

public sealed record RunningPlanResult(RunningStatus Status, RunningPlanData? Plan = null,
    RunningPlanAssessment? Assessment = null);
public sealed record RunningResultOperationResult(RunningStatus Status, RunningResultData? Result = null);
public sealed record RunningSessionResult(RunningStatus Status, RunningSessionData? Session = null);
public sealed record RunningSessionListResult(RunningStatus Status, IReadOnlyList<RunningSessionData> Sessions);

public interface IRunningService
{
    Task<RunningOverviewData> GetOverviewAsync(string userId, CancellationToken cancellationToken);
    Task<RunningWeekBadgeData> GetWeekBadgeAsync(string userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<RunningProgressionPoint>> GetProgressionAsync(string userId, int days,
        CancellationToken cancellationToken);
    Task<RunningYearProgressionData> GetYearProgressionAsync(string userId, int year, CancellationToken cancellationToken);
    Task<RunningPlanData?> GetPlanAsync(string userId, Guid planId, CancellationToken cancellationToken);
    RunningPlanAssessment? AssessPlan(string userId, RunningPlanInput input);
    Task<RunningPlanResult> CreatePlanAsync(string userId, RunningPlanInput input, CancellationToken cancellationToken);
    Task<RunningPlanResult> ReplacePlanAsync(string userId, Guid activePlanId, RunningPlanReplacementInput input,
        CancellationToken cancellationToken);
    Task<RunningStatus> DeletePlanAsync(string userId, Guid planId, Guid version, CancellationToken cancellationToken);
    Task<RunningPlanResult> UpdatePlanScheduleAsync(string userId, Guid planId, UpdateRunningPlanScheduleInput input,
        CancellationToken cancellationToken);
    Task<RunningSessionListResult> ListSessionsAsync(string userId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken);
    Task<RunningSessionData?> GetSessionAsync(string userId, Guid sessionId, CancellationToken cancellationToken);
    Task<RunningSessionResult> StartSessionAsync(string userId, Guid sessionId, CancellationToken cancellationToken);
    Task<RunningSessionResult> CancelSessionAsync(string userId, Guid sessionId, CancellationToken cancellationToken);
    Task<RunningResultOperationResult> CreateManualResultAsync(string userId, ManualRunningResultInput input,
        CancellationToken cancellationToken);
    Task<RunningResultOperationResult> CompleteSessionAsync(string userId, Guid sessionId,
        CompleteRunningSessionInput input, CancellationToken cancellationToken);
    Task<RunningResultData?> GetResultAsync(string userId, Guid resultId, CancellationToken cancellationToken);
    Task<RunningResultOperationResult> UpdateResultAsync(string userId, Guid resultId, UpdateRunningResultInput input,
        CancellationToken cancellationToken);
}
