using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 02:07. Backlog: drop counters
// were session-only until the next successful persist --
// a crash, hard write failure (oversize doc), or sending
// the raw file before that persist showed no loss at all.
// Fix: a small drop-counter sidecar journal on disk,
// merged into the document exactly once (per-session
// watermarks) on the next successful persist, and named
// in the export while still unmerged.
internal static class BughuntMon0207d27Tests
{
    private const string SidecarName =
        "omnix-bug-drop-counters.json";

    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0207d27" + tag + "-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static JObject ReadJson(string dir, string name)
    {
        string path = Path.Combine(dir, name);
        if (!File.Exists(path)) return null;
        try { return JObject.Parse(File.ReadAllText(path)); }
        catch { return null; }
    }

    private static int OwnSidecarReason(string dir, string reason)
    {
        JObject side = ReadJson(dir, SidecarName);
        if (side == null) return -1;
        var sessions = side["sessions"] as JObject;
        if (sessions == null) return -1;
        var own = sessions[BugMonitor.CurrentSessionId]
            as JObject;
        if (own == null) return -1;
        var reasons = own["reasons"] as JObject;
        return reasons == null ? -1
            : BugMonitor.SafeInt(reasons[reason], -1);
    }

    private static JObject Snap(string host, string runId,
        DateTime startedUtc)
    {
        return new JObject
        {
            ["host"] = host,
            ["runId"] = runId,
            ["startedUtc"] = startedUtc.ToString("o"),
            ["skippedAreas"] = new JArray(),
            ["findingCount"] = 0,
            ["truncated"] = false,
            ["findings"] = new JArray()
        };
    }

    private static void SeedOversizeDoc(string dir)
    {
        var doc = new JObject
        {
            ["schema"] = 1,
            ["kind"] = "omnix-bug-monitor",
            ["app"] = "OMNIX",
            ["appVersion"] = "v0.2",
            ["droppedEvents"] = 0,
            ["droppedByReason"] = new JObject(),
            ["dedupedEvents"] = 0,
            ["events"] = new JArray(),
            ["pad"] = new string('x', 17 * 1024 * 1024)
        };
        File.WriteAllText(Path.Combine(dir,
            BugMonitor.FileName), doc.ToString());
    }

