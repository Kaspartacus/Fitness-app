using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FitnessApp.Application.Authentication;
using FitnessApp.Application.Diary;
using FitnessApp.Contracts.Diary;
using FitnessApp.Domain.Users;
using FitnessApp.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FitnessApp.IntegrationTests;

public sealed class DiaryDictationTests
{
    private const string DictationPath = "/api/diary/dictation";
    private const string DiaryCode = "synthetic diary code";
    private const string Transcript = "I dag gik jeg en tur. Bagefter læste jeg en bog.";
    private const HttpStatusCode Locked = (HttpStatusCode)423;

    [Fact]
    public async Task DictationReturnsAnUnsavedTranscriptOnlyForTheUnlockedSession()
    {
        var dictation = new TestDictation();
        using var root = new AuthWebApplicationFactory();
        await root.InitializeDatabaseAsync();
        using var host = WithDictation(root, dictation);
        var owner = await root.CreateUserAsync(AccountApprovalStatus.Approved);
        var other = await root.CreateUserAsync(AccountApprovalStatus.Approved, AuthenticationConstants.AdminRole);
        using var anonymous = CreateClient(host);
        using var browser = await SignIn(root, host, owner);
        using var otherSession = await SignIn(root, host, owner);
        using var otherOwner = await SignIn(root, host, other);

        using var noAuthentication = await Submit(anonymous, Sample());
        Assert.Equal(HttpStatusCode.Unauthorized, noAuthentication.StatusCode);

        await SetCode(browser);
        await SetCode(otherOwner);
        using var noGrant = await Submit(browser, Sample());
        Assert.Equal(Locked, noGrant.StatusCode);
        var grant = await Unlock(browser);
        otherSession.DefaultRequestHeaders.Add("X-Diary-Grant", grant);
        otherOwner.DefaultRequestHeaders.Add("X-Diary-Grant", grant);
        using var foreignSession = await Submit(otherSession, Sample());
        using var foreignOwner = await Submit(otherOwner, Sample());
        Assert.Equal(Locked, foreignSession.StatusCode);
        Assert.Equal(Locked, foreignOwner.StatusCode);
        Assert.Equal(0, dictation.Calls);

        var state = await browser.GetFromJsonAsync<DiaryStatusResponse>("/api/diary/state");
        Assert.True(state!.DictationAvailable);
        using var arbitraryFormat = await Submit(browser, Sample(), "audio/wav");
        Assert.Equal(HttpStatusCode.BadRequest, arbitraryFormat.StatusCode);
        using var malformed = await Submit(browser, [1]);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        using var tooLarge = await Submit(browser, new byte[1_920_002]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal(0, dictation.Calls);

        var pcm = Sample();
        using var response = await Submit(browser, pcm);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.True(response.Headers.CacheControl?.Private);
        var payload = await response.Content.ReadFromJsonAsync<DiaryDictationResponse>();
        Assert.Equal(Transcript, payload!.Text);
        Assert.Equal(1, dictation.Calls);
        Assert.Equal(pcm, dictation.LastSamples);
        using var scope = host.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<FitnessDbContext>().DiaryEntries.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheTranscriptIsDiscardedWhenAccessIsRevokedDuringProcessing(bool signOut)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dictation = new TestDictation(async ct =>
        {
            pending.TrySetResult();
            await release.Task.WaitAsync(ct);
        });
        using var root = new AuthWebApplicationFactory();
        await root.InitializeDatabaseAsync();
        using var host = WithDictation(root, dictation);
        var owner = await root.CreateUserAsync(AccountApprovalStatus.Approved);
        using var browser = await SignIn(root, host, owner);
        await SetCode(browser);
        await Unlock(browser);

        var transcription = Submit(browser, Sample());
        try
        {
            await pending.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var busy = await Submit(browser, Sample());
            Assert.Equal(HttpStatusCode.TooManyRequests, busy.StatusCode);
            Assert.Equal(1, dictation.Calls);
            using var locked = await browser.PostAsync(signOut ? "/api/auth/logout" : "/api/diary/lock", null);
            locked.EnsureSuccessStatusCode();
        }
        finally
        {
            release.TrySetResult();
        }

        using var response = await transcription.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(signOut ? HttpStatusCode.Unauthorized : Locked, response.StatusCode);
        Assert.DoesNotContain(Transcript, await response.Content.ReadAsStringAsync());
    }

    private static WebApplicationFactory<Program> WithDictation(AuthWebApplicationFactory root, IDiaryDictation dictation) =>
        root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDiaryDictation>();
            services.AddSingleton(dictation);
        }));

    private static HttpClient CreateClient(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("Origin", "https://fitnessapp.example.test");
        client.DefaultRequestHeaders.Add("X-FitnessApp-Session", "1");
        return client;
    }

    private static async Task<HttpClient> SignIn(AuthWebApplicationFactory root, WebApplicationFactory<Program> host, ApplicationUser user)
    {
        var session = await root.CreateSessionAsync(user, DateTimeOffset.UtcNow.AddHours(1));
        var client = CreateClient(host);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", root.CreateToken(user, session, DateTimeOffset.UtcNow.AddMinutes(10)));
        return client;
    }

    private static async Task SetCode(HttpClient client)
    {
        using var response = await client.PutAsJsonAsync("/api/diary/protection", new ConfigureDiaryRequest(null, DiaryCode, DiaryCode));
        response.EnsureSuccessStatusCode();
    }

    private static async Task<string> Unlock(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/diary/unlock", new DiaryCodeRequest(DiaryCode));
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<DiaryUnlockResponse>();
        var grant = Assert.IsType<string>(result!.Grant);
        client.DefaultRequestHeaders.Add("X-Diary-Grant", grant);
        return grant;
    }

    private static async Task<HttpResponseMessage> Submit(HttpClient client, byte[] samples, string mediaType = "application/octet-stream")
    {
        using var content = new ByteArrayContent(samples);
        content.Headers.ContentType = new(mediaType);
        return await client.PostAsync(DictationPath, content);
    }

    private static byte[] Sample()
    {
        // A short RAM-only tone supplies a well-formed 16 kHz sample stream to the test adapter.
        var result = new byte[32_000];
        for (var sample = 0; sample < result.Length / 2; sample++)
        {
            var value = (short)(Math.Sin(sample * 2 * Math.PI * 440 / 16_000) * 2_000);
            BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(sample * 2, 2), value);
        }
        return result;
    }

    private sealed class TestDictation(Func<CancellationToken, Task>? wait = null) : IDiaryDictation
    {
        public bool IsAvailable => true;
        public int Calls { get; private set; }
        public byte[]? LastSamples { get; private set; }

        public async Task<DiaryResult<string>> TranscribeAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct)
        {
            Calls++;
            LastSamples = pcm.ToArray();
            if (wait is not null) await wait(ct);
            return new(DiaryStatus.Success, Transcript);
        }
    }
}
