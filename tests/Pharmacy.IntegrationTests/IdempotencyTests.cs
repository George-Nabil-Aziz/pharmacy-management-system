using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

/// <summary>CS-11: idempotency keys, tested with a small endpoint that creates an order in the test database.</summary>
public sealed class IdempotencyTests(PostgreSqlFixture database) : IClassFixture<PostgreSqlFixture>, IAsyncLifetime
{
    private sealed record OrderRequest(string Name, decimal Amount);

    private sealed record Order(Guid Id, string Name, decimal Amount, string ETag);

    private static readonly Guid Organization = Guid.CreateVersion7();
    private readonly Db _db = new(database.ConnectionString);
    private WebApplication _app = null!;

    /// <summary>What goes wrong in the next requests; null when nothing.</summary>
    private string? _fault;

    public async Task InitializeAsync()
    {
        await using (var s = await _db.OpenAsync())
        {
            await s.ExecuteAsync("CREATE TABLE IF NOT EXISTS public.test_orders (id uuid PRIMARY KEY, name text NOT NULL)");
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.Use(async (http, next) =>
        {
            var user = Guid.Parse(http.Request.Headers["X-User"].ToString());
            http.Features.Set(new Actor(user, Organization, user, "Test", new HashSet<string>(), new HashSet<string>(), true, [], false));
            try
            {
                await next(http);
            }
            catch (InvalidOperationException)
            {
                http.Response.StatusCode = 500;
            }
        });
        _app.MapPost("/orders", async (OrderRequest body, HttpContext http) =>
        {
            var result = await _db.TransactOnceAsync(http.IdempotentRequest(), async s =>
            {
                var order = new Order(Guid.CreateVersion7(), body.Name, body.Amount, "\"7\"");
                await s.ExecuteAsync("INSERT INTO public.test_orders (id, name) VALUES (@i, @n)", ("i", order.Id), ("n", order.Name));
                return _fault switch
                {
                    "rejected" => Result<Order>.Failure(new Error("TEST.REJECTED", "No.", ErrorKind.Conflict)),
                    "crash before commit" => throw new InvalidOperationException("crash"),
                    _ => Result<Order>.Success(order),
                };
            }, http.RequestAborted);
            return _fault == "crash after commit"
                ? throw new InvalidOperationException("crash")
                : http.ReplyCreated(result, o => $"/orders/{o.Id}", o => o.ETag);
        }).RequireIdempotencyKey();
        await _app.StartAsync();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<HttpResponseMessage> PostAsync(string name, string? key, Guid? user = null, decimal amount = 10.50m)
    {
        using var client = _app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/orders") { Content = JsonContent.Create(new OrderRequest(name, amount)) };
        request.Headers.Add("X-User", (user ?? Organization).ToString());
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private async Task<long> OrdersAsync(string name)
    {
        await using var s = await _db.OpenAsync();
        return await s.ScalarAsync<long>("SELECT count(*) FROM public.test_orders WHERE name = @n", ("n", name));
    }

    private static string NewKey() => Guid.NewGuid().ToString();

    [Fact] // INT-I-01
    public async Task The_same_request_again_replays_the_stored_response()
    {
        var key = NewKey();

        var first = await PostAsync("replay", key);
        var second = await PostAsync("replay", key);

        first.StatusCode.Should().Be(System.Net.HttpStatusCode.Created);
        first.Headers.Contains("Idempotency-Replayed").Should().BeFalse();
        second.StatusCode.Should().Be(first.StatusCode);
        (await second.Content.ReadAsStringAsync()).Should().Be(await first.Content.ReadAsStringAsync());
        second.Headers.Location.Should().Be(first.Headers.Location);
        second.Headers.ETag.Should().Be(first.Headers.ETag);
        second.Headers.GetValues("Idempotency-Replayed").Should().Equal("true");
        (await OrdersAsync("replay")).Should().Be(1);
    }

    [Fact] // INT-I-02
    public async Task The_same_key_with_another_body_is_refused()
    {
        var key = NewKey();
        await PostAsync("reused", key);

        var second = await PostAsync("reused", key, amount: 11);

        ((int)second.StatusCode).Should().Be(422);
        (await TestUser.ReadAsync(second)).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REUSED");
        (await OrdersAsync("reused")).Should().Be(1);
    }

    [Fact] // INT-I-03, NFR-06-005
    public async Task A_hundred_parallel_duplicates_execute_once()
    {
        var key = NewKey();

        var responses = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => PostAsync("parallel", key)));

        (await OrdersAsync("parallel")).Should().Be(1);
        responses.Should().OnlyContain(r => (int)r.StatusCode == 201);
        (await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()))).Distinct().Should().ContainSingle();
    }

    [Theory] // INT-I-04, API-DESIGN §9
    [InlineData(null)]
    [InlineData("not-a-uuid")]
    public async Task A_missing_or_malformed_key_is_refused(string? key)
    {
        var response = await PostAsync("nokey", key);

        ((int)response.StatusCode).Should().Be(400);
        (await TestUser.ReadAsync(response)).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        (await OrdersAsync("nokey")).Should().Be(0);
    }

    [Fact] // INT-I-05
    public async Task Another_user_with_the_same_key_is_a_different_request()
    {
        var key = NewKey();

        await PostAsync("users", key, Guid.NewGuid());
        await PostAsync("users", key, Guid.NewGuid());

        (await OrdersAsync("users")).Should().Be(2);
    }

    [Theory] // API-DESIGN §9.6
    [InlineData("rejected", 409)]
    [InlineData("crash before commit", 500)]
    public async Task A_failed_attempt_leaves_nothing_and_can_be_retried_with_the_same_key(string fault, int status)
    {
        var key = NewKey();
        _fault = fault;
        ((int)(await PostAsync(fault, key)).StatusCode).Should().Be(status);
        (await OrdersAsync(fault)).Should().Be(0);

        _fault = null;
        ((int)(await PostAsync(fault, key)).StatusCode).Should().Be(201);
        (await OrdersAsync(fault)).Should().Be(1);
    }

    [Fact] // INVENTORY-ARCHITECTURE §7: crash after COMMIT, before the response is delivered
    public async Task A_retry_after_a_lost_response_does_not_execute_again()
    {
        var key = NewKey();
        _fault = "crash after commit";
        ((int)(await PostAsync("lost", key)).StatusCode).Should().Be(500);

        _fault = null;
        var retry = await PostAsync("lost", key);

        ((int)retry.StatusCode).Should().Be(201);
        retry.Headers.GetValues("Idempotency-Replayed").Should().Equal("true");
        (await OrdersAsync("lost")).Should().Be(1);
    }

    [Fact] // INT-I-06
    public async Task The_cleanup_job_removes_records_older_than_24_hours()
    {
        var (old, recent) = (NewKey(), NewKey());
        await PostAsync("expired", old);
        await PostAsync("kept", recent);
        await using (var s = await _db.OpenAsync())
        {
            await s.ExecuteAsync("UPDATE platform.idempotency_records SET created_at = now() - interval '25 hours' WHERE key = @k", ("k", Guid.Parse(old)));
            await s.ExecuteAsync("UPDATE platform.idempotency_records SET created_at = now() - interval '23 hours' WHERE key = @k", ("k", Guid.Parse(recent)));
        }

        await new IdempotencyCleanupJob(_db, TimeProvider.System).RunAsync(CancellationToken.None);
        await PostAsync("expired", old);
        await PostAsync("kept", recent);

        (await OrdersAsync("expired")).Should().Be(2);
        (await OrdersAsync("kept")).Should().Be(1);
    }
}
