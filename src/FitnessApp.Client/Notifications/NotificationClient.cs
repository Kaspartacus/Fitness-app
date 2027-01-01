using FitnessApp.Client.Authentication;
using FitnessApp.Client.Settings;
using FitnessApp.Contracts.Notifications;

namespace FitnessApp.Client.Notifications;

public sealed class NotificationClient(SettingsClient api, InMemoryAuthenticationStateProvider authentication)
{
    private readonly SemaphoreSlim acknowledgements = new(1, 1);
    private long revision, countRequest, appliedRequest;
    private long countGeneration = -1;
    private int count;

    public event Action? CountChanged;
    public event Action? PageAcknowledged;
    public int UnreadCount => countGeneration == authentication.Generation && authentication.AccessToken is not null ? count : 0;

    public async Task<SettingsClientResult<NotificationPageResponse>> InboxAsync(int page, bool unreadOnly, CancellationToken ct)
    {
        var (generation, snapshot, request) = (authentication.Generation, revision, ++countRequest);
        var path = $"api/notifications?page={page}" + (unreadOnly ? "&unreadOnly=true" : "");
        var result = await api.SendAsync<NotificationPageResponse>(HttpMethod.Get, path, cancellationToken: ct);
        if (result.Value is { } value && CanPublish(generation, snapshot, request, ct)) Publish(value.UnreadCount, generation, request);
        return result;
    }

    public async Task RefreshUnreadAsync(CancellationToken ct)
    {
        var (generation, snapshot, request) = (authentication.Generation, revision, ++countRequest);
        var result = await api.SendAsync<NotificationCountResponse>(HttpMethod.Get, "api/notifications/unread", cancellationToken: ct);
        if (result.Value is { } value && CanPublish(generation, snapshot, request, ct)) Publish(value.UnreadCount, generation, request);
    }

    public Task<bool> VisitAsync(string path, DateOnly? diaryDate, CancellationToken ct) =>
        AcknowledgeAsync("api/notifications/visit", new VisitNotificationPageRequest(path, diaryDate), ct);

    public Task<bool> AcknowledgeUnavailableAsync(Guid id, CancellationToken ct) =>
        AcknowledgeAsync("api/notifications/read", new MarkNotificationsReadRequest([id]), ct);

    private async Task<bool> AcknowledgeAsync(string path, object payload, CancellationToken ct)
    {
        var generation = authentication.Generation;
        try { await acknowledgements.WaitAsync(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
        try
        {
            if (ct.IsCancellationRequested || generation != authentication.Generation || authentication.AccessToken is null) return false;
            // Once the rendered page starts acknowledging, retain the response even if navigation
            // disposes that page. The authenticated request cannot cross a session transition.
            var result = await api.SendAsync<NotificationCountResponse>(HttpMethod.Post, path, payload);
            if (generation != authentication.Generation || result.Value is not { } value) return false;
            // A delayed inbox/poll snapshot from before the acknowledgement cannot restore the old badge.
            revision++;
            Publish(value.UnreadCount, generation, ++countRequest);
            PageAcknowledged?.Invoke();
            return true;
        }
        finally { acknowledgements.Release(); }
    }

    private bool CanPublish(long generation, long snapshot, long request, CancellationToken ct) =>
        !ct.IsCancellationRequested && generation == authentication.Generation && snapshot == revision && request > appliedRequest;

    private void Publish(int unread, long generation, long request)
    {
        var changed = countGeneration != generation || count != unread;
        count = unread;
        countGeneration = generation;
        appliedRequest = request;
        if (changed) CountChanged?.Invoke();
    }

    public Task<SettingsClientResult<NotificationDestinationResponse>> DestinationAsync(Guid id, CancellationToken ct) =>
        api.SendAsync<NotificationDestinationResponse>(HttpMethod.Get, $"api/notifications/{id}/destination", cancellationToken: ct);
    public Task<SettingsClientResult<PushDeviceResponse>> DeviceAsync(string? binding, string? installationId) => api.SendAsync<PushDeviceResponse>(HttpMethod.Get, "api/notifications/device?binding=" + Uri.EscapeDataString(binding ?? "") + "&installationId=" + Uri.EscapeDataString(installationId ?? ""));
    public Task<SettingsClientResult<NotificationActionResponse>> SubscribeAsync(SubscribePushRequest input) => api.SendAsync<NotificationActionResponse>(HttpMethod.Post, "api/notifications/subscribe", input);
    public Task<SettingsClientResult<NotificationActionResponse>> UnsubscribeAsync(string installationId) => api.SendAsync<NotificationActionResponse>(HttpMethod.Post, "api/notifications/unsubscribe", new UnsubscribePushRequest(installationId));
    public Task<SettingsClientResult<NotificationActionResponse>> TestAsync(string binding) => api.SendAsync<NotificationActionResponse>(HttpMethod.Post, "api/notifications/test", new PushBindingRequest(binding));
}
