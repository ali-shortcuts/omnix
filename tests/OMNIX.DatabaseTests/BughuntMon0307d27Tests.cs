using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 03:07. Backlog: invalid-session
// counter rescue, oversized/unreadable main-doc watermark
// handling. Fresh: unknown-reason rescue, oversize sidecar
// salvage, sidecar schema naming, watermark-unknown honesty.
internal static class BughuntMon0307d27Tests
{
    private const string SidecarName =
        "omnix-bug-drop-counters.json";

    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0307d27" + tag + "-" +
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
        SeedSidecar(dir, sessions, 1, null);
    }

    private static void SeedSidecar(string dir, JObject sessions,
        int schema, string pad)
    {
        var side = new JObject
        {
            ["schema"] = schema,
            ["kind"] = "omnix-bug-drop-counters",
            ["sessions"] = sessions
        };
        if (pad != null) side["pad"] = pad;
        File.WriteAllText(Path.Combine(dir, SidecarName),
            side.ToString());
    }

    private static JObject Entry(DateTime now, JObject reasons)
    {
        return new JObject
        {
            ["updatedUtc"] = now.ToString("o"),
            ["reasons"] = reasons
        };
    }

    private static JObject AuditParticle()
    {
        MethodInfo m = typeof(BugMonitor).GetMethod(
            "DropCounterSidecarParticleForAudit",
            BindingFlags.NonPublic | BindingFlags.Static);
        return m.Invoke(null, null) as JObject;
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        DateTime now = DateTime.UtcNow;
        try
        {
            // 1. Oversized-but-readable main doc (17MB:
            // over the 16MB write cap, under the 32MB read
            // cap): watermarks must be seen, so an already
            // merged sidecar session is not unmerged again.
            string dir1 = FreshDir("a");
            try
            {
                // mon0337d27: baseline first -- in the
                // monitor shard this session's own unmerged
                // delta is nonzero, so unmerged==0 was
                // shard-order dependent.
                BugMonitor.OverrideLogsDir = dir1;
                int baseline = BugMonitor.SafeInt(
                    AuditParticle()["unmergedDropped"], 0);
                SeedSidecar(dir1, new JObject
                {
                    ["aaaaaaaaaaaaaaaa"] = Entry(now,
                        new JObject
                        { ["breadcrumb_cap"] = 5 })
                });
                File.WriteAllText(Path.Combine(dir1,
                    BugMonitor.FileName), new JObject
                {
                    ["schema"] = 1,
                    ["kind"] = "omnix-bug-monitor",
                    ["droppedEvents"] = 0,
                    ["droppedByReason"] = new JObject
                    { ["breadcrumb_cap"] = 5 },
                    ["dedupedEvents"] = 0,
                    ["events"] = new JArray(),
                    ["dropCounterSessions"] = new JObject
                    {
                        ["aaaaaaaaaaaaaaaa"] = Entry(now,
                            new JObject
                            { ["breadcrumb_cap"] = 5 })
                    },
                    ["pad"] = new string('x', 17 * 1024 * 1024)
                }.ToString());
                BugMonitor.OverrideLogsDir = dir1;
                JObject particle = AuditParticle();
                check(particle != null &&
                      BugMonitor.SafeInt(
                          particle["unmergedDropped"],
                          -1) == baseline &&
                      !BugMonitor.SafeBool(
                          particle["docWatermarksUnknown"]),
                    "mon0307d27: oversize doc watermarks seen");
            }
            finally
            {
                try { Directory.Delete(dir1, true); }
                catch { }
            }

            // 2. Schema-mismatch main doc will be
            // quarantined: its watermarks must not hide
            // unmerged sidecar drops, and the particle
            // names watermarks unknown.
            string dir2 = FreshDir("b");
            try
            {
                SeedSidecar(dir2, new JObject
                {
                    ["aaaaaaaaaaaaaaaa"] = Entry(now,
                        new JObject
                        { ["breadcrumb_cap"] = 5 })
                });
                File.WriteAllText(Path.Combine(dir2,
                    BugMonitor.FileName), new JObject
                {
                    ["schema"] = 99,
                    ["kind"] = "omnix-bug-monitor",
                    ["events"] = new JArray(),
                    ["dropCounterSessions"] = new JObject
                    {
                        ["aaaaaaaaaaaaaaaa"] = Entry(now,
                            new JObject
                            { ["breadcrumb_cap"] = 5 })
                    }
                }.ToString());
                BugMonitor.OverrideLogsDir = dir2;
                JObject particle = AuditParticle();
                check(particle != null &&
                      BugMonitor.SafeInt(
                          particle["unmergedDropped"],
                          -1) >= 5 &&
                      BugMonitor.SafeBool(
                          particle["docWatermarksUnknown"]),
                    "mon0307d27: schema-mismatch doc watermarks unknown");
            }
            finally
            {
                try { Directory.Delete(dir2, true); }
                catch { }
            }

            // 3. Invalid-session counters rescued: merged
            // exactly once, visible unmerged before merge.
            string dir3 = FreshDir("c");
            try
            {
                SeedSidecar(dir3, new JObject
                {
                    ["bad id!"] = Entry(now, new JObject
                    { ["breadcrumb_cap"] = 7 })
                });
                BugMonitor.OverrideLogsDir = dir3;
                // Particle before export: FlushPending may
                // fold+retire the invalid entry first.
                var particle = AuditParticle();
                JObject export = BugMonitor.BuildSendableReport();
                var reasons = export["droppedByReason"]
                    as JObject;
                check(reasons != null &&
                      BugMonitor.SafeInt(
                          reasons["breadcrumb_cap"], -1) == 7 &&
                      particle != null &&
                      BugMonitor.SafeInt(
                          particle["invalidSessions"], -1) >= 1 &&
                      BugMonitor.SafeInt(
                          particle["unmergedDropped"], -1) >= 7,
                    "mon0307d27: invalid session unmerged rescued");
                for (int i = 0; i < 2; i++)
                    BugMonitor.RecordStructured("warning",
                        "general", "invalid_rescue_" + i,
                        "failed", "probe", null, 0, null,
                        "Excel", "16.0", null, true);
                JObject doc = ReadJson(dir3, BugMonitor.FileName);
                check(doc != null &&
                      BugMonitor.SafeInt(doc["droppedByReason"]
                          ["breadcrumb_cap"], -1) == 7,
                    "mon0307d27: invalid session merged once");
            }
            finally
            {
                try { Directory.Delete(dir3, true); }
                catch { }
            }

            // 4. Unknown (future) reason counters rescued
            // under their own name, exactly once.
            string dir4 = FreshDir("d");
            try
            {
                SeedSidecar(dir4, new JObject
                {
                    ["cccccccccccccccc"] = Entry(now,
                        new JObject
                        {
                            ["future_cap"] = 6,
                            ["breadcrumb_cap"] = 1
                        })
                });
                BugMonitor.OverrideLogsDir = dir4;
                JObject export = BugMonitor.BuildSendableReport();
                var reasons = export["droppedByReason"]
                    as JObject;
                var particle = export["dropCounterSidecar"]
                    as JObject;
                check(reasons != null &&
                      BugMonitor.SafeInt(
                          reasons["future_cap"], -1) == 6 &&
                      particle != null &&
                      BugMonitor.SafeInt(particle[
                          "unknownReasonDropped"], -1) >= 6,
                    "mon0307d27: unknown reason unmerged rescued");
                for (int i = 0; i < 2; i++)
                    BugMonitor.RecordStructured("warning",
                        "general", "future_rescue_" + i,
                        "failed", "probe", null, 0, null,
                        "Excel", "16.0", null, true);
                JObject doc = ReadJson(dir4, BugMonitor.FileName);
                check(doc != null &&
                      BugMonitor.SafeInt(doc["droppedByReason"]
                          ["future_cap"], -1) == 6,
                    "mon0307d27: unknown reason merged once");
            }
            finally
            {
                try { Directory.Delete(dir4, true); }
                catch { }
            }

            // 5. Oversize-but-parseable sidecar salvaged,
            // named oversized, never unreadable/lost.
            string dir5 = FreshDir("e");
            try
            {
                SeedSidecar(dir5, new JObject
                {
                    ["dddddddddddddddd"] = Entry(now,
                        new JObject
                        { ["breadcrumb_cap"] = 4 })
                }, 1, new string('y', 300 * 1024));
                BugMonitor.OverrideLogsDir = dir5;
                // Particle before export: FlushPending may
                // rewrite the salvaged journal bounded.
                var particle = AuditParticle();
                check(particle != null &&
                      BugMonitor.SafeBool(particle["present"]) &&
                      !BugMonitor.SafeBool(
                          particle["unreadable"]) &&
                      BugMonitor.SafeBool(particle["oversized"]) &&
                      BugMonitor.SafeInt(
                          particle["unmergedDropped"], -1) >= 4,
                    "mon0307d27: oversize sidecar salvaged");
            }
            finally
            {
                try { Directory.Delete(dir5, true); }
                catch { }
            }

            // 6. Sidecar schema named in particle (a
            // future schema is not silently schema 1).
            string dir6 = FreshDir("f");
            try
            {
                SeedSidecar(dir6, new JObject
                {
                    ["eeeeeeeeeeeeeeee"] = Entry(now,
                        new JObject
                        { ["breadcrumb_cap"] = 2 })
                }, 99, null);
                BugMonitor.OverrideLogsDir = dir6;
                JObject particle = AuditParticle();
                check(particle != null &&
                      BugMonitor.SafeInt(
                          particle["schema"], -1) == 99,
                    "mon0307d27: sidecar schema named");
            }
            finally
            {
                try { Directory.Delete(dir6, true); }
                catch { }
            }

            // 7. Write path folds invalid sessions into
            // __pruned__ and retires the invalid entry,
            // counted as rescued.
            string dir7 = FreshDir("g");
            try
            {
                SeedSidecar(dir7, new JObject
                {
                    ["bad id!"] = Entry(now, new JObject
                    { ["breadcrumb_cap"] = 9 })
                });
                File.WriteAllText(Path.Combine(dir7,
                    BugMonitor.FileName), new JObject
                {
                    ["schema"] = 1,
                    ["kind"] = "omnix-bug-monitor",
                    ["droppedEvents"] = 0,
                    ["droppedByReason"] = new JObject(),
                    ["dedupedEvents"] = 0,
                    ["events"] = new JArray(),
                    ["pad"] = new string('x', 17 * 1024 * 1024)
                }.ToString());
                BugMonitor.OverrideLogsDir = dir7;
                BugMonitor.PersistAuditSnapshot(new JObject
                {
                    ["host"] = "Excel",
                    ["runId"] = "run-invalid-fold",
                    ["startedUtc"] = now.ToString("o"),
                    ["skippedAreas"] = new JArray(),
                    ["findingCount"] = 0,
                    ["truncated"] = false,
                    ["findings"] = new JArray()
                });
                JObject side = ReadJson(dir7, SidecarName);
                var sessions = side == null ? null
                    : side["sessions"] as JObject;
                var agg = sessions == null ? null
                    : sessions["__pruned__"] as JObject;
                var aggReasons = agg == null ? null
                    : agg["reasons"] as JObject;
                JObject doc = ReadJson(dir7, BugMonitor.FileName);
                int docCrumb = doc == null ||
                        doc["droppedByReason"] == null ? 0
                    : BugMonitor.SafeInt(
                        doc["droppedByReason"]
                            ["breadcrumb_cap"], 0);
                check(sessions != null &&
                      sessions["bad id!"] == null &&
                      BugMonitor.SafeInt(side[
                          "invalidSessionsRescued"], -1) >= 1 &&
                      ((aggReasons != null &&
                        BugMonitor.SafeInt(aggReasons[
                            "breadcrumb_cap"], -1) == 9) ||
                       docCrumb == 9),
                    "mon0307d27: invalid folded+retired on write");
            }
            finally
            {
                try { Directory.Delete(dir7, true); }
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
