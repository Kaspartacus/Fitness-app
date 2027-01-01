using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FitnessApp.Contracts.Authentication;
using FitnessApp.Contracts.Goals;
using FitnessApp.Domain.Users;

namespace FitnessApp.IntegrationTests;

public sealed class PersonalGoalTests
{
    private const string Goals = "/api/goals";
    private static readonly DateOnly DueDate = new(2026, 12, 20);

    [Fact]
    public async Task GoalLifecyclePersistsChangesAndHandlesRetriesAndStaleVersions()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var id = Guid.NewGuid();
        var draft = new CreatePersonalGoalRequest(id, "  Første løbemål  ", DueDate, "  10 km  ");

        using var created = await owner.PostAsJsonAsync(Goals, draft);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var original = (await created.Content.ReadFromJsonAsync<PersonalGoalResponse>())!;
        Assert.Equal(id, original.Id);
        Assert.Equal("Første løbemål", original.Title);
        Assert.Equal("10 km", original.Target);
        Assert.Null(original.CompletedAtUtc);

        using var retried = await owner.PostAsJsonAsync(Goals, draft);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        Assert.Equal(original, await retried.Content.ReadFromJsonAsync<PersonalGoalResponse>());
        using var changedCreate = await owner.PostAsJsonAsync(Goals, draft with { Title = "Andet mål" });
        Assert.Equal(HttpStatusCode.Conflict, changedCreate.StatusCode);

        var url = $"{Goals}/{id}";
        var edit = new UpdatePersonalGoalRequest(original.Version, "Mål efter redigering", DueDate.AddDays(1), " ");
        using var saved = await owner.PutAsJsonAsync(url, edit);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var updated = (await saved.Content.ReadFromJsonAsync<PersonalGoalResponse>())!;
        Assert.NotEqual(original.Version, updated.Version);
        Assert.Equal("Mål efter redigering", updated.Title);
        Assert.Equal(DueDate.AddDays(1), updated.DueDate);
        Assert.Null(updated.Target);
        Assert.Equal(updated, Assert.Single(await ListAsync(owner)));

        using var staleEdit = await owner.PutAsJsonAsync(url, edit with { Title = "Udateret ændring" });
        using var staleComplete = await owner.PutAsJsonAsync($"{url}/complete", new CompletePersonalGoalRequest(original.Version));
        using var staleDelete = await owner.DeleteAsync($"{url}?version={original.Version}");
        Assert.Equal(HttpStatusCode.Conflict, staleEdit.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, staleComplete.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, staleDelete.StatusCode);

        var completeRequest = new CompletePersonalGoalRequest(updated.Version);
        using var completed = await owner.PutAsJsonAsync($"{url}/complete", completeRequest);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        var finished = (await completed.Content.ReadFromJsonAsync<PersonalGoalResponse>())!;
        Assert.NotNull(finished.CompletedAtUtc);
        Assert.Equal(TimeSpan.Zero, finished.CompletedAtUtc.Value.Offset);
        Assert.NotEqual(updated.Version, finished.Version);
        using var repeatedCompletion = await owner.PutAsJsonAsync($"{url}/complete", completeRequest);
        Assert.Equal(HttpStatusCode.OK, repeatedCompletion.StatusCode);
        Assert.Equal(finished, await repeatedCompletion.Content.ReadFromJsonAsync<PersonalGoalResponse>());

        using var editFinished = await owner.PutAsJsonAsync(url, edit with { Version = finished.Version, Title = "Gennemført mål" });
        editFinished.EnsureSuccessStatusCode();
        var reloaded = Assert.Single(await ListAsync(owner));
        Assert.Equal("Gennemført mål", reloaded.Title);
        Assert.Equal(finished.CompletedAtUtc, reloaded.CompletedAtUtc);

        using var deleted = await owner.DeleteAsync($"{url}?version={reloaded.Version}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await ListAsync(owner));
    }

    [Fact]
    public async Task GoalIdentifiersAreScopedToTheAuthenticatedOwner()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        using var other = await LoginAsync(factory);
        using var anonymous = factory.CreateHttpsClient();
        var id = Guid.NewGuid();
        var draft = new CreatePersonalGoalRequest(id, "Ejerens syntetiske mål", DueDate, null);
        using var created = await owner.PostAsJsonAsync(Goals, draft);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var goal = (await created.Content.ReadFromJsonAsync<PersonalGoalResponse>())!;
        var url = $"{Goals}/{id}";

