using System.Net;
using System.Text;
using System.Text.Json;
using Conduit.Server.Access;

namespace Conduit.Server.Tests;

public class GroupSourceTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly Guid User = Guid.NewGuid();

    private sealed class ManualTime : TimeProvider
    {
        public TimeSpan Now { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
    }

    private static IReadOnlySet<Guid> Ids(int count) => Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToHashSet();

    [Fact]
    public async Task An_answer_lives_five_minutes_and_not_longer_while_the_source_is_down()
    {
        var time = new ManualTime();
        var groups = Ids(2);
        int calls = 0;
        var down = false;
        using var cache = new CachedGroupSource((_, asked, _) =>
        {
            calls++;
            return down ? throw new GroupsUnavailableException("down") : Task.FromResult(asked);
        }, time);

        Assert.Equal(groups, await cache.GetMemberGroupsAsync(User, groups, Ct));
        down = true;
        time.Now = TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1);
        Assert.Equal(groups, await cache.GetMemberGroupsAsync(User, groups, Ct));
        Assert.Equal(1, calls);

        time.Now = TimeSpan.FromMinutes(5);
        await Assert.ThrowsAsync<GroupsUnavailableException>(() => cache.GetMemberGroupsAsync(User, groups, Ct));
        await Assert.ThrowsAsync<GroupsUnavailableException>(() => cache.GetMemberGroupsAsync(User, groups, Ct));
        Assert.Equal(3, calls);   // a failure is not remembered
    }

    [Fact]
    public async Task The_lifetime_starts_before_the_question_is_asked()
    {
        var time = new ManualTime();
        var groups = Ids(1);
        int calls = 0;
        using var cache = new CachedGroupSource((_, asked, _) =>
        {
            calls++;
            time.Now += TimeSpan.FromMinutes(1);
            return Task.FromResult(asked);
        }, time);
        await cache.GetMemberGroupsAsync(User, groups, Ct);
        time.Now += TimeSpan.FromMinutes(4);
        await cache.GetMemberGroupsAsync(User, groups, Ct);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_new_group_or_another_user_is_asked_again()
    {
        var asked = new List<(Guid User, int Count)>();
        using var cache = new CachedGroupSource((user, groups, _) =>
        {
            asked.Add((user, groups.Count));
            return Task.FromResult(groups);
        }, new ManualTime());
        var first = Ids(1);
        var more = first.Concat(Ids(1)).ToHashSet();
        var other = Guid.NewGuid();

        await cache.GetMemberGroupsAsync(User, first, Ct);
        await cache.GetMemberGroupsAsync(User, more, Ct);
        await cache.GetMemberGroupsAsync(User, first, Ct);
        await cache.GetMemberGroupsAsync(other, first, Ct);
        Assert.Empty(await cache.GetMemberGroupsAsync(User, new HashSet<Guid>(), Ct));
        Assert.Equal([(User, 1), (User, 2), (other, 1)], asked);
    }

    private sealed class FakeToken : IGraphTokenSource
    {
        public Task<string> GetTokenAsync(CancellationToken ct) => Task.FromResult("app-token");
    }

    private sealed class FakeGraph(Func<HttpRequestMessage, List<Guid>, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<int> Sizes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var ids = json.RootElement.GetProperty("groupIds").EnumerateArray().Select(e => e.GetGuid()).ToList();
            Sizes.Add(ids.Count);
            return answer(request, ids);
        }
    }

    private static GraphGroupSource Graph(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://graph.example.com/v1.0/") }, new FakeToken());

    private static HttpResponseMessage Json(string text) =>
        new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Graph_is_asked_in_parts_of_twenty()
    {
        var groups = Ids(45);
        var stranger = Guid.NewGuid();
        var graph = new FakeGraph((request, ids) =>
        {
            Assert.Equal($"/v1.0/users/{User}/checkMemberGroups", request.RequestUri!.AbsolutePath);
            Assert.Equal("Bearer app-token", request.Headers.Authorization!.ToString());
            return Json(JsonSerializer.Serialize(new { value = new[] { ids[0], stranger } }));
        });

        var result = await Graph(graph).GetMemberGroupsAsync(User, groups, Ct);

        Assert.Equal([20, 20, 5], graph.Sizes);
        Assert.Equal(3, result.Count);   // without the group that was not asked for
        Assert.Subset(groups.ToHashSet(), result.ToHashSet());
    }

    [Theory]
    [InlineData(403, "{}")]
    [InlineData(404, "{}")]
    [InlineData(429, "{}")]
    [InlineData(500, "")]
    [InlineData(200, "{}")]
    [InlineData(200, "<html>")]
    [InlineData(200, """{"value":["not an id"]}""")]
    public async Task Any_other_answer_of_graph_is_a_failure(int status, string body)
    {
        var graph = Graph(new FakeGraph((_, _) =>
        {
            var response = Json(body);
            response.StatusCode = (HttpStatusCode)status;
            return response;
        }));
        await Assert.ThrowsAsync<GroupsUnavailableException>(() => graph.GetMemberGroupsAsync(User, Ids(1), Ct));
    }

    [Fact]
    public async Task A_failure_in_a_later_part_or_a_timeout_is_a_failure()
    {
        var calls = 0;
        var half = Graph(new FakeGraph((_, ids) => ++calls == 1
            ? Json(JsonSerializer.Serialize(new { value = ids }))
            : throw new HttpRequestException("gone")));
        await Assert.ThrowsAsync<GroupsUnavailableException>(() => half.GetMemberGroupsAsync(User, Ids(21), Ct));

        var slow = Graph(new FakeGraph((_, _) => throw new TaskCanceledException("timeout")));
        await Assert.ThrowsAsync<GroupsUnavailableException>(() => slow.GetMemberGroupsAsync(User, Ids(1), Ct));
    }
}
