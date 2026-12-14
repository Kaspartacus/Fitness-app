using System.Buffers;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FitnessApp.Application.Authentication;
using FitnessApp.Application.Diary;
using FitnessApp.Contracts.Diary;

namespace FitnessApp.Server.Diary;

internal static class DiaryEndpoints
{
    private const int MaxDictationBytes = 16_000 * 2 * 60;
    private static readonly SemaphoreSlim DictationSlot = new(1, 1);

    public static IEndpointRouteBuilder MapDiaryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/diary").RequireAuthorization().RequireRateLimiting("notifications");
        group.MapGet("/state", async (HttpContext context, IDiaryService service, IDiaryDictation dictation, CancellationToken ct) =>
        {
            var r = await service.StateAsync(Owner(context), Session(context), Grant(context), ct);
            return Reply(r, x => new DiaryStatusResponse(x.Initialized, x.Protected, x.Unlocked, x.Today, x.TimeZoneId)
            {
                MinimumNewEntryDate = x.MinimumNewEntryDate,
                DictationAvailable = dictation.IsAvailable
            });
        });
        group.MapPost("/unlock", async (DiaryCodeRequest request, HttpContext context, IDiaryService service, CancellationToken ct) =>
            Reply(await service.UnlockAsync(Owner(context), Session(context), request.Code, ct), x => new DiaryUnlockResponse(x)));
        group.MapPut("/protection", async (ConfigureDiaryRequest request, HttpContext context, IDiaryService service, CancellationToken ct) =>
            Reply(await service.ConfigureAsync(Owner(context), Session(context), request.CurrentCode, request.NewCode, request.Confirmation, ct), x => new DiaryUnlockResponse(x)));
        group.MapPost("/recover", async (RecoverDiaryRequest request, HttpContext context, IDiaryService service, CancellationToken ct) =>
            Reply(await service.RecoverAsync(Owner(context), request.AccountPassword, ct), x => x));
        group.MapPost("/activity", async (HttpContext context, IDiaryService service, CancellationToken ct) =>
            Reply(await service.ActivityAsync(Owner(context), Session(context), Grant(context), ct), x => x));
        group.MapPost("/lock", async (HttpContext context, IDiaryService service, CancellationToken ct) =>
        {
            await service.LockAsync(Owner(context), Session(context), Grant(context), ct);
            return Results.Ok(true);
        });
        group.MapGet("/dates/{year:int}/{month:int}", async (int year, int month, HttpContext context, IDiaryService service, CancellationToken ct) =>
            Reply(await service.DatesAsync(Owner(context), Session(context), Grant(context), year, month, ct),
                x => x.Select(d => new DiaryDateResponse(d.Date, d.Version)).ToArray()));
        group.MapGet("/entries/{date}", async (DateOnly date, HttpContext context, IDiaryService service, CancellationToken ct) =>
            Reply(await service.ReadAsync(Owner(context), Session(context), Grant(context), date, ct), Map));
        group.MapPut("/entries/{date}", async (DateOnly date, SaveDiaryRequest request, HttpContext context, IDiaryService service, CancellationToken ct) =>
            Reply(await service.SaveAsync(Owner(context), Session(context), Grant(context), date, request.Text, request.Version, ct), Map));
        group.MapDelete("/entries/{date}/{version:guid}", async (DateOnly date, Guid version, HttpContext context, IDiaryService service, CancellationToken ct) =>
            Reply(await service.DeleteAsync(Owner(context), Session(context), Grant(context), date, version, ct), x => x));
        group.MapPost("/training-reflections", SaveTrainingReflectionAsync);
        group.MapPost("/dictation", TranscribeAsync);
        return endpoints;
    }

    private static async Task<IResult> TranscribeAsync(HttpContext context, IDiaryService service, IDiaryDictation dictation,
        CancellationToken ct)
    {
        var owner = Owner(context);
        var session = Session(context);
        var grant = Grant(context);
        if (string.IsNullOrEmpty(session)) return Results.Unauthorized();
        if ((await service.StateAsync(owner, session, grant, ct)).Value?.Unlocked != true)
            return Results.StatusCode(StatusCodes.Status423Locked);
        if (!dictation.IsAvailable) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var request = context.Request;
        if (!string.Equals(request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest();
        if (request.ContentLength > MaxDictationBytes)
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

        if (!await DictationSlot.WaitAsync(0, ct)) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        byte[]? buffer = null;
        try
        {
            buffer = ArrayPool<byte>.Shared.Rent(MaxDictationBytes + 1);
            using var upload = CancellationTokenSource.CreateLinkedTokenSource(ct);
            upload.CancelAfter(TimeSpan.FromSeconds(15));
            int count;
            try
            {
                count = await request.Body.ReadAtLeastAsync(buffer.AsMemory(0, MaxDictationBytes + 1),
                    MaxDictationBytes + 1, false, upload.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status408RequestTimeout);
            }
            if (count > MaxDictationBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (count == 0 || count % 2 != 0) return Results.BadRequest();

            var result = await dictation.TranscribeAsync(buffer.AsMemory(0, count), ct);
            // Re-read with a fresh context. A code can be changed or a grant revoked while speech is processed.
            await using var scope = context.RequestServices.CreateAsyncScope();
            var authentication = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
            if (await authentication.ValidateSessionAsync(owner, session, ct) is null)
                return Results.Unauthorized();
            var current = scope.ServiceProvider.GetRequiredService<IDiaryService>();
            if ((await current.StateAsync(owner, session, grant, ct)).Value?.Unlocked != true)
                return Results.StatusCode(StatusCodes.Status423Locked);

            return result.Status switch
            {
                DiaryStatus.Success when string.IsNullOrWhiteSpace(result.Value) => Results.NoContent(),
                DiaryStatus.Success => Results.Ok(new DiaryDictationResponse(result.Value!)),
                _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
            };
        }
        finally
        {
            if (buffer is not null) ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            DictationSlot.Release();
        }
    }

    private static async Task<IResult> SaveTrainingReflectionAsync(SaveTrainingReflectionRequest request,
        HttpContext context, IDiaryService service, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(Session(context)))
        {
            return Results.Unauthorized();
        }

        var status = await service.SaveTrainingReflectionAsync(Owner(context), (DiaryTrainingActivity)request.Activity,
            request.ActivityId, request.Energy, request.Experience, ct);
        return status switch
        {
            DiaryStatus.Success => Results.NoContent(),
            DiaryStatus.Invalid => Results.BadRequest(),
            DiaryStatus.NotFound => Results.NotFound(),
            _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
        };
    }
    private static DiaryEntryResponse Map(DiaryEntryData entry) => new(entry.Date, entry.Text, entry.Version)
    {
        DeletionVersion = entry.DeletionVersion,
        TrainingReflections = entry.TrainingReflections
    };
    private static IResult Reply<T, TResponse>(DiaryResult<T> result, Func<T, TResponse> map) => result.Status switch
    {
        DiaryStatus.Success => Results.Ok(map(result.Value!)),
        DiaryStatus.Locked => Results.Json(new DiaryErrorResponse("Lås dagbogen op for at fortsætte."), statusCode: 423),
        DiaryStatus.Limited => Results.Json(new DiaryErrorResponse("For mange forsøg. Vent fem minutter, og prøv igen."), statusCode: 429),
        DiaryStatus.Conflict => Results.Conflict(new DiaryErrorResponse("Dagbogssiden er ændret i en anden fane. Genindlæs den gemte version, før du fortsætter.")),
        DiaryStatus.NotFound => Results.NotFound(new DiaryErrorResponse("Der er endnu ingen gemt side på denne dato.")),
        DiaryStatus.Unavailable => Results.Json(new DiaryErrorResponse("Siden kan ikke åbnes med serverens nuværende nøgler. Kontakt den driftsansvarlige."), statusCode: 503),
        _ => Results.BadRequest(new DiaryErrorResponse("Kontrollér oplysningerne. Dagbogskoder skal være ens og indeholde 1–128 tegn. Sider kan højst indeholde 12.000 tegn."))
    };
    private static string Owner(HttpContext context) => context.User.FindFirstValue(JwtRegisteredClaimNames.Sub)!;
    private static string Session(HttpContext context) => context.User.FindFirstValue(JwtRegisteredClaimNames.Sid)!;
    private static string? Grant(HttpContext context) => context.Request.Headers["X-Diary-Grant"].FirstOrDefault();
}
