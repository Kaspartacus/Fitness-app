using FitnessApp.Application.Notifications;
using FitnessApp.Application.Settings;
using FitnessApp.Domain.Settings;
using FitnessApp.Infrastructure.Diary;
using FitnessApp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FitnessApp.Infrastructure.Notifications;

public sealed class NotificationService(FitnessDbContext db, TimeProvider clock, IOptions<WebPushOptions> options) : INotificationService
{
    public async Task<NotificationPageData> GetInboxAsync(string owner, bool isAdministrator, int page, bool unreadOnly, CancellationToken ct)
    {
        var notices = Visible(owner, isAdministrator).AsNoTracking();
        if (unreadOnly) notices = notices.Where(x => x.ReadAtUtc == null);
        var rows = await notices
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).Skip(page * 25).Take(26).ToListAsync(ct);
        return new(rows.Take(25).Select(Map).ToArray(), rows.Count > 25, await UnreadAsync(owner, isAdministrator, ct));
    }
    public Task<int> UnreadAsync(string owner, bool isAdministrator, CancellationToken ct) => Visible(owner, isAdministrator).CountAsync(x => x.ReadAtUtc == null, ct);
    public async Task MarkReadAsync(string owner, bool isAdministrator, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await Visible(owner, isAdministrator).Where(x => ids.Contains(x.Id) && x.ReadAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReadAtUtc, now), ct);
    }
    public async Task<NotificationDestinationData> DestinationAsync(string owner, bool isAdministrator, Guid id, CancellationToken ct)
    {
        var notification = await Visible(owner, isAdministrator).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (notification is null || NotificationTarget.Parse(notification.TargetPath) is not { } target ||
            target.Section == NotificationSection.Goals && target.Id == Guid.Empty)
            return new(NotificationTarget.SettingsPath, true);

        if (target.Section == NotificationSection.Diary &&
            notification.LocalDate != (await DiaryService.LocalDayAsync(db, clock, owner, ct)).Today)
            return new("/dagbog", true);

        if (await IsAccessibleAsync(owner, isAdministrator, target, ct))
            return new(target.Section == NotificationSection.Calendar ? CalendarPath(target.Date) : notification.TargetPath, false);
        var fallback = target.Section switch
        {
            NotificationSection.Run or NotificationSection.Strength => CalendarPath(notification.LocalDate),
            NotificationSection.Goals => NotificationTarget.GoalsPath,
            _ => NotificationTarget.SettingsPath
        };
        return new(fallback, true);
    }

    public async Task<int?> VisitAsync(string owner, bool isAdministrator, string? path, DateOnly? diaryDate, CancellationToken ct)
    {
        if (NotificationTarget.Parse(path) is not { } target ||
            (target.Section == NotificationSection.Diary) != diaryDate.HasValue)
            return null;
        if (!await IsAccessibleAsync(owner, isAdministrator, target, ct))
            return await UnreadAsync(owner, isAdministrator, ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var unread = Visible(owner, isAdministrator).Where(x => x.ReadAtUtc == null);
        IQueryable<InAppNotification> matching;
        switch (target.Section)
        {
            case NotificationSection.Nutrition:
                var nutrition = NotificationTarget.NutritionPath(target.Date!.Value);
                matching = unread.Where(x => x.TargetPath == nutrition || x.TargetPath == nutrition + "&maaltid=Breakfast" ||
                    x.TargetPath == nutrition + "&maaltid=Lunch" || x.TargetPath == nutrition + "&maaltid=Dinner");
                break;
            case NotificationSection.Calendar:
                var calendar = NotificationTarget.CalendarPath(target.Date!.Value);
                var oldCalendar = FormattableString.Invariant($"/kalender?dato={target.Date:yyyy-MM-dd}");
                matching = unread.Where(x => x.TargetPath == calendar || x.TargetPath == oldCalendar);
                break;
            case NotificationSection.Strength:
                var workout = NotificationTarget.StrengthPath(target.ProgramId, target.Id);
                var occurrence = FormattableString.Invariant($"{workout}?planlagt={target.Date:yyyy-MM-dd}");
                matching = target.Date.HasValue ? unread.Where(x => x.TargetPath == occurrence || x.TargetPath == workout)
                    : unread.Where(x => x.TargetPath == workout);
                break;
            case NotificationSection.Diary:
                matching = unread.Where(x => x.TargetPath == NotificationTarget.DiaryPath && x.LocalDate == diaryDate);
                break;
            case NotificationSection.Goals when target.Id == Guid.Empty:
                var goals = await db.PersonalGoals.Where(x => x.UserId == owner).Select(x => x.Id).ToArrayAsync(ct);
                var paths = goals.Select(NotificationTarget.GoalPath).ToArray();
                matching = unread.Where(x => x.Kind == InAppNotificationKind.PersonalGoalReminder && paths.Contains(x.TargetPath));
                break;
            case NotificationSection.Goals:
                var goal = NotificationTarget.GoalPath(target.Id);
                matching = unread.Where(x => x.Kind == InAppNotificationKind.PersonalGoalReminder && x.TargetPath == goal);
                break;
            default:
                matching = unread.Where(x => x.TargetPath == path);
                break;
        }
        await matching.ExecuteUpdateAsync(s => s.SetProperty(x => x.ReadAtUtc, now), ct);
        return await UnreadAsync(owner, isAdministrator, ct);
    }

    private Task<bool> IsAccessibleAsync(string owner, bool isAdministrator, NotificationTarget target, CancellationToken ct) =>
        target.Section switch
        {
            NotificationSection.Run => db.RunningSessions.AnyAsync(x => x.Id == target.Id &&
                db.RunningPlans.Any(p => p.Id == x.PlanId && p.UserId == owner), ct),
            NotificationSection.Strength => db.ProgramWorkouts.AnyAsync(x => x.Id == target.Id && x.ProgramId == target.ProgramId &&
                db.StrengthPrograms.Any(p => p.Id == x.ProgramId && p.UserId == owner), ct),
            NotificationSection.Goals when target.Id != Guid.Empty =>
                db.PersonalGoals.AnyAsync(x => x.Id == target.Id && x.UserId == owner, ct),
            NotificationSection.Registrations => Task.FromResult(isAdministrator),
            _ => Task.FromResult(true)
        };
    // isAdministrator comes only from the server principal, whose roles are refreshed at validation.
    private IQueryable<InAppNotification> Visible(string owner, bool isAdministrator) =>
        db.InAppNotifications.Where(x => x.UserId == owner &&
            (isAdministrator || x.Kind != InAppNotificationKind.AdminRegistrationRequest));

    public static bool IsSafePath(string path) => NotificationTarget.Parse(path) is not null;
    internal static string CalendarPath(DateOnly? date) => date is { } day ? NotificationTarget.CalendarPath(day) : "/kalender";

    public async Task<PushDeviceData> DeviceAsync(string owner, string session, string? binding, string? installationId, CancellationToken ct) =>
        new(options.Value.Configured, options.Value.Configured ? options.Value.PublicKey : null,
            binding is not null && await db.WebPushSubscriptions.AnyAsync(x => x.UserId == owner && x.SessionId == session && x.Binding == binding, ct),
            installationId is not null && await db.WebPushSubscriptions.AnyAsync(x => x.UserId == owner && x.InstallationId == installationId, ct));

    public async Task<PushSaveStatus> SubscribeAsync(string owner, string session, SubscribePushInput input, CancellationToken ct)
    {
        if (!options.Value.Configured) return PushSaveStatus.Unavailable;
        if (!PushEndpointPolicy.IsAllowed(input.Endpoint) || !PushEndpointPolicy.ValidKey(input.P256dh, 65) ||
            !PushEndpointPolicy.ValidKey(input.Auth, 16) || !Guid.TryParseExact(input.Binding, "N", out _) ||
            !Guid.TryParseExact(input.InstallationId, "N", out _)) return PushSaveStatus.Invalid;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Reclaim only this owner's permanently inactive devices. Expired access tokens/sessions
        // deliberately remain eligible: phones must continue receiving push while the app is closed.
        await db.WebPushSubscriptions.Where(x => x.UserId == owner && !db.UserSessions.Any(s =>
            s.Id == x.SessionId && s.UserId == owner && s.RevokedAt == null &&
            db.Users.Any(u => u.Id == owner && u.SecurityStamp == s.SecurityStamp))).ExecuteDeleteAsync(ct);
        var existing = await db.WebPushSubscriptions.SingleOrDefaultAsync(x => x.Endpoint == input.Endpoint || x.Binding == input.Binding, ct);
        // Neither the rotating binding nor the installation ID authorizes cross-owner modification.
        if (existing is not null && (existing.UserId != owner || existing.Binding != input.Binding ||
            existing.Endpoint != input.Endpoint || existing.InstallationId != input.InstallationId)) return PushSaveStatus.Conflict;
        // An installation survives browser logout/login; replace its prior subscription for this
        // authenticated owner rather than consuming another quota slot after each login.
        await db.WebPushSubscriptions.Where(x => x.UserId == owner && x.InstallationId == input.InstallationId &&
            x.Endpoint != input.Endpoint).ExecuteDeleteAsync(ct);
        if (existing is null)
        {
            if (await db.WebPushSubscriptions.CountAsync(x => x.UserId == owner, ct) >= 10) return PushSaveStatus.Limited;
            existing = new WebPushSubscription { Id = Guid.NewGuid(), UserId = owner, Endpoint = input.Endpoint, Binding = input.Binding, InstallationId = input.InstallationId, CreatedAtUtc = clock.GetUtcNow().UtcDateTime };
            db.WebPushSubscriptions.Add(existing);
        }
        existing.SessionId = session; existing.P256dh = input.P256dh; existing.Auth = input.Auth;
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return PushSaveStatus.Saved;
    }
    public Task UnsubscribeAsync(string owner, string installationId, CancellationToken ct) =>
        // Installation identity survives privacy-first local clearing. It never authorizes another owner's rows.
        db.WebPushSubscriptions.Where(x => x.UserId == owner && x.InstallationId == installationId).ExecuteDeleteAsync(ct);

    public async Task<PushSaveStatus> TestAsync(string owner, string binding, CancellationToken ct)
    {
        if (!options.Value.Configured) return PushSaveStatus.Unavailable;
        var now = clock.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var device = await db.WebPushSubscriptions.SingleOrDefaultAsync(x => x.UserId == owner && x.Binding == binding, ct);
        if (device is null) return PushSaveStatus.NotFound;
        // Persisted account-wide cooldown survives restarts and cannot be bypassed by re-subscribing.
        if (await db.InAppNotifications.AnyAsync(x => x.UserId == owner && x.Kind == InAppNotificationKind.PushTest && x.CreatedAtUtc > now.AddMinutes(-5), ct)) return PushSaveStatus.Limited;
        var notification = new InAppNotification { Id = Guid.NewGuid(), UserId = owner, Kind = InAppNotificationKind.PushTest,
            SourceKey = "test:" + Guid.NewGuid().ToString("N"), Title = "Test fra FitnessApp", Message = "Telefonnotifikationer er klar på denne enhed.",
            TargetPath = "/indstillinger/notifikationer", CreatedAtUtc = now, ScheduledAtUtc = now };
        db.InAppNotifications.Add(notification);
        db.NotificationDeliveries.Add(new() { NotificationId = notification.Id, SubscriptionId = device.Id, NextAttemptAtUtc = now });
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return PushSaveStatus.Saved;
    }
    private static InAppNotificationData Map(InAppNotification n) => new(n.Id, n.Kind.ToString(), n.Title, n.Message, n.TargetPath,
        new(DateTime.SpecifyKind(n.CreatedAtUtc, DateTimeKind.Utc)), n.ReadAtUtc is { } read ? new DateTimeOffset(DateTime.SpecifyKind(read, DateTimeKind.Utc)) : null);
}
