using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;
using OMNIX.Core.Logging;

// Provider/agent/settings particle hunt (net0707, 2026-12-24 07:07):
// 0607 backlog -- whitespace heartbeat drip, AggregateException
// pre-send classification, BodyRetryAfter key priority, IsCompleteData
// quadratic reparse, known-secret redaction O(secrets x length).
// Mocked shapes only; no live provider.
public static class BughuntNet0707Tests
{
    // Stream that returns exactly one queued chunk per read, so drip
    // behaviour (one socket read at a time) is reproducible.
    private sealed class ChunkStream : Stream
    {
        private readonly Queue<byte[]> _chunks;
        public ChunkStream(params string[] chunks)
        {
            _chunks = new Queue<byte[]>(
                chunks.Select(c => Encoding.UTF8.GetBytes(c)));
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_chunks.Count == 0) return 0;
            byte[] chunk = _chunks.Dequeue();
            int n = Math.Min(count, chunk.Length);
            Array.Copy(chunk, 0, buffer, offset, n);
            return n;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset,
            int count, CancellationToken cancellationToken)
        {
            return Task.FromResult(Read(buffer, offset, count));
        }
        public override long Seek(long offset, SeekOrigin origin)
        { throw new NotSupportedException(); }
        public override void SetLength(long value)
        { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count)
        { throw new NotSupportedException(); }
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Whitespace-only drip must not heartbeat: a dead endpoint
        //    trickling spaces reset the stall watchdog forever (the
        //    partial line "only spacing so far" counted as protocol,
        //    and spaces after "data:" kept the head matching).
        {
            int beats = 0;
            SseLineReader.ReadDataLines(
                new ChunkStream(" ", "  ", "\t", "   "),
                CancellationToken.None, () => beats++).ToList();
            check(beats == 0,
                "net0707: whitespace-only drip earns no heartbeat");
            int beats2 = 0;
            var lines = SseLineReader.ReadDataLines(
                new ChunkStream("data: {\"a\":", "   ", "  ",
                    "1}\n\n"),
                CancellationToken.None, () => beats2++).ToList();
            // Real protocol bytes + blank-line dispatch heartbeat;
            // the two whitespace chunks in between add none.
            check(lines.Count == 1 && beats2 <= 3,
                "net0707: whitespace after data: adds no heartbeat");
            int beats3 = 0;
            SseLineReader.ReadNdjsonLines(
                new ChunkStream("  ", "\t "),
                CancellationToken.None, () => beats3++).ToList();
            check(beats3 == 0,
                "net0707: NDJSON whitespace drip earns no heartbeat");
        }

        // 2. AggregateException pre-send: net48 HttpClient can wrap
        //    the real DNS/connect failure as a non-first inner of an
        //    AggregateException; the single-chain walk missed it and
        //    a provably-unsent turn was never retried. A post-send
        //    inner anywhere still vetoes (fail closed).
        check(ProviderProtocol.IsPreSendTransportFailure(
                new AggregateException(new InvalidOperationException(),
                    new WebException("dns",
                        WebExceptionStatus.NameResolutionFailure))),
            "net0707: aggregate DNS inner is pre-send");
        check(ProviderProtocol.IsPreSendTransportFailure(
                new System.Net.Http.HttpRequestException("wrap",
                    new AggregateException(new InvalidOperationException(),
                        new SocketException(
                            (int)SocketError.ConnectionRefused)))),
            "net0707: nested aggregate refused is pre-send");
        check(!ProviderProtocol.IsPreSendTransportFailure(
                new AggregateException(
                    new WebException("dns",
                        WebExceptionStatus.NameResolutionFailure),
                    new SocketException(
                        (int)SocketError.ConnectionReset))),
            "net0707: post-send inner vetoes aggregate pre-send");
        check(!ProviderProtocol.IsPreSendTransportFailure(
                new AggregateException(new InvalidOperationException(),
                    new IOException("reset"))),
            "net0707: aggregate without pre-send evidence stays uncertain");

