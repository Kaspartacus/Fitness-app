namespace FitnessApp.Application.Diary;

public interface IDiaryDictation
{
    bool IsAvailable { get; }
    // Signed 16-bit little-endian PCM, 16 kHz, one channel. No file header.
    Task<DiaryResult<string>> TranscribeAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct);
}
