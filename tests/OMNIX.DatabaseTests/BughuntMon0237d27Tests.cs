using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 02:37. Backlog from 02:07:
// sidecar rewrite guard, dual-audit facet vs unmerged
// drop counters, FlushPending return semantics,
// watermark prune corner, mutex-outage sidecar.
internal static class BughuntMon0237d27Tests
{
    private const string SidecarName =
        "omnix-bug-drop-counters.json";

    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0237d27" + tag + "-" +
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

    private static void SeedSidecar(string dir, JObject sessions)
    {
        File.WriteAllText(Path.Combine(dir, SidecarName),
            new JObject
            {
                ["schema"] = 1,
                ["kind"] = "omnix-bug-drop-counters",
                ["sessions"] = sessions
            }.ToString());
    }

    private static void SeedOversizeDoc(string dir)
    {
        File.WriteAllText(Path.Combine(dir, BugMonitor.FileName),
            new JObject
            {
                ["schema"] = 1,
                ["kind"] = "omnix-bug-monitor",
                ["droppedEvents"] = 0,
                ["droppedByReason"] = new JObject(),
                ["dedupedEvents"] = 0,
                ["events"] = new JArray(),
                ["pad"] = new string('x', 17 * 1024 * 1024)
            }.ToString());
    }

    private static JObject Snap(string runId, DateTime now)
    {
        return new JObject
        {
            ["host"] = "Excel",
            ["runId"] = runId,
            ["startedUtc"] = now.ToString("o"),
            ["skippedAreas"] = new JArray(),
            ["findingCount"] = 0,
            ["truncated"] = false,
            ["findings"] = new JArray()
        };
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        DateTime now = DateTime.UtcNow;
        try
        {
            // 1. Mutex outage: FlushPending must not claim
            // success while the drop-counter journal is
            // still unwritten; export names pendingWrite.
            string dir1 = FreshDir("a");
            try
            {
                BugMonitor.OverrideLogsDir = dir1;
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
                BugMonitor.SimulateMutexFailureForTests = true;
                bool flushed = BugMonitor.FlushPending();
                JObject export =
                    BugMonitor.BuildSendableReport();
                var particle = export["dropCounterSidecar"]
                    as JObject;
                check(!flushed && particle != null &&
                      BugMonitor.SafeBool(
                          particle["pendingWrite"]),
                    "mon0237d27: mutex outage flush false+pendingWrite");
                BugMonitor.SimulateMutexFailureForTests = false;
                check(BugMonitor.FlushPending(),
                    "mon0237d27: flush recovers after mutex returns");
            }
            finally
            {
                BugMonitor.SimulateMutexFailureForTests = false;
                try { Directory.Delete(dir1, true); }
                catch { }
            }

            // 2. Watermark prune: a fully-merged session
            // still present in the sidecar must not lose
            // its watermark and re-merge on next persist.
            string dir2 = FreshDir("b");
            try
            {
                SeedSidecar(dir2, new JObject
                {
                    ["aaaaaaaaaaaaaaaa"] = new JObject
                    {
                        ["updatedUtc"] =
                            now.AddDays(-3).ToString("o"),
                        ["reasons"] = new JObject
                        {
                            ["breadcrumb_cap"] = 5
                        }
                    }
                });
                var marks = new JObject
                {
                    ["aaaaaaaaaaaaaaaa"] = new JObject
                    {
                        ["updatedUtc"] =
                            now.AddDays(-3).ToString("o"),
                        ["reasons"] = new JObject
                        {
                            ["breadcrumb_cap"] = 5
                        }
                    }
                };
                for (int i = 0; i < 128; i++)
                    marks["mark" + i.ToString("D4")] =
                        new JObject
                        {
                            ["updatedUtc"] = now.AddDays(-2)
                                .AddSeconds(i).ToString("o"),
                            ["reasons"] = new JObject
                            {
                                ["breadcrumb_cap"] = 0
                            }
                        };
                File.WriteAllText(Path.Combine(dir2,
                    BugMonitor.FileName), new JObject
                {
                    ["schema"] = 1,
                    ["kind"] = "omnix-bug-monitor",
                    ["droppedEvents"] = 0,
                    ["droppedByReason"] = new JObject
                    {
                        ["breadcrumb_cap"] = 5
                    },
                    ["dedupedEvents"] = 0,
                    ["events"] = new JArray(),
                    ["dropCounterSessions"] = marks
                }.ToString());
                BugMonitor.OverrideLogsDir = dir2;
                for (int i = 0; i < 2; i++)
                    BugMonitor.RecordStructured("warning",
                        "general", "wm_prune_probe_" + i,
                        "failed", "probe", null, 0, null,
                        "Excel", "16.0", null, true);
                JObject doc2 = ReadJson(dir2,
                    BugMonitor.FileName);
                check(doc2 != null &&
                      BugMonitor.SafeInt(doc2["droppedByReason"]
                          ["breadcrumb_cap"], -1) == 5,
                    "mon0237d27: pruned watermark no double merge");
            }
            finally
            {
                try { Directory.Delete(dir2, true); }
                catch { }
            }

            // 3. Sidecar prune folds unmerged counters
            // instead of losing the pruned sessions' totals.
            string dir3 = FreshDir("c");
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
                SeedSidecar(dir3, sessions);
                SeedOversizeDoc(dir3);
                BugMonitor.OverrideLogsDir = dir3;
                BugMonitor.PersistAuditSnapshot(
                    Snap("run-fold-prune", now));
                JObject export3 =
                    BugMonitor.BuildSendableReport();
                var reasons3 = export3["droppedByReason"]
                    as JObject;
                check(reasons3 != null &&
                      BugMonitor.SafeInt(
                          reasons3["breadcrumb_cap"],
                          -1) == 200,
                    "mon0237d27: sidecar prune folds unmerged totals");
            }
            finally
            {
                try { Directory.Delete(dir3, true); }
                catch { }
            }

            // 4. Corrupt sidecar export: present+unreadable,
            // never present:false. Invalid session ids are
            // counted, not silently skipped.
            string dir4 = FreshDir("d");
            try
            {
                File.WriteAllText(Path.Combine(dir4,
                    SidecarName), "{not json!!");
                BugMonitor.OverrideLogsDir = dir4;
                JObject export4 =
                    BugMonitor.BuildSendableReport();
                var particle4 = export4["dropCounterSidecar"]
                    as JObject;
                check(particle4 != null &&
                      BugMonitor.SafeBool(particle4["present"]) &&
                      (BugMonitor.SafeBool(
                           particle4["unreadable"]) ||
                       BugMonitor.SafeInt(particle4[
                           "recoveredCorruptSidecars"],
                           -1) >= 1),
                    "mon0237d27: corrupt sidecar present+unreadable");
                SeedSidecar(dir4, new JObject
                {
                    ["bad id!"] = new JObject
                    {
                        ["updatedUtc"] = now.ToString("o"),
                        ["reasons"] = new JObject
                        {
                            ["breadcrumb_cap"] = 7
                        }
                    }
                });
                JObject export4b =
                    BugMonitor.BuildSendableReport();
                var particle4b = export4b["dropCounterSidecar"]
                    as JObject;
                // mon0307d27: export flush may fold+retire
                // the invalid entry; counted either way.
                check(particle4b != null &&
                      (BugMonitor.SafeInt(
                           particle4b["invalidSessions"],
                           -1) >= 1 ||
                       BugMonitor.SafeInt(particle4b[
                           "invalidSessionsRescued"],
                           -1) >= 1),
                    "mon0237d27: invalid sidecar session counted");
            }
            finally
            {
                try { Directory.Delete(dir4, true); }
                catch { }
            }

            // 5. Own-session sidecar entry never regresses:
            // a rewrite with lower in-memory totals keeps
            // the higher journaled absolutes.
            string dir5 = FreshDir("e");
            try
            {
                SeedSidecar(dir5, new JObject
                {
                    [BugMonitor.CurrentSessionId] =
                        new JObject
                        {
                            ["updatedUtc"] =
                                now.ToString("o"),
                            ["reasons"] = new JObject
                            {
                                ["breadcrumb_cap"] = 50
                            }
                        }
                });
                SeedOversizeDoc(dir5);
                BugMonitor.OverrideLogsDir = dir5;
                BugMonitor.PersistAuditSnapshot(
                    Snap("run-own-regress", now));
                JObject side5 = ReadJson(dir5, SidecarName);
                var own = side5 == null ? null
                    : (side5["sessions"] as JObject)[
                        BugMonitor.CurrentSessionId] as JObject;
                var ownReasons = own == null ? null
                    : own["reasons"] as JObject;
                check(ownReasons != null &&
                      BugMonitor.SafeInt(
                          ownReasons["breadcrumb_cap"],
                          -1) == 50 &&
                      BugMonitor.SafeInt(ownReasons[
                          "audit_snapshot_dropped"], -1) == 1,
                    "mon0237d27: own sidecar entry monotonic");
            }
            finally
            {
                try { Directory.Delete(dir5, true); }
                catch { }
            }

            // 6. Dual audit facet: audit report/snapshot
            // carry the unmerged drop-counter particle;
            // overall cannot read pass over unmerged loss.
            string dir6 = FreshDir("f");
            try
            {
                SeedSidecar(dir6, new JObject
                {
                    ["bbbbbbbbbbbbbbbb"] = new JObject
                    {
                        ["updatedUtc"] = now.ToString("o"),
                        ["reasons"] = new JObject
                        {
                            ["breadcrumb_cap"] = 4
                        }
                    }
                });
                BugMonitor.OverrideLogsDir = dir6;
                BugMonitorAudit.ResetForTests();
                var env = new EnvironmentInfo
                {
                    CurrentHost = "Excel",
                    OfficeVersionRaw = "16.0",
                    OfficePlatform = "x64",
                    WindowsBuild = 22631,
                    ExcelInstalled = true,
                    WordInstalled = true,
                    PowerPointInstalled = true,
                    DotNet48OrLater = true,
                    VstoRuntimePresent = true
                };
                BugMonitorAudit.RunProactiveAudit(env);
                JObject report = BugMonitorAudit.LastReport;
                var particle6 = report == null ? null
                    : report["dropCounterSidecar"] as JObject;
                check(particle6 != null &&
                      BugMonitor.SafeInt(
                          particle6["unmergedDropped"],
                          -1) >= 4 &&
                      BugMonitor.SafeString(
                          report["overall"]) != "pass",
                    "mon0237d27: audit facet unmerged drops, not pass");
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
