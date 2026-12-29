using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web.Logging;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.Modules.Platform.Infrastructure.Live;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Pharmacy.IntegrationTests;

/// <summary>An open page: a WebSocket that speaks the JSON protocol of SignalR, as the browser does.</summary>
internal sealed class OpenPage : IAsyncDisposable
{
    private const char End = '\u001e';
    private readonly Channel<(string Name, JsonElement Payload)> _messages = Channel.CreateUnbounded<(string, JsonElement)>();
    private readonly WebSocket _socket;
    private readonly Task _reading;

    private OpenPage(WebSocket socket)
    {
        _socket = socket;
        _reading = ReadAsync();
    }

    /// <summary>Done as soon as the server has hung up.</summary>
    public Task Closed => _reading;

    /// <summary>A page that the server has accepted. The token is in the address, because a browser cannot send headers here.</summary>
    public static Task<OpenPage> ConnectAsync(TestPharmacy pharmacy, string token) => ConnectAsync(pharmacy.Factory, token);

    public static async Task<OpenPage> ConnectAsync(WebApplicationFactory<Program> factory, string token)
    {
        var client = factory.Server.CreateWebSocketClient();
        var socket = await client.ConnectAsync(new Uri($"ws://localhost{NotificationHub.Path}?access_token={token}"), CancellationToken.None);
        var page = new OpenPage(socket);
        await socket.SendAsync(Encoding.UTF8.GetBytes($$"""{"protocol":"json","version":1}{{End}}"""), WebSocketMessageType.Text, true, CancellationToken.None);
        return page;
    }

    public static async Task<OpenPage> ConnectAsync(TestUser user)
    {
        var page = await ConnectAsync(user.Pharmacy, user.Token);
        await page.NextAsync("ready");
        return page;
    }

    public async Task<JsonElement> NextAsync(string name)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await foreach (var message in _messages.Reader.ReadAllAsync(limit.Token))
        {
            if (message.Name == name) return message.Payload;
        }

        throw new InvalidOperationException($"The line was closed before {name} came.");
    }

    /// <summary>Everything that has come by now, after giving a wrong message time to arrive.</summary>
    public async Task<List<string>> ReceivedAsync()
    {
        await Task.Delay(500);
        var names = new List<string>();
        while (_messages.Reader.TryRead(out var message)) names.Add(message.Name);
        return names;
    }

    public async ValueTask DisposeAsync()
    {
        _socket.Abort();
        await _reading;
        _socket.Dispose();
    }

    private async Task ReadAsync()
    {
        var (buffer, text) = (new byte[16 * 1024], new StringBuilder());
        try
        {
            while (await _socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None) is { MessageType: not WebSocketMessageType.Close } part)
            {
                text.Append(Encoding.UTF8.GetString(buffer, 0, part.Count));
                while (text.ToString().IndexOf(End, StringComparison.Ordinal) is >= 0 and var end)
                {
                    var message = JsonSerializer.Deserialize<JsonElement>(text.ToString(0, end));
                    text.Remove(0, end + 1);
                    if (message.TryGetProperty("target", out var target)) _messages.Writer.TryWrite((target.GetString()!, message.GetProperty("arguments")[0]));
                }
            }
        }
#pragma warning disable CA1031 // However the line ends, it has ended.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        _messages.Writer.TryComplete();
    }
}

internal static class Wait
{
    public static async Task UntilAsync(Func<bool> condition)
    {
        for (var watch = Stopwatch.StartNew(); !condition(); await Task.Delay(20))
        {
            watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
        }
    }
}

