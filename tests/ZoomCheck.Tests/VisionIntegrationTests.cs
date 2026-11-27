using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZoomCheck.Backend;
using ZoomCheck.Infrastructure.Persistence;
using ZoomCheck.Vision.Dispatch;
using ZoomCheck.Vision.Frames;
using ZoomCheck.Vision.Models;

namespace ZoomCheck.Tests;

/// <summary>
/// End to end through the real backend: HTTP API → folder frames → a stub OpenAI-compatible /
/// System One model server on a loopback port → roster matching → policy → dispatch → audit.
/// </summary>
public sealed class VisionIntegrationTests : IAsyncLifetime
{
    private const string TestKey = "test-only-key-7f3a";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("zoomcheck-vision-it");
    private readonly StubModelServer _model = new();
    private readonly FakeBroadcast _broadcast = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _frames = null!;

    private string DatabasePath => Path.Combine(_work.FullName, "zoomcheck.db");

    public async Task InitializeAsync()
    {
        await _model.StartAsync();
        _frames = Directory.CreateDirectory(Path.Combine(_work.FullName, "frames")).FullName;
        for (var i = 1; i <= 3; i++)
        {
            var pixels = Enumerable.Repeat((byte)(40 * i), 320 * 180 * 4).ToArray();
            File.WriteAllBytes(Path.Combine(_frames, $"frame-0{i}.png"), PngEncoder.EncodeBgra(320, 180, pixels, 320 * 4));
        }

        (_app, _client) = await StartApp(new Dictionary<string, string?>());
    }