    private static void SeedSidecar(string dir, JObject sessions)
    {
        var side = new JObject
        {
            ["schema"] = 1,
            ["kind"] = "omnix-bug-drop-counters",
            ["sessions"] = sessions
        };
        File.WriteAllText(Path.Combine(dir, SidecarName),
            side.ToString());
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        DateTime now = DateTime.UtcNow;
        try
        {
            // 1. Deferred-info cap drop: counter on disk
            // BEFORE the deferred flush persist lands.
            string dir1 = FreshDir("a");
            try
            {
                BugMonitor.OverrideLogsDir = dir1;
                for (int i = 0; i < 1030; i++)
                    BugMonitor.RecordStructured("info",
                        "general", "deferred_sidecar_" + i,
                        "recorded", "probe", null, 0, null,
                        "Excel", "16.0", null, true);
                check(BugMonitor.DroppedDeferredInfoCount == 6 &&
                      OwnSidecarReason(dir1,
                          "deferred_info_cap") >= 1,
                    "mon0207d27: deferred drop on disk before persist");
                BugMonitor.FlushPending();
                JObject doc1 = ReadJson(dir1,
                    BugMonitor.FileName);
                check(OwnSidecarReason(dir1,
                          "deferred_info_cap") == 6 &&
                      doc1 != null &&
                      BugMonitor.SafeInt(doc1["droppedByReason"]
                          ["deferred_info_cap"], -1) == 6,
                    "mon0207d27: flush exact sidecar, doc merged once");
            }
            finally
            {
                try { Directory.Delete(dir1, true); }
                catch { }
            }

            // 2. Backlog core: hard-failure (oversize doc)
            // snapshot drop -- doc cannot be rewritten, so
            // the counter must still reach disk (sidecar)
            // and the export must name the sidecar.
            string dir2 = FreshDir("b");
            try
            {
                SeedOversizeDoc(dir2);
                BugMonitor.OverrideLogsDir = dir2;
                bool landed = BugMonitor.PersistAuditSnapshot(
                    Snap("Excel", "run-hard-sidecar", now));
                check(!landed &&
                      OwnSidecarReason(dir2,
                          "audit_snapshot_dropped") == 1,
                    "mon0207d27: hard drop counter on disk sidecar");
                JObject export =
                    BugMonitor.BuildSendableReport();
                var particle = export["dropCounterSidecar"]
                    as JObject;
                check(particle != null &&
                      BugMonitor.SafeBool(particle["present"]) &&
                      BugMonitor.SafeInt(
                          particle["unmergedDropped"], -1) >= 1,
                    "mon0207d27: export names unmerged sidecar");
            }
            finally
            {
                try { Directory.Delete(dir2, true); }
                catch { }
            }

            // 3. Crash recovery: a previous session's
            // sidecar counters merge into the document on
            // the next successful persist, exactly once.
            string dir3 = FreshDir("c");
            try
            {
                SeedSidecar(dir3, new JObject
                {
                    ["deadbeefdeadbeef"] = new JObject
                    {
                        ["updatedUtc"] = now.ToString("o"),
                        ["reasons"] = new JObject
                        {
                            ["breadcrumb_cap"] = 5,
                            ["pending_batch_cap"] = 3
                        }
                    }
                });
                BugMonitor.OverrideLogsDir = dir3;
                BugMonitor.RecordStructured("warning",
                    "general", "sidecar_merge_probe", "failed",
                    "probe", null, 0, null, "Excel", "16.0",
                    null, true);
                JObject doc3 = ReadJson(dir3,
                    BugMonitor.FileName);
                check(doc3 != null &&
                      BugMonitor.SafeInt(doc3["droppedByReason"]
                          ["breadcrumb_cap"], -1) == 5 &&
                      BugMonitor.SafeInt(doc3["droppedByReason"]
                          ["pending_batch_cap"], -1) == 3,
                    "mon0207d27: prior session sidecar merged");
                BugMonitor.RecordStructured("warning",
                    "general", "sidecar_merge_probe2", "failed",
                    "probe", null, 0, null, "Excel", "16.0",
                    null, true);
                JObject doc3b = ReadJson(dir3,
                    BugMonitor.FileName);
                check(doc3b != null &&
                      BugMonitor.SafeInt(doc3b["droppedByReason"]
                          ["breadcrumb_cap"], -1) == 5 &&
                      BugMonitor.SafeInt(doc3b["droppedByReason"]
                          ["pending_batch_cap"], -1) == 3,
                    "mon0207d27: sidecar merge exactly once");
            }
            finally
            {
                try { Directory.Delete(dir3, true); }
                catch { }
            }

            // 4. Export before any persist: another
            // session's unmerged sidecar drops are in the
            // export reasons, not hidden behind the doc.
            string dir4 = FreshDir("d");
            try
            {
                SeedSidecar(dir4, new JObject
                {
                    ["cafebabecafebabe"] = new JObject
                    {
                        ["updatedUtc"] = now.ToString("o"),
                        ["reasons"] = new JObject
                        {
                            ["deferred_info_cap"] = 4
                        }
                    }
                });
                BugMonitor.OverrideLogsDir = dir4;
                JObject export4 =
                    BugMonitor.BuildSendableReport();
                var reasons4 = export4["droppedByReason"]
                    as JObject;
                var particle4 = export4["dropCounterSidecar"]
                    as JObject;
                check(reasons4 != null &&
                      BugMonitor.SafeInt(
                          reasons4["deferred_info_cap"],
                          -1) == 4 &&
                      particle4 != null &&
                      BugMonitor.SafeInt(
                          particle4["unmergedDropped"],
                          -1) >= 4,
                    "mon0207d27: export includes unmerged sidecar");
            }
            finally
            {
                try { Directory.Delete(dir4, true); }
                catch { }
            }

            // 5. Malformed sidecar is quarantined aside,
            // never silently overwritten; the new counter
            // still lands and recovery is counted.
            string dir5 = FreshDir("e");
            try
            {
                SeedOversizeDoc(dir5);
                File.WriteAllText(Path.Combine(dir5,
                    SidecarName), "{not json!!");
                BugMonitor.OverrideLogsDir = dir5;
                BugMonitor.PersistAuditSnapshot(
                    Snap("Excel", "run-corrupt-sidecar", now));
                string[] backups = Directory.GetFiles(dir5,
                    SidecarName + ".corrupt-*");
                JObject side5 = ReadJson(dir5, SidecarName);
                check(backups.Length == 1 &&
                      OwnSidecarReason(dir5,
                          "audit_snapshot_dropped") == 1 &&
                      side5 != null &&
                      BugMonitor.SafeInt(side5[
                          "recoveredCorruptSidecars"], -1) >= 1,
                    "mon0207d27: corrupt sidecar quarantined+counted");
            }
            finally
            {
                try { Directory.Delete(dir5, true); }
                catch { }
            }

            // 6. Sidecar session cap: pruning oldest
            // sessions is counted in the sidecar itself,
            // never a silent cap.
            string dir6 = FreshDir("f");
            try
            {
                var sessions = new JObject();
                for (int i = 0; i < 200; i++)
                    sessions["session" + i.ToString("D4")] =
                        new JObject
                        {
                            ["updatedUtc"] = now.AddDays(-2)
                                .AddSeconds(i).ToString("o"),
                            ["reasons"] = new JObject
                            {
                                ["breadcrumb_cap"] = 1
                            }
                        };
                SeedSidecar(dir6, sessions);
                SeedOversizeDoc(dir6);
                BugMonitor.OverrideLogsDir = dir6;
                BugMonitor.PersistAuditSnapshot(
                    Snap("Excel", "run-prune-sidecar", now));
                JObject side6 = ReadJson(dir6, SidecarName);
                var kept = side6 == null ? null
                    : side6["sessions"] as JObject;
                check(kept != null && kept.Count <= 128 &&
                      BugMonitor.SafeInt(
                          side6["prunedSessions"], -1) >= 72 &&
                      OwnSidecarReason(dir6,
                          "audit_snapshot_dropped") == 1,
                    "mon0207d27: sidecar prune counted, own kept");
            }
            finally
            {
                try { Directory.Delete(dir6, true); }
                catch { }
            }

            // 7. Suppressed UI repeats: journal increments
            // with no BugMonitor persist at all; the
            // counter still reaches disk.
            string dir7 = FreshDir("g");
            try
            {
                BugMonitor.OverrideLogsDir = dir7;
                RuntimeDiagnosticJournal.Ui("show_chat",
                    "sidecar_probe=1");
                RuntimeDiagnosticJournal.Ui("show_chat",
                    "sidecar_probe=1");
                check(OwnSidecarReason(dir7,
                          "suppressed_ui_repeats") >= 1,
                    "mon0207d27: suppressed UI counter on disk");
            }
            finally
            {
                try { Directory.Delete(dir7, true); }
                catch { }
            }

            // 8. Breadcrumb cap on the persist=false path:
            // no persist follows, counter on disk anyway;
            // FlushPending (shutdown) forces the exact
            // total past the write throttle.
            string dir8 = FreshDir("h");
            try
            {
                BugMonitor.OverrideLogsDir = dir8;
                MethodInfo enqueue = typeof(BugMonitor)
                    .GetMethod("EnqueueBreadcrumbLocked",
                        BindingFlags.NonPublic |
                        BindingFlags.Static);
                for (int i = 0; i < 3005; i++)
                    enqueue.Invoke(null, new object[]
                    {
                        new JObject
                        {
                            ["operation"] = "crumb_" + i,
                            ["severity"] = "info"
                        }
                    });
                check(BugMonitor.DroppedBreadcrumbCount == 5 &&
                      OwnSidecarReason(dir8,
                          "breadcrumb_cap") >= 1 &&
                      !File.Exists(Path.Combine(dir8,
                          BugMonitor.FileName)),
                    "mon0207d27: breadcrumb drop on disk, no persist");
                BugMonitor.FlushPending();
                check(OwnSidecarReason(dir8,
                          "breadcrumb_cap") == 5,
                    "mon0207d27: flush forces exact sidecar total");
            }
            finally
            {
                try { Directory.Delete(dir8, true); }
                catch { }
            }

            // 9. Pending-batch cap drop (persist failing
            // class): counter reaches the sidecar.
            string dir9 = FreshDir("i");
            try
            {
                BugMonitor.OverrideLogsDir = dir9;
                MethodInfo enqueue = typeof(BugMonitor)
                    .GetMethod("EnqueuePendingLocked",
                        BindingFlags.NonPublic |
                        BindingFlags.Static);
                for (int i = 0; i < 1001; i++)
                    enqueue.Invoke(null, new object[]
                    {
                        new List<JObject>
                        {
                            new JObject
                            {
                                ["operation"] =
                                    "pending_sidecar_" + i,
                                ["severity"] = "warning",
                                ["status"] = "failed"
                            }
                        },
                        null
                    });
                check(BugMonitor.DroppedPendingBatchCount
                          >= 1 &&
                      OwnSidecarReason(dir9,
                          "pending_batch_cap") >= 1,
                    "mon0207d27: pending cap drop on disk");
                BugMonitor.FlushPending();
            }
            finally
            {
                try { Directory.Delete(dir9, true); }
                catch { }
            }
        }
        finally
        {
            BugMonitor.SimulateMutexFailureForTests = false;
            BugMonitor.OverrideLogsDir = prevDir;
        }
    }
}