/// <summary>US-10-12: notifications reach open pages at once, after the commit, and only those of their recipients.</summary>
public sealed class LiveNotificationTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = "/api/v1/notifications";
    private const string Created = "notificationCreated";

    private IServiceProvider Services => pharmacy.Factory.Services;

    private Task<Result> TellAsync(Guid? branch = null, bool commit = true)
        => Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await Services.GetRequiredService<IDomainEventPublisher>().PublishAsync(new NotificationRequested(s.Transaction!, pharmacy.OrganizationId, branch ?? pharmacy.BranchId, NotificationType.LowStock,
                new Dictionary<string, object?> { ["medicineName"] = new { en = "Panadol", ar = "بنادول" }, ["sellableQty"] = 4, ["reorderMin"] = 20 }, "Medicine", Guid.NewGuid()));
            return commit ? Result.Success() : Result.Failure(new Error("TEST", "Rolled back.", ErrorKind.Conflict));
        });

    [Fact] // US-10-12-AC1, TS-10-066, FR-10-030, NFR-10-001
    public async Task A_notification_reaches_every_open_page_of_its_recipients_and_nobody_else()
    {
        var (keeper, cashier, elsewhere) = (await pharmacy.UserAsync(SystemRoles.Inventory), await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Inventory, branches: pharmacy.OtherBranchId));
        await using var first = await OpenPage.ConnectAsync(keeper);
        await using var second = await OpenPage.ConnectAsync(keeper);
        await using var notRecipient = await OpenPage.ConnectAsync(cashier);
        await using var otherBranch = await OpenPage.ConnectAsync(elsewhere);

        var watch = Stopwatch.StartNew();
        await TellAsync();
        var item = await first.NextAsync(Created);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        (await second.NextAsync(Created)).GetRawText().Should().Be(item.GetRawText());
        JsonSerializer.Serialize(item).Should().Be(JsonSerializer.Serialize((await keeper.GetAsync(Url))["items"][0]), "the message has the shape of the list (SPEC-10 §8.2)");
        var count = await first.NextAsync("unreadCountChanged");
        (count.GetProperty("total").GetInt32(), count.GetProperty("byBranch").GetProperty(pharmacy.BranchId.ToString()).GetInt32()).Should().Be((1, 1));

        (await notRecipient.ReceivedAsync()).Should().BeEmpty();
        (await otherBranch.ReceivedAsync()).Should().BeEmpty();
    }

    [Fact] // US-10-12-AC1, FR-10-030: only after the commit
    public async Task What_is_rolled_back_or_not_yet_committed_is_not_sent()
    {
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        await using var page = await OpenPage.ConnectAsync(keeper);

        await TellAsync(commit: false);
        await ((Func<Task>)(() => Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await Services.GetRequiredService<IDomainEventPublisher>().PublishAsync(new NotificationRequested(s.Transaction!, pharmacy.OrganizationId, pharmacy.BranchId, NotificationType.LowStock, new Dictionary<string, object?>()));
            throw new InvalidOperationException("something else fails");
#pragma warning disable CS0162 // the compiler needs a result
            return Result.Success();
#pragma warning restore CS0162
        }))).Should().ThrowAsync<InvalidOperationException>();
        (await page.ReceivedAsync()).Should().BeEmpty();

        // The next transactions of the same connections do not send it either.
        for (var i = 0; i < 5; i++) await Services.GetRequiredService<Db>().TransactAsync(_ => Task.FromResult(Result.Success()));
        (await page.ReceivedAsync()).Should().BeEmpty();

        var publishing = new TaskCompletionSource();
        var commit = new TaskCompletionSource();
        var telling = Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await Services.GetRequiredService<IDomainEventPublisher>().PublishAsync(new NotificationRequested(s.Transaction!, pharmacy.OrganizationId, pharmacy.BranchId, NotificationType.LowStock, new Dictionary<string, object?>()));
            publishing.SetResult();
            await commit.Task;
            return Result.Success();
        });
        await publishing.Task;
        (await page.ReceivedAsync()).Should().BeEmpty("the transaction is still open");
        commit.SetResult();
        await telling;
        await page.NextAsync(Created);
    }

    [Fact] // US-10-12-AC1, FR-10-030: the other pages of the user follow
    public async Task Reading_and_dismissing_is_told_to_the_other_pages()
    {
        var (keeper, colleague) = (await pharmacy.UserAsync(SystemRoles.Inventory), await pharmacy.UserAsync(SystemRoles.Inventory));
        await TellAsync();
        await TellAsync();
        var id = (await keeper.GetAsync(Url))["items"][0].GetProperty("id").GetGuid();
        await using var page = await OpenPage.ConnectAsync(keeper);
        await using var other = await OpenPage.ConnectAsync(colleague);

        await keeper.PostAsync($"{Url}/{id}/read");
        var read = await page.NextAsync("notificationStatusChanged");
        (read.GetProperty("id").GetGuid(), read.GetProperty("status").GetString()).Should().Be((id, "Read"));
        (await page.NextAsync("unreadCountChanged")).GetProperty("total").GetInt32().Should().Be(1);
        await keeper.PostAsync($"{Url}/{id}/read");
        (await page.ReceivedAsync()).Should().BeEmpty("repeating it changes nothing");
        await keeper.PostAsync($"{Url}/{id}/dismiss");
        (await page.NextAsync("notificationStatusChanged")).GetProperty("status").GetString().Should().Be("Dismissed");
        await keeper.PostAsync($"{Url}/read-all");
        (await page.NextAsync("notificationStatusChanged")).GetProperty("id").ValueKind.Should().Be(JsonValueKind.Null);
        (await page.NextAsync("unreadCountChanged")).GetProperty("total").GetInt32().Should().Be(0);
        (await other.ReceivedAsync()).Should().BeEmpty();
    }

    [Fact] // US-10-12-AC1, FR-10-031: what came while a page was not connected
    public async Task A_page_asks_for_everything_since_the_last_one_it_knows()
    {
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        await TellAsync();
        var last = (await keeper.GetAsync(Url))["items"][0].GetProperty("cursor").GetString();
        (await keeper.GetAsync($"{Url}?since={last}"))["items"].GetArrayLength().Should().Be(0);
        for (var i = 0; i < 3; i++) await TellAsync();

        var all = (await keeper.GetAsync(Url))["items"].EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        var missed = await keeper.GetAsync($"{Url}?since={last}&limit=2");
        missed["items"].EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal(all.Take(2));
        var rest = await keeper.GetAsync($"{Url}?since={last}&limit=2&cursor={missed["nextCursor"].GetString()}");
        rest["items"].EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).Should().Equal(all[2]);
        rest["nextCursor"].ValueKind.Should().Be(JsonValueKind.Null);

        // US-10-12-AC2, TS-10-067
        var refused = await keeper.GetAsync($"{Url}?since=yesterday");
        (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
        refused["errors"].GetProperty("since")[0].GetString().Should().Be("COMMON.CURSOR_INVALID");
    }

    [Theory] // US-10-12-AC3, FR-10-029, SPEC-10 §13 case 4: the line ends without another request of the user
    [InlineData("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u")]
    [InlineData("UPDATE identity.sessions SET revoked_at = now() WHERE user_id = @u")]
    [InlineData("UPDATE identity.users SET must_change_password = true WHERE id = @u")]
    [InlineData("DELETE FROM identity.user_roles WHERE user_id = @u")]
    [InlineData("DELETE FROM identity.user_branches WHERE user_id = @u AND branch_id = @b")]
    public async Task A_page_is_disconnected_when_its_user_may_no_longer_listen(string change)
    {
        ConnectionGuard.Interval.Should().BeLessThan(TimeSpan.FromSeconds(40), "together with the work of one round it must stay below a minute");
        var both = new[] { pharmacy.BranchId, pharmacy.OtherBranchId };
        var (keeper, colleague) = (await pharmacy.UserAsync(SystemRoles.Inventory, branches: both), await pharmacy.UserAsync(SystemRoles.Inventory, branches: both));
        await using var page = await OpenPage.ConnectAsync(keeper);
        await using var stays = await OpenPage.ConnectAsync(colleague);
        await Services.GetRequiredService<ConnectionGuard>().CheckAsync(CancellationToken.None);
        page.Closed.IsCompleted.Should().BeFalse();

        await pharmacy.ExecuteAsync(change, ("u", keeper.Id), ("b", pharmacy.BranchId));
        await Services.GetRequiredService<ConnectionGuard>().CheckAsync(CancellationToken.None);
        await page.Closed.WaitAsync(TimeSpan.FromSeconds(30));
        await Wait.UntilAsync(() => Services.GetRequiredService<LiveConnections>().CountOf(keeper.Id) == 0);

        // The branch group has lost the page, and the others are still in it.
        await Services.GetRequiredService<IHubContext<NotificationHub>>().Clients.Group(NotificationHub.BranchGroup(pharmacy.BranchId)).SendAsync("test", new { });
        await stays.NextAsync("test");
        (await page.ReceivedAsync()).Should().BeEmpty();
    }

    [Fact] // US-10-12-AC1, FR-10-029: branch and organization groups follow the assignments
    public async Task The_groups_are_those_of_the_user()
    {
        var (keeper, elsewhere) = (await pharmacy.UserAsync(SystemRoles.Inventory), await pharmacy.UserAsync(SystemRoles.Inventory, branches: pharmacy.OtherBranchId));
        await using var here = await OpenPage.ConnectAsync(keeper);
        await using var there = await OpenPage.ConnectAsync(elsewhere);
        var hub = Services.GetRequiredService<IHubContext<NotificationHub>>();

        await hub.Clients.Group(NotificationHub.BranchGroup(pharmacy.BranchId)).SendAsync("branch", new { });
        await hub.Clients.Group(NotificationHub.OrganizationGroup(pharmacy.OrganizationId)).SendAsync("organization", new { });

        (await here.ReceivedAsync()).Should().Equal("branch", "organization");
        (await there.ReceivedAsync()).Should().Equal("organization");
    }

    [Fact] // US-10-12-AC3, TS-10-068
    public async Task Only_a_signed_in_user_with_the_permission_can_connect()
    {
        async Task<int> StatusAsync(string token)
        {
            using var client = pharmacy.Client();
            using var response = await client.GetAsync($"{NotificationHub.Path}?access_token={token}");
            return (int)response.StatusCode;
        }

        var silent = await pharmacy.CustomUserAsync("catalog.medicines.read");
        var temporary = await pharmacy.UserAsync(SystemRoles.Inventory);
        await pharmacy.ExecuteAsync("UPDATE identity.users SET must_change_password = true WHERE id = @u", ("u", temporary.Id));
        (await StatusAsync("")).Should().Be(401);
        (await StatusAsync("nonsense")).Should().Be(401);
        (await StatusAsync(silent.Token)).Should().Be(403);
        (await StatusAsync(temporary.Token)).Should().Be(403);
        await ((Func<Task>)(() => OpenPage.ConnectAsync(pharmacy, silent.Token))).Should().ThrowAsync<InvalidOperationException>();

        // The token in the address counts for the hub only.
        using var http = pharmacy.Client();
        using var elsewhere = await http.GetAsync($"{Url}?access_token={pharmacy.Owner.Token}");
        ((int)elsewhere.StatusCode).Should().Be(401);
    }

    [Fact] // US-10-12-AC3, BR-01-023: two-step sign-in is required and not turned on yet
    public async Task Whoever_still_has_to_turn_on_two_step_sign_in_cannot_listen()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        await using var page = await OpenPage.ConnectAsync(manager);
        await pharmacy.ExecuteAsync("INSERT INTO org.organization_settings (organization_id, key, value, updated_at, updated_by) VALUES (@o, 'RequireMfaForOwnerAndManager', 'true', now(), @u)", ("o", pharmacy.OrganizationId), ("u", pharmacy.OwnerId));
        try
        {
            (await manager.GetAsync(Url)).Code.Should().Be("IDENTITY.MFA_ENROLLMENT_REQUIRED");
            await Services.GetRequiredService<ConnectionGuard>().CheckAsync(CancellationToken.None);
            await page.Closed.WaitAsync(TimeSpan.FromSeconds(30));
            await ((Func<Task>)(() => OpenPage.ConnectAsync(pharmacy, manager.Token))).Should().ThrowAsync<InvalidOperationException>();
        }
        finally
        {
            await pharmacy.ExecuteAsync("DELETE FROM org.organization_settings WHERE key = 'RequireMfaForOwnerAndManager'");
        }

    }

    [Fact] // US-10-12-AC2: a page that opens too many lines loses the new ones, not the others
    public async Task One_user_has_at_most_ten_lines()
    {
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        var pages = new List<OpenPage>();
        try
        {
            for (var i = 0; i < 10; i++) pages.Add(await OpenPage.ConnectAsync(keeper));
            await using var tooMany = await OpenPage.ConnectAsync(pharmacy, keeper.Token);
            await tooMany.Closed.WaitAsync(TimeSpan.FromSeconds(30));
            pages.Should().OnlyContain(p => !p.Closed.IsCompleted);
        }
        finally
        {
            foreach (var page in pages) await page.DisposeAsync();
        }
    }

    /// <summary>The line of one user never takes a message, as when the page behind it has stopped reading.</summary>
    private sealed class HubWithDeafUser(IHubContext<NotificationHub> real, Guid deaf) : IHubContext<NotificationHub>, IHubClients, IClientProxy
    {
        public IHubClients Clients => this;

        public IGroupManager Groups => real.Groups;

        public IClientProxy All => real.Clients.All;

        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => real.Clients.AllExcept(excludedConnectionIds);

        public IClientProxy Client(string connectionId) => real.Clients.Client(connectionId);

        

        IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> connectionIds) => real.Clients.Clients(connectionIds);

        public IClientProxy Group(string groupName) => groupName == NotificationHub.UserGroup(deaf) ? this : real.Clients.Group(groupName);

        

        IClientProxy IHubClients<IClientProxy>.Groups(IReadOnlyList<string> groupNames) => real.Clients.Groups(groupNames);

        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => real.Clients.GroupExcept(groupName, excludedConnectionIds);

        public IClientProxy User(string userId) => real.Clients.User(userId);

        public IClientProxy Users(IReadOnlyList<string> userIds) => real.Clients.Users(userIds);

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) => new TaskCompletionSource().Task;
    }

    [Fact] // US-10-12-AC1, NFR-10-001: one queue serves everybody
    public async Task A_page_that_never_reads_is_disconnected_and_does_not_hold_up_the_others()
    {
        var (deaf, keeper) = (await pharmacy.UserAsync(SystemRoles.Inventory), await pharmacy.UserAsync(SystemRoles.Inventory));
        await TellAsync();
        var id = (await keeper.GetAsync(Url))["items"][0].GetProperty("id").GetGuid();
        await using var stuck = await OpenPage.ConnectAsync(deaf);
        await using var page = await OpenPage.ConnectAsync(keeper);
        using var push = new NotificationPush(Services.GetRequiredService<LiveConnections>(), new HubWithDeafUser(Services.GetRequiredService<IHubContext<NotificationHub>>(), deaf.Id), Services, NullLogger<NotificationPush>.Instance);
        await push.StartAsync(CancellationToken.None);

        push.StatusChanged(pharmacy.OrganizationId, deaf.Id, null, "Read");
        push.Created(pharmacy.OrganizationId, id);

        (await page.NextAsync(Created)).GetProperty("id").GetGuid().Should().Be(id);
        await stuck.Closed.WaitAsync(TimeSpan.FromSeconds(30));
        page.Closed.IsCompleted.Should().BeFalse();
        await push.StopAsync(CancellationToken.None);
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public ConcurrentQueue<string> Events { get; } = new();

        public void Emit(LogEvent logEvent)
        {
            using var text = new StringWriter();
            new CompactJsonFormatter().Format(logEvent, text); // as the application writes it
            Events.Enqueue(text + logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Fact] // US-10-12, SPEC-10 §17, NFR-G-10: a real line, while the server writes everything it can
    public async Task The_token_of_a_real_line_is_in_no_event_of_the_log()
    {
        var sink = new CapturingSink();
        await using var factory = pharmacy.Factory.WithWebHostBuilder(b => b
            .UseSetting("Serilog:MinimumLevel:Default", "Verbose").UseSetting("Serilog:MinimumLevel:Override:Microsoft.AspNetCore", "Verbose")
            .ConfigureTestServices(s => s.AddSingleton<ILogEventSink>(sink)));
        var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u AND revoked_at IS NULL LIMIT 1", ("u", pharmacy.OwnerId));
        var token = factory.Services.GetRequiredService<TokenService>().CreateAccessToken(pharmacy.OwnerId, pharmacy.OrganizationId, session);

        await using (var page = await OpenPage.ConnectAsync(factory, token))
        {
            await page.NextAsync("ready");
        }

        await Wait.UntilAsync(() => factory.Services.GetRequiredService<LiveConnections>().IsEmpty);
        sink.Events.Should().Contain(e => e.Contains(NotificationHub.Path, StringComparison.Ordinal), "the line was written about");
        var signature = token.Split('.')[2];
        sink.Events.Where(e => e.Contains(signature, StringComparison.Ordinal)).Should().BeEmpty();
    }

    [Theory] // SPEC-10 §17, NFR-G-10: whatever writes the address of the line into a log
    [InlineData("Request starting HTTP/1.1 GET http://localhost/hubs/notifications?access_token={0} - -")]
    [InlineData("/hubs/notifications?id=1&access_token={0}")]
    [InlineData("?access_token={0}")]
    public void The_token_in_the_address_never_reaches_a_log(string line)
    {
        foreach (var token in new[] { pharmacy.Owner.Token, "opaque-token-without-dots" })
        {
            LogRedactor.Redact(string.Format(System.Globalization.CultureInfo.InvariantCulture, line, token)).Should().NotContain(token).And.Contain("access_token=***");
        }
    }
}

/// <summary>US-10-12 with a second pharmacy in the same database.</summary>
public sealed class LiveNotificationsOfTwoPharmaciesTests(TwoPharmacies two) : IClassFixture<TwoPharmacies>
{
    [Fact] // US-10-12-AC4, TS-10-069
    public async Task Nothing_reaches_the_pages_of_another_pharmacy()
    {
        await using var ours = await OpenPage.ConnectAsync(two.Pharmacy.Owner);
        await using var theirs = await OpenPage.ConnectAsync(two.Outsider);

        await two.Db.TransactAsync(async s =>
        {
            await two.Pharmacy.Factory.Services.GetRequiredService<IDomainEventPublisher>().PublishAsync(
                new NotificationRequested(s.Transaction!, two.Pharmacy.OrganizationId, two.Pharmacy.BranchId, NotificationType.ReconciliationDriftDetected, new Dictionary<string, object?> { ["batchCount"] = 1 }));
            return Result.Success();
        });

        var id = (await ours.NextAsync("notificationCreated")).GetProperty("id").GetGuid();
        (await two.Outsider.PostAsync($"/api/v1/notifications/{id}/read")).Status.Should().Be(404);
        (await theirs.ReceivedAsync()).Should().BeEmpty();
    }
}
