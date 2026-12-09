using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FitnessApp.Client.Authentication;
using FitnessApp.Contracts.Goals;

namespace FitnessApp.Client.Goals;

public sealed record GoalsClientResult<T>(T? Value, string? Error = null, bool IsConflict = false);

public sealed class GoalsClient(IHttpClientFactory httpClientFactory)
{
    public Task<GoalsClientResult<List<PersonalGoalResponse>>> ListAsync() =>
        SendAsync<List<PersonalGoalResponse>>(HttpMethod.Get, "api/goals");

    public Task<GoalsClientResult<PersonalGoalResponse>> CreateAsync(CreatePersonalGoalRequest goal) =>
        SendAsync<PersonalGoalResponse>(HttpMethod.Post, "api/goals", goal);

    public Task<GoalsClientResult<PersonalGoalResponse>> UpdateAsync(Guid id, UpdatePersonalGoalRequest goal) =>
        SendAsync<PersonalGoalResponse>(HttpMethod.Put, $"api/goals/{id}", goal);

    public Task<GoalsClientResult<PersonalGoalResponse>> CompleteAsync(Guid id, Guid version) =>
        SendAsync<PersonalGoalResponse>(HttpMethod.Put, $"api/goals/{id}/complete", new CompletePersonalGoalRequest(version));

    public Task<GoalsClientResult<object>> DeleteAsync(Guid id, Guid version) =>
        SendAsync<object>(HttpMethod.Delete, $"api/goals/{id}?version={version}");

    private async Task<GoalsClientResult<T>> SendAsync<T>(HttpMethod method, string path, object? body = null)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            using var response = await httpClientFactory.CreateClient(AuthenticationClient.ClientName).SendAsync(request);
            if (response.StatusCode is HttpStatusCode.NoContent)
            {
                return new(default);
            }

            if (response.IsSuccessStatusCode)
            {
                var value = await response.Content.ReadFromJsonAsync<T>();
                return value is null ? new(default, "Serveren returnerede et tomt svar. Prøv igen.") : new(value);
            }

            return response.StatusCode switch
            {
                HttpStatusCode.Conflict or HttpStatusCode.NotFound => new(default,
                    "Målet er ændret eller fjernet. Genindlæs listen, før du prøver igen.", IsConflict: true),
                HttpStatusCode.BadRequest => new(default, "Kontrollér titel, måldato og måltal, og prøv igen."),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    new(default, "Du skal være logget ind med en godkendt konto."),
                _ => new(default, "Handlingen kunne ikke gennemføres. Prøv igen.")
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            return new(default, "Kunne ikke kontakte serveren. Prøv igen.");
        }
    }
}
