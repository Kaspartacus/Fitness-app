using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FitnessApp.Application.Diary;
using Microsoft.Extensions.Configuration;
using Whisper.net;

namespace FitnessApp.Infrastructure.Diary;

internal sealed class WhisperDiaryDictation(IConfiguration configuration) : IDiaryDictation, IDisposable
{
    private const string DanishModelHash = "55e73c83b66e38a34484c715325f602f3f5aba6d4db1958541d7244c032546ab";
    private const string PreviousModelHash = "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb";
    private readonly string? modelPath = configuration["DiaryDictation:ModelPath"];
    private (WhisperFactory Factory, bool Danish)? model;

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
            if (model is not { } loaded) return new(DiaryStatus.Unavailable);

            var builder = loaded.Factory.CreateBuilder()
                .WithLanguage("da").WithNoContext()
                .WithThreads(Math.Min(Environment.ProcessorCount, 2));
            if (loaded.Danish)
            {
                // Whisper processes 320 samples per audio frame at 16 kHz. Leave
                // a little padding so short recordings do not use a 30-second window.
                var contextFrames = Math.Max(256, (samples.Length + 319) / 320 + 128);
                if (contextFrames < 1500)
                {
                    builder.WithAudioContextSize(contextFrames);
                    builder.WithBeamSearchSamplingStrategy(search => search.WithBeamSize(5));
                }
                else
                {
                    // Repeated decoding at higher temperatures can exhaust the time limit on long clips.
                    builder.WithTemperatureInc(0);
                }
            }
            await using var processor = builder.Build();
            var text = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(samples, timeout.Token))
            {
                var part = segment.Text.Trim();
                if (part.Length == 0) continue;
                if (text.Length != 0) text.Append(' ');
                text.Append(part);
            }
            timeout.Token.ThrowIfCancellationRequested();
            if (loaded.Danish && text.Length > 0)
            {
                text[0] = char.ToUpperInvariant(text[0]);
                if (char.IsLetterOrDigit(text[^1])) text.Append('.');
            }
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

    private async Task<(WhisperFactory Factory, bool Danish)?> LoadModelAsync(CancellationToken ct)
    {
        await using var file = File.OpenRead(modelPath!);
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        if (digest is not (DanishModelHash or PreviousModelHash)) return null;
        var danish = digest == DanishModelHash;
        var factory = WhisperFactory.FromPath(modelPath!, new()
        {
            UseGpu = false,
            UseFlashAttention = danish
        });
        return (factory, danish);
    }

    private static float[] DecodePcm(ReadOnlySpan<byte> pcm)
    {
        var samples = new float[pcm.Length / 2];
        for (var index = 0; index < samples.Length; index++)
            samples[index] = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(index * 2, 2)) / 32768f;
        return samples;
    }

    public void Dispose() => model?.Factory.Dispose();
}
