using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;

internal static class BugMonitorTests
{
    public static void Run(Action<bool, string> check, Action<string, string, string> eq)
    {
        string dir = Path.Combine(Path.GetTempPath(), "omnix-bug-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            Logger.OfficeVersion = "16.0";

            check(BugMonitor.RecordLifecycle("startup",
                "=== OMNIX.Excel ThisAddIn: static ctor reached ===", "Excel", "16.0"),
                "bug: lifecycle recorded");
            var env = new EnvironmentInfo
            {
                CurrentHost = "Excel", OfficeVersionRaw = "16.0.1", OfficePlatform = "x64",
                WindowsBuild = 22631, ExcelInstalled = true, WordInstalled = true,
                PowerPointInstalled = true, DotNet48OrLater = true, VstoRuntimePresent = true
            };
            env.AddinLoadBehavior["Excel"] = 3;
            env.AddinLoadBehavior["Word"] = 3;
            env.AddinLoadBehavior["PowerPoint"] = 3;
            check(BugMonitor.SetEnvironment(env), "bug: environment snapshot recorded");
            JObject self = BugMonitor.SelfCheck(env);
            check((bool)self["ok"], "bug: self-check ok");
            check((bool)self["redaction"], "bug: self-check redaction canary");
            check(BugMonitor.RunSelfCheck(env), "bug: host-safe RunSelfCheck (no JObject in public API)");

            Exception com = null;
            try { throw new InvalidOperationException("provider failed api_key=sk-secret123456789 https://user:pass@private.example/x?token=abc"); }
            catch (Exception ex) { com = ex; }
            check(BugMonitor.RecordError("provider_call", "Provider call failed", com, "Excel", "16.0"),
                "bug: provider error recorded");
            check(BugMonitor.RecordError("provider_call", "Provider call failed", com, "Excel", "16.0"),
                "bug: repeat error recorded");
            check(BugMonitor.RecordError("ui-dispatcher", "Dispatcher.UnhandledException (handled=True)",
                new InvalidOperationException("pane boom"), "Excel", "16.0"),
                "bug: unhandled recorded");
            check(BugMonitor.RecordEvent("warning", "tool", "tool_execute_end",
                "status=failed; tool=build_database", null, "Excel", "16.0", "trace123", true),
                "bug: tool failure recorded");

            string path = BugMonitor.BugFilePath;
            check(File.Exists(path), "bug: canonical file exists");
            string text = File.ReadAllText(path);
            JObject doc = JObject.Parse(text); // valid single JSON document
            eq("v0.1", (string)doc["appVersion"], "bug: version stays v0.1");
            check(doc["environment"] != null && (bool)doc["environment"]["ready"],
                "bug: environment in document");
            var events = (JArray)doc["events"];
            check(events.Count >= 5, "bug: events persisted");
            bool provider = false, unhandled = false, tool = false, deduped = false, breadcrumbs = false;
            foreach (JObject ev in events)
            {
                if ((string)ev["category"] == "provider") provider = true;
                if ((string)ev["category"] == "unhandled") unhandled = true;
                if ((string)ev["category"] == "tool") tool = true;
                if (((int?)ev["repeatCount"] ?? 1) >= 2) deduped = true;
                if (ev["breadcrumbs"] is JArray && ((JArray)ev["breadcrumbs"]).Count > 0) breadcrumbs = true;
                check(!string.IsNullOrEmpty((string)ev["fingerprint"]), "bug: fingerprint present");
            }
            check(provider && unhandled && tool, "bug: categories provider/unhandled/tool");
            check(deduped, "bug: repeating error deduped with repeatCount");
            check(breadcrumbs, "bug: breadcrumbs attached to failures");
            check(!text.Contains("sk-secret") && !text.Contains("private.example") &&
                  !text.Contains("user:pass"), "bug: secrets and endpoint redacted before disk");

            // Installer events + log tails merge into one sendable report.
            File.WriteAllText(BugMonitor.InstallEventsPath,
                "{\"tsUtc\":\"2026-12-20T00:00:00Z\",\"severity\":\"error\",\"category\":\"install\",\"operation\":\"installer\",\"message\":\"REGISTRATION_ERROR api_key=sk-installsecret123\"}\n");
            File.WriteAllText(Path.Combine(dir, "install-debug.log"),
                "install line https://private.example/path?token=abc\n");
            JObject report = BugMonitor.BuildSendableReport();
            eq("omnix-bug-report", (string)report["kind"], "bug: sendable report kind");
            check(((JArray)report["installEvents"]).Count == 1, "bug: install events merged");
            string reportText = report.ToString();
            check(!reportText.Contains("sk-installsecret") && !reportText.Contains("private.example"),
                "bug: sendable report redacted");

            // Corrupt file recovery: preserved aside, fresh valid document.
            File.WriteAllText(path, "{not json");
            check(BugMonitor.RecordLifecycle("startup", "OMNIX.Word startup after corrupt file", "Word", "16.0"),
                "bug: corrupt file recovered");
            JObject recovered = JObject.Parse(File.ReadAllText(path));
            check(((JArray)recovered["events"]).Count >= 1, "bug: recovered document has event");
            check(Directory.GetFiles(dir, "omnix-bugs.json.corrupt-*").Length >= 1,
                "bug: corrupt original preserved");

            // Category inference coverage.
            eq("install", BugMonitor.InferCategory("installer", "registration failed", null), "bug: infer install");
            eq("ribbon", BugMonitor.InferCategory("ui", "GetCustomUI failed", null), "bug: infer ribbon");
            eq("pane", BugMonitor.InferCategory("ui", "task pane created", null), "bug: infer pane");
            eq("vsto_load", BugMonitor.InferCategory("startup-debug", "ThisAddIn_Startup failed", null), "bug: infer vsto");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
