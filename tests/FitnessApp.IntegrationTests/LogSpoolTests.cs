using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FitnessApp.IntegrationTests;

public sealed class LogSpoolTests
{
    [Fact]
    public async Task QuietSpoolExpiresOnlyItsOwnOldClosedFiles()
    {
        using var storage = new TestAppStorage();
        var (application, spool) = CreateApplication(storage);
        var clock = new SpoolClock();
        var expired = WriteSlot(spool, 0, clock.GetUtcNow().AddDays(-7).AddHours(-1).UtcDateTime);
        var nearExpiry = WriteSlot(spool, 1, clock.GetUtcNow().AddDays(-7).AddHours(1).UtcDateTime);
        var fresh = WriteSlot(spool, 2, clock.GetUtcNow().AddHours(-1).UtcDateTime);
        var unrelated = Path.Combine(spool, "unrelated.jsonl");
        File.WriteAllText(unrelated, "synthetic");
        File.SetLastWriteTimeUtc(unrelated, clock.GetUtcNow().AddDays(-10).UtcDateTime);

        using var factory = CreateFactory(storage, clock, minimumLevel: "None");
        using var host = factory.WithWebHostBuilder(builder => builder.UseContentRoot(application));
        using var client = CreateClient(host);
        await WaitUntilAsync(() => !File.Exists(expired));
        Assert.True(File.Exists(nearExpiry));

        // The periodic sweep works while the host is quiet, without an incoming log.
        await clock.AdvanceSweepAsync(TimeSpan.FromHours(2));
        await WaitUntilAsync(() => !File.Exists(nearExpiry));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public async Task RotationKeepsFourBoundedSlotsAndRollsAnActiveFileByAge()
    {
        using var storage = new TestAppStorage();
        var (application, spool) = CreateApplication(storage);
        var clock = new SpoolClock();
        const int fileLimit = 5 * 1024 * 1024;
        // Prepopulate every slot. The spool must rotate in place, never create extra files.
        for (var index = 0; index < 4; index++)
        {
            var path = WriteSlot(spool, index, clock.GetUtcNow().AddHours(-4 + index).UtcDateTime);
            using (var file = File.OpenWrite(path)) file.SetLength(fileLimit);
            File.SetLastWriteTimeUtc(path, clock.GetUtcNow().AddHours(-4 + index).UtcDateTime);
        }

        using var factory = CreateFactory(storage, clock);
        using var host = factory.WithWebHostBuilder(builder => builder.UseContentRoot(application));
        using var client = CreateClient(host);
        await clock.WaitForTimerAsync();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FitnessApp.SyntheticSpoolTest");
        KeyValuePair<string, object?>[] payload = [new("{OriginalFormat}", new string('x', 60 * 1024))];
        for (var index = 0; index < 100; index++)
            logger.Log(LogLevel.Information, new EventId(6200, "SyntheticSpoolPayload"), payload, null,
                static (_, _) => "Synthetic spool payload.");
        logger.LogInformation("Synthetic size rotation finished.");

        var next = Path.Combine(spool, "fitness-1.jsonl");
        await WaitUntilAsync(() => Contains(next, "Synthetic size rotation finished."));
        Assert.Equal(4, Directory.GetFiles(spool).Length);
        Assert.All(Directory.GetFiles(spool), path => Assert.InRange(new FileInfo(path).Length, 1, fileLimit));

        await clock.AdvanceSweepAsync(TimeSpan.FromHours(25));
        logger.LogInformation("Synthetic age rotation finished.");
        await WaitUntilAsync(() => Contains(Path.Combine(spool, "fitness-2.jsonl"), "Synthetic age rotation finished."));
        Assert.True(Contains(next, "Synthetic size rotation finished."));
        Assert.Equal(4, Directory.GetFiles(spool).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedSpoolFailsClosedWhileTheHostKeepsServingRequests(bool linkedDirectory)
    {
        if (OperatingSystem.IsWindows()) return; // Windows test workers may not have symlink permission.
        using var storage = new TestAppStorage();
        var (application, spool) = CreateApplication(storage);
        var destination = Path.Combine(Path.GetDirectoryName(storage.DatabasePath)!, "synthetic-protected-dir");
        Directory.CreateDirectory(destination);
        const string sentinel = "synthetic data outside the spool";
        var target = Path.Combine(destination, "fitness-0.jsonl");
        File.WriteAllText(target, sentinel);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddDays(-10));
        if (linkedDirectory)
        {
            Directory.Delete(spool);
            Directory.CreateSymbolicLink(spool, destination);
        }
        else File.CreateSymbolicLink(Path.Combine(spool, "fitness-0.jsonl"), target);

        using var factory = CreateFactory(storage, new SpoolClock());
        using var host = factory.WithWebHostBuilder(builder => builder.UseContentRoot(application));
        using var client = CreateClient(host);
        await WaitUntilAsync(() => factory.LogSink.Entries.Any(entry => entry.Contains("|5200|", StringComparison.Ordinal)));

        using var response = await client.GetAsync("/api/test/admin");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(sentinel, File.ReadAllText(target));
        Assert.Single(Directory.GetFiles(destination));
    }

    private static AuthWebApplicationFactory CreateFactory(TestAppStorage storage, SpoolClock clock,
        string minimumLevel = "Information") => new(
        storage: storage, timeProvider: clock, configurationOverrides: new Dictionary<string, string?>
        {
            ["Logging:Dashboard:Enabled"] = "true",
            // The testing host must still spool to its own content root with this flag set.
            ["Logging:Dashboard:UseStagingDirectory"] = "true",
            ["Logging:LogLevel:Default"] = minimumLevel
        });

    private static HttpClient CreateClient(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    private static (string Application, string Spool) CreateApplication(TestAppStorage storage)
    {
        var application = Path.Combine(Path.GetDirectoryName(storage.DatabasePath)!, "synthetic-application");
        var spool = Path.Combine(application, "App_Data", "logs");
        Directory.CreateDirectory(spool);
        // The minimal host needs an isolated connection string before factory configuration is applied.
        File.WriteAllText(Path.Combine(application, "appsettings.json"), JsonSerializer.Serialize(new
        {
            ConnectionStrings = new { DefaultConnection = $"Data Source={storage.DatabasePath}" }
        }));
        return (application, spool);
    }

    private static string WriteSlot(string directory, int index, DateTime timestamp)
    {
        var path = Path.Combine(directory, $"fitness-{index}.jsonl");
        File.WriteAllText(path, "synthetic");
        File.SetLastWriteTimeUtc(path, timestamp);
        return path;
    }

    private static bool Contains(string path, string marker)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Contains(marker, StringComparison.Ordinal);
        }
        catch (FileNotFoundException) { return false; }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.True(condition(), "The expected spool condition was not observed.");
    }

    private sealed class SpoolClock : TimeProvider
    {
        private readonly TaskCompletionSource<TestTimer> timer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long ticks = DateTimeOffset.UtcNow.UtcTicks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (period != TimeSpan.FromHours(1)) return base.CreateTimer(callback, state, dueTime, period);
            var created = new TestTimer(callback, state);
            timer.SetResult(created);
            return created;
        }

        public Task WaitForTimerAsync() => timer.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public async Task AdvanceSweepAsync(TimeSpan elapsed)
        {
            var sweep = await timer.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Interlocked.Add(ref ticks, elapsed.Ticks);
            sweep.Tick();
        }

        private sealed class TestTimer(TimerCallback callback, object? state) : ITimer
        {
            private volatile bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period) => !disposed;
            public void Tick() { if (!disposed) callback(state); }
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
