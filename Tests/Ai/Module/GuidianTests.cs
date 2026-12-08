using System.Net;
using System.Text;
using System.Text.Json;
using CanvasDesktop.Ai;
using CanvasDesktop.Ai.Guidian;

namespace CanvasDesktop.Tests;

public class GuidianTests
{
    private const string Issuer = "https://guidian.test";
    private const string LoopbackRedirect = "http://127.0.0.1:51234/oauth/callback";

    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Uri, string Body, string? Session, string? Version, string? Authorization)> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!.AbsoluteUri, body,
                Header(request, "Mcp-Session-Id"), Header(request, "MCP-Protocol-Version"), Header(request, "Authorization")));
            return respond(request, body);
        }

        private static string? Header(HttpRequestMessage request, string name)
            => request.Headers.TryGetValues(name, out IEnumerable<string>? values) ? values.FirstOrDefault() : null;
    }

    private sealed class MemoryStore : IGuidianCredentialStore
    {
        public GuidianCredential? Credential { get; set; }
        public GuidianCredential? Load() => Credential;
        public void Save(GuidianCredential credential) => Credential = credential;
        public void Clear() => Credential = null;
    }

    private sealed class FakeMcp(Func<string, string> respond) : IGuidianMcp
    {
        public IReadOnlyDictionary<string, object?>? LastArguments { get; private set; }
        public IReadOnlyList<string> Tools { get; init; } = [];
        public List<string> Calls { get; } = [];
        public Task InitializeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> ListToolsAsync(CancellationToken cancellationToken)
            => Task.FromResult(Tools);
        public Task<JsonDocument> CallToolAsync(string name, IReadOnlyDictionary<string, object?> arguments, CancellationToken cancellationToken)
        {
            LastArguments = arguments;
            Calls.Add(name);
            return Task.FromResult(JsonDocument.Parse(respond(name)));
        }
        public Task EndSessionAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string MetadataJson(string issuer) => $$"""
        {"issuer":"{{issuer}}","authorization_endpoint":"{{issuer}}/oauth/authorize","token_endpoint":"{{issuer}}/oauth/token","revocation_endpoint":"{{issuer}}/oauth/revoke","registration_endpoint":"{{issuer}}/oauth/register","response_types_supported":["code"],"grant_types_supported":["authorization_code"],"scopes_supported":["roadmap:read","roadmap:write"],"code_challenge_methods_supported":["S256"],"token_endpoint_auth_methods_supported":["none"]}
        """;

    private static string ResourceJson(string issuer) => $$"""
        {"resource":"{{issuer}}/mcp","authorization_servers":["{{issuer}}"],"scopes_supported":["roadmap:read"],"bearer_methods_supported":["header"]}
        """;

    private static GuidianMetadata Metadata() => new(Issuer,
        new Uri(Issuer + "/oauth/authorize"), new Uri(Issuer + "/oauth/token"),
        new Uri(Issuer + "/oauth/revoke"), new Uri(Issuer + "/oauth/register"),
        Issuer + "/mcp", ["roadmap:read", "roadmap:write"]);

    [Theory]
    [InlineData("http://guidian.test", GuidianOptions.DevelopmentIssuer)]
    [InlineData("https://guidian.test/path", GuidianOptions.DevelopmentIssuer)]
    [InlineData("https://guidian.test:8443", GuidianOptions.DevelopmentIssuer)]
    [InlineData("", GuidianOptions.DevelopmentIssuer)]
    [InlineData("https://guidian.test/", "https://guidian.test")]
    public void IssuerNormalizationOnlyAcceptsABareHttpsOrigin(string input, string expected)
        => Assert.Equal(expected, GuidianOptions.Normalize(input));

    [Fact]
    public void PkceMatchesTheRfc7636S256Vector()
        => Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            GuidianPkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Fact]
    public void EachAttemptUsesAFreshUrlSafeVerifierAndState()
    {
        string first = GuidianPkce.CreateVerifier();
        string second = GuidianPkce.CreateVerifier();
        Assert.Equal(43, first.Length);
        Assert.All(first, character => Assert.True(char.IsLetterOrDigit(character) || character is '-' or '_'));
        Assert.NotEqual(first, second);
        Assert.NotEqual(GuidianPkce.CreateState(), GuidianPkce.CreateState());
    }

    [Fact]
    public async Task DiscoveryRejectsMetadataFromAnotherIssuer()
    {
        var handler = new StubHandler((_, _) => Json(MetadataJson("https://other.test")));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<AiConnectionException>(() =>
            GuidianDiscovery.DiscoverAsync(http, new GuidianOptions(Issuer), default));
    }

    [Fact]
    public async Task DiscoveryRejectsAMissingS256Challenge()
    {
        string json = MetadataJson(Issuer).Replace("\"S256\"", "\"plain\"");
        var handler = new StubHandler((_, _) => Json(json));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<AiConnectionException>(() =>
            GuidianDiscovery.DiscoverAsync(http, new GuidianOptions(Issuer), default));
    }

    [Fact]
    public async Task DiscoveryTakesEndpointsFromMetadataAndValidatesTheMcpResource()
    {
        var handler = new StubHandler((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/.well-known/oauth-authorization-server" => Json(MetadataJson(Issuer)),
            "/.well-known/oauth-protected-resource" => Json(ResourceJson(Issuer)),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        using var http = new HttpClient(handler);
        GuidianMetadata metadata = await GuidianDiscovery.DiscoverAsync(http, new GuidianOptions(Issuer), default);
        Assert.Equal(Issuer + "/oauth/authorize", metadata.AuthorizationEndpoint.AbsoluteUri);
        Assert.Equal(Issuer + "/oauth/token", metadata.TokenEndpoint.AbsoluteUri);
        Assert.Equal(Issuer + "/mcp", metadata.Resource);
        Assert.Contains("roadmap:read", metadata.Scopes);
    }

    [Theory]
    [InlineData("http://127.0.0.1:51234/oauth/callback", true)]
    [InlineData("http://127.0.0.1/oauth/callback", false)]
    [InlineData("http://localhost:51234/oauth/callback", false)]
    [InlineData("https://127.0.0.1:51234/oauth/callback", false)]
    [InlineData("http://127.0.0.1:51234/other", false)]
    public void OnlyLoopbackRedirectsWithAnExplicitPortAreSupported(string value, bool expected)
        => Assert.Equal(expected, GuidianOptions.IsSupportedRedirectUri(value));

    [Fact]
    public async Task RegistrationSendsTheLoopbackRedirectWithItsPortAndNoSecret()
    {
        var handler = new StubHandler((_, _) => Json("{\"client_id\":\"client-1\",\"token_endpoint_auth_method\":\"none\"}"));
        using var http = new HttpClient(handler);
        GuidianClientRegistration registration = await GuidianRegistration
            .RegisterAsync(http, Metadata(), GuidianOptions.ClientName, LoopbackRedirect, default);

        Assert.Equal("client-1", registration.ClientId);
        Assert.Equal(LoopbackRedirect, registration.RedirectUri);
        string body = handler.Requests[^1].Body;
        Assert.Contains("\"client_name\":\"Canvas Window Composer\"", body);
        Assert.Contains("\"redirect_uris\":[\"http://127.0.0.1:51234/oauth/callback\"]", body);
        Assert.DoesNotContain("client_secret", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RegistrationRefusesAPortlessRedirectBeforeCallingTheServer()
    {
        var handler = new StubHandler((_, _) => Json("{\"client_id\":\"client-1\"}"));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<AiConnectionException>(() => GuidianRegistration
            .RegisterAsync(http, Metadata(), GuidianOptions.ClientName, "http://127.0.0.1/oauth/callback", default));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task RegistrationRejectsAClientSecret()
    {
        var handler = new StubHandler((_, _) => Json("{\"client_id\":\"client-1\",\"client_secret\":\"s3cret\"}"));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<AiConnectionException>(() => GuidianRegistration
            .RegisterAsync(http, Metadata(), GuidianOptions.ClientName, LoopbackRedirect, default));
    }

    [Fact]
    public async Task McpInitializeAdoptsTheServerVersionAndReusesTheSession()
    {
        var handler = new StubHandler((request, body) =>
        {
            if (body.Contains("\"initialize\""))
            {
                HttpResponseMessage response = Json("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{}}}");
                response.Headers.TryAddWithoutValidation("Mcp-Session-Id", "session-1");
                return response;
            }
            return Json("{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"tools\":[{\"name\":\"get_my_account\"},{\"name\":\"list_roadmaps\"}]}}");
        });
        using var http = new HttpClient(handler);
        await using var session = new GuidianMcpSession(http, new Uri(Issuer + "/mcp"), "token-value");

        await session.InitializeAsync(default);
        IReadOnlyList<string> tools = await session.ListToolsAsync(default);

        Assert.Equal("2025-03-26", session.ProtocolVersion);
        Assert.Contains("get_my_account", tools);
        Assert.Equal("Bearer token-value", handler.Requests[^1].Authorization);
        Assert.Equal("session-1", handler.Requests[^1].Session);
        Assert.Equal("2025-03-26", handler.Requests[^1].Version);
        Assert.Contains("\"notifications/initialized\"", handler.Requests[1].Body);
    }

    [Fact]
    public async Task McpUnauthorizedMeansTheSessionExpired()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var http = new HttpClient(handler);
        await using var session = new GuidianMcpSession(http, new Uri(Issuer + "/mcp"), "stale-token");
        await Assert.ThrowsAsync<GuidianSessionExpiredException>(() => session.InitializeAsync(default));
    }

    [Fact]
    public async Task McpReadsEventStreamBodiesAndUnwrapsToolJson()
    {
        var handler = new StubHandler((request, body) =>
        {
            if (body.Contains("\"initialize\""))
                return Json("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"protocolVersion\":\"2025-06-18\"}}");
            if (body.Contains("notifications/initialized")) return new HttpResponseMessage(HttpStatusCode.Accepted);
            string payload = JsonSerializer.Serialize(new
            {
                ok = true,
                account = new { userId = "u-1", email = "a@b.c", subscriptionTier = "pro", subscriptionStatus = "active" }
            });
            string envelope = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0", id = 2, result = new { content = new[] { new { type = "text", text = payload } } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"event: message\ndata: {envelope}\n\n", Encoding.UTF8, "text/event-stream")
            };
        });
        using var http = new HttpClient(handler);
        await using var session = new GuidianMcpSession(http, new Uri(Issuer + "/mcp"), "token-value");
        await session.InitializeAsync(default);

        using JsonDocument result = await session.CallToolAsync("get_my_account",
            new Dictionary<string, object?>(), default);
        GuidianAccount account = GuidianProjections.ParseAccount(result.RootElement);

        Assert.Equal("u-1", account.UserId);
        Assert.Equal("pro", account.SubscriptionTier);
    }

    [Fact]
    public async Task CurrentFocusToolReturnsAccountAndProgressInOneCall()
    {
        var mcp = new FakeMcp(_ => """
            {"ok":true,"account":{"userId":"u1"},"focus":{"roadmap":{"id":42,"title":"Roadmap"},"milestone":{"id":7,"title":"Milestone"},"nextSubtask":{"id":9,"title":"Task"},"progress":{"completedSubtasks":1,"totalSubtasks":3,"percent":33}}}
            """) { Tools = ["get_my_current_focus"] };
        var result = await new GuidianFocusService(mcp).LoadAsync(default);
        Assert.Equal(new[] { "get_my_current_focus" }, mcp.Calls);
        Assert.Equal("u1", result.Account.UserId);
        Assert.Equal("Task", result.Focus!.Title);
        Assert.Equal("42", result.Focus.RoadmapId);
        Assert.Equal(1, result.Focus.CompletedSubtasks);
        Assert.Equal(3, result.Focus.TotalSubtasks);
    }

    [Fact]
    public async Task CurrentFocusToolHandlesAnEmptyFocus()
    {
        var mcp = new FakeMcp(_ => "{\"account\":{\"userId\":\"u1\"},\"focus\":null}") { Tools = ["get_my_current_focus"] };
        var result = await new GuidianFocusService(mcp).LoadAsync(default);
        Assert.Null(result.Focus);
        Assert.Single(mcp.Calls);
    }

    [Fact]
    public async Task NumericGuidianIdsFindFocusAndSendNumericRoadmapId()
    {
        var mcp = new FakeMcp(name => name switch
        {
            "get_my_account" => "{\"account\":{\"userId\":\"u1\"}}",
            "list_roadmaps" => "{\"roadmaps\":[{\"id\":42,\"title\":\"Roadmap\"}]}",
            _ => "{\"roadmap\":{\"milestones\":[{\"id\":7,\"title\":\"Milestone\",\"aiFocus\":true,\"subtasks\":[{\"id\":9,\"milestoneId\":7,\"title\":\"Task\",\"completed\":false,\"position\":2}]}]}}"
        });
        var result = await new GuidianFocusService(mcp).LoadAsync(default);
        Assert.Equal("Task", result.Focus!.Title);
        Assert.Equal(42L, Assert.IsType<long>(mcp.LastArguments!["roadmapId"]));
        using var flat = JsonDocument.Parse("{\"subtasks\":[{\"id\":9,\"milestoneId\":7,\"title\":\"Task\"}]}");
        Assert.Single(GuidianProjections.ParseSubtasks(flat.RootElement, "7"));
    }

    [Fact]
    public async Task FocusUsesTheAiFocusMilestoneAndItsHighestPositionOpenSubtask()
    {
        var mcp = new FakeMcp(name => name switch
        {
            "get_my_account" => "{\"ok\":true,\"account\":{\"userId\":\"u1\",\"email\":\"a@b.c\",\"subscriptionTier\":\"pro\",\"subscriptionStatus\":\"active\"}}",
            "list_roadmaps" => "{\"ok\":true,\"roadmaps\":[{\"id\":\"r1\",\"name\":\"Ship it\"}]}",
            _ => "{\"ok\":true,\"roadmap\":{\"id\":\"r1\",\"name\":\"Ship it\",\"milestones\":[" +
                 "{\"id\":\"m1\",\"title\":\"Plan\",\"aiFocus\":false,\"position\":1,\"subtasks\":[]}," +
                 "{\"id\":\"m2\",\"title\":\"Build\",\"aiFocus\":true,\"position\":2,\"subtasks\":[" +
                 "{\"id\":\"s1\",\"title\":\"Later\",\"position\":1,\"completed\":false}," +
                 "{\"id\":\"s2\",\"title\":\"Next\",\"position\":3,\"completed\":false}," +
                 "{\"id\":\"s3\",\"title\":\"Done\",\"position\":9,\"completed\":true}]}]}}"
        });

        GuidianFocusResult result = await new GuidianFocusService(mcp).LoadAsync(default);

        Assert.NotNull(result.Focus);
        Assert.Equal("Next", result.Focus!.Title);
        Assert.Equal(GuidianFocusKind.Subtask, result.Focus.Kind);
        Assert.Equal("Build", result.Focus.MilestoneTitle);
        Assert.Equal("Ship it", result.Focus.RoadmapTitle);
        Assert.Equal("u1", result.Account.UserId);
    }

    [Fact]
    public async Task FocusFallsBackToTheMilestoneWhenEverySubtaskIsComplete()
    {
        var mcp = new FakeMcp(name => name switch
        {
            "get_my_account" => "{\"account\":{\"userId\":\"u1\"}}",
            "list_roadmaps" => "{\"roadmaps\":[{\"id\":\"r1\",\"name\":\"Ship it\"}]}",
            _ => "{\"roadmap\":{\"id\":\"r1\",\"milestones\":[{\"id\":\"m2\",\"title\":\"Build\",\"aiFocus\":true," +
                 "\"subtasks\":[{\"id\":\"s1\",\"title\":\"Done\",\"position\":2,\"status\":\"done\"}]}]}}"
        });

        GuidianFocusResult result = await new GuidianFocusService(mcp).LoadAsync(default);

        Assert.Equal(GuidianFocusKind.Milestone, result.Focus!.Kind);
        Assert.Equal("Build", result.Focus.Title);
    }

    [Fact]
    public async Task FocusStaysEmptyWhenNoMilestoneIsMarkedAsTheAiFocus()
    {
        var mcp = new FakeMcp(name => name switch
        {
            "get_my_account" => "{\"account\":{\"userId\":\"u1\"}}",
            "list_roadmaps" => "{\"roadmaps\":[{\"id\":\"r1\",\"name\":\"Ship it\"}]}",
            _ => "{\"roadmap\":{\"id\":\"r1\",\"milestones\":[{\"id\":\"m1\",\"title\":\"Plan\",\"aiFocus\":false}]}}"
        });

        GuidianFocusResult result = await new GuidianFocusService(mcp).LoadAsync(default);

        Assert.Null(result.Focus);
    }

    [Fact]
    public async Task RefreshWithoutAStoredCredentialStaysDisconnectedAndMakesNoRequest()
    {
        var handler = new StubHandler((_, _) => Json("{}"));
        using var http = new HttpClient(handler);
        using var session = new GuidianSession(http, new MemoryStore(), _ => { }, new GuidianOptions(Issuer));

        await session.RefreshAsync(default);

        Assert.Empty(handler.Requests);
        Assert.Equal(GuidianConnectionState.Disconnected, session.Snapshot.State);
        Assert.False(session.HasStoredCredential);
    }

    [Fact]
    public async Task ARejectedTokenIsDroppedSoTheNextConnectCanSignInAgain()
    {
        var store = new MemoryStore
        {
            Credential = new GuidianCredential(Issuer, "client-1", LoopbackRedirect, "u1",
                "rejected-token", DateTimeOffset.UtcNow.AddDays(30), ["roadmap:read"])
        };
        var handler = new StubHandler((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/.well-known/oauth-authorization-server" => Json(MetadataJson(Issuer)),
            "/.well-known/oauth-protected-resource" => Json(ResourceJson(Issuer)),
            _ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        });
        using var http = new HttpClient(handler);
        using var session = new GuidianSession(http, store, _ => { }, new GuidianOptions(Issuer));

        await session.ConnectAsync(default);

        Assert.Equal(GuidianConnectionState.Expired, session.Snapshot.State);
        Assert.Null(store.Credential);
        Assert.False(session.HasStoredCredential);
    }

    [Fact]
    public void AnExpiredCredentialIsNotRestorable()
    {
        var store = new MemoryStore
        {
            Credential = new GuidianCredential(Issuer, "client-1", LoopbackRedirect, "u1",
                "token", DateTimeOffset.UtcNow.AddMinutes(-5), ["roadmap:read"])
        };
        using var http = new HttpClient(new StubHandler((_, _) => Json("{}")));
        using var session = new GuidianSession(http, store, _ => { }, new GuidianOptions(Issuer));

        Assert.False(session.HasStoredCredential);
    }
}
