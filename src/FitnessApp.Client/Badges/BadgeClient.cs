using System.Net.Http.Json;
using FitnessApp.Client.Authentication;
using FitnessApp.Contracts.Badges;

namespace FitnessApp.Client.Badges;

public sealed class BadgeClient(IHttpClientFactory httpClients)
{
    public Task<BadgeProgressResponse[]?> GetCollectionAsync(CancellationToken cancellationToken) =>
        SendAsync<BadgeProgressResponse[]>(HttpMethod.Get, "api/badges", cancellationToken);

    public Task<BadgeCelebrationResponse?> ClaimAsync(CancellationToken cancellationToken) =>
        SendAsync<BadgeCelebrationResponse>(HttpMethod.Post, "api/badges/celebrations/claim", cancellationToken);

    public async Task<bool> AcknowledgeAsync(Guid claimId, CancellationToken cancellationToken)
    {
        using var client = httpClients.CreateClient(AuthenticationClient.ClientName);
        try
        {
            using var response = await client.PostAsync($"api/badges/celebrations/{claimId}/acknowledge", null, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        using var client = httpClients.CreateClient(AuthenticationClient.ClientName);
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                : default;
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException or NotSupportedException)
        {
            return default;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return default;
        }
    }
}
