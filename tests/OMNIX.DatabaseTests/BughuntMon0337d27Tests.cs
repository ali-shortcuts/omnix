using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-27 03:37. Backlog: unknown-reason
// headline decision, malformed invalid entry rescue.
// Fresh: invalid-token reason rescue under a reserved
// name, malformed watermark rescue, own-session journal
// excess/unknown visibility, merged-unknown audit naming,
// write-path normalization of malformed entries.
internal static class BughuntMon0337d27Tests
{
    private const string SidecarName =
        "omnix-bug-drop-counters.json";

    private static string FreshDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon0337d27" + tag + "-" +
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

    private static void SeedDoc(string dir, JObject doc)
    {
        doc["schema"] = 1;
        doc["kind"] = "omnix-bug-monitor";
        if (doc["events"] == null) doc["events"] = new JArray();
        File.WriteAllText(Path.Combine(dir,
            BugMonitor.FileName), doc.ToString());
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

    private static void Record(string tag)
    {
        BugMonitor.RecordStructured("warning", "general",
            tag, "failed", "probe", null, 0, null,
            "Excel", "16.0", null, true);
    }

    public static void Run(Action<bool, string> check)
    {
        string prevDir = BugMonitor.OverrideLogsDir;
        DateTime now = DateTime.UtcNow;
        try
        {
            // 1. Backlog headline decision: unknown
            // (future) reasons count in droppedEvents;
            // trim subsets (event/byte/critical) and
            // deduped_repeat do not double-count.
            string dir1 = FreshDir("a");
            try
            {
                SeedDoc(dir1, new JObject
                {
                    ["droppedEvents"] = 5,
                    ["dedupedEvents"] = 4,
                    ["droppedByReason"] = new JObject
                    {
                        ["event_cap"] = 3,
                        ["byte_cap"] = 2,
                        ["critical_evicted"] = 1,
                        ["deduped_repeat"] = 4,
                        ["breadcrumb_cap"] = 1,
                        ["future_cap"] = 6
                    }
                });
                BugMonitor.OverrideLogsDir = dir1;
                JObject export = BugMonitor
                    .BuildSendableReport();
                var reasons = export["droppedByReason"]
                    as JObject;
                long expected = 5;
                if (reasons != null)
                    foreach (JProperty prop in
                             reasons.Properties())
                        if (prop.Name != "event_cap" &&
                            prop.Name != "byte_cap" &&
                            prop.Name != "critical_evicted" &&
                            prop.Name != "deduped_repeat")
                            expected += Math.Max(0,
                                BugMonitor.SafeInt(
                                    prop.Value, 0));
                check(reasons != null &&
                      BugMonitor.SafeInt(
                          reasons["future_cap"], -1) == 6 &&
                      BugMonitor.SafeInt(
                          export["droppedEvents"], -1) ==
                          expected && expected >= 12,
                    "mon0337d27: unknown reason in headline");
            }
            finally
            {
                try { Directory.Delete(dir1, true); }
                catch { }
            }

            // 2. Backlog malformed entry rescue: counters
            // at entry top level (no reasons object) merge
            // exactly once and stay named invalid until
            // normalized.
            string dir2 = FreshDir("b");
            try
            {
                SeedSidecar(dir2, new JObject
                {
                    ["aaaaaaaaaaaaaaaa"] = new JObject
                    {
                        ["updatedUtc"] = now.ToString("o"),
                        ["breadcrumb_cap"] = 7,
                        ["future_cap"] = 2
                    }
                });
                BugMonitor.OverrideLogsDir = dir2;
                var particle = AuditParticle();
                JObject export = BugMonitor
                    .BuildSendableReport();
                var reasons = export["droppedByReason"]
                    as JObject;
                check(particle != null &&
                      BugMonitor.SafeInt(
                          particle["invalidSessions"], -1) >= 1 &&
                      BugMonitor.SafeInt(
                          particle["unmergedDropped"], -1) >= 9 &&
                      reasons != null &&
                      BugMonitor.SafeInt(
                          reasons["breadcrumb_cap"], -1) >= 7 &&
                      BugMonitor.SafeInt(
                          reasons["future_cap"], -1) == 2,
                    "mon0337d27: malformed top-level rescued");
                Record("malformed_top_1");
                Record("malformed_top_2");
                JObject doc = ReadJson(dir2,
                    BugMonitor.FileName);
                check(doc != null &&
                      BugMonitor.SafeInt(doc["droppedByReason"]
                          ["future_cap"], -1) == 2,
                    "mon0337d27: malformed merged once");
            }
            finally
            {
                try { Directory.Delete(dir2, true); }
                catch { }
            }

            // 3. Malformed reasons shapes: array of
            // {reason,count}/{name,value:{count}} and
            // value-object counters rescue exactly once.
            string dir3 = FreshDir("c");
            try
            {
                SeedSidecar(dir3, new JObject
                {
                    ["bbbbbbbbbbbbbbbb"] = new JObject
                    {
                        ["updatedUtc"] = now.ToString("o"),
                        ["reasons"] = new JArray
                        {
                            new JObject
                            {
                                ["reason"] = "breadcrumb_cap",
                                ["count"] = 3
                            },
                            new JObject
                            {
                                ["name"] =
                                    "deferred_info_cap",
                                ["value"] = new JObject
                                { ["count"] = 4 }
                            }
                        }
                    },
                    ["cccccccccccccccc"] = Entry(now,
                        new JObject
                        {
                            ["pending_batch_cap"] =
                                new JObject { ["count"] = 5 }
                        })
                });
                BugMonitor.OverrideLogsDir = dir3;
                JObject export = BugMonitor
                    .BuildSendableReport();
                var reasons = export["droppedByReason"]
                    as JObject;
                check(reasons != null &&
                      BugMonitor.SafeInt(
                          reasons["breadcrumb_cap"], -1) >= 3 &&
                      BugMonitor.SafeInt(
                          reasons["deferred_info_cap"], -1) >= 4 &&
                      BugMonitor.SafeInt(
                          reasons["pending_batch_cap"], -1) >= 5,
                    "mon0337d27: malformed reasons shapes rescued");
                Record("malformed_shape_1");
                Record("malformed_shape_2");
                JObject doc = ReadJson(dir3,
                    BugMonitor.FileName);
                check(doc != null &&
                      BugMonitor.SafeInt(doc["droppedByReason"]
                          ["pending_batch_cap"], -1) == 5,
                    "mon0337d27: malformed shapes merged once");
            }
            finally
            {
                try { Directory.Delete(dir3, true); }
                catch { }
            }

            // 4. Invalid-token reason name: amount rescued
            // under reserved invalid_reason_name, the raw
            // name never exported, merged exactly once.
            string dir4 = FreshDir("d");
            try
            {
                SeedSidecar(dir4, new JObject
                {
                    ["dddddddddddddddd"] = Entry(now,
                        new JObject
                        {
                            ["bad reason!"] = 8,
                            ["breadcrumb_cap"] = 1
                        })
                });
                BugMonitor.OverrideLogsDir = dir4;
                var particle = AuditParticle();
                JObject export = BugMonitor
                    .BuildSendableReport();
                var reasons = export["droppedByReason"]
                    as JObject;
                check(particle != null &&
                      BugMonitor.SafeInt(
                          particle["unmergedDropped"], -1) >= 9 &&
                      BugMonitor.SafeInt(particle[
                          "invalidReasonDropped"], -1) >= 8 &&
                      reasons != null &&
                      BugMonitor.SafeInt(reasons[
                          "invalid_reason_name"], -1) == 8 &&
                      export.ToString().IndexOf(
                          "bad reason",
                          StringComparison.Ordinal) < 0,
                    "mon0337d27: invalid-token reason rescued");
                Record("invalid_token_1");
                Record("invalid_token_2");
                JObject doc = ReadJson(dir4,
                    BugMonitor.FileName);
                check(doc != null &&
                      BugMonitor.SafeInt(doc["droppedByReason"]
                          ["invalid_reason_name"], -1) == 8 &&
                      doc.ToString().IndexOf("bad reason",
                          StringComparison.Ordinal) < 0,
                    "mon0337d27: invalid-token merged once");
            }
            finally
            {
                try { Directory.Delete(dir4, true); }
                catch { }
            }

            // 5. Malformed watermark entry (top-level
            // counters) still watermarks: no double merge.
            string dir5 = FreshDir("e");
            try
            {
                SeedSidecar(dir5, new JObject
                {
                    ["eeeeeeeeeeeeeeee"] = Entry(now,
                        new JObject
                        { ["breadcrumb_cap"] = 5 })
                });
                SeedDoc(dir5, new JObject
                {
                    ["droppedEvents"] = 0,
                    ["dedupedEvents"] = 0,
                    ["droppedByReason"] = new JObject
                    { ["breadcrumb_cap"] = 5 },
                    ["dropCounterSessions"] = new JObject
                    {
                        ["eeeeeeeeeeeeeeee"] = new JObject
                        {
                            ["updatedUtc"] =
                                now.ToString("o"),
                            ["breadcrumb_cap"] = 5
                        }
                    }
                });
                BugMonitor.OverrideLogsDir = dir5;
                JObject export = BugMonitor
                    .BuildSendableReport();
                var reasons = export["droppedByReason"]
                    as JObject;
                check(reasons != null &&
                      BugMonitor.SafeInt(
                          reasons["breadcrumb_cap"], -1) == 5,
                    "mon0337d27: malformed watermark seen");
            }
            finally
            {
                try { Directory.Delete(dir5, true); }
                catch { }
            }

            // 6. Own-session journal excess + unknown
            // reason: visible in export, preserved on
            // sidecar rewrite, merged exactly once.
            string dir6 = FreshDir("f");
            try
            {
                SeedSidecar(dir6, new JObject
                {
                    [BugMonitor.CurrentSessionId] =
                        Entry(now, new JObject
                        {
                            ["breadcrumb_cap"] = 50,
                            ["future_cap"] = 6
                        })
                });
                BugMonitor.OverrideLogsDir = dir6;
                JObject export = BugMonitor
                    .BuildSendableReport();
                var reasons = export["droppedByReason"]
                    as JObject;
                BugMonitor.FlushPending();
                JObject side = ReadJson(dir6, SidecarName);
                var own = side == null ? null
                    : (side["sessions"] as JObject) == null
                        ? null
                        : (side["sessions"] as JObject)[
                            BugMonitor.CurrentSessionId]
                            as JObject;
                var ownReasons = own == null ? null
                    : own["reasons"] as JObject;
                check(reasons != null &&
                      BugMonitor.SafeInt(
                          reasons["breadcrumb_cap"], -1) >= 50 &&
                      BugMonitor.SafeInt(
                          reasons["future_cap"], -1) == 6 &&
                      ownReasons != null &&
                      BugMonitor.SafeInt(
                          ownReasons["future_cap"], -1) == 6 &&
                      BugMonitor.SafeInt(
                          ownReasons["breadcrumb_cap"],
                          -1) >= 50,
                    "mon0337d27: own journal excess visible+kept");
                Record("own_excess_1");
                Record("own_excess_2");
                JObject doc = ReadJson(dir6,
                    BugMonitor.FileName);
                check(doc != null &&
                      BugMonitor.SafeInt(doc["droppedByReason"]
                          ["future_cap"], -1) == 6,
                    "mon0337d27: own unknown merged once");
            }
            finally
            {
                try { Directory.Delete(dir6, true); }
                catch { }
            }

            // 7. Write path normalizes a malformed valid
            // entry to canonical form, counted rescued.
            string dir7 = FreshDir("g");
            try
            {
                SeedSidecar(dir7, new JObject
                {
                    ["ffffffffffffffff"] = new JObject
                    {
                        ["updatedUtc"] = now.ToString("o"),
                        ["breadcrumb_cap"] = 9
                    }
                });
                BugMonitor.OverrideLogsDir = dir7;
                BugMonitor.FlushPending();
                JObject side = ReadJson(dir7, SidecarName);
                var entry = side == null ? null
                    : (side["sessions"] as JObject) == null
                        ? null
                        : (side["sessions"] as JObject)[
                            "ffffffffffffffff"] as JObject;
                var entryReasons = entry == null ? null
                    : entry["reasons"] as JObject;
                check(entryReasons != null &&
                      BugMonitor.SafeInt(
                          entryReasons["breadcrumb_cap"],
                          -1) == 9 &&
                      BugMonitor.SafeInt(side[
                          "malformedSessionsRescued"],
                          -1) >= 1,
                    "mon0337d27: malformed normalized on write");
            }
            finally
            {
                try { Directory.Delete(dir7, true); }
                catch { }
            }

            // 8. Merged unknown reason still named for the
            // audit (unmerged 0 is not "understood").
            string dir8 = FreshDir("h");
            try
            {
                SeedSidecar(dir8, new JObject
                {
                    ["1111111111111111"] = Entry(now,
                        new JObject { ["future_cap"] = 6 })
                });
                SeedDoc(dir8, new JObject
                {
                    ["droppedEvents"] = 0,
                    ["dedupedEvents"] = 0,
                    ["droppedByReason"] = new JObject
                    { ["future_cap"] = 6 },
                    ["dropCounterSessions"] = new JObject
                    {
                        ["1111111111111111"] = Entry(now,
                            new JObject
                            { ["future_cap"] = 6 })
                    }
                });
                BugMonitor.OverrideLogsDir = dir8;
                var particle = AuditParticle();
                check(particle != null &&
                      BugMonitor.SafeInt(particle[
                          "unknownReasonSessions"], -1) >= 1 &&
                      BugMonitor.SafeInt(particle[
                          "unknownReasonDropped"], -1) == 0,
                    "mon0337d27: merged unknown named for audit");
            }
            finally
            {
                try { Directory.Delete(dir8, true); }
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
