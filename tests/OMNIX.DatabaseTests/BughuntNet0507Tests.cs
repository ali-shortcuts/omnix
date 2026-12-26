using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;

// Provider/agent/settings particle hunt (net0507, 2026-12-24 05:07):
// byte-level stream heartbeat, error:false envelopes, tool-cap alias
// keys, custom-Gemini duplicate calls, catalog name rows/cursor,
// partial-apply counts, settings-only verification trap, verification
// repair reset, corrupt-at-startup overwrite, dpapi1: plaintext,
// pin path case, LocalOnly loopback, unsendable keys, approval wait
// vs the 10-minute cap. Mocked shapes only; no live provider/keys.
public static class BughuntNet0507Tests
{
    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0x5A;
            for (int i = 0; i < plain.Length; i++)
                result[i + 1] = (byte)(plain[i] ^ 0xA5);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (protectedBytes == null || protectedBytes.Length == 0 ||
                protectedBytes[0] != 0x5A)
                throw new System.Security.Cryptography.CryptographicException(
                    "not protected by this user");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0xA5);
            return result;
        }
    }

    private static string RepoRoot()
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core",
                    "AiGateway", "AiGateway.cs")))
                return cwd;
            cwd = Path.GetDirectoryName(cwd);
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Source(params string[] parts)
    {
        string path = RepoRoot();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static string TempSettings(string json)
    {
        string path = Path.Combine(Path.GetTempPath(),
            "omnix-net0507-" + Guid.NewGuid().ToString("N") + ".dat");
        File.WriteAllText(path, json.StartsWith("{") ? "OMNIXS01" + json : json);
        return path;
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Byte-level heartbeat: a partial data: line trickling in
        // heartbeats before any newline; garbage drip does not.
        {
            int beats = 0;
            var lines = SseLineReader.ReadDataLines(
                new MemoryStream(Encoding.UTF8.GetBytes(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}\n\n")),
                CancellationToken.None, () => beats++).ToList();
            check(lines.Count == 1 && beats > 0,
                "net0507: data-line bytes heartbeat before line completes");
            int garbageBeats = 0;
            SseLineReader.ReadDataLines(
                new MemoryStream(Encoding.UTF8.GetBytes(
                    "<html><body>proxy error page drip</body></html>\n")),
                CancellationToken.None, () => garbageBeats++).ToList();
            check(garbageBeats == 0,
                "net0507: garbage drip earns no heartbeat");
            int ndBeats = 0;
            var nd = SseLineReader.ReadNdjsonLines(
                new MemoryStream(Encoding.UTF8.GetBytes(
                    "{\"message\":{\"content\":\"hi\"},\"done\":true}\n")),
                CancellationToken.None, () => ndBeats++).ToList();
            check(nd.Count == 1 && ndBeats > 0,
                "net0507: NDJSON partial-line bytes heartbeat");
            int ndGarbage = 0;
            SseLineReader.ReadNdjsonLines(
                new MemoryStream(Encoding.UTF8.GetBytes("<html>nope</html>\n")),
                CancellationToken.None, () => ndGarbage++).ToList();
            check(ndGarbage == 0,
                "net0507: NDJSON garbage earns no heartbeat");
        }

        // 2. error:false / 0 / {success:true} are success envelopes.
        check(!ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":false,\"choices\":[{}]}")),
            "net0507: error:false is not an embedded error");
        check(!ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":0,\"data\":[]}")),
            "net0507: error:0 is not an embedded error");
        check(!ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":{\"code\":0,\"message\":\"\"}}")),
            "net0507: error code 0 empty message is not an error");
        check(!ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":{\"success\":true}}")),
            "net0507: error success:true is not an error");
        check(ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":true}")) &&
              ProviderProtocol.HasEmbeddedError(
                JObject.Parse("{\"error\":{\"success\":false,\"message\":\"x\"}}")),
            "net0507: error:true / success:false still fail");

        // 3-5. Client particles (source-verified; client not in the
        // net8 test compile set).
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("if (ordered.Count >= MaxStreamingToolCalls)"),
            "net0507: streaming tool cap counts calls, not alias keys");
        // Union: dedupe against the prior-chunk snapshot
        // (identical parallel calls in one chunk stay two calls).
        check(client.Contains("var priorGeminiCalls") &&
              client.Contains("bool duplicate = false;") &&
              client.Contains("if (!duplicate)"),
            "net0507: custom Gemini repeated functionCall deduped");
        check(client.Contains(
                "ProviderProtocol.SafeString(itemObj[\"name\"])));"),
            "net0507: catalog name-only data rows listed");
        check(client.Contains("\"&after_id=\"") &&
              client.Contains("Uri.EscapeDataString(cursor)"),
            "net0507: catalog cursor survives custom catalogPath");

        // 6-8. Agent particles (source-verified).
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        check(executor.Contains("AppliedWrites = 1,") &&
              executor.Contains("AppliedButUnverified = true") &&
              !executor.Contains("throw new InvalidOperationException(partialNote"),
            "net0507: partial apply returns counted applied-failure");
        check(executor.Contains("settingsResult.VerifiedWrites = 1;"),
            "net0507: settings-only success counted verified");
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(gateway.Contains("result.VerifiedWrites > 0 ||") &&
              gateway.Contains("verificationRepairTurns = 0;"),
            "net0507: verification budget refills only on verified progress");
        check(gateway.Contains("taskElapsed() >= TimeSpan.FromMinutes(10)") &&
              executor.Contains("UserWaitClock.Measure()"),
            "net0507: 10-minute cap excludes user approval wait");

        // 14. UserWaitClock actually accumulates.
        {
            TimeSpan before = UserWaitClock.Total;
            using (UserWaitClock.Measure()) Thread.Sleep(30);
            check(UserWaitClock.Total - before >= TimeSpan.FromMilliseconds(20),
                "net0507: UserWaitClock accumulates dialog time");
        }

        // 9. Corrupt at startup: routine save must not overwrite.
        {
            string path = TempSettings("OMNIXS01{not json");
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                host.Settings.UiLanguage = "fa";
                host.Save();
                check(!host.LastSaveSucceeded &&
                      File.ReadAllText(path) == "OMNIXS01{not json",
                    "net0507: routine save keeps corrupt-at-startup file");
                host.SaveExplicit();
                check(host.LastSaveSucceeded,
                    "net0507: explicit save still recovers corrupt file");
            }
        }

        // 10. dpapi1: + base64(plaintext) migrated + purged, not kept.
        {
            string marked = "dpapi1:" + Convert.ToBase64String(
                Encoding.UTF8.GetBytes("sk-marked-plaintext-key-123"));
            string path = TempSettings(
                "{\"settings\":{\"SchemaVersion\":6},\"protectedKeys\":{\"groq\":\"" +
                marked + "\"}}");
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                check(host.GetApiKey("groq") == "sk-marked-plaintext-key-123",
                    "net0507: dpapi1-marked plaintext migrated");
                check(!File.ReadAllText(path).Contains(marked),
                    "net0507: dpapi1-marked plaintext purged from disk");
            }
        }

        // 11. Pin: path case is a different endpoint; host case same.
        check(ProviderPinPolicy.Decide("custom", "m",
                "https://host/TenantA/v1", null, false,
                "custom", "m", "https://host/tenanta/v1", null) ==
              ProviderPinPolicy.StopEndpointChanged,
            "net0507: pin stops on endpoint path-case change");
        check(ProviderPinPolicy.Decide("custom", "m",
                "https://HOST/v1/", null, false,
                "custom", "m", "https://host/v1", null) ==
              ProviderPinPolicy.Same,
            "net0507: pin ignores host case and trailing slash");

        // 12. LocalOnly loopback definition matches EndpointPolicy.
        check(EndpointPolicy.Classify("models.localhost") ==
                  EndpointClass.Loopback &&
              EndpointPolicy.Classify("127.0.0.2") ==
                  EndpointClass.Loopback &&
              Source("src", "OMNIX.Core", "AiGateway", "PrivacyGate.cs")
                  .Contains("EndpointPolicy.Classify(uri.Host)"),
            "net0507: LocalOnly uses shared loopback classification");

        // 13. Unsendable keys rejected at save, previous kept.
        {
            string path = TempSettings(
                "{\"settings\":{\"SchemaVersion\":6},\"protectedKeys\":{}}");
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                host.SetApiKey("groq", "sk-good-key-123");
                check(host.GetApiKey("groq") == "sk-good-key-123",
                    "net0507: sendable key saved");
                host.SetApiKey("groq", "Bearer sk-good-key-123");
                check(!host.LastSaveSucceeded &&
                      host.GetApiKey("groq") == "sk-good-key-123",
                    "net0507: space-bearing key rejected, previous kept");
                host.SetApiKey("groq", "sk-\u200bhidden");
                check(!host.LastSaveSucceeded &&
                      host.GetApiKey("groq") == "sk-good-key-123",
                    "net0507: non-ASCII key rejected, previous kept");
            }
        }
    }
}