        using var deniedList = await anonymous.GetAsync(Goals);
        using var deniedCreate = await anonymous.PostAsJsonAsync(Goals, draft);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedList.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedCreate.StatusCode);
        Assert.Empty(await ListAsync(other));
        using var foreignEdit = await other.PutAsJsonAsync(url, new UpdatePersonalGoalRequest(goal.Version, "Fremmed mål", DueDate, null));
        using var foreignComplete = await other.PutAsJsonAsync($"{url}/complete", new CompletePersonalGoalRequest(goal.Version));
        using var foreignDelete = await other.DeleteAsync($"{url}?version={goal.Version}");
        Assert.Equal(HttpStatusCode.NotFound, foreignEdit.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignComplete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignDelete.StatusCode);

        using var otherCreate = await other.PostAsJsonAsync(Goals, draft with { Title = "En anden brugers mål" });
        Assert.Equal(HttpStatusCode.Created, otherCreate.StatusCode);
        Assert.Equal("En anden brugers mål", Assert.Single(await ListAsync(other)).Title);
        Assert.Equal(goal, Assert.Single(await ListAsync(owner)));
    }

    [Fact]
    public async Task InvalidGoalDetailsAreRejectedAndOverdueDatesCanBeRecorded()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = new CreatePersonalGoalRequest(Guid.NewGuid(), "Mit mål", new DateOnly(2020, 1, 1), null);
        foreach (var (candidate, field) in new[]
        {
            (request with { Id = Guid.Empty }, "id"),
            (request with { Title = "   " }, "title"),
            (request with { Title = new string('a', 101) }, "title"),
            (request with { DueDate = DateOnly.MinValue }, "dueDate"),
            (request with { Target = new string('a', 81) }, "target")
        })
        {
            using var invalid = await owner.PostAsJsonAsync(Goals, candidate);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Contains($"\"{field}\"", await invalid.Content.ReadAsStringAsync());
        }

        Assert.Empty(await ListAsync(owner));
        using var created = await owner.PostAsJsonAsync(Goals, request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(request.DueDate, Assert.Single(await ListAsync(owner)).DueDate);
    }

    [Fact]
    public async Task UndatedGoalCanBeCreatedDatedAndClearedAgain()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var id = Guid.NewGuid();
        using var created = await owner.PostAsJsonAsync(Goals, new CreatePersonalGoalRequest(id, "Syntetisk mål", null, null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var goal = Assert.Single(await ListAsync(owner));
        Assert.Null(goal.DueDate);

        using var dated = await owner.PutAsJsonAsync($"{Goals}/{id}", new UpdatePersonalGoalRequest(goal.Version, goal.Title, DueDate, null));
        Assert.Equal(HttpStatusCode.OK, dated.StatusCode);
        goal = Assert.Single(await ListAsync(owner));
        Assert.Equal(DueDate, goal.DueDate);

        using var cleared = await owner.PutAsJsonAsync($"{Goals}/{id}", new UpdatePersonalGoalRequest(goal.Version, goal.Title, null, null));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(Assert.Single(await ListAsync(owner)).DueDate);
    }

    [Fact]
    public async Task ConcurrentCreationAndCompletionDoNotDuplicateTheGoal()
    {
        using var factory = new AuthWebApplicationFactory();
        await factory.InitializeDatabaseAsync();
        using var owner = await LoginAsync(factory);
        var request = new CreatePersonalGoalRequest(Guid.NewGuid(), "Mål ved dobbelttryk", DueDate, null);
        var created = await Task.WhenAll(owner.PostAsJsonAsync(Goals, request), owner.PostAsJsonAsync(Goals, request));
        try
        {
            Assert.Single(created, response => response.StatusCode == HttpStatusCode.Created);
            Assert.Single(created, response => response.StatusCode == HttpStatusCode.OK);
        }
        finally
        {
            foreach (var response in created)
            {
                response.Dispose();
            }
        }

        var goal = Assert.Single(await ListAsync(owner));
        var completion = new CompletePersonalGoalRequest(goal.Version);
        var url = $"{Goals}/{goal.Id}/complete";
        var completions = await Task.WhenAll(owner.PutAsJsonAsync(url, completion), owner.PutAsJsonAsync(url, completion));
        try
        {
            var finished = Assert.Single(await ListAsync(owner));
            Assert.NotNull(finished.CompletedAtUtc);
            foreach (var response in completions)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(finished, await response.Content.ReadFromJsonAsync<PersonalGoalResponse>());
            }
        }
        finally
        {
            foreach (var response in completions)
            {
                response.Dispose();
            }
        }
    }

    private static async Task<PersonalGoalResponse[]> ListAsync(HttpClient client)
    {
        using var response = await client.GetAsync(Goals);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (await response.Content.ReadFromJsonAsync<PersonalGoalResponse[]>())!;
    }

    private static async Task<HttpClient> LoginAsync(AuthWebApplicationFactory factory)
    {
        var user = await factory.CreateUserAsync(AccountApprovalStatus.Approved);
        var client = factory.CreateHttpsClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Email = user.Email!, Password = factory.ValidPassword });
        response.EnsureSuccessStatusCode();
        var login = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }
}
