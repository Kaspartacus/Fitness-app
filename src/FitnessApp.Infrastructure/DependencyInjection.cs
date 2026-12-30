using FitnessApp.Application.Authentication;
using FitnessApp.Application.Calendar;
using FitnessApp.Application.Email;
using FitnessApp.Application.Goals;
using FitnessApp.Application.Running;
using FitnessApp.Application.Settings;
using FitnessApp.Infrastructure.Authentication;
using FitnessApp.Infrastructure.Calendar;
using FitnessApp.Infrastructure.Email;
using FitnessApp.Infrastructure.Goals;
using FitnessApp.Infrastructure.Persistence;
using FitnessApp.Infrastructure.Running;
using FitnessApp.Infrastructure.Nutrition;
using FitnessApp.Application.Nutrition;
using FitnessApp.Infrastructure.Settings;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FitnessApp.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        string connectionString,
        TimeSpan passwordResetTokenLifetime)
    {
        services.AddDbContext<FitnessDbContext>(options => options.UseSqlite(connectionString));

        services
            .AddIdentityCore<ApplicationUser>(options =>
            {
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                options.User.RequireUniqueEmail = true;
                options.Tokens.PasswordResetTokenProvider = PasswordResetConstants.TokenProviderName;
            })
            .AddRoles<IdentityRole>()
            .AddSignInManager()
            .AddEntityFrameworkStores<FitnessDbContext>()
            .AddTokenProvider<PasswordResetTokenProvider<ApplicationUser>>(
                PasswordResetConstants.TokenProviderName);

        services.Configure<PasswordResetTokenProviderOptions>(options =>
            options.TokenLifespan = passwordResetTokenLifetime);

        services.AddScoped<FitnessApp.Application.Strength.IStrengthProgramService, FitnessApp.Infrastructure.Strength.StrengthProgramService>();
        services.AddScoped<ICalendarService, CalendarService>();
        services.AddScoped<IPersonalGoalService, PersonalGoalService>();
        services.AddScoped<FitnessApp.Application.Badges.IBadgeService, FitnessApp.Infrastructure.Badges.BadgeService>();
        services.AddScoped<IRunningService, RunningService>();
        services.AddScoped<INutritionService, NutritionService>();
        services.AddScoped<FridaImportService>();
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddSingleton<FitnessApp.Infrastructure.Diary.DiaryOperationLocks>();
        services.AddSingleton<FitnessApp.Infrastructure.Diary.DiaryCipher>();
        services.AddScoped<FitnessApp.Application.Diary.IDiaryService, FitnessApp.Infrastructure.Diary.DiaryService>();
        services.AddSingleton<FitnessApp.Application.Diary.IDiaryDictation, FitnessApp.Infrastructure.Diary.WhisperDiaryDictation>();
        services.AddScoped<FitnessApp.Infrastructure.Diary.DiaryCleanup>();
        services.AddScoped<FitnessApp.Application.Notifications.INotificationService, FitnessApp.Infrastructure.Notifications.NotificationService>();
        services.AddScoped<FitnessApp.Infrastructure.Notifications.NotificationScheduler>();
        services.AddScoped<IAuthenticationService, AuthenticationService>();
        services.AddScoped<IAdminBootstrapper, AdminBootstrapper>();
        services.AddScoped<IRegistrationService, RegistrationService>();
        services.AddScoped<IUserAdministrationService, UserAdministrationService>();
        services.AddScoped<IPasswordResetService, PasswordResetService>();

        return services;
    }

    public static IServiceCollection AddEmailDelivery(
        this IServiceCollection services,
        bool? usePickupDirectory = null)
    {
        services.AddSingleton<BoundedEmailQueue>();
        services.AddSingleton<IEmailQueue>(provider => provider.GetRequiredService<BoundedEmailQueue>());
        services.AddSingleton<IEmailSender>(provider => (usePickupDirectory ??
            provider.GetRequiredService<IOptions<EmailDeliveryOptions>>().Value.Transport is "Pickup")
            ? ActivatorUtilities.CreateInstance<PickupDirectoryEmailSender>(provider)
            : ActivatorUtilities.CreateInstance<SmtpEmailSender>(provider));
        services.AddHostedService<EmailDeliveryWorker>();
        return services;
    }
}
