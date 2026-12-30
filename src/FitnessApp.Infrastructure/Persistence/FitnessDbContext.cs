using FitnessApp.Infrastructure.Diary;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using FitnessApp.Domain.Calendar;
using FitnessApp.Domain.Goals;
using FitnessApp.Domain.Running;
using FitnessApp.Domain.Settings;
using FitnessApp.Domain.Strength;
using FitnessApp.Infrastructure.Badges;
using FitnessApp.Infrastructure.Nutrition;
using FitnessApp.Infrastructure.Notifications;

namespace FitnessApp.Infrastructure.Persistence;

public sealed class FitnessDbContext(DbContextOptions<FitnessDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole, string>(options)
{
    public DbSet<ConsumedRefreshToken> ConsumedRefreshTokens => Set<ConsumedRefreshToken>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

    public DbSet<StrengthProgram> StrengthPrograms => Set<StrengthProgram>();
    public DbSet<ProgramWorkout> ProgramWorkouts => Set<ProgramWorkout>();
    public DbSet<ProgramExercise> ProgramExercises => Set<ProgramExercise>();
    internal DbSet<ProgramExercisePhoto> ProgramExercisePhotos => Set<ProgramExercisePhoto>();
    public DbSet<CatalogExercise> StrengthCatalog => Set<CatalogExercise>();
    public DbSet<ProgramScheduleEntry> ProgramScheduleEntries => Set<ProgramScheduleEntry>();
    public DbSet<CompletedWorkout> CompletedWorkouts => Set<CompletedWorkout>();
    public DbSet<CompletedWorkoutExercise> CompletedWorkoutExercises => Set<CompletedWorkoutExercise>();

    public DbSet<RunningPlan> RunningPlans => Set<RunningPlan>();
    public DbSet<RunningPlanDay> RunningPlanDays => Set<RunningPlanDay>();
    public DbSet<RunningSession> RunningSessions => Set<RunningSession>();
    public DbSet<RunningResult> RunningResults => Set<RunningResult>();
    public DbSet<CalendarOccurrenceMove> CalendarOccurrenceMoves => Set<CalendarOccurrenceMove>();
    public DbSet<PersonalGoal> PersonalGoals => Set<PersonalGoal>();
    public DbSet<BadgeCelebrationReceipt> BadgeCelebrationReceipts => Set<BadgeCelebrationReceipt>();
    internal DbSet<BadgeRollout> BadgeRollouts => Set<BadgeRollout>();
    public DbSet<FridaFood> FridaFoods => Set<FridaFood>();
    public DbSet<NutritionCustomFood> NutritionCustomFoods => Set<NutritionCustomFood>();
    public DbSet<FridaCatalogueRelease> FridaCatalogueReleases => Set<FridaCatalogueRelease>();
    public DbSet<NutritionMeal> NutritionMeals => Set<NutritionMeal>();
    public DbSet<NutritionFoodEntry> NutritionFoodEntries => Set<NutritionFoodEntry>();
    public DbSet<NutritionRecipe> NutritionRecipes => Set<NutritionRecipe>();
    public DbSet<NutritionRecipeIngredient> NutritionRecipeIngredients => Set<NutritionRecipeIngredient>();
    public DbSet<NutritionRecipeCreation> NutritionRecipeCreations => Set<NutritionRecipeCreation>();
    public DbSet<NutritionRecipeAddition> NutritionRecipeAdditions => Set<NutritionRecipeAddition>();
    public DbSet<NutritionFoodAddition> NutritionFoodAdditions => Set<NutritionFoodAddition>();
    public DbSet<UserSettings> UserSettings => Set<UserSettings>();
    public DbSet<InAppNotification> InAppNotifications => Set<InAppNotification>();

    public DbSet<NotificationOccurrence> NotificationOccurrences => Set<NotificationOccurrence>();
    public DbSet<NutritionLogAddition> NutritionLogAdditions => Set<NutritionLogAddition>();
    public DbSet<WebPushSubscription> WebPushSubscriptions => Set<WebPushSubscription>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();

    public DbSet<DiaryEntry> DiaryEntries => Set<DiaryEntry>();
    public DbSet<DiaryProtection> DiaryProtections => Set<DiaryProtection>();
    public DbSet<DiaryGrant> DiaryGrants => Set<DiaryGrant>();
    public DbSet<DiaryMaintenance> DiaryMaintenance => Set<DiaryMaintenance>();
    public DbSet<DiaryReflectionReceipt> DiaryReflectionReceipts => Set<DiaryReflectionReceipt>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<PersonalGoal>(entity =>
        {
            entity.HasKey(goal => new { goal.UserId, goal.Id });
            entity.Property(goal => goal.UserId).HasMaxLength(450);
            entity.Property(goal => goal.Title).HasMaxLength(PersonalGoal.TitleMaxLength).IsRequired();
            entity.Property(goal => goal.Target).HasMaxLength(PersonalGoal.TargetMaxLength);
            entity.Property(goal => goal.Version).IsConcurrencyToken();
            entity.HasIndex(goal => new { goal.UserId, goal.DueDate });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(goal => goal.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<BadgeCelebrationReceipt>(entity =>
        {
            entity.HasKey(receipt => new { receipt.UserId, receipt.Family, receipt.Level });
            entity.Property(receipt => receipt.UserId).HasMaxLength(450);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(receipt => receipt.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<BadgeRollout>().Property(rollout => rollout.Id).ValueGeneratedNever();
        builder.Entity<DiaryEntry>(entity =>
        {
            entity.HasKey(x => new { x.UserId, x.Date });
            entity.Property(x => x.UserId).HasMaxLength(450);
            entity.Property(x => x.Ciphertext).IsRequired();
            entity.Property(x => x.Version).IsConcurrencyToken();
            entity.HasIndex(x => x.ExpiresAtUtc);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<DiaryProtection>(entity =>
        {
            entity.HasKey(x => x.UserId);
            entity.Property(x => x.UserId).HasMaxLength(450);
            entity.Property(x => x.CodeHash).HasMaxLength(1024);
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasOne<ApplicationUser>().WithOne().HasForeignKey<DiaryProtection>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<DiaryGrant>(entity =>
        {
            entity.HasKey(x => x.Hash);
            entity.Property(x => x.Hash).HasMaxLength(64);
            entity.Property(x => x.UserId).HasMaxLength(450);
            entity.HasIndex(x => new { x.UserId, x.SessionId });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<UserSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<DiaryMaintenance>().HasKey(x => x.Id);
        builder.Entity<DiaryReflectionReceipt>(entity =>
        {
            entity.HasKey(x => new { x.UserId, x.Activity, x.ActivityId });
            entity.Property(x => x.UserId).HasMaxLength(450);
            entity.HasIndex(x => x.ExpiresAtUtc);
            entity.HasIndex(x => new { x.UserId, x.Date });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StrengthProgram>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Name).HasMaxLength(100).IsRequired();
            entity.Property(p => p.Version).IsConcurrencyToken();
            entity.HasIndex(p => new { p.UserId, p.CreatedAt });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(p => p.Workouts).WithOne().HasForeignKey(w => w.ProgramId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(p => p.Schedule).WithOne().HasForeignKey(entry => entry.ProgramId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ProgramWorkout>(entity =>
        {
            entity.HasKey(workout => workout.Id);
            entity.Property(workout => workout.Name).HasMaxLength(100).IsRequired();
            entity.HasIndex(workout => new { workout.ProgramId, workout.Position }).IsUnique();
            entity.HasMany(workout => workout.Exercises).WithOne().HasForeignKey(exercise => exercise.WorkoutId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ProgramExercise>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Weight).HasPrecision(7, 2);
            entity.Property(e => e.Note).HasMaxLength(250);
            entity.Property(e => e.CatalogExerciseId).HasMaxLength(60);
            entity.HasIndex(e => new { e.WorkoutId, e.Position }).IsUnique();
        });
        builder.Entity<ProgramExercisePhoto>(entity =>
        {
            entity.HasKey(photo => photo.ExerciseId);
            entity.Property(photo => photo.Content).IsRequired();
            entity.HasOne<StrengthProgram>().WithMany().HasForeignKey(photo => photo.ProgramId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<CatalogExercise>(entity =>
        {
            entity.HasKey(exercise => exercise.Id);
            entity.Property(exercise => exercise.Id).HasMaxLength(60);
            entity.Property(exercise => exercise.Name).HasMaxLength(100).IsRequired();
            entity.Property(exercise => exercise.Category).HasMaxLength(30).IsRequired();
            entity.Property(exercise => exercise.SearchAliases).HasMaxLength(400).IsRequired();
            entity.Property(exercise => exercise.ImageAlt).HasMaxLength(250).IsRequired();
            entity.HasData(FitnessApp.Infrastructure.Strength.StrengthCatalogSeed.Create());
        });
        builder.Entity<ProgramScheduleEntry>(entity =>
        {
            entity.HasKey(entry => entry.Id);
            entity.HasIndex(entry => new { entry.ProgramId, entry.DayOfWeek }).IsUnique();
            entity.HasOne<ProgramWorkout>().WithMany().HasForeignKey(entry => entry.WorkoutId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<CompletedWorkout>(entity =>
        {
            entity.HasKey(workout => workout.Id);
            entity.Property(workout => workout.WorkoutName).HasMaxLength(100).IsRequired();
            entity.HasIndex(workout => new { workout.UserId, workout.CompletedAt });
            entity.HasIndex(workout => new { workout.UserId, workout.CompletionId }).IsUnique();
            entity.HasIndex(workout => new
                { workout.UserId, workout.ProgramId, workout.WorkoutId, workout.ScheduledOccurrenceDate })
                .IsUnique()
                .HasFilter("\"ScheduledOccurrenceDate\" IS NOT NULL");
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(workout => workout.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(workout => workout.Exercises).WithOne().HasForeignKey(exercise => exercise.CompletedWorkoutId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<CompletedWorkoutExercise>(entity =>
        {
            entity.HasKey(exercise => exercise.Id);
            entity.Property(exercise => exercise.Name).HasMaxLength(100).IsRequired();
            entity.Property(exercise => exercise.Weight).HasPrecision(7, 2);
            entity.Property(exercise => exercise.Note).HasMaxLength(StrengthRules.MaxNoteLength);
            entity.Property(exercise => exercise.CatalogExerciseId).HasMaxLength(60);
            entity.HasIndex(exercise => new { exercise.CompletedWorkoutId, exercise.Position }).IsUnique();
        });

        builder.Entity<RunningPlan>(entity =>
        {
            entity.HasKey(plan => plan.Id);
            entity.Property(plan => plan.Version).IsConcurrencyToken();
            entity.Property(plan => plan.ThirtyMinuteDistanceKm).HasPrecision(5, 2);
            entity.Property(plan => plan.TargetDistanceKm).HasPrecision(5, 2);
            entity.Property(plan => plan.RecentWeeklyDistanceKm).HasPrecision(5, 2);
            entity.Property(plan => plan.RecentLongestRunKm).HasPrecision(5, 2);
            entity.Property(plan => plan.RecentResultDistanceKm).HasPrecision(5, 2);
            entity.HasIndex(plan => new { plan.UserId, plan.CreatedAtUtc });
            entity.HasIndex(plan => plan.UserId).IsUnique().HasFilter("\"IsActive\" = 1");
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(plan => plan.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(plan => plan.SelectedDays).WithOne().HasForeignKey(day => day.PlanId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(plan => plan.Sessions).WithOne().HasForeignKey(session => session.PlanId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<RunningPlanDay>(entity =>
        {
            entity.HasKey(day => day.Id);
            entity.HasIndex(day => new { day.PlanId, day.DayOfWeek }).IsUnique();
        });
        builder.Entity<RunningSession>(entity =>
        {
            entity.HasKey(session => session.Id);
            entity.Property(session => session.PlannedDistanceKm).HasPrecision(5, 2);
            entity.Property(session => session.Structure).HasMaxLength(RunningRules.MaxStructureLength).IsRequired();
            entity.HasIndex(session => new { session.PlanId, session.Date }).IsUnique();
            entity.HasIndex(session => new { session.PlanId, session.Position }).IsUnique();
        });
        builder.Entity<RunningResult>(entity =>
        {
            entity.HasKey(result => result.Id);
            entity.Property(result => result.DistanceKm).HasPrecision(5, 2);
            entity.Property(result => result.Note).HasMaxLength(RunningRules.MaxNoteLength);
            entity.Property(result => result.Version).IsConcurrencyToken();
            entity.HasIndex(result => new { result.UserId, result.Date });
            entity.HasIndex(result => new { result.UserId, result.CompletionId }).IsUnique();
            entity.HasIndex(result => result.SessionId).IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(result => result.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<RunningSession>().WithOne().HasForeignKey<RunningResult>(result => result.SessionId)
                .OnDelete(DeleteBehavior.SetNull);
        });
        builder.Entity<CalendarOccurrenceMove>(entity =>
        {
            entity.HasKey(move => move.Id);
            entity.Property(move => move.UserId).HasMaxLength(450).IsRequired();
            entity.Property(move => move.Kind).HasConversion<int>();
            entity.HasIndex(move => new
            {
                move.UserId,
                move.Kind,
                move.ScopeId,
                move.SourceId,
                move.OriginalDate
            }).IsUnique();
            entity.HasIndex(move => new { move.UserId, move.Kind, move.OriginalDate });
            entity.HasIndex(move => new { move.UserId, move.Kind, move.TargetDate });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(move => move.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<FridaFood>(entity =>
        {
            entity.HasKey(food => food.FoodId);
            entity.Property(food => food.DanishName).HasMaxLength(500).IsRequired();
            entity.Property(food => food.FoodGroup).HasMaxLength(300).IsRequired();
            entity.Property(food => food.SearchName).HasMaxLength(700).IsRequired();
            entity.Property(food => food.PublishedNutrientsJson).IsRequired();
            entity.HasIndex(food => food.SearchName);
        });
        builder.Entity<NutritionCustomFood>(entity =>
        {
            entity.HasKey(food => food.Id);
            entity.Property(food => food.UserId).HasMaxLength(450).IsRequired();
            entity.Property(food => food.Name).HasMaxLength(120).IsRequired();
            entity.Property(food => food.SearchName).HasMaxLength(200).IsRequired();
            entity.Property(food => food.CreatedAtUtc).IsRequired();
            entity.HasIndex(food => new { food.UserId, food.SearchName });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(food => food.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<FridaCatalogueRelease>(entity =>
        {
            entity.HasKey(release => release.Id);
            entity.Property(release => release.Version).HasMaxLength(32).IsRequired();
            entity.Property(release => release.SourceUrl).HasMaxLength(1024).IsRequired();
            entity.Property(release => release.Checksum).HasMaxLength(64).IsRequired();
        });
        builder.Entity<NutritionMeal>(entity =>
        {
            entity.HasKey(meal => meal.Id);
            entity.Property(meal => meal.UserId).HasMaxLength(450).IsRequired();
            entity.Property(meal => meal.Slot).HasConversion<int>();
            entity.HasIndex(meal => new { meal.UserId, meal.Date, meal.Slot }).IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(meal => meal.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(meal => meal.Entries).WithOne(entry => entry.Meal).HasForeignKey(entry => entry.MealId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<NutritionFoodEntry>(entity =>
        {
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.Name).HasMaxLength(500).IsRequired();
            entity.Property(entry => entry.FoodGroup).HasMaxLength(300).IsRequired();
            entity.Property(entry => entry.CatalogueVersion).HasMaxLength(32).IsRequired();
        });
        builder.Entity<NutritionRecipe>(entity =>
        {
            entity.HasKey(recipe => recipe.Id);
            entity.Property(recipe => recipe.UserId).HasMaxLength(450).IsRequired();
            entity.Property(recipe => recipe.Name).HasMaxLength(160).IsRequired();
            entity.Property(recipe => recipe.CreatedFromSlot).HasConversion<int>();
            entity.HasIndex(recipe => new { recipe.UserId, recipe.Name });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(recipe => recipe.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(recipe => recipe.Ingredients).WithOne(ingredient => ingredient.Recipe)
                .HasForeignKey(ingredient => ingredient.RecipeId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<NutritionRecipeIngredient>(entity =>
        {
            entity.HasKey(ingredient => ingredient.Id);
            entity.Property(ingredient => ingredient.Name).HasMaxLength(500).IsRequired();
            entity.Property(ingredient => ingredient.FoodGroup).HasMaxLength(300).IsRequired();
            entity.Property(ingredient => ingredient.CatalogueVersion).HasMaxLength(32).IsRequired();
        });
        builder.Entity<NutritionRecipeCreation>(entity =>
        {
            entity.HasKey(creation => new { creation.UserId, creation.RequestId });
            entity.Property(creation => creation.UserId).HasMaxLength(450).IsRequired();
            entity.Property(creation => creation.Slot).HasConversion<int>();
            entity.Property(creation => creation.Name).HasMaxLength(160).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(creation => creation.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<NutritionRecipeAddition>(entity =>
        {
            entity.HasKey(addition => new { addition.UserId, addition.RequestId });
            entity.Property(addition => addition.UserId).HasMaxLength(450).IsRequired();
            entity.Property(addition => addition.Slot).HasConversion<int>();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(addition => addition.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<NutritionFoodAddition>(entity =>
        {
            entity.HasKey(addition => new { addition.UserId, addition.RequestId });
            entity.Property(addition => addition.UserId).HasMaxLength(450).IsRequired();
            entity.Property(addition => addition.Slot).HasConversion<int>();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(addition => addition.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserSettings>(entity =>
        {
            entity.HasKey(settings => settings.UserId);
            entity.Property(settings => settings.UserId).HasMaxLength(450);
            entity.Property(settings => settings.HeightCm).HasPrecision(5, 1);
            entity.Property(settings => settings.WeightKg).HasPrecision(5, 1);
            // Retired UI preference retained only to restore independent opt-outs on rollback.
            entity.Property<bool>("LegacyAdminRequestNotificationsEnabled").HasDefaultValue(true);
            entity.Property(settings => settings.RunningNotificationsEnabled).HasDefaultValue(true);
            entity.Property(settings => settings.StrengthNotificationsEnabled).HasDefaultValue(true);
            entity.Property(settings => settings.MealRemindersEnabled).HasDefaultValue(true);
            entity.Property(settings => settings.NutritionProgressEnabled).HasDefaultValue(true);
            entity.Property(settings => settings.Theme).HasMaxLength(5).HasDefaultValue("dark");
            entity.Property(settings => settings.TimeZoneId).HasMaxLength(100).HasDefaultValue("Europe/Copenhagen");
            entity.HasOne<ApplicationUser>().WithOne().HasForeignKey<UserSettings>(settings => settings.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<InAppNotification>(entity =>
        {
            entity.HasKey(notification => notification.Id);
            entity.Property(notification => notification.UserId).HasMaxLength(450).IsRequired();
            entity.Property(notification => notification.Kind).HasConversion<int>();
            entity.Property(notification => notification.SourceKey).HasMaxLength(200).IsRequired();
            entity.Property(notification => notification.Title).HasMaxLength(160).IsRequired();
            entity.Property(notification => notification.Message).HasMaxLength(500).IsRequired();
            entity.Property(notification => notification.TargetPath).HasMaxLength(300).IsRequired();
            entity.HasIndex(notification => new { notification.UserId, notification.SourceKey }).IsUnique();
            entity.HasIndex(notification => new { notification.UserId, notification.ReadAtUtc, notification.CreatedAtUtc });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(notification => notification.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<NotificationOccurrence>(entity =>
        {
            entity.HasKey(x => new { x.UserId, x.Date, x.Slot });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<NutritionLogAddition>(entity =>
        {
            entity.HasKey(x => x.Sequence);
            entity.Property(x => x.Sequence).ValueGeneratedOnAdd();
            entity.HasIndex(x => x.EntryId).IsUnique();
            entity.HasIndex(x => new { x.UserId, x.Date, x.Sequence });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<WebPushSubscription>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.Endpoint).IsUnique();
            entity.HasIndex(x => x.Binding).IsUnique();
            entity.HasIndex(x => new { x.UserId, x.InstallationId }).IsUnique();
            entity.Property(x => x.Endpoint).HasMaxLength(2048);
            entity.Property(x => x.P256dh).HasMaxLength(100);
            entity.Property(x => x.Auth).HasMaxLength(32);
            entity.Property(x => x.Binding).HasMaxLength(64);
            entity.Property(x => x.InstallationId).HasMaxLength(32);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<UserSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<NotificationDelivery>(entity =>
        {
            entity.HasKey(x => new { x.NotificationId, x.SubscriptionId });
            entity.HasIndex(x => new { x.Finished, x.NextAttemptAtUtc });
            entity.HasOne<InAppNotification>().WithMany().HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<WebPushSubscription>().WithMany().HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(user => user.DisplayName).HasMaxLength(100).IsRequired();
            entity.Property(user => user.ApprovalStatus).HasConversion<int>().IsRequired();
            entity.Property(user => user.DecidedByUserId).HasMaxLength(450);
            entity.HasIndex(user => new { user.ApprovalStatus, user.RegisteredAt });
        });

        builder.Entity<ConsumedRefreshToken>(entity =>
        {
            entity.HasKey(token => token.Hash);
            entity.Property(token => token.Hash).HasMaxLength(64);
            entity.HasIndex(token => token.SessionId);
            entity.HasOne<UserSession>().WithMany().HasForeignKey(token => token.SessionId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserSession>(entity =>
        {
            entity.HasKey(session => session.Id);
            entity.Property(session => session.Id).HasMaxLength(32);
            entity.Property(session => session.RefreshTokenHash).HasMaxLength(64);
            entity.HasIndex(session => session.RefreshTokenHash).IsUnique();
            entity.Property(session => session.SecurityStamp).HasMaxLength(450);
            entity.HasIndex(session => new { session.UserId, session.RevokedAt });
            entity.HasOne(session => session.User)
                .WithMany(user => user.Sessions)
                .HasForeignKey(session => session.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
