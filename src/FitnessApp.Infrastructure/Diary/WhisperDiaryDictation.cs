using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FitnessApp.Application.Diary;
using Microsoft.Extensions.Configuration;
using Whisper.net;

namespace FitnessApp.Infrastructure.Diary;

internal sealed class WhisperDiaryDictation(IConfiguration configuration) : IDiaryDictation, IDisposable
{
    private const string ModelHash = "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb";
    private readonly string? modelPath = configuration["DiaryDictation:ModelPath"];
    private WhisperFactory? model;

    public bool IsAvailable => File.Exists(modelPath);

    public async Task<DiaryResult<string>> TranscribeAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct)
    {
        float[]? samples = null;
        try
        {
            if (!IsAvailable) return new(DiaryStatus.Unavailable);
            samples = DecodePcm(pcm.Span);
            if (Array.TrueForAll(samples, sample => Math.Abs(sample) < 0.003f))
                return new(DiaryStatus.Success, "");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(55));
            model ??= await LoadModelAsync(timeout.Token);
            if (model is null) return new(DiaryStatus.Unavailable);

            await using var processor = model.CreateBuilder()
                .WithLanguage("da").WithNoContext()
                .WithThreads(Math.Min(Environment.ProcessorCount, 2))
                .Build();
            var text = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(samples, timeout.Token))
            {
                var part = segment.Text.Trim();
                if (part.Length == 0) continue;
                if (text.Length != 0) text.Append(' ');
                text.Append(part);
            }
            timeout.Token.ThrowIfCancellationRequested();
            return new(DiaryStatus.Success, text.ToString());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(DiaryStatus.Unavailable);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Native/decoder messages can contain audio-derived text. Share a constant status only.
            return new(DiaryStatus.Unavailable);
        }
        finally
        {
            if (samples is not null) Array.Clear(samples);
        }
    }

    private async Task<WhisperFactory?> LoadModelAsync(CancellationToken ct)
    {
        await using var file = File.OpenRead(modelPath!);
        var digest = await SHA256.HashDataAsync(file, ct);
        if (!Convert.ToHexStringLower(digest).Equals(ModelHash, StringComparison.Ordinal)) return null;
        return WhisperFactory.FromPath(modelPath!, new() { UseGpu = false });
    }

    private static float[] DecodePcm(ReadOnlySpan<byte> pcm)
    {
        var samples = new float[pcm.Length / 2];
        for (var index = 0; index < samples.Length; index++)
            samples[index] = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(index * 2, 2)) / 32768f;
        return samples;
    }

    public void Dispose() => model?.Dispose();
}
