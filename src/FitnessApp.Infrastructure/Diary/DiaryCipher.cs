using System.Globalization;
using FitnessApp.Application.Diary;
using Microsoft.AspNetCore.DataProtection;

namespace FitnessApp.Infrastructure.Diary;

public sealed class DiaryCipher(IDataProtectionProvider provider)
{
    // Bind ciphertext to both owner and diary date, preventing cross-row substitution.
    private IDataProtector Protector(string owner, DateOnly date) => provider.CreateProtector(
        "FitnessApp.Diary.Text.v1", owner, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    public string Encrypt(string owner, DateOnly date, string text) => Protector(owner, date).Protect(text);
    public string Decrypt(string owner, DateOnly date, string ciphertext) => Protector(owner, date).Unprotect(ciphertext);

    private IDataProtector ReflectionProtector(string owner, DateOnly date, DiaryTrainingActivity activity, Guid activityId) =>
        provider.CreateProtector("FitnessApp.Diary.TrainingReflection.v1", owner, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ((int)activity).ToString(CultureInfo.InvariantCulture), activityId.ToString("N"));
    public string EncryptReflection(string owner, DateOnly date, DiaryTrainingActivity activity, Guid activityId, string text) =>
        ReflectionProtector(owner, date, activity, activityId).Protect(text);
    public string DecryptReflection(string owner, DateOnly date, DiaryTrainingActivity activity, Guid activityId, string ciphertext) =>
        ReflectionProtector(owner, date, activity, activityId).Unprotect(ciphertext);
}