        // 3. BodyRetryAfter priority matches parsed-JSON priority:
        //    second-valued keys beat millisecond keys regardless of
        //    document order (raw scan had retry_after_ms ahead of
        //    retry_after, so 500ms shadowed a real 30s).
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retry_after\":30,\"retry_after_ms\":500}") == 30,
            "net0707: retry_after beats later retry_after_ms");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retry_after_ms\":500,\"retry_after\":30}") == 30,
            "net0707: retry_after beats earlier retry_after_ms");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retryAfterMs\":500,\"retryAfter\":12}") == 12,
            "net0707: retryAfter beats retryAfterMs");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retry_after\":\"soon\",\"retry_after_ms\":2000}") == 2,
            "net0707: invalid seconds value falls through to ms");

        // 4. Multi-line pretty JSON: completeness must not reparse
        //    the whole growing buffer per data line (quadratic).
        //    Correctness: one dispatch, braces/escapes inside strings
        //    do not fake balance, next chunk stays separate.
        {
            var sb = new StringBuilder();
            sb.Append("data: {\"choices\":[{\"delta\":{\"content\":\"");
            for (int i = 0; i < 4000; i++)
                sb.Append("data: abc}]{\\\"def\n");
            sb.Append("data: \"}}]}\n\n");
            sb.Append("data: {\"second\":true}\n\n");
            var watch = Stopwatch.StartNew();
            var lines = SseLineReader.ReadDataLines(
                new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString())),
                CancellationToken.None).ToList();
            watch.Stop();
            check(lines.Count == 2 &&
                  lines[1].Contains("\"second\""),
                "net0707: 4000-line pretty JSON dispatches once, next chunk separate");
            check(watch.ElapsedMilliseconds < 4000,
                "net0707: multi-line completeness is not quadratic (" +
                watch.ElapsedMilliseconds + "ms)");
        }

        // 5. Known-secret redaction: whitespace-split search must not
        //    rebuild the normalized text per registered secret form
        //    (O(secrets x length) on every log line). Correctness:
        //    split + exact + repeated occurrences all redacted.
        try
        {
            LogRedactor.ClearKnownSecretsForTests();
            for (int i = 0; i < 200; i++)
                LogRedactor.RegisterKnownSecret(
                    "sk-" + "testsecret" + i.ToString("D4") + "-abcdefghij");
            var fillerBuilder = new StringBuilder();
            while (fillerBuilder.Length < 200 * 1024)
                fillerBuilder.Append("lorem ipsum dolor sit amet ");
            string filler = fillerBuilder.ToString();
            string text = filler +
                " split sk-" + "testsecret0042-\n  abcdefghij end " +
                "exact sk-" + "testsecret0007-abcdefghij " +
                "again sk-" + "testsecret0042- abcdefghij done";
            var watch = Stopwatch.StartNew();
            string redacted = LogRedactor.Redact(text);
            watch.Stop();
            check(!redacted.Contains("testsecret0042") &&
                  !redacted.Contains("testsecret0007"),
                "net0707: split and exact known secrets redacted among many");
            check(watch.ElapsedMilliseconds < 4000,
                "net0707: known-secret redaction is not O(secrets x length) (" +
                watch.ElapsedMilliseconds + "ms)");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }

        // 6. Pending model for an INVALID pending provider must not
        //    land on the currently selected provider (selected model
        //    stays); a model-only pending still applies.
        {
            var s = OmnixSettings.CreateDefaults();
            s.SelectedProviderId = "groq";
            s.Models["groq"] = "groq-own-model";
            s.PendingProviderId = "removed-provider";
            s.PendingModel = "foreign-model";
            ModelSelfAccess.ApplyPending(s);
            check(s.SelectedProviderId == "groq" &&
                  s.Models["groq"] == "groq-own-model" &&
                  s.PendingProviderId == null && s.PendingModel == null,
                "net0707: pending model of invalid provider dropped, selected stays");
            s.PendingModel = "groq-new-model";
            ModelSelfAccess.ApplyPending(s);
            check(s.Models["groq"] == "groq-new-model",
                "net0707: model-only pending still applies to selected provider");
        }

        // 7. Health cooldown key: endpoint path case is significant
        //    (tenant paths), scheme/host case is not. ProviderHealth
        //    is not compiled into this test host (WPF deps via
        //    OmnixErrors), so assert the source shape.
        {
            string health = "";
            string cwd = Directory.GetCurrentDirectory();
            for (int i = 0; i < 8 && cwd != null; i++)
            {
                string candidate = Path.Combine(cwd, "src", "OMNIX.Core",
                    "AiGateway", "ProviderHealth.cs");
                if (File.Exists(candidate))
                { health = File.ReadAllText(candidate); break; }
                cwd = Path.GetDirectoryName(cwd);
            }
            check(health.Contains("StableTag(path)") &&
                  !health.Contains("path.ToLowerInvariant()"),
                "net0707: health key preserves endpoint path case");
        }

        // 8. Duplicate fingerprint: distinct large integers must not
        //    collapse through double; respellings still match.
        check(DuplicateCallBreaker.Fingerprint("tool",
                  "{\"value\":9007199254740992}") !=
              DuplicateCallBreaker.Fingerprint("tool",
                  "{\"value\":9007199254740993}"),
            "net0707: fingerprint distinguishes large integers");
        check(DuplicateCallBreaker.Fingerprint("tool",
                  "{\"value\":-9007199254740993}") !=
              DuplicateCallBreaker.Fingerprint("tool",
                  "{\"value\":-9007199254740992}"),
            "net0707: fingerprint distinguishes negative large integers");
    }
}

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet0707LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/model/mode/settings bug-hunt lane (2026-12-25 07:07):
// fresh angles -- top-level-array model catalogs, bare "unspecified"
// finish reasons, Google canonical embedded-error statuses, BOM after
// leading whitespace, Gemini model-id length measured pre-strip.
public static class BughuntNet0707LaneTests
{
    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++)
                result[i + 1] = (byte)(plain[i] ^ 0x5A);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (protectedBytes == null || protectedBytes.Length == 0 ||
                protectedBytes[0] != 0xA5)
                throw new InvalidDataException("bad blob");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        // Weak compatible servers return the catalog as a bare
        // top-level array ([{"id":...}] or ["m1","m2"]); the generic
        // client's ParseObjectBounded threw and Load Models failed
        // with "invalid model catalog" although ParseTokenBounded
        // exists exactly for this shape. Client is net48-side here:
        // source contract + pure-helper behaviour below.
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("ParseCatalogRoot"),
            "net0707 catalog parse accepts top-level array (wiring)");

        // Bare enum placeholder: Gemini's FINISH_REASON_UNSPECIFIED
        // was handled, but a gateway stripping the prefix sends
        // "UNSPECIFIED", which normalized to an unknown TERMINAL
        // verdict -- the next real chunk then failed the whole
        // answer as post-terminal data.
        check(ProviderProtocol.NormalizeFinishReason("UNSPECIFIED") == null &&
              ProviderProtocol.NormalizeFinishReason("unspecified") == null,
            "net0707 bare unspecified finish reason is not a verdict");
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        var first = tracker.Observe(
            "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Hel\"}]}," +
            "\"finishReason\":\"UNSPECIFIED\"}]}", out chunk);
        var second = tracker.Observe(
            "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"lo\"}]}," +
            "\"finishReason\":\"STOP\"}]}", out chunk);
        check(first == ProviderStreamEvent.Chunk &&
              second == ProviderStreamEvent.Terminal,
            "net0707 stream continues after bare UNSPECIFIED chunk");

        // Google canonical error statuses (Gemini error.status):
        // ABORTED/ALREADY_EXISTS/OUT_OF_RANGE/UNIMPLEMENTED/
        // DATA_LOSS/UNKNOWN mapped to nothing, so an embedded
        // failure collapsed into generic stream_error/empty instead
        // of its real category (conflict/request/inavailable).
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"status\":\"ABORTED\"}}")) == 409 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"status\":\"ALREADY_EXISTS\"}}")) == 409 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"status\":\"OUT_OF_RANGE\"}}")) == 400 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"status\":\"UNIMPLEMENTED\"}}")) == 501 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"status\":\"DATA_LOSS\"}}")) == 500 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"status\":\"UNKNOWN\"}}")) == 500,
            "net0707 google canonical embedded statuses mapped");

        // BOM after leading whitespace (proxy-prepended newline):
        // only a BOM at index 0 was stripped, so an otherwise valid
        // body failed JSON parsing as malformed.
        bool bomObject = false, bomArray = false;
        try
        {
            bomObject = ProviderProtocol.ParseObjectBounded(
                " \r\n\uFEFF{\"a\":1}")["a"].Value<int>() == 1;
        }
        catch { }
        try
        {
            bomArray = ProviderProtocol.ParseTokenBounded(
                "\n\uFEFF[1,2]") is JArray;
        }
        catch { }
        check(bomObject && bomArray,
            "net0707 BOM after leading whitespace still parses");

        // Gemini catalog: the 512-char cap was measured on the full
        // resource name ("models/<id>"), so a max-length id was
        // dropped from Load Models although the id itself fits --
        // ParseDataModels measures the id, Gemini must too.
        string maxId = new string('m', ProviderProtocol.MaxModelIdChars);
        var geminiRoot = new JObject
        {
            { "models", new JArray(
                new JObject { { "name", "models/" + maxId } },
                new JObject { { "name", "tunedModels/" + maxId } }) }
        };
        var geminiModels = ProviderProtocol.ParseGeminiModels(geminiRoot);
        check(geminiModels.Count == 2 &&
              geminiModels[0] == maxId &&
              geminiModels[1] == "tunedModels/" + maxId,
            "net0707 gemini max-length model id not dropped by prefix");
        // Gemini JSON-array stream (alt=sse stripped by a proxy):
        // the scanner retained the WHOLE array in _raw and threw
        // once it crossed the 4M pending cap, however small each
        // chunk object was -- a long answer died as invalid_response
        // although every object had already been yielded.
        var arraySb = new StringBuilder();
        // Pretty-printed form (Google's array stream): one chunk
        // object per line, so no single line nears the pending cap.
        arraySb.Append("[\n");
        string piece = "{\"candidates\":[{\"content\":{\"parts\":" +
            "[{\"text\":\"" + new string('x', 200) + "\"}]}}]}";
        int pieces = 0;
        while (arraySb.Length < 5 * 1024 * 1024)
        {
            if (pieces > 0) arraySb.Append(",\n");
            arraySb.Append(piece);
            pieces++;
        }
        arraySb.Append(",\n{\"candidates\":[{\"finishReason\":\"STOP\"}]}]");
        int yielded = 0;
        bool arrayThrew = false;
        try
        {
            using (var ms = new MemoryStream(
                       Encoding.UTF8.GetBytes(arraySb.ToString())))
                foreach (string line in SseLineReader.ReadDataLines(
                             ms, CancellationToken.None))
                    yielded++;
        }
        catch { arrayThrew = true; }
        check(!arrayThrew && yielded == pieces + 1,
            "net0707 long json-array stream past 4M chars survives");

        // Current Gemini FinishReason values: IMAGE_RECITATION is a
        // block (content_filter, not empty_response + circuit),
        // MALFORMED_RESPONSE / MISSING_THOUGHT_SIGNATURE are errors,
        // not unknown labels treated as successful partial text.
        check(ProviderProtocol.NormalizeFinishReason("IMAGE_RECITATION") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("MALFORMED_RESPONSE") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason(
                  "MISSING_THOUGHT_SIGNATURE") ==
                  ProviderProtocol.FinishError,
            "net0707 gemini image/malformed finish reasons mapped");

        // Error frame with top-level code/message and no error/type
        // key (event: error gateways): invisible to the tracker, so
        // truncated text was accepted as eof_unverified complete
        // instead of the provider's 529.
        var errTracker = new ProviderStreamTracker();
        JObject errChunk;
        errTracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}",
            out errChunk);
        var errEvent = errTracker.Observe(
            "{\"code\":529,\"message\":\"overloaded\"}", out errChunk);
        check(errEvent == ProviderStreamEvent.Error &&
              errTracker.LastErrorStatus == 529 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"code\":404,\"message\":\"not found\"}")) == 404 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"code\":200,\"message\":\"ok\",\"choices\":[]}")) == null,
            "net0707 top-level code/message error frame detected");

        // Mid-stream embedded errors were mapped with an EMPTY body,
        // losing guardrail/tool-rejection/max-tokens categorization
        // the same body earns non-streaming (OpenRouter guardrail
        // 403 read as access_forbidden). Client not in this
        // assembly: source contract.
        check(!client.Contains(
                  "HttpStatusMapper.Map(tracker.LastErrorStatus.Value,\n" +
                  "                                                \"\","),
            "net0707 mid-stream error mapping keeps error body (wiring)");

        // HTTP 429 whose body says insufficient_quota (OpenAI's
        // shape, no Retry-After) is billing, not a refill wait: it
        // earned no payment message and no immediate cooldown, so
        // every next send burned another counted attempt. Mapper
        // not in this assembly: source contract.
        string mapper = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderContracts.cs");
        check(mapper.Contains("insufficient_quota"),
            "net0707 429 insufficient_quota maps to payment (wiring)");

        // Behaviour behind the catalog wiring check above (added
        // with the helper; the wiring check was the red evidence).
        var bareObjects = ProviderProtocol.ParseDataModels(
            ProviderProtocol.ParseCatalogRoot(
                "[{\"id\":\"m1\"},{\"name\":\"m2\"},\"m3\",\"m1\"]"));
        var bareStrings = ProviderProtocol.ParseDataModels(
            ProviderProtocol.ParseCatalogRoot("[\"a\",\"b\"]"));
        check(bareObjects.Count == 3 && bareObjects[0] == "m1" &&
              bareObjects[2] == "m3" && bareStrings.Count == 2,
            "net0707 bare-array catalog yields deduped model ids");

        // Corrupt at INITIAL load: a routine save (mode/language
        // toggle, pane resize) overwrote settings.dat with fail-safe
        // defaults, destroying the stored keys the corrupt file may
        // still hold -- the documented contract is explicit-save
        // only. Routine must refuse and leave bytes untouched;
        // explicit save remains the recovery path.
        string corruptDir = Path.Combine(Path.GetTempPath(),
            "omnix-net0707-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(corruptDir);
        try
        {
            string corruptPath = Path.Combine(corruptDir, "settings.dat");
            File.WriteAllText(corruptPath, "OMNIXS01{corrupt");
            string before = File.ReadAllText(corruptPath);
            using (var manager = new SettingsManager(corruptPath, false,
                       new FakeProtector()))
            {
                manager.Settings.UiLanguage = "fa";
                manager.Save();
                check(!manager.LastSaveSucceeded &&
                      File.ReadAllText(corruptPath) == before,
                    "net0707 routine save after corrupt load keeps file");
                manager.SaveExplicit();
                check(manager.LastSaveSucceeded &&
                      File.ReadAllText(corruptPath) != before,
                    "net0707 explicit save after corrupt load recovers");
            }
        }
        finally
        {
            try { Directory.Delete(corruptDir, true); } catch { }
        }

        // CamelCase compound secret names leaked verbatim into
        // logs/monitor/exports: assignment patterns require a [_-]
        // separator before the keyword, so userPassword/appSecret/
        // bearerToken never matched.
        string redacted = LogRedactor.Redact(
            "userPassword=hunter2xyz99 appSecret=shhhsecret99 " +
            "bearerToken=tokvalue12345 {\"dbPassword\":\"p@ssw0rd99\"} " +
            "passphrase=correcthorse99");
        check(redacted.IndexOf("hunter2xyz99", StringComparison.Ordinal) < 0 &&
              redacted.IndexOf("shhhsecret99", StringComparison.Ordinal) < 0 &&
              redacted.IndexOf("tokvalue12345", StringComparison.Ordinal) < 0 &&
              redacted.IndexOf("p@ssw0rd99", StringComparison.Ordinal) < 0 &&
              redacted.IndexOf("correcthorse99", StringComparison.Ordinal) < 0,
            "net0707 camelcase compound secrets redacted");

        // Numeric model ids dropped everywhere; present-but-empty
        // data array masked the models fallback in the client.
        var numeric = ProviderProtocol.ParseDataModels(JObject.Parse(
            "{\"data\":[{\"id\":456},{\"id\":\"m2\"}]}"));
        check(numeric.Count == 2 && numeric[0] == "456" &&
              client.Contains("ParseDataModels(root)"),
            "net0707 numeric model id listed, empty data falls back");

        // Unsendable keys ("Bearer sk-..." paste, internal space,
        // non-ASCII) were stored as saved successfully, then every
        // send failed invalid_api_key_format. Reject at save, keep
        // the prior key.
        string keyDir = Path.Combine(Path.GetTempPath(),
            "omnix-net0707k-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keyDir);
        try
        {
            using (var manager = new SettingsManager(
                       Path.Combine(keyDir, "settings.dat"), false,
                       new FakeProtector()))
            {
                manager.SetApiKey("custom", "goodkey123");
                bool storedGood = manager.GetApiKey("custom") == "goodkey123";
                manager.SetApiKey("custom", "Bearer goodkey123");
                check(storedGood &&
                      manager.GetApiKey("custom") == "goodkey123" &&
                      !manager.LastSaveSucceeded,
                    "net0707 unsendable api key rejected at save");
            }
        }
        finally
        {
            try { Directory.Delete(keyDir, true); } catch { }
        }

    }
}
