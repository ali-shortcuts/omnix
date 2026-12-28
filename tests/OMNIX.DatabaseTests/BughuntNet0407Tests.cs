using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;

// Provider/mode/settings bug-hunt lane (2026-12-25 04:07): backlog
// verification cycle. Mocked shapes only; no live provider calls.
public static class BughuntNet0407Tests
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

    private static List<string> Sse(string text, out int heartbeats)
    {
        int beats = 0;
        List<string> lines;
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            lines = SseLineReader.ReadDataLines(ms, CancellationToken.None,
                delegate { beats++; }).ToList();
        heartbeats = beats;
        return lines;
    }

    private static string Feed(params string[] deltas)
    {
        var merger = new CumulativeDeltaMerger();
        var sb = new StringBuilder();
        foreach (string delta in deltas) sb.Append(merger.Append(delta));
        sb.Append(merger.Flush());
        return sb.ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- CumulativeDeltaMerger 1-char lock (both directions) ----
        // A 1-char first chunk must not decide the dialect immediately:
        // cumulative "a","abc","abcd" duplicated, and ordinary
        // "a","ab","c" locked cumulative and ate a char.
        check(Feed("a", "abc", "abcd") == "abcd" &&
              Feed("a", "ab", "abc") == "abc" &&
              Feed("a", "a", "ab") == "ab" &&
              Feed("a", "abc", "x") == "aabcx" &&
              Feed("a", "ab", "c") == "aabc" &&
              Feed("*", "**", "x") == "***x",
            "net0407 merger 1-char first chunk defers dialect decision");

        // ---- Gemini raw JSON-array stream (alt=sse stripped) ----
        int beats;
        var compact = Sse(
            "[{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"hi\"}]}}]}," +
            "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"yo\"}]}," +
            "\"finishReason\":\"STOP\"}]}]\n", out beats);
        var pretty = Sse(
            "[\n{\n\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"a ]} b\"}]}}]\n},\n" +
            "{\n\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"yo\"}]}," +
            "\"finishReason\":\"STOP\"}]\n}\n]\n", out beats);
        var wrapped = Sse(
            "data: [{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"hi\"}]}}]}," +
            "{\"candidates\":[{\"finishReason\":\"STOP\"}]}]\n\n", out beats);
        var nonObject = Sse("[1,2]\n", out beats);
        check(compact.Count == 2 && compact[0].Contains("\"hi\"") &&
              compact[1].Contains("STOP") &&
              pretty.Count == 2 && pretty[0].Contains("a ]} b") &&
              wrapped.Count == 2 && wrapped[1].Contains("STOP") &&
              nonObject.Count == 1 && nonObject[0] == "[1,2]",
            "net0407 raw JSON-array stream unwraps to chunk objects");

        var chunkArray = ProviderProtocol.ParseChunkArrayBounded(
            "[{\"a\":1},{\"b\":2}]");
        bool arrayThrew = false;
        try { ProviderProtocol.ParseChunkArrayBounded("[1,2]"); }
        catch { arrayThrew = true; }
        check(chunkArray != null && chunkArray.Count == 2 &&
              ProviderProtocol.ParseChunkArrayBounded("{\"a\":1}") == null &&
              arrayThrew &&
              Source("src", "OMNIX.Core", "AiGateway", "Http",
                  "OpenAiCompatibleClient.cs")
                  .Contains("ParseChunkArrayBounded"),
            "net0407 whole-body JSON array chunks parsed and wired");

        // ---- SSE keepalive heartbeat gaps ----
        int blankBeats, wsBeats, unknownBeats, commentBeats, emptyDataBeats,
            pingBeats, dripBeats;
        var blank = Sse("\n\n", out blankBeats);
        Sse("  \n", out wsBeats);
        Sse("ping\nping: 1\nx-keepalive: 1\n", out unknownBeats);
        Sse(" : keepalive\n", out commentBeats);
        Sse("data:\n\n", out emptyDataBeats);
        var ping = Sse("data: ping\n\n", out pingBeats);
        var drip = Sse("data: {\"a\":\"\ndata: x\"}\n\n", out dripBeats);
        check(blank.Count == 0 && blankBeats >= 1 && wsBeats >= 1 &&
              unknownBeats >= 3 && commentBeats >= 1 &&
              emptyDataBeats >= 1 && ping.Count == 0 && pingBeats >= 1 &&
              drip.Count == 1 && dripBeats >= 1,
            "net0407 sse keepalive forms all heartbeat");

        // ---- Exposure cap 0 merge: 0 is the unset sentinel (clamp
        // maps it to the default), so it must not win as "most
        // restrictive" and then loosen past both sides. ----
        Func<string, int, int, int, int> mergedCap =
            delegate(string field, int b, int c, int r)
            {
                var baseObj = new JObject(); baseObj[field] = b;
                var current = new JObject(); current[field] = c;
                var remote = new JObject(); remote[field] = r;
                return (int)SettingsMerge.MergeSettings(
                    baseObj, current, remote)[field];
            };
        check(mergedCap("ContextMaxChars", 6000, 0, 500) == 500 &&
              mergedCap("ContextMaxChars", 6000, 0, 128000) == 6000 &&
              mergedCap("ContextMaxTokens", 3000, -5, 100) == 100 &&
              mergedCap("ContextMaxCells", 2000, 0, 10) == 10 &&
              mergedCap("HistoryMaxMessages", 500, 0, 10) == 10 &&
              mergedCap("HistoryMaxAgeDays", 30, 0, 1) == 1,
            "net0407 exposure cap 0 merges as default, not most restrictive");

        // ---- Tool-rejection signature false pos/neg ----
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "tool use is not supported by this model") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "functions are not supported") &&
              ProviderProtocol.LooksLikeNativeToolRejection(422,
                  "function declarations are not supported") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "tools[0]: unknown field") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "toolConfig is not supported") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "Unrecognized request argument: tools") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "response_format json_schema: anyOf is not supported in schema") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "additionalProperties is not allowed in response_format schema") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "invalid model: toolbox-7b not found") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"error\":{\"message\":\"context length exceeded\",\"param\":\"tools\"}}") &&
              !ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "response_format schema is invalid; tool results unchanged") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "tools are unsupported for this model") &&
              ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "unsupported feature: function declarations"),
            "net0407 tool-rejection signatures neither miss nor overreach");

        // ---- Cloudflare validation scope + adapter snapshot ----
        string cloudflare = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "CloudflareAdapter.cs");
        string custom = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "CustomOpenAiCompatibleAdapter.cs");
        string account = new string('a', 32);
        check(ProviderProtocol.IsCloudflareBaseUrl(
                  "https://api.cloudflare.com/client/v4/accounts/" +
                  account + "/ai/v1") &&
              !ProviderProtocol.IsCloudflareBaseUrl(
                  "https://api.cloudflare.com/client/v4/accounts/" +
                  account + "/ai/v1/extra") &&
              !ProviderProtocol.IsCloudflareBaseUrl(
                  "https://api.cloudflare.com:8443/client/v4/accounts/" +
                  account + "/ai/v1") &&
              !ProviderProtocol.IsCloudflareBaseUrl(
                  "https://api.cloudflare.com/anything") &&
              !ProviderProtocol.IsCloudflareBaseUrl(
                  "https://api.cloudflare.com/client/v4/accounts/" +
                  account + "/ai/v1?x=1"),
            "net0407 cloudflare base url exact shape only");
        check(cloudflare.Contains("IsCloudflareBaseUrl") &&
              cloudflare.Contains("volatile Snapshot") &&
              custom.Contains("volatile Snapshot"),
            "net0407 cloudflare exact-shape validation, atomic snapshots");

        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net0407-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // ---- Oversized preserved key blocks every save ----
            string junkPath = Path.Combine(dir, "junk.dat");
            string junk = new string('A', 4193500);
            File.WriteAllText(junkPath,
                "OMNIXS01{\"settings\":{},\"protectedKeys\":{\"junk\":\"" +
                junk + "\"}}");
            using (var manager = new SettingsManager(junkPath, false,
                       new FakeProtector()))
            {
                manager.Settings.UiLanguage = "fa";
                manager.Save();
                check(manager.LastSaveSucceeded,
                    "net0407 oversized preserved key cannot block saves");
            }
            using (var manager = new SettingsManager(junkPath, false,
                       new FakeProtector()))
            {
                check(manager.Settings.UiLanguage == "fa",
                    "net0407 save after preserved eviction reloads");
            }

            // ---- Queued save failure is retried, not dropped ----
            string queuePath = Path.Combine(dir, "queue.dat");
            using (var manager = new SettingsManager(queuePath, false,
                       new FakeProtector()))
            {
                manager.Settings.UiLanguage = "en";
                manager.Save();
                // Corrupt the file externally: the queued routine save
                // is refused, but must stay pending for retry instead
                // of being silently discarded.
                File.WriteAllText(queuePath, "OMNIXS01{corrupt");
                manager.Settings.UiLanguage = "fa";
                manager.QueueSave();
                manager.FlushPendingSave();
                check(manager.HasPendingQueuedSave,
                    "net0407 failed queued save stays pending for retry");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
