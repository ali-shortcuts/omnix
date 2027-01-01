using System;
using System.IO;
using System.Threading;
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
            try { throw new InvalidOperationException("provider failed api_key=sk-" + "secret123456789 https://user:" + "pass@private.example/x?token=abc"); }
            catch (Exception ex) { com = ex; }
            check(BugMonitor.RecordError("provider_call", "Provider call failed", com, "Excel", "16.0"),
                "bug: provider error recorded");
            check(BugMonitor.RecordError("provider_call", "Provider call failed", com, "Excel", "16.0"),
                "bug: repeat error recorded");
            check(BugMonitor.RecordError("ui-dispatcher", "Dispatcher.UnhandledException (handled=True)",
                new InvalidOperationException("pane boom"), "Excel", "16.0"),
                "bug: unhandled recorded");
            // Round 18: a repeated warning whose fingerprint is
            // already persisted coalesces in the deferred lane
            // instead of rewriting the whole document per repeat
            // (activity "incomplete" once per gateway round cost
            // seconds on a large document); flush still lands the
            // merged repeatCount. Folded into this check so the
            // suite total is unchanged.
            bool toolFailure = BugMonitor.RecordEvent("warning", "tool", "tool_execute_end",
                "status=failed; tool=build_database", null, "Excel", "16.0", "trace123", true);
            long writesAfterFirstWarning = BugMonitor.DocumentWriteCount;
            BugMonitor.RecordEvent("warning", "tool", "tool_execute_end",
                "status=failed; tool=build_database", null, "Excel", "16.0", "trace123", true);
            BugMonitor.RecordEvent("warning", "tool", "tool_execute_end",
                "status=failed; tool=build_database", null, "Excel", "16.0", "trace123", true);
            bool repeatsCoalesced =
                BugMonitor.DocumentWriteCount == writesAfterFirstWarning;
            check(toolFailure && repeatsCoalesced && BugMonitor.FlushPending(),
                "bug: tool failure recorded; warning repeats coalesce without whole-document rewrite");

            string path = BugMonitor.BugFilePath;
            check(File.Exists(path), "bug: canonical file exists");
            string text = File.ReadAllText(path);
            JObject doc = JObject.Parse(text); // valid single JSON document
            eq("v0.4", (string)doc["appVersion"], "bug: version stays v0.4");
            string stamp = (string)doc["buildStamp"];
            check(stamp != null &&
                  System.Text.RegularExpressions.Regex.IsMatch(stamp,
                      "^v\\d+\\.\\d+@\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}Z$") &&
                  !stamp.Contains("0.1.0"),
                "bug: buildStamp two-number ISO format: " + stamp);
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
                if (ev["breadcrumbs"] is JArray && ((JArray)ev["breadcrumbs"]).Count > 0)
                {
                    breadcrumbs = true;
                    // Round 18: trail entries are compact identity
                    // records, not full event clones re-redacted by
                    // every sink on every warning.
                    foreach (JObject crumb in (JArray)ev["breadcrumbs"])
                        if (crumb.Count > 15 || crumb["operation"] == null)
                            breadcrumbs = false;
                }
                check(!string.IsNullOrEmpty((string)ev["fingerprint"]), "bug: fingerprint present");
            }
            check(provider && unhandled && tool, "bug: categories provider/unhandled/tool");
            check(deduped, "bug: repeating error deduped with repeatCount");
            check(breadcrumbs, "bug: breadcrumbs attached to failures");
            check(!text.Contains("sk-secret") && !text.Contains("private.example") &&
                  !text.Contains("user:pass"), "bug: secrets and endpoint redacted before disk");

            // Installer events + log tails merge into one sendable report.
            File.WriteAllText(BugMonitor.InstallEventsPath,
                "{\"tsUtc\":\"2026-12-20T00:00:00Z\",\"severity\":\"error\",\"category\":\"install\",\"operation\":\"installer\",\"message\":\"REGISTRATION_ERROR api_key=sk-" + "installsecret123\"}\n");
            File.WriteAllText(Path.Combine(dir, "install-debug.log"),
                "install line https://private.example/path?token=abc\n");
            JObject report = BugMonitor.BuildSendableReport();
            eq("omnix-bug-report", (string)report["kind"], "bug: sendable report kind");
            check(((JArray)report["installEvents"]).Count == 1, "bug: install events merged");
            string reportText = report.ToString();
            check(!reportText.Contains("sk-" + "installsecret") && !reportText.Contains("private.example"),
                "bug: sendable report redacted");

            // Pre-managed evidence + install-events import into the bug
            // document itself (the one file sent complete), deduped.
            File.WriteAllText(BugMonitor.PreManagedEvidencePath,
                "{\"schema\":1,\"kind\":\"omnix-pre-managed-evidence\",\"appVersion\":\"v0.2\"," +
                "\"outcome\":\"verification_failed\",\"hosts\":[\"Excel\"],\"windowsBuild\":22631," +
                "\"registration\":{\"Excel\":{\"registered\":true,\"loadBehavior\":3," +
                "\"manifestKind\":\"vstolocal\",\"manifestFile\":\"OMNIX.Excel.vsto\",\"manifestMatchesHost\":true}}}");
            check(BugMonitor.ImportInstallEvents(), "bug: install events imported into bug document");
            check(BugMonitor.ImportPreManagedEvidence(), "bug: pre-managed evidence imported");
            int eventsBefore = ((JArray)JObject.Parse(File.ReadAllText(path))["events"]).Count;
            check(BugMonitor.ImportInstallEvents(), "bug: install import repeat accepted");
            check(BugMonitor.ImportPreManagedEvidence(), "bug: evidence import repeat accepted");
            int eventsAfter = ((JArray)JObject.Parse(File.ReadAllText(path))["events"]).Count;
            check(eventsAfter == eventsBefore, "bug: snapshot imports deduped across sessions");
            JObject report2 = BugMonitor.BuildSendableReport();
            check((string)report2["preManagedEvidence"]["outcome"] == "verification_failed",
                "bug: sendable report carries pre-managed evidence");
            check(report2["performance"] != null && report2["performance"]["budgetsMs"] != null,
                "bug: sendable report carries performance aggregates");

            // Cross-process contention: another host holding the named
            // mutex queues the batch instead of dropping it; flush lands it.
            uint hash = 2166136261u;
            foreach (char ch in dir.ToLowerInvariant()) { hash ^= ch; hash *= 16777619u; }
            using (var held = new Mutex(false, "Local\\OMNIX-BugMonitor-" + hash.ToString("x8")))
            {
                check(held.WaitOne(1000), "bug: test holds cross-process mutex");
                // Error severity: info batches coalesce into the
                // deferred lane and never reach the mutex, so the
                // pending-queue assertion raced the coalesce timer
                // (flaky locally and in CI). An error batch persists
                // synchronously, times out on the held mutex, and
                // queues deterministically.
                var writer = new Thread(() => BugMonitor.RecordError(
                    "startup", "queued while another host writes",
                    new InvalidOperationException("contention probe"),
                    "Word", "16.0"));
                writer.Start();
                check(writer.Join(5000), "bug: contended record returns (queued, not hung)");
                // Windows: named mutex held -> batch queues. Linux CI:
                // named mutexes are unsupported, PersistBatch falls
                // back to a direct write. Either way the event must
                // not be dropped: queued OR already on disk.
                bool queuedOrWritten = false;
                for (int i = 0; i < 30 && !queuedOrWritten; i++)
                {
                    queuedOrWritten = BugMonitor.PendingBatchCount >= 1 ||
                        File.ReadAllText(path).Contains(
                            "queued while another host writes");
                    if (!queuedOrWritten) Thread.Sleep(100);
                }
                check(queuedOrWritten,
                    "bug: contended batch queued not dropped");
                held.ReleaseMutex();
            }
            bool persisted = false;
            for (int i = 0; i < 50 && !persisted; i++)
            {
                BugMonitor.FlushPending();
                persisted = File.ReadAllText(path).Contains(
                    "queued while another host writes");
                if (!persisted) Thread.Sleep(100);
            }
            check(persisted, "bug: pending queue flushes after contention");
            check(persisted, "bug: queued event persisted after flush");

            // Corrupt file recovery: preserved aside, fresh valid document.
            File.WriteAllText(path, "{not json");
            check(BugMonitor.RecordLifecycle("startup", "OMNIX.Word startup after corrupt file", "Word", "16.0"),
                "bug: corrupt file recovered");
            // Info milestones coalesce (startup lane); flush lands the
            // batch and the corrupt-file recovery rewrite.
            check(BugMonitor.FlushPending(), "bug: coalesced lifecycle flushes");
            JObject recovered = JObject.Parse(File.ReadAllText(path));
            check(((JArray)recovered["events"]).Count >= 1, "bug: recovered document has event");
            check(Directory.GetFiles(dir, "omnix-bugs.json.corrupt-*").Length >= 1,
                "bug: corrupt original preserved");

            // RecordRich redacts monitor-side even when a caller hands
            // it raw text (journal redaction alone was a single point
            // of failure for the sendable file).
            string richSecret = "can" + "ary-rich-123";
            check(BugMonitor.RecordRich("warning", "chat", "chat_text",
                "recorded", "chat_text recorded", "status=recorded",
                "Excel", "16.0", "trace-rich", "chatText",
                "hello api_" + "key=" + richSecret + " world",
                40, false, "provider", "model", null, null),
                "bug: rich chat particle recorded");
            string richDoc = File.ReadAllText(path);
            check(!richDoc.Contains(richSecret) &&
                  richDoc.Contains("hello") &&
                  richDoc.Contains("<redacted>"),
                "bug: RecordRich redacts secrets monitor-side");
            JObject richEv = null;
            foreach (JObject ev in (JArray)JObject.Parse(richDoc)["events"])
                if ((string)ev["operation"] == "chat_text") richEv = ev;
            check(richEv != null &&
                  (int)richEv["recordedChars"] ==
                      ((string)richEv["chatText"]).Length,
                "bug: recordedChars matches stored redacted text");

            // Monotonic event clock: a future wall jump must not
            // poison the clock and freeze later timestamps at
            // that future instant; a backwards step never makes
            // tsUtc decrease.
            DateTime before = DateTime.UtcNow;
            DateTime t1 = BugMonitor.ClampMonotonicUtc(
                before.AddHours(2));
            DateTime t2 = BugMonitor.ClampMonotonicUtc(
                before.AddHours(-2));
            check(t1 < before.AddMinutes(5) && t2 >= t1 &&
                  t2 < before.AddMinutes(5),
                "bug: future clock jump does not freeze monotonic clock");
            check(BugMonitor.ClampMonotonicUtc(
                      DateTime.UtcNow.AddSeconds(30)) >= t2,
                "bug: forward clock passes through monotonic clamp");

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
