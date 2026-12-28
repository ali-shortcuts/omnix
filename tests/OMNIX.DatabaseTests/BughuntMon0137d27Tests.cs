using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 01:37. Backlog: snapshot-drop
// counter visibility after hard failure. Fresh: stale
// snapshot stored nowhere, per-host slot cap, host-less
// wipe of per-host slots, counter rollback on oversize.
internal static class BughuntMon0137d27Tests
{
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

    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0137d27" + tag + "-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static JObject ReadDoc(string dir)
    {
        return JObject.Parse(File.ReadAllText(
            Path.Combine(dir, BugMonitor.FileName)));
    }

    private static void SeedOversizeDoc(string dir,
        JObject extra)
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
            // > MaxDocumentBytes (16MB), < read cap (32MB):
            // readable, but any snapshot rewrite is a
            // deterministic oversize hard failure.
            ["pad"] = new string('x', 17 * 1024 * 1024)
        };
        if (extra != null)
            foreach (JProperty p in extra.Properties())
                doc[p.Name] = p.Value.DeepClone();
        File.WriteAllText(Path.Combine(dir,
            BugMonitor.FileName), doc.ToString());
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        DateTime now = DateTime.UtcNow;
        try
        {
            // 1. BACKLOG: hard failure (oversize) in
            // PersistAuditSnapshot dropped the snapshot
            // uncounted -- FlushPendingSnapshotLocked
            // counted its deterministic drop, this path
            // did not, so export/file showed no loss.
            string dir1 = FreshDir("a");
            try
            {
                SeedOversizeDoc(dir1, null);
                BugMonitor.OverrideLogsDir = dir1;
                bool landed = BugMonitor.PersistAuditSnapshot(
                    Snap("Excel", "run-hard", now));
                check(!landed &&
                      BugMonitor.DroppedAuditSnapshotCount == 1,
                    "mon0137d27: hard-failure snapshot drop counted");
                bool landed2 = BugMonitor.PersistAuditSnapshot(
                    Snap("Excel", "run-hard2",
                        now.AddSeconds(1)));
                check(!landed2 &&
                      BugMonitor.DroppedAuditSnapshotCount == 2 &&
                      BugMonitor.SupersededAuditSnapshotCount == 0,
                    "mon0137d27: each hard drop counted once");
                JObject session =
                    BugMonitor.DroppedByReasonSession();
                check(BugMonitor.SafeInt(
                          session["audit_snapshot_dropped"],
                          -1) == 2,
                    "mon0137d27: hard drop in session reasons");
            }
            finally
            {
                try { Directory.Delete(dir1, true); }
                catch { }
            }

            // 2. Queued (transient) vs dropped (hard) was
            // indistinguishable: snapshotPersisted=false
            // for both, no snapshotQueued particle, and
            // export pendingPersistBatches hid the queued
            // snapshot entirely.
            string dir2 = FreshDir("b");
            try
            {
                BugMonitor.OverrideLogsDir = dir2;
                BugMonitor.SimulateMutexFailureForTests = true;
                bool landed = BugMonitor.PersistAuditSnapshot(
                    Snap("Excel", "run-queued", now));
                JObject export =
                    BugMonitor.BuildSendableReport();
                check(!landed &&
                      BugMonitor.DroppedAuditSnapshotCount == 0 &&
                      BugMonitor.SafeInt(
                          export["pendingAuditSnapshots"],
                          -1) == 1,
                    "mon0137d27: queued snapshot visible in export");
                JObject report = BugMonitorAudit.Audit(
                    null, null, null, null, null, null);
                check(report["snapshotQueued"] != null &&
                      BugMonitor.SafeBool(
                          report["snapshotQueued"]) &&
                      !BugMonitor.SafeBool(
                          report["snapshotPersisted"]),
                    "mon0137d27: audit report snapshotQueued");
                BugMonitor.SimulateMutexFailureForTests = false;
                check(BugMonitor.FlushPending(),
                    "mon0137d27: flush lands queued snapshot");
                JObject export2 =
                    BugMonitor.BuildSendableReport();
                check(BugMonitor.SafeInt(
                          export2["pendingAuditSnapshots"],
                          -1) == 0,
                    "mon0137d27: pending snapshot clears");
                // Structured particle survives diagnostic
                // export like findingsQueued does.
                JObject diag = DiagnosticReport.Analyze(new[]
                {
                    new JObject
                    {
                        ["event"] = "proactive_audit",
                        ["traceId"] = "no-trace",
                        ["status"] = "incomplete",
                        ["overall"] = "incomplete",
                        ["checksRun"] = 10,
                        ["checksSkipped"] = 0,
                        ["findingCount"] = 0,
                        ["findingsPersisted"] = true,
                        ["findingsQueued"] = false,
                        ["snapshotPersisted"] = false,
                        ["snapshotQueued"] = true,
                        ["auditRunId"] = "run-mon0137d27"
                    }
                });
                check(diag.ToString()
                          .Contains("snapshotQueued"),
                    "mon0137d27: snapshotQueued in diagnostic export");
                // Journal/doc event carries it structured.
                JObject doc2 = ReadDoc(dir2);
                bool structured = false;
                foreach (JToken t in (JArray)doc2["events"])
                {
                    var ev = t as JObject;
                    if (ev == null ||
                        BugMonitor.SafeString(
                            ev["operation"]) !=
                            "proactive_audit")
                        continue;
                    if (ev["snapshotQueued"] != null)
                        structured = true;
                }
                check(structured,
                    "mon0137d27: snapshotQueued structured in doc");
            }
            finally
            {
                BugMonitor.SimulateMutexFailureForTests = false;
                try { Directory.Delete(dir2, true); }
                catch { }
            }

            // 3. Stale incoming snapshot stored nowhere
            // (legacy + per-host both newer) yet returned
            // true uncounted: caller believed this run
            // became the dual-monitor baseline.
            string dir3 = FreshDir("c");
            try
            {
                BugMonitor.OverrideLogsDir = dir3;
                check(BugMonitor.PersistAuditSnapshot(
                          Snap("Excel", "run-newer", now)),
                    "mon0137d27: newer snapshot lands");
                BugMonitor.PersistAuditSnapshot(
                    Snap("Excel", "run-stale",
                        now.AddHours(-1)));
                JObject doc3 = ReadDoc(dir3);
                check(BugMonitor.SupersededAuditSnapshotCount
                          == 1 &&
                      BugMonitor.SafeString(doc3
                          ["lastAuditSnapshot"]["runId"]) ==
                          "run-newer" &&
                      BugMonitor.SafeInt(doc3
                          ["droppedByReason"]
                          ["audit_snapshot_superseded"],
                          -1) == 1,
                    "mon0137d27: stale snapshot counted superseded");
                // Re-persisting the same run (equal start)
                // stores again; not a stale drop.
                BugMonitor.PersistAuditSnapshot(
                    Snap("Excel", "run-newer", now));
                check(BugMonitor.SupersededAuditSnapshotCount
                          == 1,
                    "mon0137d27: equal-start re-persist not stale");
            }
            finally
            {
                try { Directory.Delete(dir3, true); }
                catch { }
            }

            // 4. Per-host slot cap (8): the 9th host's slot
            // silently never stored; only legacy held it
            // until the next host overwrote legacy.
            string dir4 = FreshDir("d");
            try
            {
                BugMonitor.OverrideLogsDir = dir4;
                for (int i = 1; i <= 9; i++)
                    BugMonitor.PersistAuditSnapshot(Snap(
                        "host" + i, "run-h" + i,
                        now.AddSeconds(i)));
                JObject doc4 = ReadDoc(dir4);
                var byHost = (JObject)doc4
                    ["lastAuditSnapshotsByHost"];
                check(byHost.Count == 8 &&
                      byHost["host9"] == null &&
                      BugMonitor.DroppedAuditSnapshotCount == 1 &&
                      BugMonitor.SafeInt(doc4
                          ["droppedByReason"]
                          ["audit_snapshot_dropped"],
                          -1) == 1,
                    "mon0137d27: host-slot cap drop counted");
            }
            finally
            {
                try { Directory.Delete(dir4, true); }
                catch { }
            }

            // 5. Host-less snapshot wipes every per-host
            // slot uncounted: those runs' baselines
            // vanished with no supersede record.
            string dir5 = FreshDir("e");
            try
            {
                BugMonitor.OverrideLogsDir = dir5;
                BugMonitor.PersistAuditSnapshot(
                    Snap("Excel", "run-xl", now));
                BugMonitor.PersistAuditSnapshot(
                    Snap("Word", "run-wd",
                        now.AddSeconds(1)));
                BugMonitor.PersistAuditSnapshot(
                    Snap("", "run-hostless",
                        now.AddSeconds(2)));
                JObject doc5 = ReadDoc(dir5);
                check(doc5["lastAuditSnapshotsByHost"] == null &&
                      BugMonitor.SupersededAuditSnapshotCount
                          == 2 &&
                      BugMonitor.SafeInt(doc5
                          ["droppedByReason"]
                          ["audit_snapshot_superseded"],
                          -1) == 2,
                    "mon0137d27: host-less wipe counted superseded");
            }
            finally
            {
                try { Directory.Delete(dir5, true); }
                catch { }
            }

            // 6. Counter rollback: a wipe/stale/cap count
            // inside a write that then fails oversize must
            // not advance (retry would double-count), while
            // the dropped snapshot itself counts once.
            string dir6 = FreshDir("f");
            try
            {
                var byHost = new JObject
                {
                    ["Excel"] = Snap("Excel", "run-xl", now),
                    ["Word"] = Snap("Word", "run-wd", now)
                };
                SeedOversizeDoc(dir6, new JObject
                {
                    ["lastAuditSnapshot"] =
                        Snap("Excel", "run-xl", now),
                    ["lastAuditSnapshotsByHost"] = byHost
                });
                BugMonitor.OverrideLogsDir = dir6;
                bool landed = BugMonitor.PersistAuditSnapshot(
                    Snap("", "run-hostless",
                        now.AddSeconds(5)));
                check(!landed &&
                      BugMonitor.SupersededAuditSnapshotCount
                          == 0 &&
                      BugMonitor.DroppedAuditSnapshotCount == 1,
                    "mon0137d27: failed write rolls wipe count back");
            }
            finally
            {
                try { Directory.Delete(dir6, true); }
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
