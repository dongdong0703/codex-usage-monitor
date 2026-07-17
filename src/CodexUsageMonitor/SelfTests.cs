using Microsoft.Data.Sqlite;
using System.Text;
using System.Text.Json;

namespace CodexUsageMonitor;

internal static class SelfTests
{
    public static async Task<int> RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "codex-usage-monitor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var codex = Path.Combine(root, ".codex");
            var sessions = Path.Combine(codex, "sessions", "2026", "07", "16");
            var project = Path.Combine(root, "repo");
            var nested = Path.Combine(project, "src", "feature");
            Directory.CreateDirectory(sessions);
            Directory.CreateDirectory(Path.Combine(project, ".git"));
            Directory.CreateDirectory(nested);
            var file = Path.Combine(sessions, "rollout-test.jsonl");
            var timestamp = DateTimeOffset.UtcNow.AddMinutes(-1);
            var lines = new[]
            {
                Json(new { timestamp, type = "session_meta", payload = new { id = "thread-json", cwd = nested, source = "vscode" } }),
                Json(new { timestamp, type = "turn_context", payload = new { turn_id = "turn-1", cwd = nested, model = "gpt-test" } }),
                Json(new { timestamp, type = "response_item", payload = new { type = "message", content = "DO_NOT_CACHE_SECRET_PROMPT" } }),
                Json(new { timestamp, type = "event_msg", payload = new { type = "token_count", info = new { total_token_usage = Usage(90, 40, 10, 3, 100), last_token_usage = Usage(90, 40, 10, 3, 100) }, rate_limits = new { limit_id = "codex", primary = new { used_percent = 25, window_minutes = 300, resets_at = timestamp.AddHours(1).ToUnixTimeSeconds() } } } }),
                "{ malformed",
                Json(new { timestamp = timestamp.AddSeconds(2), type = "event_msg", payload = new { type = "token_count", info = new { total_token_usage = Usage(270, 140, 30, 7, 300), last_token_usage = Usage(180, 100, 20, 4, 200) }, rate_limits = new { limit_id = "codex", primary = new { used_percent = 30, window_minutes = 300, resets_at = timestamp.AddHours(1).ToUnixTimeSeconds() } } } })
            };
            await File.WriteAllLinesAsync(file, lines, new UTF8Encoding(false));
            CreateStateDatabase(codex, Path.Combine(root, "fallback-project"));

            var cache = Path.Combine(root, "data", "usage-index.sqlite");
            var scanner = new CodexLogScanner(codex, cache);
            var dataset = await scanner.ScanAsync(true);
            Assert(dataset.Activities.Count == 2, "two token activity rows");
            Assert(dataset.Threads.Count == 2, "JSONL thread plus state DB fallback");
            Assert(dataset.Threads.Single(x => x.ThreadId == "thread-json").Tokens.Total == 300, "latest cumulative thread total");
            Assert(dataset.Threads.Single(x => x.ThreadId == "thread-json").ProjectPath == project, "nested cwd resolves to Git root");
            Assert(dataset.Activities.Aggregate(0L, (sum, row) => sum + row.Tokens.Total) == 300, "activity increments sum to cumulative total");
            Assert(dataset.Quota?.Primary?.RemainingPercent == 70, "remaining quota percentage");
            Assert(dataset.Errors.Any(x => x.Contains("invalid JSON", StringComparison.OrdinalIgnoreCase)), "malformed line is reported and skipped");

            var cached = await scanner.ScanAsync();
            Assert(cached.FilesFromCache == 1, "unchanged session is served from cache");
            Assert(!ReadCachePayload(cache).Contains("DO_NOT_CACHE_SECRET_PROMPT", StringComparison.Ordinal), "cache excludes message content");

            var service = new UsageService(scanner);
            var overview = JsonSerializer.SerializeToElement(await service.GetOverviewAsync("all"), JsonDefaults.Compact);
            Assert(overview.GetProperty("totals").GetProperty("tokens").GetProperty("total").GetInt64() == 350, "overview includes state fallback total without double counting");
            var projects = await service.GetProjectsAsync("all");
            Assert(projects.Count == 2 && projects.Sum(x => x.Tokens.Total) == 350, "project aggregation");

