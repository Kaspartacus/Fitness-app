using System.Text;
using System.Threading.Channels;
using FitnessApp.Server.Configuration;

namespace FitnessApp.Server.Logging;

// Optional local transport buffer, not another logging framework. Network access and
// retries belong exclusively to Alloy. TryWrite never waits for disk or a collector.
internal sealed class LogSpool(IConfiguration configuration, IWebHostEnvironment environment, IServiceProvider services,
    TimeProvider timeProvider) : BackgroundService
{
    private const string StagingDirectory = "/var/lib/fitness-staging/logs";
    private const int FileCount = 4;
    private const int FileBytes = 5 * 1024 * 1024;
    private const int EntryBytes = 64 * 1024;
    private static readonly TimeSpan SweepInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan Retention = TimeSpan.FromHours(72);
    private static readonly TimeSpan ActiveFileLimit = TimeSpan.FromHours(24);
    private readonly Channel<PendingLog> queue = Channel.CreateBounded<PendingLog>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait
    });
    private readonly bool enabled = configuration.GetValue<bool>("Logging:Dashboard:Enabled");
    private volatile bool ready;

    public bool TryWrite(string line, bool consoleFallback)
    {
        if (!ready) return false;
        // Bound queued memory as well as file sizes. Oversized events remain on console.
        return Encoding.UTF8.GetByteCount(line) <= EntryBytes && queue.Writer.TryWrite(new PendingLog(line, consoleFallback));
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Run(async () =>
    {
        if (!enabled) return;
        PendingLog? pending = null;
        try
        {
            var useStagingDirectory = environment.IsStaging() &&
                configuration.GetValue<bool>("Logging:Dashboard:UseStagingDirectory");
            var directory = useStagingDirectory ? StagingDirectory : Path.Combine(environment.ContentRootPath, "App_Data", "logs");
            RejectLinkedDirectory(directory);
            if (useStagingDirectory && !Directory.Exists(directory))
                throw new IOException("The private staging log mount is unavailable.");
            directory = PrivateDirectory.ResolveAndCreate(directory, environment.ContentRootPath,
                environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"), "Logging spool");
            var slots = Enumerable.Range(0, FileCount)
                .Select(index => Path.Combine(directory, $"fitness-{index}.jsonl")).ToArray();
            FileStream? current = null;
            string? lastSlot = null;
            var openedAt = DateTimeOffset.MinValue;
            ExpireClosedSlots(directory, slots, activeSlot: null);
            // Until the private directory is checked, startup events stay on the console.
            ready = true;

            try
            {
                using var timer = new PeriodicTimer(SweepInterval, timeProvider);
                var sweep = timer.WaitForNextTickAsync(stoppingToken).AsTask();
                var readable = queue.Reader.WaitToReadAsync(stoppingToken).AsTask();
                while (!stoppingToken.IsCancellationRequested)
                {
                    await Task.WhenAny(sweep, readable);
                    if (sweep.IsCompleted)
                    {
                        if (!await sweep) break;
                        if (current is not null && timeProvider.GetUtcNow() - openedAt >= ActiveFileLimit)
                        {
                            await current.DisposeAsync();
                            current = null;
                        }
                        ExpireClosedSlots(directory, slots, current is null ? null : lastSlot);
                        sweep = timer.WaitForNextTickAsync(stoppingToken).AsTask();
                    }

                    if (!readable.IsCompleted) continue;
                    if (!await readable) break;
                    // Yield to maintenance even if a steady stream keeps the queue nonempty.
                    while (!sweep.IsCompleted && queue.Reader.TryRead(out var entry))
                    {
                        pending = entry;
                        var bytes = Encoding.UTF8.GetBytes(entry.Line + "\n");
                        var now = timeProvider.GetUtcNow();
                        if (current is null || now - openedAt >= ActiveFileLimit || current.Length + bytes.Length > FileBytes)
                        {
                            if (current is not null) await current.DisposeAsync();
                            RejectLinkedDirectory(directory);
                            lastSlot = SelectSlot(slots, lastSlot);
                            current = OpenSlot(lastSlot);
                            openedAt = now;
                        }
                        await current.WriteAsync(bytes, stoppingToken);
                        await current.FlushAsync(stoppingToken);
                        pending = null;
                    }
                    readable = queue.Reader.WaitToReadAsync(stoppingToken).AsTask();
                }
            }
            finally { if (current is not null) await current.DisposeAsync(); }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            // Disable until restart, with one safe diagnostic. Never retry or report file paths.
            ready = false;
            queue.Writer.TryComplete();
            services.GetRequiredService<ILogger<LogSpool>>().LogWarning(
                new EventId(5200, "DashboardSpoolUnavailable"), exception,
                "Dashboard log spool unavailable; console logging continues. Restart to retry.");
        }
        finally
        {
            ready = false;
            queue.Writer.TryComplete();
            // Admission is not delivery: replay only entries whose console copy was
            // suppressed. Completion prevents concurrent writers adding after this drain.
            WriteFallback(pending);
            while (queue.Reader.TryRead(out var entry)) WriteFallback(entry);
        }
    }, CancellationToken.None);

    private readonly record struct PendingLog(string Line, bool ConsoleFallback);

    private static void WriteFallback(PendingLog? entry)
    {
        if (entry is not { ConsoleFallback: true } value) return;
        // Already privacy-filtered JSON. Bypass ILogger to avoid re-enqueueing the
        // abandoned event or repeating exception serialization/deduplication.
        try { Console.Error.WriteLine(value.Line); }
        catch (IOException) { /* The console is unavailable too; never retry. */ }
        catch (ObjectDisposedException) { /* The host may be shutting down. */ }
    }

    private void ExpireClosedSlots(string directory, string[] slots, string? activeSlot)
    {
        RejectLinkedDirectory(directory);
        var cutoff = timeProvider.GetUtcNow().UtcDateTime - Retention;
        var expired = slots.Where(slot => slot != activeSlot)
            .Where(slot => ReadSlotWriteTime(slot) is { } modified && modified <= cutoff)
            .ToArray();
        foreach (var slot in expired) File.Delete(slot);
    }

    private static string SelectSlot(string[] slots, string? lastSlot) =>
        slots.Where(slot => slot != lastSlot)
            .OrderBy(slot => ReadSlotWriteTime(slot) ?? DateTime.MinValue).First();

    private static DateTime? ReadSlotWriteTime(string path)
    {
        var slot = new FileInfo(path);
        if (slot.LinkTarget is not null)
            throw new IOException("The log spool contains a linked file.");
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("The log spool contains an unsupported file.");
        return slot.LastWriteTimeUtc;
    }

    private static void RejectLinkedDirectory(string directory)
    {
        var spool = new DirectoryInfo(directory);
        foreach (var component in new[] { spool.Parent!, spool })
        {
            if (component.LinkTarget is not null ||
                (component.Exists && (component.Attributes & FileAttributes.ReparsePoint) != 0))
                throw new IOException("The log spool directory is linked.");
        }
    }

    private static FileStream OpenSlot(string path)
    {
        // Recreate the same slot instead of following or truncating an existing entry.
        // CreateNew also fails closed if a file appears between removal and open.
        if (ReadSlotWriteTime(path) is not null) File.Delete(path);
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.Read | FileShare.Delete,
            Options = FileOptions.Asynchronous
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }
}
