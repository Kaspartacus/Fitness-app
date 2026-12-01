using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FitnessApp.Client.Authentication;
using FitnessApp.Contracts.Strength;

namespace FitnessApp.Client.Strength;

public sealed record ProgramClientResult<T>(T? Value, string? Error = null, bool Conflict = false, bool NotFound = false)
{
    public bool Succeeded => Error is null;
}

public sealed class StrengthProgramClient(IHttpClientFactory factory)
{
    public Task<ProgramClientResult<List<CatalogExerciseResponse>>> GetCatalogAsync() =>
        Send<List<CatalogExerciseResponse>>(HttpMethod.Get, "api/strength/exercises");

    public Task<ProgramClientResult<List<StrengthExerciseProgressionResponse>>> GetProgressionAsync(int days) =>
        Send<List<StrengthExerciseProgressionResponse>>(HttpMethod.Get, $"api/strength/progression?days={days}");

    public Task<ProgramClientResult<List<StrengthWorkoutFrequencyWeekResponse>>> GetWorkoutFrequencyAsync(int days) =>
        Send<List<StrengthWorkoutFrequencyWeekResponse>>(HttpMethod.Get, $"api/strength/progression/frequency?days={days}");
    public Task<ProgramClientResult<StrengthMilestonesResponse>> GetMilestonesAsync() =>
        Send<StrengthMilestonesResponse>(HttpMethod.Get, "api/strength/milestones");

    public Task<ProgramClientResult<StrengthOverviewResponse>> GetOverviewAsync() =>
        Send<StrengthOverviewResponse>(HttpMethod.Get, "api/strength/overview");

    public Task<ProgramClientResult<List<ProgramResponse>>> ListAsync() =>
        Send<List<ProgramResponse>>(HttpMethod.Get, "api/strength/programs");

    public Task<ProgramClientResult<ProgramResponse>> GetAsync(Guid id) =>
        Send<ProgramResponse>(HttpMethod.Get, $"api/strength/programs/{id}");

    public async Task<byte[]?> GetExercisePhotoAsync(Guid programId, Guid exerciseId, CancellationToken cancellationToken)
    {
        try
        {
            var client = factory.CreateClient(AuthenticationClient.ClientName);
            using var response = await client.GetAsync($"api/strength/programs/{programId}/exercises/{exerciseId}/photo",
                cancellationToken);
            return response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "image/png"
                ? await response.Content.ReadAsByteArrayAsync(cancellationToken)
                : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public Task<ProgramClientResult<ProgramResponse>> SaveAsync(Guid? id, SaveProgramRequest request) =>
        Send<ProgramResponse>(id is null ? HttpMethod.Post : HttpMethod.Put,
            id is null ? "api/strength/programs" : $"api/strength/programs/{id}", request);

    public Task<ProgramClientResult<object>> DeleteAsync(Guid id, Guid version) =>
        Send<object>(HttpMethod.Delete, $"api/strength/programs/{id}?version={version}");

    public Task<ProgramClientResult<ScheduleResponse>> GetScheduleAsync(Guid id) =>
        Send<ScheduleResponse>(HttpMethod.Get, $"api/strength/programs/{id}/schedule");

    public Task<ProgramClientResult<object>> SaveScheduleAsync(Guid id, ScheduleResponse request) =>
        Send<object>(HttpMethod.Put, $"api/strength/programs/{id}/schedule", request);

    public Task<ProgramClientResult<PlannedWorkoutResponse>> GetWorkoutAsync(Guid programId, Guid workoutId) =>
        Send<PlannedWorkoutResponse>(HttpMethod.Get, $"api/strength/programs/{programId}/workouts/{workoutId}");

    public Task<ProgramClientResult<object>> CompleteWorkoutAsync(Guid programId, Guid workoutId, CompleteWorkoutRequest request) =>
        Send<object>(HttpMethod.Post, $"api/strength/programs/{programId}/workouts/{workoutId}/complete", request);

    public Task<ProgramClientResult<CompletedWorkoutResponse>> GetCompletedWorkoutAsync(Guid completionId) =>
        Send<CompletedWorkoutResponse>(HttpMethod.Get, $"api/strength/completions/{completionId}");

    private async Task<ProgramClientResult<T>> Send<T>(HttpMethod method, string url, object? body = null)
    {
        try
        {
            using var request = new HttpRequestMessage(method, url);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            using var response = await factory.CreateClient(AuthenticationClient.ClientName).SendAsync(request);
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return new(default);
            }

            if (response.IsSuccessStatusCode)
            {
                var value = await response.Content.ReadFromJsonAsync<T>();
                if (value is not null)
                {
                    return new(value);
                }
            }

            return response.StatusCode switch
            {
                HttpStatusCode.NotFound => new(default, "Programmet eller træningen blev ikke fundet.", NotFound: true),
                HttpStatusCode.Conflict => new(default,
                    "Programmet er ændret i en anden fane. Dit udkast er bevaret. Genindlæs for at se den nyeste version.", Conflict: true),
                HttpStatusCode.BadRequest => new(default,
                    "Kontrollér program, træninger, øvelser, vægt, sæt, gentagelser og planen, og prøv igen."),
                HttpStatusCode.UnprocessableEntity => new(default,
                    "Et billede er ugyldigt, eller de nye billeder fylder for meget til at blive gemt på én gang."),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new(default,
                    "Du skal være logget ind med en godkendt konto."),
                _ => new(default, "Kunne ikke kontakte serveren. Kontrollér forbindelsen, og prøv igen.")
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new(default, "Kunne ikke kontakte serveren. Kontrollér forbindelsen, og prøv igen.");
        }
    }
}