            var activities = await service.GetActivitiesAsync(null, null, null, null, null, 0, 10);
            Assert(activities.Total == 2 && activities.Data.Count == 2, "strongly typed activity page preserves token rows");
            var exclusivePage = await service.GetActivitiesAsync(null, null, timestamp.AddSeconds(1), null, null, 0, 10);
            Assert(exclusivePage.Total == 1, "activity until boundary is exclusive");
            var today = DateOnly.FromDateTime(timestamp.LocalDateTime);
            var dailyRange = await service.GetDailyRangeAsync(today, today);
            Assert(dailyRange.Count == 1 && dailyRange[0].Tokens.Total == 300, "custom daily range preserves activity totals");

            var migrated = JsonSerializer.Deserialize<MonitorConfig>("{\"autostart\":true,\"alertThresholds\":[20,5]}", JsonDefaults.Compact);
            Assert(migrated is { Autostart: true, Theme: "light", LightGlassOpacity: 0.78, DarkGlassOpacity: 0.70, UiRevision: 0 },
                "legacy configuration receives glass UI defaults");

            TestNativeWindow(service);

            Console.WriteLine(JsonSerializer.Serialize(new { success = true, tests = 17, root }, JsonDefaults.Pretty));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { success = false, error = ex.Message, detail = ex.ToString(), root }, JsonDefaults.Pretty));
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static object Usage(long input, long cached, long output, long reasoning, long total) => new
    {
        input_tokens = input,
        cached_input_tokens = cached,
        output_tokens = output,
        reasoning_output_tokens = reasoning,
        total_tokens = total
    };

    private static string Json(object value) => JsonSerializer.Serialize(value, JsonDefaults.Compact);

    private static void CreateStateDatabase(string codexHome, string cwd)
    {
        Directory.CreateDirectory(cwd);
        var path = Path.Combine(codexHome, "state_1.sqlite");
        Directory.CreateDirectory(codexHome);
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE threads(id TEXT PRIMARY KEY,cwd TEXT,tokens_used INTEGER,updated_at INTEGER,source TEXT,model TEXT);
            INSERT INTO threads VALUES('thread-fallback',$cwd,50,$updated,'cli','gpt-fallback');
            """;
        command.Parameters.AddWithValue("$cwd", cwd);
        command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        command.ExecuteNonQuery();
    }

    private static string ReadCachePayload(string cachePath)
    {
        using var connection = new SqliteConnection($"Data Source={cachePath};Mode=ReadOnly");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(payload,'') FROM file_cache";
        return command.ExecuteScalar()?.ToString() ?? "";
    }

    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Self-test failed: " + name);
    }

    private static void TestNativeWindow(UsageService service)
    {
        Exception? error = null;
        var passed = false;
        var thread = new Thread(() =>
        {
            try
            {
                var nativeWindow = new MainWindow(service);
                var date = DateOnly.FromDateTime(DateTime.Today);
                var heatmapInvoked = false;
                var lineInvoked = false;
                var heatmap = new UsageHeatmap { Focusable = true };
                var lineChart = new TokenLineChart { Focusable = true };
                heatmap.DateInvoked += (_, args) => heatmapInvoked = args.Date == date;
                lineChart.DateInvoked += (_, args) => lineInvoked = args.Date == date;
                heatmap.RaiseEvent(new DateInvokedEventArgs(UsageHeatmap.DateInvokedEvent, date));
                lineChart.RaiseEvent(new DateInvokedEventArgs(TokenLineChart.DateInvokedEvent, date));
                passed = nativeWindow.MinWidth == 860 && nativeWindow.MinHeight == 560 && nativeWindow.Content is not null
                    && heatmapInvoked && lineInvoked && heatmap.Focusable && lineChart.Focusable;
                nativeWindow.CloseWithoutSaving();
            }
            catch (Exception ex) { error = ex; }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("Native WPF window smoke test failed.", error);
        Assert(passed, "native WPF window parses and interactive charts expose routed keyboard-accessible events");
    }
}
