using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Area-D deepening tests: performance/memory/boundary/provider-edge.
// Malformed provider payloads must fail as catchable errors, never crash
// the Office process or grow unbounded collections.
internal static class PerformanceTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        BoundedParseTests();
        SafeTokenTests();
        CatalogCapTests();
        StreamTrackerEdgeTests();
        SseReaderTests();
        SettingsClampTests();
        CompilerGuardTests();
        UserSkillsCapTests();
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
        catch { return false; }
    }

    private static void BoundedParseTests()
    {
        var ok = ProviderProtocol.ParseObjectBounded("{\"a\":1,\"when\":\"2026-12-19T10:00:00\"}");
        Eq(1, (int)ok["a"], "perf: bounded parse normal object");
        Eq("2026-12-19T10:00:00", (string)ok["when"],
            "perf: bounded parse keeps date strings unparsed");

        // Megabytes of nesting must be a catchable error, not a stack
        // overflow crash inside the Office process.
        string deep = "{\"x\":" + new string('[', 5000) + new string(']', 5000) + "}";
        Check(Throws<JsonReaderException>(() => ProviderProtocol.ParseObjectBounded(deep)),
            "perf: deeply nested provider JSON rejected catchably");
        Check(Throws<JsonReaderException>(() =>
                ProviderProtocol.ParseObjectBounded("{\"a\":1} {\"b\":2}")),
            "perf: trailing content after provider JSON rejected");
        Check(Throws<JsonReaderException>(() => ProviderProtocol.ParseObjectBounded("")),
            "perf: empty provider body rejected");
        Check(Throws<JsonReaderException>(() => ProviderProtocol.ParseObjectBounded(null)),
            "perf: null provider body rejected");
        Check(Throws<JsonReaderException>(() => ProviderProtocol.ParseObjectBounded("[1,2]")),
            "perf: non-object provider body rejected");
    }

    private static void SafeTokenTests()
    {
        Eq(null, ProviderProtocol.SafeString(JObject.Parse("{\"x\":{}}")["x"]),
            "perf: SafeString object -> null");
        Eq(null, ProviderProtocol.SafeString(new JValue(42)), "perf: SafeString number -> null");
        Eq("hi", ProviderProtocol.SafeString(new JValue("hi")), "perf: SafeString string");
        Eq(3, ProviderProtocol.SafeInt(new JValue("3")), "perf: SafeInt quoted number parsed (weak gateways)");
        Eq(3, ProviderProtocol.SafeInt(new JValue(3)), "perf: SafeInt integer");
        Eq(null, ProviderProtocol.SafeInt(new JValue(3000000000L)),
            "perf: SafeInt overflow -> null");
        Eq(null, ProviderProtocol.SafeBool(new JValue("true")), "perf: SafeBool string -> null");
        Eq(true, ProviderProtocol.SafeBool(new JValue(true)), "perf: SafeBool bool");

        Eq("plain", ProviderProtocol.ExtractOpenAiContent(new JValue("plain")),
            "perf: openai content string");
        var parts = JArray.Parse(
            "[{\"type\":\"text\",\"text\":\"ab\"},{\"type\":\"image_url\"},{\"type\":\"text\",\"text\":\"cd\"},\"junk\"]");
        Eq("abcd", ProviderProtocol.ExtractOpenAiContent(parts),
            "perf: openai content array-of-parts joined");
        Eq(null, ProviderProtocol.ExtractOpenAiContent(JObject.Parse("{\"x\":1}")),
            "perf: openai content object -> null");
        Eq(null, ProviderProtocol.ExtractOpenAiContent(null),
            "perf: openai content null -> null");

        // Gemini parts with non-string text/name must not crash the cast.
        var weird = JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":123},{\"text\":\"ok\"}," +
            "{\"functionCall\":{\"name\":7,\"args\":{\"a\":1}}}]}}]}");
        Eq("ok", ProviderProtocol.ParseGeminiText(weird),
            "perf: gemini non-string text part skipped");
        var calls = ProviderProtocol.ParseGeminiFunctionCalls(weird);
        Check(calls.Count == 1 && calls[0].Key == "",
            "perf: gemini non-string function name -> empty");

        // Function-call count and argument size caps.
        var manyParts = new JArray();
        for (int i = 0; i < ProviderProtocol.MaxFunctionCalls + 1; i++)
            manyParts.Add(new JObject
            {
                ["functionCall"] = new JObject { ["name"] = "omnix_tool", ["args"] = new JObject() }
            });
        var many = new JObject
        {
            ["candidates"] = new JArray(new JObject
            {
                ["content"] = new JObject { ["parts"] = manyParts }
            })
        };
        Check(Throws<InvalidDataException>(() => ProviderProtocol.ParseGeminiFunctionCalls(many)),
            "perf: gemini too many function calls rejected");

        var bigArgs = JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[{\"functionCall\":" +
            "{\"name\":\"omnix_tool\",\"args\":{\"blob\":\"" +
            new string('x', ProviderProtocol.MaxFunctionArgChars + 10) + "\"}}}]}}]}");
        var bigCalls = ProviderProtocol.ParseGeminiFunctionCalls(bigArgs);
        Check(bigCalls.Count == 1 &&
              bigCalls[0].Value == ProviderProtocol.MalformedNativeToolArguments,
            "perf: gemini over-sized function args rejected");

        var declaration = ProviderProtocol.BuildGeminiToolDeclaration(null);
        Check(declaration != null, "perf: gemini tool declaration null names tolerated");
        var deduped = ProviderProtocol.BuildGeminiToolDeclaration(
            new[] { "a_tool", "a_tool", "", null, "b_tool" });
        string json = deduped.ToString(Formatting.None);
        Check(json.Contains("\"a_tool\"") && json.Contains("\"b_tool\"") &&
              json.IndexOf("a_tool", StringComparison.Ordinal) ==
              json.LastIndexOf("a_tool", StringComparison.Ordinal),
            "perf: gemini tool declaration dedupes names");

        Eq(250, ProviderProtocol.RateLimitRetryDelayMs(
                "category=rate_limit_or_quota; retry_after_seconds=0"),
            "perf: retry-after 0 still leaves a small gap");
    }

    private static void CatalogCapTests()
    {
        var data = new JArray();
        for (int i = 0; i < 20000; i++)
            data.Add(new JObject { ["id"] = "model-" + i });
        data.Add(new JObject { ["id"] = "model-0" });            // duplicate
        data.Add(new JObject { ["id"] = 42 });                   // non-string
        data.Add(new JObject { ["id"] = new string('m', 600) }); // over-long
        data.Add("junk");
        var root = new JObject { ["data"] = data };
        var models = ProviderProtocol.ParseDataModels(root);
        Eq(ProviderProtocol.MaxModelIds, models.Count,
            "perf: data catalog capped at MaxModelIds");
        Eq(models.Count, models.Distinct().Count(), "perf: data catalog deduped");

        var geminiData = new JArray();
        for (int i = 0; i < 20000; i++)
            geminiData.Add(new JObject
            {
                ["name"] = "models/gemini-" + i,
                ["supportedGenerationMethods"] = new JArray("generateContent", 7)
            });
        geminiData.Add(new JObject { ["name"] = 9 });
        var geminiModels = ProviderProtocol.ParseGeminiModels(
            new JObject { ["models"] = geminiData });
        Eq(ProviderProtocol.MaxModelIds, geminiModels.Count,
            "perf: gemini catalog capped at MaxModelIds");
    }

    private static void StreamTrackerEdgeTests()
    {
        JObject chunk;
        var tracker = new ProviderStreamTracker();
        Eq(ProviderStreamEvent.Chunk,
            tracker.Observe("{\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}", out chunk),
            "perf: tracker ordinary chunk");
        Eq(ProviderStreamEvent.Terminal,
            tracker.Observe("{\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}", out chunk),
            "perf: tracker finish_reason terminal");
        // A trailing [DONE] after finish_reason is the normal OpenAI shape.
        Eq(ProviderStreamEvent.Terminal, tracker.Observe("[DONE]", out chunk),
            "perf: tracker [DONE] after finish allowed");
        Check(tracker.IsComplete, "perf: tracker complete after terminal + [DONE]");

        var spliced = new ProviderStreamTracker();
        spliced.Observe("{\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}", out chunk);
        Eq(ProviderStreamEvent.Malformed,
            spliced.Observe("{\"choices\":[{\"delta\":{\"content\":\"more\"}}]}", out chunk),
            "perf: tracker content after terminal is malformed");

        var weirdTypes = new ProviderStreamTracker();
        Eq(ProviderStreamEvent.Chunk,
            weirdTypes.Observe("{\"type\":123,\"done\":\"true\",\"candidates\":\"x\",\"choices\":{}}",
                out chunk),
            "perf: tracker wrong-typed fields do not crash or fake terminal");
        Check(!weirdTypes.IsComplete, "perf: tracker string done is not terminal");

        var deep = new ProviderStreamTracker();
        string deepChunk = "{\"x\":" + new string('[', 5000) + new string(']', 5000) + "}";
        Eq(ProviderStreamEvent.Malformed, deep.Observe(deepChunk, out chunk),
            "perf: tracker deeply nested chunk malformed, not a crash");

        var errorAfter = new ProviderStreamTracker();
        Eq(ProviderStreamEvent.Error,
            errorAfter.Observe("{\"error\":{\"message\":\"boom\"}}", out chunk),
            "perf: tracker error object still error");
    }

    // Stream that returns at most N bytes per read (slow-drip endpoint).
    private sealed class DripStream : MemoryStream
    {
        private readonly int _maxPerRead;
        public DripStream(byte[] bytes, int maxPerRead) : base(bytes)
        {
            _maxPerRead = maxPerRead;
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            return base.Read(buffer, offset, Math.Min(count, _maxPerRead));
        }
        public override System.Threading.Tasks.Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return System.Threading.Tasks.Task.FromResult(
                Read(buffer, offset, count));
        }
    }

    private static void SseReaderTests()
    {
        // Mixed short complete lines + one long growing line, drip-fed:
        // correctness of the offset-based extractor.
        var sb = new StringBuilder();
        sb.Append("\uFEFFdata: {\"a\":1}\r\n");
        sb.Append(": keepalive\n");
        sb.Append("data: ").Append(new string('x', 100000)).Append("\n");
        for (int i = 0; i < 500; i++) sb.Append("data: line").Append(i).Append("\n");
        sb.Append("data: [DONE]"); // no trailing newline
        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
        using (var drip = new DripStream(bytes, 7))
        {
            var lines = SseLineReader.ReadDataLines(drip, CancellationToken.None).ToList();
            Eq(503, lines.Count, "perf: sse drip-fed line count");
            Eq("{\"a\":1}", lines[0], "perf: sse BOM + CRLF first line");
            Eq(100000, lines[1].Length, "perf: sse long line intact");
            Eq("line499", lines[501], "perf: sse many short lines intact");
            Eq("[DONE]", lines[502], "perf: sse final unterminated line");
        }

        // Split multi-byte UTF-8 across reads must survive.
        byte[] persian = Encoding.UTF8.GetBytes("data: سلام دنیا\n");
        using (var drip = new DripStream(persian, 1))
        {
            var lines = SseLineReader.ReadDataLines(drip, CancellationToken.None).ToList();
            Eq("سلام دنیا", lines[0], "perf: sse split UTF-8 preserved");
        }

        // Invalid UTF-8 is a protocol error, not replacement chars.
        byte[] invalid = { (byte)'d', (byte)'a', (byte)'t', (byte)'a', (byte)':', 0xFF, 0xFE, (byte)'\n' };
        Check(Throws<InvalidDataException>(() =>
            {
                using (var ms = new MemoryStream(invalid))
                    SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
            }),
            "perf: sse invalid UTF-8 rejected");

        // Over-sized single line rejected.
        byte[] huge = Encoding.UTF8.GetBytes("data: " + new string('y', 4 * 1024 * 1024 + 100));
        Check(Throws<InvalidDataException>(() =>
            {
                using (var ms = new MemoryStream(huge))
                    SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
            }),
            "perf: sse over-sized line rejected");

        // Bounded body: cap, strict UTF-8, and int.MaxValue must not wrap.
        using (var content = new ByteArrayContent(Encoding.UTF8.GetBytes("{\"ok\":true}")))
        {
            string body = SseLineReader.ReadBodyBoundedAsync(
                content, int.MaxValue, CancellationToken.None).GetAwaiter().GetResult();
            Eq("{\"ok\":true}", body, "perf: bounded body int.MaxValue cap does not wrap");
        }
        using (var content = new ByteArrayContent(new byte[] { 0x7B, 0xFF, 0x7D }))
        {
            Check(Throws<InvalidDataException>(() =>
                SseLineReader.ReadBodyBoundedAsync(content, 1024, CancellationToken.None)
                    .GetAwaiter().GetResult()),
                "perf: bounded body invalid UTF-8 rejected");
        }
        using (var content = new ByteArrayContent(new byte[2048]))
        {
            Check(Throws<InvalidDataException>(() =>
                SseLineReader.ReadBodyBoundedAsync(content, 1024, CancellationToken.None)
                    .GetAwaiter().GetResult()),
                "perf: bounded body over cap rejected");
        }

        // HttpClient timeout clamping: zero/negative/huge never throw.
        using (var client = HttpClientFactory.Create(TimeSpan.Zero))
            Check(client.Timeout > TimeSpan.Zero, "perf: http timeout zero clamped");
        using (var client = HttpClientFactory.Create(TimeSpan.FromDays(365)))
            Eq(TimeSpan.FromMinutes(10), client.Timeout, "perf: http timeout huge clamped");

        // Loopback provider traffic must bypass system/corporate proxies
        // (WPAD stall + local-only privacy); cloud endpoints keep proxying.
        Check(HttpClientFactory.IsLoopbackEndpoint("http://127.0.0.1:11434/v1"),
            "perf: 127.0.0.1 endpoint is loopback (proxy bypass)");
        Check(HttpClientFactory.IsLoopbackEndpoint("http://localhost:1234/v1"),
            "perf: localhost endpoint is loopback (proxy bypass)");
        Check(HttpClientFactory.IsLoopbackEndpoint("http://[::1]:11434/v1"),
            "perf: ::1 endpoint is loopback (proxy bypass)");
        Check(!HttpClientFactory.IsLoopbackEndpoint("https://api.example.com/v1"),
            "perf: cloud endpoint is not loopback (system proxy kept)");
        Check(!HttpClientFactory.IsLoopbackEndpoint("http://192.168.1.20:11434/v1"),
            "perf: LAN endpoint is not loopback");
        Check(HttpClientFactory.ShouldBypassProxy("http://192.168.1.20:11434/v1") &&
              HttpClientFactory.ShouldBypassProxy("http://my-pc.local:1234/v1") &&
              HttpClientFactory.ShouldBypassProxy("http://127.0.0.1:11434/v1"),
            "perf: loopback/private-LAN endpoints bypass system proxy");
        Check(!HttpClientFactory.ShouldBypassProxy("https://api.example.com/v1"),
            "perf: public endpoint keeps system proxy");
        Check(!HttpClientFactory.IsLoopbackEndpoint(null) &&
              !HttpClientFactory.IsLoopbackEndpoint("not a uri"),
            "perf: invalid endpoint is not loopback");
        using (var client = HttpClientFactory.CreateForEndpoint("http://127.0.0.1:11434/v1"))
            Check(client.Timeout > TimeSpan.Zero, "perf: loopback client created");
    }

    private static void SettingsClampTests()
    {
        var defaults = OmnixSettings.CreateDefaults();
        Check(!defaults.ClampLimits(), "perf: default settings need no clamping");

        var corrupt = OmnixSettings.CreateDefaults();
        corrupt.HistoryMaxMessages = int.MaxValue;
        corrupt.HistoryMaxAgeDays = int.MaxValue;
        corrupt.ContextMaxCells = int.MaxValue;
        corrupt.ContextMaxChars = int.MaxValue;
        corrupt.ContextMaxTokens = int.MaxValue;
        corrupt.ExecutionStepDelayMs = int.MaxValue;
        Check(corrupt.ClampLimits(), "perf: corrupt huge settings clamped");
        Eq(10000, corrupt.HistoryMaxMessages, "perf: history messages ceiling");
        Eq(3650, corrupt.HistoryMaxAgeDays, "perf: history age ceiling (AddDays safe)");
        Eq(50000, corrupt.ContextMaxCells, "perf: context cells ceiling");
        Eq(128 * 1024, corrupt.ContextMaxChars, "perf: context chars ceiling");
        Eq(128 * 1024, corrupt.ContextMaxTokens, "perf: context tokens ceiling");
        Eq(5000, corrupt.ExecutionStepDelayMs, "perf: step delay ceiling");
        // The clamped age must be usable.
        DateTime cutoff = DateTime.UtcNow.AddDays(-corrupt.HistoryMaxAgeDays);
        Check(cutoff < DateTime.UtcNow, "perf: clamped age AddDays works");

        var negative = OmnixSettings.CreateDefaults();
        negative.HistoryMaxMessages = -5;
        negative.HistoryMaxAgeDays = 0;
        negative.ContextMaxChars = -1;
        negative.ExecutionStepDelayMs = -100;
        negative.ClampLimits();
        Eq(500, negative.HistoryMaxMessages, "perf: negative history messages -> default");
        Eq(30, negative.HistoryMaxAgeDays, "perf: zero history age -> default");
        Eq(6000, negative.ContextMaxChars, "perf: negative context chars -> default");
        Eq(0, negative.ExecutionStepDelayMs, "perf: negative step delay -> 0");

        var saved = OmnixSettings.CreateDefaults();
        saved.SavedModels["groq"] = Enumerable.Range(0, 900)
            .Select(i => "m" + i).ToList();
        saved.ClampLimits();
        Eq(500, saved.SavedModels["groq"].Count, "perf: saved models list capped");
    }

    private static DatabaseSpec MinimalSpec()
    {
        var spec = new DatabaseSpec { Title = "t", Language = "en", Capacity = 200 };
        spec.Entities.Add(new DbEntity
        {
            Key = "items",
            Sheet = "Items",
            Title = "Items",
            Fields = new List<DbField>
            {
                new DbField { Key = "id", Label = "Id", Type = "id" },
                new DbField { Key = "name", Label = "Name", Type = "text" }
            }
        });
        return spec;
    }

    private static void CompilerGuardTests()
    {
        Check(Throws<ArgumentException>(() => DatabaseCompiler.Compile(null)),
            "perf: compiler null spec rejected cleanly");
        var hugeCapacity = MinimalSpec();
        hugeCapacity.Capacity = int.MaxValue;
        Check(Throws<ArgumentException>(() => DatabaseCompiler.Compile(hugeCapacity)),
            "perf: compiler huge capacity rejected before overflow");
        var zeroCapacity = MinimalSpec();
        zeroCapacity.Capacity = 0;
        Check(Throws<ArgumentException>(() => DatabaseCompiler.Compile(zeroCapacity)),
            "perf: compiler zero capacity rejected");
        var noEntities = MinimalSpec();
        noEntities.Entities.Clear();
        Check(Throws<ArgumentException>(() => DatabaseCompiler.Compile(noEntities)),
            "perf: compiler zero entities rejected");
        var manyEntities = MinimalSpec();
        for (int i = 0; i < 40; i++)
            manyEntities.Entities.Add(new DbEntity
            {
                Key = "e" + i, Sheet = "S" + i, Title = "S" + i,
                Fields = new List<DbField> { new DbField { Key = "id", Label = "Id", Type = "id" } }
            });
        Check(Throws<ArgumentException>(() => DatabaseCompiler.Compile(manyEntities)),
            "perf: compiler entity count bounded before stage building");
        var nullField = MinimalSpec();
        nullField.Entities[0].Fields.Add(null);
        Check(Throws<ArgumentException>(() => DatabaseCompiler.Compile(nullField)),
            "perf: compiler null field rejected cleanly");

        // Null Rows/Metrics are normalized, not NREs.
        var sparse = MinimalSpec();
        sparse.Entities[0].Rows = null;
        sparse.Summary = new DbSummary { Sheet = "Summary", Title = "Summary", Metrics = null };
        var plan = DatabaseCompiler.Compile(sparse);
        Check(plan != null && plan.Stages.Count > 0,
            "perf: compiler null rows/metrics normalized");

        var nullCollections = new DatabaseSpec { Entities = null };
        Eq(null, nullCollections.Entity("x"), "perf: spec Entity null collection -> null");
        var entity = new DbEntity { Fields = null };
        Eq(null, entity.Field("x"), "perf: entity Field null collection -> null");
        Eq(-1, entity.FieldIndex("x"), "perf: entity FieldIndex null collection -> -1");
    }

    private static void UserSkillsCapTests()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-perf-skills-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            for (int i = 0; i < SkillLoader.MaxUserPacks + 25; i++)
                File.WriteAllText(Path.Combine(dir, "pack" + i.ToString("D3") + ".md"),
                    "---\nid: pack-" + i + "\n---\n");
            var texts = SkillLoader.UserTexts(dir);
            Eq(SkillLoader.MaxUserPacks, texts.Count,
                "perf: user skill packs capped by count");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
