using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Provider/agent/settings particle hunt (net0837, 2026-12-24 08:37).
// Mocked shapes only; no live provider. Files not compiled into this
// harness (client/gateway/health/privacy/tool-executor/UI) are pinned
// by source checks, following the net0737 pattern.
public static class BughuntNet0837Tests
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
            if (protectedBytes.Length == 0 || protectedBytes[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    private static string ReadSource(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string candidate = cwd;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            cwd = Path.GetDirectoryName(cwd);
        }
        return "";
    }

    private static List<string> ReadSse(string text)
    {
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            return SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-net0837-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static JObject ReadSettingsFile(string path)
    {
        byte[] blob = File.ReadAllBytes(path);
        return JObject.Parse(Encoding.UTF8.GetString(
            blob, 8, blob.Length - 8));
    }

    private static void WriteSettingsFile(string path, JObject root)
    {
        byte[] magic = Encoding.ASCII.GetBytes("OMNIXS01");
        byte[] json = Encoding.UTF8.GetBytes(root.ToString());
        var blob = new byte[magic.Length + json.Length];
        Buffer.BlockCopy(magic, 0, blob, 0, magic.Length);
        Buffer.BlockCopy(json, 0, blob, magic.Length, json.Length);
        File.WriteAllBytes(path, blob);
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- SSE particles ----
        var bom = ReadSse(" \uFEFFdata: {\"a\":1}\n\ndata: [DONE]\n");
        check(bom.Count == 2 && bom[0] == "{\"a\":1}",
            "net0837: whitespace+BOM prefix does not swallow first SSE chunk");
        var eventBetween = ReadSse(
            "data: {\"a\":\nevent: message\ndata: 1}\n\ndata: [DONE]\n");
        check(eventBetween.Count == 2 &&
              eventBetween[0].Replace("\n", "") == "{\"a\":1}",
            "net0837: event field between data lines does not dispatch half event");
        var malformed = ReadSse(
            "data: {\"choices\":[{\"delta\":{\"content\":}}]}\n" +
            "data: {\"b\":2}\ndata: [DONE]\n");
        check(malformed.Count == 3 && malformed[1] == "{\"b\":2}",
            "net0837: large balanced malformed chunk dispatches, next chunk unmerged");

        // ---- Anthropic cap: seed not double-counted ----
        {
            var input = new ProviderProtocol.AnthropicToolInput();
            input.SeedFromBlockStart(JObject.Parse(
                "{\"x\":\"" + new string('a', 100000) + "\"}"));
            check(!input.ExceedsCapWith(new string('b', 50000), 131072),
                "net0837: anthropic seed+first delta not double-counted vs cap");
            input.AppendDelta("{\"a\":1}");
            check(input.Result == "{\"a\":1}" &&
                  !input.ExceedsCapWith(" ", 131072),
                "net0837: anthropic delta replaces oversized seed");
            var seedOnly = new ProviderProtocol.AnthropicToolInput();
            seedOnly.SeedFromBlockStart(JObject.Parse(
                "{\"x\":\"" + new string('a', 200000) + "\"}"));
            check(seedOnly.ExceedsCapWith(null, 131072),
                "net0837: anthropic seed-only over cap still detected");
        }

        // ---- Cumulative/replay string tool arguments ----
        check(ProviderProtocol.MergeToolArgumentFragment(
                  "{\"a\":1}", "{\"a\":1}") == "{\"a\":1}" &&
              ProviderProtocol.MergeToolArgumentFragment(
                  "{\"tool\":\"x\",\"args\":{",
                  "{\"tool\":\"x\",\"args\":{\"n\":1}}") ==
                  "{\"tool\":\"x\",\"args\":{\"n\":1}}" &&
              ProviderProtocol.MergeToolArgumentFragment(
                  "{\"a\":", "1}") == "{\"a\":1}" &&
              ProviderProtocol.MergeToolArgumentFragment(
                  "{\"a\":1}", "{\"b\":2}") == "{\"b\":2}",
            "net0837: cumulative/replay string tool args replace, fragments append");

        // ---- Retry-After particles ----
        var now = new DateTimeOffset(2026, 10, 7, 7, 27, 0, TimeSpan.Zero);
        check(ProviderProtocol.ParseRetryAfterHeader(
                  "Wed Oct  7 07:28:00 2026", now) == 60,
            "net0837: asctime space-padded day Retry-After parsed");
        check(ProviderProtocol.ParseRetryAfterHeader(
                  "999999999999999999999.5", now) == 3600 &&
              ProviderProtocol.ParseRetryAfterHeader("1e999", now) == null &&
              ProviderProtocol.ParseRetryDelay("1e999s") == 3600 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\":1e999}") == 3600,
            "net0837: huge fractional/exponent Retry-After caps at 3600");

        // ---- Pin endpoint identity / backoff watchdog ----
        check(ProviderPinPolicy.HostKey("https://host:443/v1") ==
              ProviderPinPolicy.HostKey("https://host/v1") &&
              ProviderPinPolicy.HostKey("https://host:8443/v1") !=
              ProviderPinPolicy.HostKey("https://host/v1"),
            "net0837: pin host key ignores explicit default port only");
        {
            var progress = new StreamProgress();
            long before = DateTime.UtcNow.Ticks;
            progress.BeginBackoff(30000);
            check(progress.AttemptStartTicks >=
                  before + TimeSpan.FromSeconds(29).Ticks,
                "net0837: retry backoff pushes watchdog clocks past delay");
        }

        // ---- Full-access high-risk capabilities ----
        string[] highRisk =
        {
            "slide.hidden", "header.even_page", "page.margins",
            "page.orientation", "style.modify", "range.insert_rows",
            "range.insert_columns", "worksheet.rename", "filter.apply",
            "selection.case", "print_area.set", "name.visible"
        };
        check(highRisk.All(id => AgentModePolicy.IsHighRisk(
                  ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"" + id + "\",\"args\":{}}")),
            "net0837: document-wide/hiding/structural capabilities confirm in Full");

        // ---- Settings: future schema never purge-saved ----
        {
            string path = Path.Combine(TempDir(), "settings.dat");
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                host.Settings.SchemaVersion =
                    SettingsManager.CurrentSchemaVersion + 1;
                host.SaveExplicit();
            }
            var root = ReadSettingsFile(path);
            root["settings"]["futureField"] = "keep-me";
            root["settings"]["HistoryMaxMessages"] = 99999;
            WriteSettingsFile(path, root);
            byte[] before = File.ReadAllBytes(path);
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                check(File.ReadAllBytes(path).SequenceEqual(before) &&
                      ReadSettingsFile(path)["settings"]["futureField"] != null,
                    "net0837: future-schema file untouched despite clamp delta");
            }
        }

        // ---- Settings: one bad field does not brick keys ----
        {
            string path = Path.Combine(TempDir(), "settings.dat");
            using (var host = new SettingsManager(path, false, new FakeProtector()))
                host.SetApiKey("groq", "gsk-real-key-1234567890");
            var root = ReadSettingsFile(path);
            root["settings"]["Privacy"] = true;
            root["settings"]["HistoryMaxMessages"] = "many";
            WriteSettingsFile(path, root);
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                check(!host.DiskStateCorrupt &&
                      host.GetApiKey("groq") == "gsk-real-key-1234567890" &&
                      host.Settings.Privacy == PrivacyMode.LocalOnly,
                    "net0837: single-field type mismatch salvaged, keys kept, privacy fail-safe");
            }
        }

        // ---- Settings: padded / case-duplicate key ids ----
        {
            string path = Path.Combine(TempDir(), "settings.dat");
            using (var host = new SettingsManager(path, false, new FakeProtector()))
                host.SetApiKey("groq", "gsk-first-key-1234567890");
            var root = ReadSettingsFile(path);
            var keys = (JObject)root["protectedKeys"];
            string value = (string)keys["groq"];
            keys.Remove("groq");
            keys[" groq "] = value;
            var fake = new FakeProtector();
            keys["GROQ"] = "dpapi1:" + Convert.ToBase64String(
                fake.Protect(Encoding.UTF8.GetBytes("gsk-second-key-0987654321")));
            WriteSettingsFile(path, root);
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                check(host.GetApiKey("groq") == "gsk-first-key-1234567890",
                    "net0837: padded protectedKeys id trimmed, case-duplicate first wins");
            }
        }

        // ---- Settings: oversized preserved blob cannot brick saves ----
        {
            string path = Path.Combine(TempDir(), "settings.dat");
            using (var host = new SettingsManager(path, false, new FakeProtector()))
                host.SetApiKey("groq", "gsk-real-key-1234567890");
            var root = ReadSettingsFile(path);
            ((JObject)root["protectedKeys"])["unknown"] =
                "dpapi1:" + new string('A', 200000);
            WriteSettingsFile(path, root);
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                host.Settings.UiLanguage = "fa";
                host.Save();
                check(host.LastSaveSucceeded &&
                      host.GetApiKey("groq") == "gsk-real-key-1234567890",
                    "net0837: oversized preserved ciphertext dropped, saves work");
            }
        }

        // ---- Settings: transient missing file during save ----
        {
            string path = Path.Combine(TempDir(), "settings.dat");
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                host.SetApiKey("groq", "gsk-real-key-1234567890");
                byte[] original = File.ReadAllBytes(path);
                File.Delete(path);
                var recreator = new Thread(() =>
                {
                    Thread.Sleep(60);
                    File.WriteAllBytes(path, original);
                });
                recreator.Start();
                host.Settings.UiLanguage = "fa";
                host.Save();
                recreator.Join();
                check(host.GetApiKey("groq") == "gsk-real-key-1234567890" &&
                      host.LastSaveSucceeded,
                    "net0837: save inside delete+create gap keeps keys");
            }
        }

        // ---- Settings: stale tmp sweep only own shape ----
        {
            string dir = TempDir();
            string path = Path.Combine(dir, "settings.dat");
            string backup = Path.Combine(dir, "settings.dat.backup.tmp");
            string own = Path.Combine(dir,
                "settings.dat." + new string('a', 32) + ".tmp");
            File.WriteAllText(backup, "keep");
            File.WriteAllText(own, "sweep");
            File.SetLastWriteTimeUtc(backup, DateTime.UtcNow.AddHours(-2));
            File.SetLastWriteTimeUtc(own, DateTime.UtcNow.AddHours(-2));
            using (var host = new SettingsManager(path, false, new FakeProtector())) { }
            check(File.Exists(backup) && !File.Exists(own),
                "net0837: stale tmp sweep deletes only own GUID shape");
        }

        // ---- Settings: case-variant migration + dedupe-before-cap ----
        {
            string path = Path.Combine(TempDir(), "settings.dat");
            using (var host = new SettingsManager(path, false, new FakeProtector()))
                host.SaveExplicit();
            var root = ReadSettingsFile(path);
            root["settings"]["SchemaVersion"] = 5;
            root["settings"]["Models"] = new JObject
            {
                ["Gemini"] = "gemini-3.8-flash"
            };
            root["settings"]["SavedModels"] = new JObject();
            WriteSettingsFile(path, root);
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                string model;
                check(host.Settings.Models.TryGetValue("gemini", out model) &&
                      string.IsNullOrEmpty(model),
                    "net0837: case-variant Models key still migrates schema 6");
            }

            var settings = OmnixSettings.CreateDefaults();
            var saved = new List<string> { "m0", "m0", "" };
            for (int i = 1; i < 499; i++) saved.Add("m" + i);
            settings.SavedModels["groq"] = saved;
            settings.Models = new Dictionary<string, string>();
            settings.Models["groq"] = "model-g";
            settings.Models["Gemini"] = "";
            settings.Models["gemini"] = "model-x";
            for (int i = 0; i < 98; i++)
                settings.Models["p" + i] = "m";
            settings.ClampLimits();
            check(settings.SavedModels["groq"].Count == 499 &&
                  settings.SavedModels["groq"].Contains("m498") &&
                  settings.Models.Count == 100 &&
                  settings.Models["groq"] == "model-g" &&
                  settings.Models["gemini"] == "model-x",
                "net0837: model caps apply after dedupe, not before");
        }

        // ---- Source-pinned wiring (not compiled in this harness) ----
        string client = ReadSource("src", "OMNIX.Core", "AiGateway",
            "Http", "OpenAiCompatibleClient.cs");
        check(client.Contains("foreach (var a in sequence)\n            {") &&
              client.Contains("messageShape") &&
              client.Contains("\"ping\"") &&
              client.Contains("MergeToolArgumentFragment") &&
              client.Contains("ExceedsCapWith"),
            "net0837: client materialize braces/message-shape/ping/merge wired");
        string health = ReadSource("src", "OMNIX.Core", "AiGateway",
            "ProviderHealth.cs");
        check(!health.Contains("case \"circuit_open\":") &&
              health.Contains("thresholdUntil"),
            "net0837: circuit_open not recorded, cooldown never shortened");
        string gateway = ReadSource("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(gateway.Contains("deferred_unresolvable_selection") &&
              gateway.Contains("resolvedProvider = pinnedProvider;") &&
              gateway.Contains("progress.BeginBackoff(delayMs)"),
            "net0837: pin stop rechecked on resolve failure, backoff watchdog wired");
        string privacy = ReadSource("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(privacy.Contains("epochAtDialog") &&
              privacy.Contains("ProviderHealthTracker.HostKey(id, cp.BaseUrl)") &&
              privacy.Contains("LocalModel(provider.Info.Id)"),
            "net0837: privacy epoch recheck, loopback bucket, prefer-local model wired");
        string executor = ReadSource("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        string chat = ReadSource("src", "OMNIX.Core", "Ui", "Views",
            "ChatView.xaml.cs");
        check(executor.Contains("mode_tightened_during_pace") &&
              chat.Contains("settings.PendingAgentMode = null;"),
            "net0837: pace tightening recheck, manual mode clears pending loosening");
        string manager = ReadSource("src", "OMNIX.Core", "Settings",
            "SettingsManager.cs");
        check(manager.Contains("_lastSaveRetryable") &&
              manager.Contains("LiveSettingsJson(snapshotJson)"),
            "net0837: queued save requeues, timer serialize falls back safely");
    }
}
