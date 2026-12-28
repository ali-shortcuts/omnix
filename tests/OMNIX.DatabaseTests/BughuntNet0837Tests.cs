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

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet0837LaneTests so neither side's
// checks are lost in the merge. ----

// Providers/modes/settings bug-hunt lane (2026-12-25 08:37): plain-text
// signature backlog, unlinked tool split, stale pre-existing failures
// (net2237 20/2, net1937 15/1), plus fresh slices.
public static class BughuntNet0837LaneTests
{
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
        // G1 backlog: whole-body signature scan when no error fields /
        // plain text. A plain-text gateway page echoing the request
        // (tool_choice/tools/max_tokens JSON) beside an unrelated
        // error faked a tool/cap rejection and burned the resend.
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "Invalid temperature. Your request was: " +
                  "{\"tool_choice\":\"auto\",\"tools\":[{\"type\":\"function\"}]}"),
            "net0837 signature: plain-text echoed request no fake tool rejection");
        check(!ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "Invalid temperature. Echo: {\"max_tokens\":100," +
                  "\"max_completion_tokens\":100}"),
            "net0837 signature: plain-text echoed cap names no fake cap rejection");
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"data\":{\"tool_choice\":\"auto\"},\"note\":\"invalid temperature\"}"),
            "net0837 signature: JSON without error fields not whole-body scanned");
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "Unknown parameter: tool_choice"),
            "net0837 signature: plain-text real tool rejection detected (guard)");
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "tools are not supported by this model"),
            "net0837 signature: plain-text prose rejection detected (guard)");
        check(ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "'max_tokens' is not supported with this model. " +
                  "Use 'max_completion_tokens' instead."),
            "net0837 signature: plain-text real cap rejection detected (guard)");
        // Legit error shapes the error-field scan must not lose:
        // errors as string array, Apigee faultstring.
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"errors\":[\"tool_choice is not supported\"]}"),
            "net0837 signature: errors string-array detected (guard)");
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"fault\":{\"faultstring\":\"tools not supported\"}}"),
            "net0837 signature: faultstring detected (guard)");

        // G2 backlog: unlinked tool split. Index-only name half +
        // id-only args half with no linking delta materialized as two
        // half-calls (name with empty args could execute routine).
        var halves = new List<ProviderProtocol.ToolCallParts>
        {
            new ProviderProtocol.ToolCallParts
                { Id = "", Name = "write_to_cell", Arguments = "" },
            new ProviderProtocol.ToolCallParts
                { Id = "call_1", Name = "", Arguments = "{\"cell\":\"A1\"}" }
        };
        var merged = ProviderProtocol.MergeUnlinkedToolHalves(halves);
        check(merged.Count == 1 && merged[0].Name == "write_to_cell" &&
              merged[0].Id == "call_1" &&
              merged[0].Arguments == "{\"cell\":\"A1\"}",
            "net0837 stream: unlinked name/args halves merged");
        var ambiguous = new List<ProviderProtocol.ToolCallParts>
        {
            new ProviderProtocol.ToolCallParts
                { Id = "", Name = "write_to_cell", Arguments = "" },
            new ProviderProtocol.ToolCallParts
                { Id = "", Name = "read_range", Arguments = "" },
            new ProviderProtocol.ToolCallParts
                { Id = "call_1", Name = "", Arguments = "{}" }
        };
        check(ProviderProtocol.MergeUnlinkedToolHalves(ambiguous).Count == 3,
            "net0837 stream: ambiguous halves left malformed, not guessed");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("MergeUnlinkedToolHalves"),
            "net0837 stream: materialize merges unlinked halves (wiring)");

        // G3: category/retry_after routing tokens must be whole
        // fields: "subcategory=rate_limit_or_quota" (or a spoofed
        // prefix field) must not reroute retry/circuit decisions.
        check(ProviderProtocol.ProviderCategory(
                  "Provider=X; subcategory=rate_limit_or_quota; " +
                  "category=request_rejected") == "request_rejected",
            "net0837 category: subcategory does not spoof category");
        check(ProviderProtocol.RateLimitRetryDelayMs(
                  "category=rate_limit_or_quota; " +
                  "xretry_after_seconds=5") == 0 &&
              ProviderProtocol.RateLimitRetryDelayMs(
                  "category=rate_limit_or_quota; " +
                  "retry_after_seconds=5") == 5000,
            "net0837 category: retry_after whole-field only");
        string resilience = Source("src", "OMNIX.Core", "AiGateway",
            "Resilience.cs");
        check(!resilience.Contains("IndexOf(\"category=provider_unavailable\"") &&
              !resilience.Contains("IndexOf(\"category=provider_timeout\""),
            "net0837 category: retry gate exact category, not substring (source)");

        // G4: mode parse whitespace/ZWNJ edges must not loosen Ask to
        // Plan; a Plan approval must not stay valid after tightening
        // to Ask.
        check(AgentModePolicy.Parse("پرسش‌") == AgentMode.Ask &&
              AgentModePolicy.Parse("Full  access") == AgentMode.Edit &&
              AgentModePolicy.Parse("دسترسی‌ کامل") == AgentMode.Edit,
            "net0837 mode parse: trailing ZWNJ/double-space variants");
        check(!AgentModePolicy.ConfirmationStillValid(AgentMode.Plan,
                  AgentMode.Ask, ToolNames.WriteToCell, "{}") &&
              AgentModePolicy.ConfirmationStillValid(AgentMode.Plan,
                  AgentMode.Plan, ToolNames.WriteToCell, "{}"),
            "net0837 confirmation: Plan approval void after switch to Ask");

        // G5: password-setting args: numeric password / passphrase
        // confirm in Full access like string password does.
        check(AgentModePolicy.IsHighRisk(ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"cell.set_value\",\"args\":{\"password\":1234}}") &&
              AgentModePolicy.IsHighRisk(ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"cell.set_value\",\"args\":{\"passphrase\":\"x\"}}") &&
              !AgentModePolicy.IsHighRisk(ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"cell.set_value\",\"args\":{\"password\":\"\"}}"),
            "net0837 high-risk: numeric password/passphrase confirm");

        // G6: settings self-access: pinned skill id redacted like
        // every other value; language canonicalized case/tag variants;
        // bidi-control spoofing in locale/model rejected, ZWNJ kept.
        string keyLike = "sk-" + "proj-abcdefghijklmnopqrstuvwxyz0123456789ABCD";
        string read = ModelSelfAccess.ReadSettings(
            OmnixSettings.CreateDefaults(), id => false, "Excel", keyLike);
        check(!read.Contains(keyLike),
            "net0837 settings read: key-like pinned skill id redacted");
        string error;
        var lang = ModelSelfAccess.Parse(
            "{\"changes\":{\"language\":\"FA\"}}",
            OmnixSettings.CreateDefaults(), "Excel", out error);
        check(lang != null && lang.Language == "fa",
            "net0837 settings parse: language FA canonicalized");
        var bidi = ModelSelfAccess.Parse(
            "{\"changes\":{\"businessLocale\":\"Kabul\\u202Eevil\"}}",
            OmnixSettings.CreateDefaults(), "Excel", out error);
        var zwnj = ModelSelfAccess.Parse(
            "{\"changes\":{\"businessLocale\":\"کابل‌جان\"}}",
            OmnixSettings.CreateDefaults(), "Excel", out error);
        check(bidi == null && zwnj != null,
            "net0837 settings parse: bidi control rejected, ZWNJ kept");

        // G7: destination path label must not show session/token
        // path params in the consent prompt.
        string label = ProviderProtocol.DestinationPathLabel(
            "https://example.com/v1;sid=SECRET1/tenant");
        check(!label.Contains("SECRET1"),
            "net0837 destination label: jsessionid param masked");
        string label2 = ProviderProtocol.DestinationPathLabel(
            "https://example.com/token=SECRETTOKEN1/v1");
        check(!label2.Contains("SECRETTOKEN1") && label2.Contains("/v1"),
            "net0837 destination label: token= segment value masked");

        // G8 (source): threshold circuit opening must never shorten
        // an existing longer immediate cooldown (402/long-429).
        string health = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderHealth.cs");
        int thresholdAt = health.IndexOf(
            "state.ConsecutiveAvailabilityFailures = 0;\n                state.CircuitOpenCount++;",
            StringComparison.Ordinal);
        string thresholdBody = thresholdAt >= 0
            ? health.Substring(thresholdAt,
                Math.Min(700, health.Length - thresholdAt)) : "";
        check(thresholdBody.Contains("CircuitOpenUntilUtc.Value < thresholdUntil"),
            "net0837 health: threshold cooldown never shortens immediate (source)");

        // G9: dead local-substitution helper removed (net1937 stale
        // failure root): PreferLocal/LocalOnly never substitute, and
        // no dormant ResolveAvailableLocal remains to re-wire.
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(!privacy.Contains("ResolveAvailableLocal") &&
              !privacy.Contains("IsCompatibleAvailableLocal"),
            "net0837 privacy: dead local-substitution helper removed (source)");
    }
}
