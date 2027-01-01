using System.Globalization;
using System.Text.Json;
using FitnessApp.Application.Calendar;
using FitnessApp.Application.Nutrition;
using FitnessApp.Domain.Nutrition;
using FitnessApp.Domain.Settings;
using FitnessApp.Domain.Users;
using FitnessApp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FitnessApp.Infrastructure.Notifications;

public sealed class NotificationScheduler(FitnessDbContext db, ICalendarService calendar, INutritionService nutrition,
    TimeProvider clock, IWebPushSender sender, IOptions<WebPushOptions> options,
    Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? diaryProtection = null)
{
    public async Task TickAsync(CancellationToken ct)
    {
        var owners = await db.Users.AsNoTracking().Where(x => x.ApprovalStatus == AccountApprovalStatus.Approved).Select(x => x.Id).ToListAsync(ct);
        foreach (var owner in owners)
        {
            var settings = await db.UserSettings.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == owner, ct) ?? new UserSettings { UserId = owner };
            foreach (var due in NotificationSchedule.Due(clock.GetUtcNow(), settings.TimeZoneId))
                if (due.Slot != NotificationSchedule.PersonalGoalSlot || settings.PersonalGoalRemindersEnabled)
                    await CreateAsync(owner, due, ct);
        }
        if (options.Value.Configured) await DeliverAsync(ct);
    }

    public async Task CreateAsync(string owner, ScheduledNotification due, CancellationToken ct)
    {
        // SQLite serializes the decision, cursor advancement, inbox row and device outbox in one transaction.
        // A primary key also guards the occurrence if two server workers overlap.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var recorded = await db.NotificationOccurrences.AnyAsync(x => x.UserId == owner && x.Date == due.Date && x.Slot == due.Slot, ct);
        if (recorded && due.Slot != NotificationSchedule.PersonalGoalSlot) return;
        if (!await db.Users.AnyAsync(x => x.Id == owner && x.ApprovalStatus == AccountApprovalStatus.Approved, ct)) return;
        var now = clock.GetUtcNow().UtcDateTime;
        if (now < due.ScheduledAtUtc || now - due.ScheduledAtUtc > NotificationSchedule.LatenessWindow) return;
        var settings = await db.UserSettings.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == owner, ct) ?? new UserSettings { UserId = owner };
        if (!recorded)
            db.NotificationOccurrences.Add(new() { UserId = owner, Date = due.Date, Slot = due.Slot, ScheduledAtUtc = due.ScheduledAtUtc });
        if (due.Slot == NotificationSchedule.PersonalGoalSlot)
        {
            if (settings.PersonalGoalRemindersEnabled)
                await CreatePersonalGoalRemindersAsync(owner, due, now, ct);
        }
        else
        {
            var previous = await db.InAppNotifications.Where(x => x.UserId == owner && x.LocalDate == due.Date && x.Kind == InAppNotificationKind.NutritionProgress)
                .Select(x => (long?)x.FoodSequence).MaxAsync(ct) ?? 0;
            var candidate = await CandidateAsync(owner, settings, due.Date, due.Slot, previous, ct);
            if (candidate is not null)
                await QueueAsync([new InAppNotification { Id = Guid.NewGuid(), UserId = owner,
                    SourceKey = $"scheduled:{due.Date:yyyy-MM-dd}:{due.Slot}", Kind = candidate.Kind,
                    Title = candidate.Title, Message = candidate.Message, TargetPath = candidate.Path,
                    CreatedAtUtc = now, ScheduledAtUtc = due.ScheduledAtUtc, LocalDate = due.Date, ScheduleSlot = due.Slot,
                    FoodSequence = candidate.Sequence, PreviousFoodSequence = previous }], owner, now, ct);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task CreatePersonalGoalRemindersAsync(string owner, ScheduledNotification due, DateTime now, CancellationToken ct)
    {
        var lastEligibleDay = DateOnly.FromDayNumber(Math.Min(due.Date.DayNumber + 3, DateOnly.MaxValue.DayNumber));
        var weekly = due.Date.DayOfWeek == DayOfWeek.Monday;
        var goals = await db.PersonalGoals.AsNoTracking()
            .Where(x => x.UserId == owner && x.CompletedAtUtc == null &&
                ((weekly && x.DueDate == null) || (x.DueDate >= due.Date && x.DueDate <= lastEligibleDay)))
            .Select(x => new { x.Id, x.Title, x.DueDate }).ToListAsync(ct);
        var existing = (await db.InAppNotifications.Where(x => x.UserId == owner &&
                x.Kind == InAppNotificationKind.PersonalGoalReminder && x.LocalDate == due.Date)
            .Select(x => x.SourceKey).ToListAsync(ct)).ToHashSet();
        var notifications = new List<InAppNotification>();
        foreach (var goal in goals)
        {
            // A date edit inside the same window cannot produce a second reminder for the same goal and day.
            var source = FormattableString.Invariant($"goal:{goal.Id:N}:{due.Date:yyyy-MM-dd}");
            if (!NotificationSchedule.IsPersonalGoalDue(due.Date, goal.DueDate) || existing.Contains(source)) continue;
            notifications.Add(new()
            {
                Id = Guid.NewGuid(), UserId = owner, SourceKey = source, Kind = InAppNotificationKind.PersonalGoalReminder,
                Title = "Husk dit mål", Message = goal.DueDate is { } deadline
                    ? $"“{goal.Title}” · Måldato {deadline.ToString("d. MMMM yyyy", CultureInfo.GetCultureInfo("da-DK"))}"
                    : $"“{goal.Title}” · Ingen måldato",
                TargetPath = NotificationTarget.GoalPath(goal.Id), CreatedAtUtc = now, ScheduledAtUtc = due.ScheduledAtUtc,
                LocalDate = due.Date, ScheduleSlot = due.Slot, PersonalGoalDueDate = goal.DueDate
            });
        }
        await QueueAsync(notifications, owner, now, ct);
    }

    private async Task QueueAsync(IReadOnlyCollection<InAppNotification> notifications, string owner, DateTime now, CancellationToken ct)
    {
        if (notifications.Count == 0) return;
        var devices = await ActiveDevices(owner).Select(x => x.Id).ToListAsync(ct);
        foreach (var notification in notifications)
        {
            db.InAppNotifications.Add(notification);
            foreach (var device in devices)
                db.NotificationDeliveries.Add(new() { NotificationId = notification.Id, SubscriptionId = device, NextAttemptAtUtc = now });
        }
    }

    private IQueryable<WebPushSubscription> ActiveDevices(string owner) => db.WebPushSubscriptions.Where(x => x.UserId == owner &&
        db.UserSessions.Any(s => s.Id == x.SessionId && s.UserId == owner && s.RevokedAt == null &&
            db.Users.Any(u => u.Id == owner && u.ApprovalStatus == AccountApprovalStatus.Approved && u.SecurityStamp == s.SecurityStamp)));

    private async Task<Candidate?> CandidateAsync(string owner, UserSettings settings, DateOnly date, int slot, long previous, CancellationToken ct)
    {
        if (slot == 4)
        {
            if (!settings.DiaryRemindersEnabled) return null;
            var now = clock.GetUtcNow().UtcDateTime;
            // A live reflection contains saved text. Suppress the reminder even if the reflection key is unavailable.
            if (await db.DiaryReflectionReceipts.AsNoTracking().AnyAsync(x =>
                    x.UserId == owner && x.Date == date && x.Ciphertext != null && x.ExpiresAtUtc > now, ct))
                return null;
            var entry = await db.DiaryEntries.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == owner && x.Date == date && x.ExpiresAtUtc > now, ct);
            // No plaintext content flag is persisted; the scheduler decrypts only this one row.
            // A missing encryption key must suppress rather than send a potentially incorrect reminder.
            bool hasContent;
            try { hasContent = entry is not null && !string.IsNullOrWhiteSpace(new FitnessApp.Infrastructure.Diary.DiaryCipher(
                diaryProtection ?? throw new InvalidOperationException("Diary key provider is required.")).Decrypt(owner, date, entry.Ciphertext)); }
            catch (System.Security.Cryptography.CryptographicException) { return null; }
            if (!FitnessApp.Domain.Diary.DiaryRules.ShouldRemind(settings.DiaryRemindersEnabled, hasContent)) return null;
            return new(InAppNotificationKind.DiaryReminder, "Tid til din dagbog", "Har du lyst til at skrive lidt om din dag?",
                "/dagbog?iDag=true", 0, "Har du lyst til at skrive lidt om din dag?");
        }
        if (slot == 0)
        {
            var day = await calendar.GetRangeAsync(owner, date, date, ct);
            var activities = day.Activities.Where(x => x.Date == date && x.State == CalendarActivityState.Planned &&
                (x.Type == CalendarActivityType.Running ? settings.RunningNotificationsEnabled : settings.StrengthNotificationsEnabled)).ToArray();
            if (activities.Length == 0) return null;
            var path = NotificationService.CalendarPath(date);
            if (activities.Length == 1)
            {
                var activity = activities[0];
                if (activity.RunningSessionId is { } run) path = $"/loeb/plan/{run}";
                else if (activity.StrengthProgramId is { } program && activity.StrengthWorkoutId is { } workout)
                    path = $"/styrke/{program}/træninger/{workout}/aktiv?planlagt={activity.PlannedDate ?? date:yyyy-MM-dd}";
            }
            var names = string.Join(", ", activities.Select(x => string.IsNullOrWhiteSpace(x.Title)
                ? x.Type == CalendarActivityType.Running ? "Løbetur" : "Styrketræning" : x.Title));
            return new(InAppNotificationKind.TrainingReminder, "Dagens træning", Clip(names, 450), path, 0,
                activities.Length == 1 ? Clip(names, 120) : $"Du har {activities.Length} træninger i kalenderen i dag.");
        }
        var mealSlot = slot switch { 1 => NutritionMealSlot.Breakfast, 2 => NutritionMealSlot.Lunch, 3 => NutritionMealSlot.Dinner, _ => (NutritionMealSlot)(-1) };
        if ((int)mealSlot < 0) return null;
        var dayNutrition = await nutrition.GetDayAsync(owner, date, ct);
        var mealHasFood = dayNutrition.Meals.Any(x => x.Slot == mealSlot && x.Entries.Count > 0);
        var sequence = await db.NutritionLogAdditions.Where(x => x.UserId == owner && x.Date == date).Select(x => (long?)x.Sequence).MaxAsync(ct) ?? 0;
        var kind = NotificationSchedule.SelectNutrition(mealHasFood, settings.MealRemindersEnabled, settings.NutritionProgressEnabled, sequence, previous);
        var mealName = slot switch { 1 => "morgenmad", 2 => "frokost", _ => "aftensmad" };
        if (kind == InAppNotificationKind.MealReminder)
            return new(kind.Value, $"Husk din {mealName}", $"Du har ikke registreret {mealName} i dag.", $"/kost?dato={date:yyyy-MM-dd}&maaltid={mealSlot}", sequence, $"Husk at registrere din {mealName}.");
        if (kind != InAppNotificationKind.NutritionProgress) return null;
        var totals = dayNutrition.Totals; var target = dayNutrition.Target;
        var message = string.Join(" · ", new[] {
            Nutrient("Energi", totals.EnergyKcal, target?.EnergyKcal, "kcal"),
            Nutrient("Protein", totals.Protein, target?.Protein, "g"),
            Nutrient("Fedt", totals.Fat, target?.Fat, "g"),
            Nutrient("Kulhydrat", totals.Carbohydrate, target?.Carbohydrate, "g"),
            Nutrient("Sukker", totals.Sugar, target?.Sugar, "g") });
        return new(kind.Value, "Din kost i dag", message, $"/kost?dato={date:yyyy-MM-dd}", sequence,
            Nutrient("Energi", totals.EnergyKcal, target?.EnergyKcal, "kcal") + ". Se alle næringsstoffer i appen.");
    }

    public async Task DeliverAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var pending = await db.NotificationDeliveries.AsNoTracking().Where(x => !x.Finished && x.NextAttemptAtUtc <= now).OrderBy(x => x.NextAttemptAtUtc).Take(100).ToListAsync(ct);
        foreach (var delivery in pending)
        {
            now = clock.GetUtcNow().UtcDateTime;
            // Atomic lease; attempts are persisted before the network call, bounding retries even after crashes.
            var claimed = await db.NotificationDeliveries.Where(x => x.NotificationId == delivery.NotificationId && x.SubscriptionId == delivery.SubscriptionId && !x.Finished && x.NextAttemptAtUtc <= now && x.Attempts < 3)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Attempts, x => x.Attempts + 1).SetProperty(x => x.NextAttemptAtUtc, now.AddSeconds(60)), ct);
            if (claimed == 0)
            {
                if (delivery.Attempts >= 3) await FinishAsync(delivery, ct);
                continue;
            }
            db.ChangeTracker.Clear();
            var n = await db.InAppNotifications.SingleAsync(x => x.Id == delivery.NotificationId, ct);
            var device = await ActiveDevices(n.UserId).SingleOrDefaultAsync(x => x.Id == delivery.SubscriptionId, ct);
            if (device is null || n.ScheduledAtUtc is not { } scheduled || now - scheduled > NotificationSchedule.LatenessWindow)
            { await FinishAsync(delivery, ct); continue; }
            var settings = await db.UserSettings.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == n.UserId, ct) ?? new UserSettings();
            var shortBody = n.Message;
            if (n.Kind == InAppNotificationKind.PersonalGoalReminder)
            {
                if (!await CanDeliverPersonalGoalAsync(n, settings, ct)) { await FinishAsync(delivery, ct); continue; }
            }
            else if (n.Kind != InAppNotificationKind.PushTest)
            {
                if (n.LocalDate is not { } date || n.ScheduleSlot is not { } slot) { await FinishAsync(delivery, ct); continue; }
                var candidate = await CandidateAsync(n.UserId, settings, date, slot, n.PreviousFoodSequence, ct);
                if (candidate is null || candidate.Kind != n.Kind) { await FinishAsync(delivery, ct); continue; }
                n.Title = candidate.Title; n.Message = candidate.Message; n.TargetPath = candidate.Path;
                n.FoodSequence = candidate.Sequence;
                shortBody = candidate.ShortMessage;
                await db.SaveChangesAsync(ct);
            }
            var detailed = settings.DetailedPushPreviews && n.Kind != InAppNotificationKind.PersonalGoalReminder;
            var payload = JsonSerializer.Serialize(new { id = n.Id, binding = device.Binding,
                title = detailed ? n.Title : "FitnessApp",
                body = detailed ? shortBody : "Du har en ny besked i FitnessApp.",
                path = $"/notifikationer/{n.Id}" });
            var ttl = Math.Max(1, (int)(scheduled.Add(NotificationSchedule.LatenessWindow) - clock.GetUtcNow().UtcDateTime).TotalSeconds);
            var result = await sender.SendAsync(device, payload, n.Id.ToString("N"), ttl, ct);
            if (result == PushDeliveryResult.Expired)
                await db.WebPushSubscriptions.Where(x => x.Id == device.Id).ExecuteDeleteAsync(ct);
            else if (result != PushDeliveryResult.Retry || delivery.Attempts >= 2) await FinishAsync(delivery, ct);
            db.ChangeTracker.Clear();
        }
    }

    private Task<bool> CanDeliverPersonalGoalAsync(InAppNotification notice, UserSettings settings, CancellationToken ct)
    {
        if (!settings.PersonalGoalRemindersEnabled || notice.LocalDate is not { } date ||
            !NotificationSchedule.IsPersonalGoalDue(date, notice.PersonalGoalDueDate) ||
            NotificationTarget.Parse(notice.TargetPath) is not { Section: NotificationSection.Goals } target)
            return Task.FromResult(false);
        return db.PersonalGoals.AnyAsync(x => x.UserId == notice.UserId && x.Id == target.Id &&
            x.CompletedAtUtc == null && x.DueDate == notice.PersonalGoalDueDate, ct);
    }

    private Task FinishAsync(NotificationDelivery d, CancellationToken ct) => db.NotificationDeliveries.Where(x => x.NotificationId == d.NotificationId && x.SubscriptionId == d.SubscriptionId)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.Finished, true), ct);
    private static string Clip(string value, int length) => value.Length > length ? value[..length] + "…" : value;
    private static string Nutrient(string name, decimal? total, decimal? target, string unit) =>
        $"{name}: {(total is { } value ? value.ToString("0.#", CultureInfo.GetCultureInfo("da-DK")) : "ukendt")}" +
        (target is { } goal ? $" / {goal.ToString("0.#", CultureInfo.GetCultureInfo("da-DK"))}" : "") + $" {unit}";
    private sealed record Candidate(InAppNotificationKind Kind, string Title, string Message, string Path, long Sequence, string ShortMessage);
}