    private async Task<(WebApplication App, HttpClient Client)> StartApp(Dictionary<string, string?> extra)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(BackendApp).Assembly.GetName().Name,
            EnvironmentName = Environments.Production,
            ContentRootPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/ZoomCheck.Backend")),
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        var settings = new Dictionary<string, string?>
        {
            ["Storage:DatabasePath"] = DatabasePath,
            ["Dashboard:OpenBrowserOnStart"] = "false",
            ["ZoomRelay:Enabled"] = "false",
            ["ZoomRecovery:Enabled"] = "false",
            ["Update:Enabled"] = "false",
            ["Vision:Policy:JoinGraceSeconds"] = "0",
        };
        foreach (var (key, value) in extra)
        {
            settings[key] = value;
        }
        builder.Configuration.AddInMemoryCollection(settings);
        var app = BackendApp.Build(builder, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IBroadcastSender>(_broadcast));
            services.Replace(ServiceDescriptor.Singleton(new VisionApiKeys(name => name == VisionApiKeys.ReaderVariable ? TestKey : null)));
        });
        await app.Services.GetRequiredService<SqliteAttendanceRepository>().InitializeAsync();
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _model.DisposeAsync();
        _work.Delete(recursive: true);
    }

    [Fact]
    public async Task The_module_is_off_until_the_operator_opts_in()
    {
        var status = await Status();

        Assert.False(status.GetProperty("running").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("session").ValueKind);
        Assert.Equal(["present", "away", "camera_off", "unreadable"], status.GetProperty("labels").EnumerateArray().Select(l => l.GetProperty("id").GetString()!).ToArray());
        Assert.Equal(3, status.GetProperty("presets").GetArrayLength());
        Assert.True(status.GetProperty("apiKeyConfigured").GetBoolean());
        Assert.Equal(2, status.GetProperty("policy").GetProperty("debounceSamples").GetInt32());
        Assert.Empty(_model.Calls);
        Assert.Empty((await Audit()).EnumerateArray());
    }

    [Theory]
    [InlineData("notice", "notice_required")]
    [InlineData("remote", "remote_ack_required")]
    [InlineData("live", "live_confirm_required")]
    [InlineData("plainHttp", "invalid_endpoint")]
    [InlineData("badFolder", "invalid_source")]
    [InlineData("noRoster", "roster_required")]
    public async Task Start_refuses_without_every_consent_and_a_valid_setup(string variant, string code)
    {
        if (variant != "noRoster")
        {
            await UploadRoster();
        }

        var request = StartBody(
            notified: variant != "notice",
            readerBaseUrl: variant switch { "remote" => "https://models.invalid/v1", "plainHttp" => "http://models.invalid/v1", _ => _model.BaseUrl },
            mode: variant == "live" ? "live" : "dryRun",
            folder: variant == "badFolder" ? Path.Combine(_frames, "missing") : _frames);

        using var response = await _client.PostAsJsonAsync("/api/vision/session", request, Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.False((await Status()).GetProperty("running").GetBoolean());
        Assert.Empty(_model.Calls);
    }

    [Fact]
    public async Task Screen_source_is_refused_off_windows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        await UploadRoster();
        var body = StartBody() with { Source = new { kind = "screen", x = 0, y = 0, width = 1920, height = 1080 } };
        using var response = await _client.PostAsJsonAsync("/api/vision/session", body, Json);
        Assert.Equal("screen_unsupported", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Dry_run_end_to_end_records_one_advisory_and_never_touches_attendance()
    {
        await UploadRoster();
        var attendanceBefore = AttendanceFingerprint();
        _model.ReaderReplies.Enqueue(ReaderJson(("윤태오", "camera_off", 0.93), ("장보미", "present", 0.9), ("iPad (2)", "camera_off", 0.9)));
        _model.ReaderReplies.Enqueue(ReaderJson(("윤태오", "camera_off", 0.95), ("장보미", "away", 0.9), ("iPad (2)", "camera_off", 0.9)));

        await Start(StartBody());
        await Sample();
        var status = await Sample();

        var session = status.GetProperty("session");
        Assert.Equal("dryRun", session.GetProperty("mode").GetString());
        Assert.Equal(1, session.GetProperty("counts").GetProperty("wouldSend").GetInt32());
        Assert.Equal(0, session.GetProperty("counts").GetProperty("sent").GetInt32());
        var last = session.GetProperty("lastSample");
        Assert.Equal((3, 2, 1), (last.GetProperty("tiles").GetInt32(), last.GetProperty("matched").GetInt32(), last.GetProperty("unmatched").GetInt32()));
        Assert.False(session.GetProperty("endpoint").GetProperty("remote").GetBoolean());

        var audit = (await Audit()).EnumerateArray().ToArray();
        var advisory = Assert.Single(audit, row => row.GetProperty("rule").GetString() == "advisory");
        Assert.Equal(("윤태오", "would_send", "camera_off"), (advisory.GetProperty("name").GetString(), advisory.GetProperty("detail").GetString(), advisory.GetProperty("label").GetString()));
        Assert.Contains(audit, row => row.GetProperty("event").GetString() == "session_started"
            && row.GetProperty("detail").GetString()!.StartsWith("notice=confirmed;"));
        Assert.Contains(audit, row => row.GetProperty("rule").GetString() == "unmatched");
        Assert.Contains(audit, row => row.GetProperty("rule").GetString() == "debounce" && row.GetProperty("name").GetString() == "장보미");

        Assert.Equal(2, _model.Calls.Count);
        Assert.All(_model.Calls, call =>
        {
            Assert.Equal("/v1/chat/completions", call.Path);
            Assert.Equal($"Bearer {TestKey}", call.Authorization);
            Assert.Contains("data:image/png;base64,", call.Body);
            Assert.DoesNotContain("장보미", call.Body); // roster names are never sent to the model
        });
        Assert.Empty(_broadcast.Messages);
        Assert.Empty((await _client.GetFromJsonAsync<JsonElement>("/api/vision/queue")).GetProperty("items").EnumerateArray());
        Assert.Equal(attendanceBefore, AttendanceFingerprint());
        Assert.DoesNotContain(TestKey, await _client.GetStringAsync("/api/vision/audit?limit=500"));
        Assert.DoesNotContain(TestKey, await _client.GetStringAsync("/api/vision/status"));
        Assert.DoesNotContain(TestKey, Encoding.UTF8.GetString(File.ReadAllBytes(DatabasePath)));
    }

    [Fact]
    public async Task Jev_classifier_path_reads_names_then_classifies_with_probabilities()
    {
        await UploadRoster();
        _model.ReaderReplies.Enqueue(ReaderJson(("윤태오", "unreadable", 0), ("Alex Kim", "unreadable", 0)));
        _model.ReaderReplies.Enqueue(ReaderJson(("윤태오", "unreadable", 0), ("Alex Kim", "unreadable", 0)));
        _model.JevAnswers["윤태오"] = ("camera_off", 0.94);
        _model.JevAnswers["Alex Kim"] = ("present", 0.97);

        await Start(StartBody(classifier: "jev"));
        await Sample();
        var status = await Sample();

        Assert.Equal(1, status.GetProperty("session").GetProperty("counts").GetProperty("wouldSend").GetInt32());
        var people = status.GetProperty("session").GetProperty("participants").EnumerateArray()
            .ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("label").GetString());
        Assert.Equal("camera_off", people["윤태오"]);
        Assert.Equal("present", people["Alex Kim"]);
        var jevCall = _model.Calls.First(call => call.Path == "/v1/systemone");
        Assert.Contains("\"type\":\"choice\"", jevCall.Body);
        Assert.Equal($"Bearer {TestKey}", jevCall.Authorization); // same host as the reader
        Assert.Contains("jev-test", status.GetProperty("session").GetProperty("endpoint").GetProperty("classifierModel").GetString());
    }

    [Fact]
    public async Task Queue_drafts_are_copied_by_the_operator_and_audited()
    {
        await UploadRoster();
        _model.ReaderReplies.Enqueue(ReaderJson(("장보미", "away", 0.9)));
        _model.ReaderReplies.Enqueue(ReaderJson(("장보미", "away", 0.9)));
        await Start(StartBody(mode: "queue"));
        await Sample();
        await Sample();

        var item = (await _client.GetFromJsonAsync<JsonElement>("/api/vision/queue")).GetProperty("items").EnumerateArray().Single();
        Assert.Equal("pending", item.GetProperty("status").GetString());
        Assert.StartsWith("장보미님", item.GetProperty("message").GetString());

        using var sent = await _client.PostAsync($"/api/vision/queue/{item.GetProperty("id").GetString()}/sent", null);
        Assert.Equal("sent", (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        using var missing = await _client.PostAsync("/api/vision/queue/q-404/dismiss", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains((await Audit()).EnumerateArray(), row => row.GetProperty("operatorAction").GetString() == "sent");
    }

    [Fact]
    public async Task A_failing_model_leaves_everyone_unreadable_and_sends_nothing()
    {
        await UploadRoster();
        _model.ReaderReplies.Enqueue(ReaderJson(("윤태오", "camera_off", 0.95)));
        _model.FailNextReader = 1;
        await Start(StartBody());
        await Sample();
        var status = await Sample();

        Assert.Equal("reader returned HTTP 500", status.GetProperty("session").GetProperty("lastSample").GetProperty("error").GetString());
        Assert.Equal("unreadable", status.GetProperty("session").GetProperty("participants")[0].GetProperty("label").GetString());
        Assert.Equal(0, status.GetProperty("session").GetProperty("counts").GetProperty("wouldSend").GetInt32());
    }

    [Fact]
    public async Task Live_mode_needs_its_own_confirmation_and_broadcasts_without_names()
    {
        await UploadRoster();
        for (var i = 0; i < 2; i++) _model.ReaderReplies.Enqueue(ReaderJson(("윤태오", "camera_off", 0.95), ("장보미", "camera_off", 0.9)));
        await Start(StartBody());

        using var refused = await _client.PatchAsJsonAsync("/api/vision/session", new { mode = "live" }, Json);
        Assert.Equal("live_confirm_required", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        using var accepted = await _client.PatchAsJsonAsync("/api/vision/session", new { mode = "live", liveBroadcastConfirmed = true }, Json);
        accepted.EnsureSuccessStatusCode();
        await Sample();
        var status = await Sample();

        var message = Assert.Single(_broadcast.Messages);
        Assert.DoesNotContain("윤태오", message);
        Assert.DoesNotContain("장보미", message);
        Assert.Equal(2, status.GetProperty("session").GetProperty("counts").GetProperty("sent").GetInt32());
        Assert.Contains((await Audit()).EnumerateArray(), row => row.GetProperty("event").GetString() == "mode_changed");
    }

    [Fact]
    public async Task Pause_stop_and_preview()
    {
        await UploadRoster();
        await Start(StartBody());

        using var preview = await _client.PostAsJsonAsync("/api/vision/preview", new { kind = "folder", folderPath = _frames }, Json);
        var image = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.StartsWith("data:image/png;base64,", image.GetProperty("imageDataUrl").GetString());
        Assert.Equal(320, image.GetProperty("width").GetInt32());

        (await _client.PatchAsJsonAsync("/api/vision/session", new { paused = true }, Json)).EnsureSuccessStatusCode();
        using var whilePaused = await _client.PostAsync("/api/vision/session/sample", null);
        Assert.Equal(HttpStatusCode.Conflict, whilePaused.StatusCode);
        Assert.Empty(_model.Calls);

        using var again = await _client.PostAsJsonAsync("/api/vision/session", StartBody(), Json);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var stopped = await (await _client.DeleteAsync("/api/vision/session")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(stopped.GetProperty("running").GetBoolean());
        using var afterStop = await _client.PostAsync("/api/vision/session/sample", null);
        Assert.Equal("not_running", (await afterStop.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var events = (await Audit()).EnumerateArray().Select(row => row.GetProperty("event").GetString()!).ToArray();
        Assert.Equal(["session_stopped", "paused", "session_started"], events);
    }

    [Fact]
    public async Task The_audit_table_is_append_only()
    {
        await UploadRoster();
        await Start(StartBody());
        await The_audit_table_is_append_only_now();
    }

    private async Task The_audit_table_is_append_only_now()
    {
        await using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        await connection.OpenAsync();
        foreach (var sql in new[] { "UPDATE vision_audit SET detail = 'x'", "DELETE FROM vision_audit" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            var error = await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
            Assert.Contains("append-only", error.Message);
        }
    }

    [Fact]
    public async Task Retention_removes_only_rows_past_the_period_and_ordinary_deletes_stay_blocked()
    {
        await UploadRoster();
        await Start(StartBody());
        var store = _app.Services.GetRequiredService<ZoomCheck.Vision.Audit.IVisionAuditStore>();
        var now = DateTimeOffset.UtcNow;
        await store.AppendAsync(new ZoomCheck.Vision.Audit.VisionAuditEntry(now.AddDays(-31), "old", "m", "sample"));
        await store.AppendAsync(new ZoomCheck.Vision.Audit.VisionAuditEntry(now.AddDays(-29), "recent", "m", "sample"));

        Assert.Equal(1, await store.PurgeOlderThanAsync(now.AddDays(-30)));

        var sessions = (await store.ListAsync(500)).Select(row => row.SessionId).ToArray();
        Assert.DoesNotContain("old", sessions);
        Assert.Contains("recent", sessions);
        await The_audit_table_is_append_only_now();
    }

    [Fact]
    public async Task Invalid_labels_are_reported_and_no_session_starts()
    {
        var (app, client) = await StartApp(new Dictionary<string, string?>
        {
            ["Vision:Labels:0:Id"] = "Camera Off",
            ["Vision:Labels:0:Description"] = "tile is dark",
        });
        await using var _ = app;
        var status = await client.GetFromJsonAsync<JsonElement>("/api/vision/status");
        Assert.Contains("Camera Off", status.GetProperty("settingsError").GetString());
        var response = await client.PostAsJsonAsync("/api/vision/session", StartBody(), Json);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_settings", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    private sealed record StartRequest(
        string MeetingId, bool ParticipantsNotified, object Source, object Endpoint, bool RemoteEndpointAcknowledged,
        string Mode, bool LiveBroadcastConfirmed, int SampleIntervalSeconds);

    private StartRequest StartBody(
        bool notified = true, string? readerBaseUrl = null, string mode = "dryRun", string? folder = null, string classifier = "reader")
        => new("123 456 7890", notified,
            new { kind = "folder", folderPath = folder ?? _frames },
            new
            {
                preset = classifier == "jev" ? "opencode-zen-jev" : "openai-compatible",
                readerBaseUrl = readerBaseUrl ?? _model.BaseUrl,
                readerModel = "vision-test",
                classifier,
                classifierBaseUrl = classifier == "jev" ? _model.BaseUrl : "",
                classifierModel = classifier == "jev" ? "jev-test" : "",
            },
            RemoteEndpointAcknowledged: false, mode, LiveBroadcastConfirmed: false, SampleIntervalSeconds: 600);

    private async Task Start(StartRequest body)
    {
        using var response = await _client.PostAsJsonAsync("/api/vision/session", body, Json);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<JsonElement> Sample()
    {
        using var response = await _client.PostAsync("/api/vision/session/sample", null);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task<JsonElement> Status() => _client.GetFromJsonAsync<JsonElement>("/api/vision/status");

    private async Task<JsonElement> Audit()
        => (await _client.GetFromJsonAsync<JsonElement>("/api/vision/audit?limit=500")).GetProperty("items");

    private async Task UploadRoster()
    {
        var path = MinimalXlsxBuilder.WriteWorkbook(_work.FullName, "roster.xlsx", "명단", new List<string?[]>
        {
            new string?[] { "번호", "성명", "이메일", "연락처", "소속기관" },
            new string?[] { "1", "윤태오", "", "", "합성" },
            new string?[] { "2", "장보미", "", "", "합성" },
            new string?[] { "3", "Alex Kim", "", "", "합성" },
        });
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(File.ReadAllBytes(path)), "file", "roster.xlsx");
        using var response = await _client.PostAsync("/api/roster/upload", content);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Every table except vision_audit, dumped row by row.</summary>
    private string AttendanceFingerprint()
    {
        using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        connection.Open();
        var tables = new List<string>();
        using (var list = connection.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT IN ('vision_audit', 'sqlite_sequence') ORDER BY name";
            using var reader = list.ExecuteReader();
            while (reader.Read()) tables.Add(reader.GetString(0));
        }

        var dump = new StringBuilder();
        foreach (var table in tables)
        {
            using var select = connection.CreateCommand();
            select.CommandText = $"SELECT * FROM \"{table}\" ORDER BY 1";
            using var reader = select.ExecuteReader();
            dump.Append(table).Append('\n');
            while (reader.Read())
            {
                for (var i = 0; i < reader.FieldCount; i++) dump.Append(reader.GetValue(i)).Append('|');
                dump.Append('\n');
            }
        }
        Assert.Contains("participant_events", dump.ToString());
        return dump.ToString();
    }

    private static string ReaderJson(params (string Name, string State, double Confidence)[] tiles)
        => JsonSerializer.Serialize(new
        {
            tiles = tiles.Select((tile, i) => new { row = 1, column = i + 1, name = tile.Name, state = tile.State, confidence = tile.Confidence }),
        });

    private sealed class FakeBroadcast : IBroadcastSender
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public bool IsAvailable => true;

        public Task<string?> BroadcastAsync(string message, CancellationToken cancellationToken)
        {
            Messages.Enqueue(message);
            return Task.FromResult<string?>(null);
        }
    }

    /// <summary>In-process stand-in for an OpenAI-compatible reader and a System One (Jev) classifier.</summary>
    private sealed class StubModelServer : IAsyncDisposable
    {
        private WebApplication? _app;
        public string BaseUrl { get; private set; } = string.Empty;
        public ConcurrentQueue<string> ReaderReplies { get; } = new();
        public ConcurrentDictionary<string, (string Label, double Confidence)> JevAnswers { get; } = new();
        public List<(string Path, string? Authorization, string Body)> Calls { get; } = new();
        public int FailNextReader { get; set; }

        public async Task StartAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            _app = builder.Build();
            _app.MapPost("/v1/chat/completions", async (HttpContext context) =>
            {
                var body = await Record(context);
                if (ReaderReplies.IsEmpty && FailNextReader > 0)
                {
                    FailNextReader--;
                    return Results.StatusCode(500);
                }
                var content = ReaderReplies.TryDequeue(out var reply) ? reply : "{\"tiles\":[]}";
                return Results.Json(new { choices = new[] { new { message = new { role = "assistant", content } } } });
            });
            _app.MapPost("/v1/systemone", async (HttpContext context) =>
            {
                using var json = JsonDocument.Parse(await Record(context));
                var answers = new Dictionary<string, object>();
                foreach (var question in json.RootElement.GetProperty("questions").EnumerateObject())
                {
                    var instructions = question.Value.GetProperty("instructions").GetString()!;
                    var match = JevAnswers.FirstOrDefault(pair => instructions.Contains($"\"{pair.Key}\"", StringComparison.Ordinal));
                    answers[question.Name] = match.Key is null
                        ? new { type = "choice", choice = "present", confidence = 0.5 }
                        : new { type = "choice", choice = match.Value.Label, confidence = match.Value.Confidence };
                }
                return Results.Json(new { model = "jev-test", answers });
            });
            await _app.StartAsync();
            var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            BaseUrl = address.TrimEnd('/') + "/v1";
        }

        private async Task<string> Record(HttpContext context)
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            lock (Calls)
            {
                Calls.Add((context.Request.Path.Value!, context.Request.Headers.Authorization.ToString() is { Length: > 0 } auth ? auth : null, body));
            }
            return body;
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null) await _app.DisposeAsync();
        }
    }
}

public sealed class VisionSettingsFileTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("zoomcheck-vision-settings");

    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public void Vision_json_holds_the_vision_section_and_binds_labels_and_policy()
    {
        var path = Path.Combine(_dir.FullName, ZoomCheck.Backend.Options.VisionSettingsFile.FileName);
        File.WriteAllText(path, """
            { "AuditRetentionDays": 7, "Policy": { "CooldownMinutes": 15 },
              "Labels": [ { "Id": "camera_off", "Description": "dark tile", "Advisory": true,
                            "PrivateTemplate": "{name}, please turn on your camera.", "BroadcastTemplate": "Please turn on your camera." } ] }
            """);
        var builder = new ConfigurationBuilder();
        var status = ZoomCheck.Backend.Options.VisionSettingsFile.AddTo(builder, path);
        var options = builder.Build().GetSection("Vision").Get<ZoomCheck.Backend.Options.VisionOptions>()!;

        Assert.Equal((true, (string?)null), (status.Loaded, status.Problem));
        Assert.Equal((7, 15), (options.AuditRetentionDays, options.Policy.CooldownMinutes));
        Assert.Equal(["camera_off", "unreadable"], options.ResolveLabels().Select(label => label.Id).ToArray());
    }

    [Fact]
    public void A_broken_or_missing_vision_json_is_reported_not_loaded()
    {
        var path = Path.Combine(_dir.FullName, "vision.json");
        Assert.Equal((false, (string?)null), Status(path));
        File.WriteAllText(path, "{ \"Policy\": ");
        var (loaded, problem) = Status(path);
        Assert.False(loaded);
        Assert.StartsWith(path, problem);

        static (bool, string?) Status(string file)
        {
            var status = ZoomCheck.Backend.Options.VisionSettingsFile.AddTo(new ConfigurationBuilder(), file);
            return (status.Loaded, status.Problem);
        }
    }
}
