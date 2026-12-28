using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Monitor-lane bug hunt 2026-12-24 11:07 Kabul (mon1107b: the
// 2026-12-23 mon1107 lane already owns BughuntMon1107Tests).
internal static class BughuntMon1107bTests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1107-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        Logger.OverrideBaseDir = dir;
        return dir;
    }

    private static void Cleanup(string dir)
    {
        BugMonitor.OverrideLogsDir = null;
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        Logger.OverrideBaseDir = null;
        try { Directory.Delete(dir, true); } catch { }
    }

    public static void Run(Action<bool, string> check)
    {
        ChangeJournalCrossProcess(check);
        LogWriterMutexTimeout(check);
        SafeDetailTrimFlagged(check);
        PhaseTransitions(check);
        DualRotationSeen(check);
        DualHugeTailLine(check);
        DualSegmentHoleAndBoundary(check);
        DeferredAllowanceBounded(check);
        LegacyAllowanceUnits(check);
        InFlightPending(check);
        DualBoundaryAsymmetry(check);
        DualLegacyEraAndOverflow(check);
        DualPendingAllowanceAndTorn(check);
        DualMismatchSingleAndForeignInflight(check);
    }

    private static void HoldMutex(string name,
        System.Threading.ManualResetEventSlim held,
        System.Threading.ManualResetEventSlim release)
    {
        var holder = new System.Threading.Thread(
            (System.Threading.ThreadStart)delegate
            {
                using (var mutex =
                    new System.Threading.Mutex(false, name))
                {
                    mutex.WaitOne();
                    held.Set();
                    release.Wait(30000);
                    mutex.ReleaseMutex();
                }
            });
        holder.IsBackground = true;
        holder.Start();
        held.Wait(5000);
    }

    private static JournalEntry Entry(string id)
    {
        return new JournalEntry
        {
            Id = id, TimestampUtc = DateTime.UtcNow,
            Host = "Excel", ToolName = "write_to_cell",
            Title = "t", State = JournalState.PendingReview,
            Snapshot = new JournalSnapshot()
        };
    }

    private static void ChangeJournalCrossProcess(
        Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1107-journal-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "changes.dat");
            var store = new ChangeJournalStore(path);
            check(store.Append(Entry("a")),
                "mon1107 journal: first append succeeds");
            string before = File.ReadAllText(path);
            var held = new System.Threading
                .ManualResetEventSlim();
            var release = new System.Threading
                .ManualResetEventSlim();
            HoldMutex(ChangeJournalStore.MutexNameFor(path),
                held, release);
            // Another host holds the journal: append must fail
            // honestly, never save unlocked over its update.
            check(!store.Append(Entry("b")) &&
                    File.ReadAllText(path) == before,
                "mon1107 journal: mutex timeout no unlocked save");
            release.Set();
            System.Threading.Thread.Sleep(200);
            check(store.Append(Entry("b")) &&
                    store.Load().Count == 2,
                "mon1107 journal: append after release kept both");
            // Retried append of same id upserts, not duplicates.
            check(store.Append(Entry("b")) &&
                    store.Load().Count == 2,
                "mon1107 journal: duplicate id upserted");
            // Stale quarantine flag: corrupt seen, then another
            // host repairs the file; next append must not
            // quarantine the healthy history.
            File.WriteAllText(path, "{corrupt!!!");
            store.Load();
            var repair = new ChangeJournalStore(
                Path.Combine(dir, "repair.dat"));
            repair.Append(Entry("kept"));
            File.Copy(Path.Combine(dir, "repair.dat"), path,
                true);
            check(store.Append(Entry("c")) &&
                    Directory.GetFiles(dir,
                        "changes.dat.corrupt-*").Length == 0 &&
                    store.Load().Count == 2,
                "mon1107 journal: repaired file not quarantined");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void LogWriterMutexTimeout(
        Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1107-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "probe.log");
            check(LogFileWriter.TryAppend(path, "first\n"),
                "mon1107 logwriter: first append succeeds");
            int droppedBefore = LogFileWriter.DroppedLineCount;
            var held = new System.Threading
                .ManualResetEventSlim();
            var release = new System.Threading
                .ManualResetEventSlim();
            HoldMutex(LogFileWriter.MutexNameForDir(dir),
                held, release);
            check(!LogFileWriter.TryAppend(path, "second\n") &&
                    File.ReadAllText(path) == "first\n" &&
                    LogFileWriter.DroppedLineCount ==
                        droppedBefore + 1,
                "mon1107 logwriter: timeout drops counted, " +
                "no unlocked append");
            release.Set();
            System.Threading.Thread.Sleep(200);
            check(LogFileWriter.TryAppend(path, "second\n") &&
                    File.ReadAllText(path) == "first\nsecond\n",
                "mon1107 logwriter: append after release once");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void SafeDetailTrimFlagged(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            RuntimeDiagnosticJournal.Event("probe", null,
                "failed", null, null,
                new string('a', 2000) + ";rootCause=tail");
            RuntimeDiagnosticJournal.Event("probe", null,
                "failed", null, null, "short detail");
            string text = File.ReadAllText(Path.Combine(dir, "logs",
                "runtime-events.jsonl"));
            var details = text.Split('\n')
                .Where(l => l.Trim().Length > 0)
                .Select(l => (string)JObject.Parse(l)["detail"])
                .ToList();
            check(details.Count >= 2 &&
                    details[0].Length <= 900 &&
                    details[0].Contains("detailTruncated=true") &&
                    details[0].Contains("detailOriginalChars="),
                "mon1107 safedetail: trim flagged with length");
            check(details[1] == "short detail",
                "mon1107 safedetail: short detail unmarked");
            // Shrinkable filler: window cap hides the tail even
            // though redacted result is under the cap.
            RuntimeDiagnosticJournal.Event("probe", null,
                "failed", null, null,
                "cookie: " + new string('x', 300000) +
                ";rootCause=tail");
            text = File.ReadAllText(Path.Combine(dir, "logs",
                "runtime-events.jsonl"));
            check(text.Contains("detailTruncated=true"),
                "mon1107 safedetail: window overflow flagged");
        }
        finally { Cleanup(dir); }
    }

    private static void PhaseTransitions(
        Action<bool, string> check)
    {
        // ToolExecutor is not in the test assembly; assert the
        // central EmitActivity transition wiring at source and
        // the tracker semantics it relies on.
        string root = FindRoot();
        string executor = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Tools/ToolExecutor.cs"));
        check(executor.Contains("TrackerPhaseFor(phase)") &&
                executor.Contains(
                    "PhaseTracker.Transition(trackerPhase)") &&
                executor.Contains(
                    "case \"apply\": case \"repair\":") &&
                executor.Contains(
                    "EmitActivity(label, \"stage_execution\")"),
            "mon1107 phase: stage/repair transition wired");
        check(executor.Contains("case \"complete\":") &&
                executor.Contains("return null;"),
            "mon1107 phase: per-tool terminal/unknown skipped");
        var tracker = new OMNIX.Core.Agent
            .RequestPhaseTracker();
        tracker.Transition("plan_compile");
        tracker.Transition("stage_execution");
        check(tracker.Phase == "stage_execution" &&
                OMNIX.Core.Agent.RequestPhaseTracker
                    .WaitingFor(tracker.Phase) == "office_write",
            "mon1107 phase: stage wait attribution");
        string gateway = File.ReadAllText(Path.Combine(
            root, "src/OMNIX.Core/AiGateway/AiGateway.cs"));
        check(gateway.Contains(
                "ReportRequestPhase(\"streaming\""),
            "mon1107 phase: streaming transition wired");
        string controller = File.ReadAllText(Path.Combine(
            root, "src/OMNIX.Core/Ui/WorkspaceController.cs"));
        int successAt = controller.IndexOf(
            "terminalPhase = _toolExecutor.Execution.Required",
            StringComparison.Ordinal);
        int flushAt = successAt < 0 ? -1
            : controller.IndexOf("flushDeltas();", successAt,
                StringComparison.Ordinal);
        check(controller.Contains(
                "string terminalPhase = null;") &&
                successAt >= 0 && flushAt > successAt &&
                controller.Contains(
                    "if (terminalPhase == null) " +
                    "terminalPhase = \"cancelled\";"),
            "mon1107 phase: dispose-after-success not failed");
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain
            .BaseDirectory);
        while (dir != null &&
            !File.Exists(Path.Combine(dir.FullName,
                "OMNIX.sln")))
            dir = dir.Parent;
        return dir == null ? "." : dir.FullName;
    }

    private static JObject Ev(string id, string ts = null,
        string severity = "error")
    {
        return new JObject
        {
            ["id"] = id,
            ["sessionId"] = "0123456789abcdef",
            ["seq"] = 1,
            ["tsUtc"] = ts ?? DateTime.UtcNow.ToString(
                "yyyy-MM-ddTHH:mm:ss.fffZ"),
            ["severity"] = severity,
            ["category"] = "test",
            ["operation"] = "probe_op",
            ["status"] = "failed",
            ["outcome"] = "failure",
            ["fingerprint"] = "fp-" + id,
            ["host"] = "Excel",
            ["traceId"] = "no-trace"
        };
    }

    private static void DualRotationSeen(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            DualMonitor.Record(Ev("rot-a"));
            string second = DualMonitor.SecondPath;
            // Another host rotates: history moves to .1, new
            // current starts empty (shrink).
            File.Move(second, second + ".1");
            File.WriteAllText(second, "");
            DualMonitor.Record(Ev("rot-a"));
            check(File.ReadAllText(second).Length == 0,
                "mon1107 dual: rotation keeps seen ids");
            DualMonitor.Record(Ev("rot-b"));
            string[] lines = File.ReadAllLines(second);
            check(lines.Length == 1 &&
                    (long)JObject.Parse(lines[0])["dualSeq"] == 2,
                "mon1107 dual: chain continues after rotation");
        }
        finally { Cleanup(dir); }
    }

    private static void DualHugeTailLine(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            DualMonitor.Record(Ev("huge-a"));
            string second = DualMonitor.SecondPath;
            var huge = new JObject
            {
                ["dualSeq"] = 7, ["id"] = "huge-foreign",
                ["hash"] = "abc123",
                ["pad"] = new string('p', 300000)
            };
            File.AppendAllText(second,
                huge.ToString(Newtonsoft.Json.Formatting.None) +
                "\n");
            DualMonitor.Record(Ev("huge-b"));
            string[] lines = File.ReadAllLines(second);
            var last = JObject.Parse(lines[lines.Length - 1]);
            check((string)last["id"] == "huge-b" &&
                    (long)last["dualSeq"] == 8 &&
                    (string)last["prevHash"] == "abc123",
                "mon1107 dual: >256KB tail line adopted");
        }
        finally { Cleanup(dir); }
    }

    private static string FillerLine(long seq, string ts)
    {
        return new JObject
        {
            ["dualSeq"] = seq, ["id"] = "filler-" + seq,
            ["sessionId"] = "0123456789abcdef", ["seq"] = 1,
            ["tsUtc"] = ts, ["severity"] = "error",
            ["category"] = "test", ["operation"] = "probe_op",
            ["status"] = "failed", ["outcome"] = "failure",
            ["fingerprint"] = "fp-filler-" + seq,
            ["host"] = "Excel", ["traceId"] = "no-trace",
            ["prevHash"] = "", ["hash"] = "h" + seq,
            ["pad"] = new string('p', 900)
        }.ToString(Newtonsoft.Json.Formatting.None);
    }

    private static void DualSegmentHoleAndBoundary(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            // Rotated segment between 4MB and 5MB: fully read,
            // its head record is not "only in primary".
            string ts = "2026-12-24T00:00:00.000Z";
            string second = DualMonitor.SecondPath;
            using (var writer = new StreamWriter(second + ".1"))
            {
                var head = Ev("hole-ev", ts);
                head["dualSeq"] = 1;
                head["prevHash"] = "";
                head["hash"] = "h1";
                writer.WriteLine(head.ToString(
                    Newtonsoft.Json.Formatting.None));
                long seq = 2;
                while (new FileInfo(second + ".1").Length <
                        4500000)
                {
                    writer.WriteLine(FillerLine(seq++, ts));
                    if (seq % 500 == 0) writer.Flush();
                }
            }
            var primary = new JArray { Ev("hole-ev", ts) };
            var dual = DualMonitor.CompareAndExport(primary);
            var comparison = (JObject)dual["comparison"];
            check(!(bool)dual["windowTruncated"] &&
                    (int)comparison["onlyInPrimaryCount"] == 0,
                "mon1107 dual: 4-5MB segment read whole");
        }
        finally { Cleanup(dir); }

        dir = FreshDir();
        try
        {
            // Foreign oversized segment: unread-head hole upper
            // boundary is inclusive at the first read ts.
            string headTs = "2026-12-24T00:00:00.000Z";
            string readTs = "2026-12-24T01:00:00.000Z";
            string second = DualMonitor.SecondPath;
            using (var writer = new StreamWriter(second + ".1"))
            {
                writer.WriteLine(FillerLine(1, headTs));
                long seq = 2;
                while (new FileInfo(second + ".1").Length <
                        6200000)
                {
                    writer.WriteLine(FillerLine(seq++, readTs));
                    if (seq % 500 == 0) writer.Flush();
                }
            }
            var primary = new JArray { Ev("boundary-ev", readTs) };
            var dual = DualMonitor.CompareAndExport(primary);
            var comparison = (JObject)dual["comparison"];
            check((bool)dual["windowTruncated"] &&
                    (int)comparison["onlyInPrimaryCount"] == 0,
                "mon1107 dual: hole boundary ts inclusive");
        }
        finally { Cleanup(dir); }
    }

    private static void DeferredAllowanceBounded(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string second = DualMonitor.SecondPath;
            var rec = Ev("info-new",
                "2026-12-24T02:00:00.000Z", "info");
            rec["dualSeq"] = 1;
            rec["prevHash"] = "";
            rec["hash"] = "h1";
            File.WriteAllText(second, rec.ToString(
                Newtonsoft.Json.Formatting.None) + "\n");
            var allowance = new DualMonitor.EvictionAllowance
            {
                DeferredInfo = 1,
                DeferredInfoLastTs =
                    "2026-12-24T01:00:00.000Z"
            };
            List<JObject> ignored;
            var dual = DualMonitor.CompareAndExport(
                new JArray(), allowance, out ignored);
            check((int)((JObject)dual["comparison"])
                    ["onlyInSecondCount"] == 1,
                "mon1107 dual: deferred excuse ts-bounded");
            rec["tsUtc"] = "2026-12-24T00:30:00.000Z";
            File.WriteAllText(second, rec.ToString(
                Newtonsoft.Json.Formatting.None) + "\n");
            dual = DualMonitor.CompareAndExport(
                new JArray(), allowance, out ignored);
            check((int)((JObject)dual["comparison"])
                    ["onlyInSecondCount"] == 0,
                "mon1107 dual: deferred drop within bound excused");
            // Same instant, different format (no ms): ordinal
            // compare ordered it after the bound and refused.
            var infoAllowance =
                new DualMonitor.EvictionAllowance
                {
                    Info = 1,
                    InfoLastTs = "2026-12-24T00:30:00Z"
                };
            dual = DualMonitor.CompareAndExport(
                new JArray(), infoAllowance, out ignored);
            check((int)((JObject)dual["comparison"])
                    ["onlyInSecondCount"] == 0,
                "mon1107 dual: boundary ts format-equal excused");
        }
        finally { Cleanup(dir); }
    }

    private static void LegacyAllowanceUnits(
        Action<bool, string> check)
    {
        var doc = new JObject
        {
            ["droppedByReason"] = new JObject
            {
                ["event_cap"] = 10
            },
            ["trimEvictedBySeverity"] = new JObject
            {
                ["warning"] = new JObject
                {
                    ["count"] = 50,
                    ["events"] = 3,
                    ["lastTsUtc"] =
                        "2026-12-24T00:00:00.000Z"
                }
            },
            ["events"] = new JArray()
        };
        var allowance = BugMonitor.BuildEvictionAllowance(doc);
        check(allowance.Warning == 50 &&
                allowance.Legacy == 7,
            "mon1107 dual: legacy pool event-units (" +
            allowance.Legacy + ")");
    }

    private static void InFlightPending(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            var flags = System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static;
            var inFlight = (Dictionary<string, int>)
                typeof(BugMonitor).GetField("InFlightIds", flags)
                    .GetValue(null);
            lock (typeof(BugMonitor).GetField("Gate", flags)
                    .GetValue(null))
                inFlight["inflight-1"] = 1;
            check(BugMonitor.IsPendingEventId("inflight-1"),
                "mon1107 dual: in-flight persist is pending");
            lock (typeof(BugMonitor).GetField("Gate", flags)
                    .GetValue(null))
                inFlight.Remove("inflight-1");
            check(!BugMonitor.IsPendingEventId("inflight-1"),
                "mon1107 dual: completed persist not pending");
        }
        finally { Cleanup(dir); }
    }

    private static string Sha(string text)
    {
        using (var sha = System.Security.Cryptography
            .SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(
                System.Text.Encoding.UTF8.GetBytes(text));
            return string.Concat(hash.Select(
                b => b.ToString("x2")));
        }
    }

    private static void DualBoundaryAsymmetry(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string ts = "2026-12-24T00:00:00.000Z";
            DualMonitor.Record(Ev("bound-a", ts));
            var primary = new JArray
            {
                Ev("bound-a", ts), Ev("bound-b", ts)
            };
            var dual = DualMonitor.CompareAndExport(primary);
            check((int)((JObject)dual["comparison"])
                    ["onlyInPrimaryCount"] == 1,
                "mon1107 dual: boundary-ms loss not scoped out");
        }
        finally { Cleanup(dir); }
    }

    private static void DualLegacyEraAndOverflow(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string ts = "2026-12-24T00:00:00.000Z";
            DualMonitor.Record(Ev("era-a", ts));
            string second = DualMonitor.SecondPath;
            var first = JObject.Parse(
                File.ReadAllLines(second)[0]);
            // Legacy-hash record AFTER a canonical one, with
            // dualSeq renumbered: era-gated chain break.
            var legacy = Ev("era-b", ts);
            legacy["dualSeq"] = 9;
            string prev = (string)first["hash"];
            string legacyCanonical = string.Join("|", new[]
            {
                "era-b", "0123456789abcdef", "1", ts, "error",
                "test", "probe_op", "failed", "failure",
                "fp-era-b", "Excel", "no-trace"
            });
            legacy["prevHash"] = prev;
            legacy["hash"] = Sha(prev + "|" + legacyCanonical);
            File.AppendAllText(second, legacy.ToString(
                Newtonsoft.Json.Formatting.None) + "\n");
            var primary = new JArray
            {
                Ev("era-a", ts), Ev("era-b", ts)
            };
            var dual = DualMonitor.CompareAndExport(primary);
            check((int)((JObject)dual["comparison"])
                    ["hashChainBreaks"] >= 1,
                "mon1107 dual: legacy hash after canonical breaks");
            // Overflow credit must match the exact id.
            var flags = System.Reflection.BindingFlags
                .NonPublic |
                System.Reflection.BindingFlags.Static;
            typeof(DualMonitor).GetField("_droppedOverflow",
                flags).SetValue(null, 1);
            typeof(DualMonitor).GetField("_unrecoveredDrops",
                flags).SetValue(null, 1);
            DualMonitor.Record(Ev("ordinary-new"));
            check(DualMonitor.UnrecoveredDroppedThisSession
                    == 1,
                "mon1107 dual: overflow not credited to any id");
            // Oversized dual line dropped honestly, not
            // truncated-and-counted-recorded.
            int droppedBefore =
                DualMonitor.DroppedThisSession;
            var huge = Ev("huge-op");
            huge["operation"] = new string('o', 300000);
            DualMonitor.Record(huge);
            check(DualMonitor.DroppedThisSession ==
                    droppedBefore + 1 &&
                !File.ReadAllText(second).Contains("huge-op"),
                "mon1107 dual: oversized line dropped counted");
        }
        finally { Cleanup(dir); }
    }

    private static void DualPendingAllowanceAndTorn(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string ts = "2026-12-24T00:00:00.000Z";
            DualMonitor.Record(Ev("pend-a", ts));
            var allowance =
                new DualMonitor.EvictionAllowance
                {
                    PendingError = 1,
                    PendingErrorLastTs =
                        "2026-12-24T01:00:00.000Z"
                };
            List<JObject> ignored;
            var dual = DualMonitor.CompareAndExport(
                new JArray(), allowance, out ignored);
            check((int)((JObject)dual["comparison"])
                    ["onlyInSecondCount"] == 0,
                "mon1107 dual: pending-batch drop excused");
            var doc = new JObject
            {
                ["droppedByReason"] = new JObject
                {
                    ["pending_batch_cap"] = 2
                },
                ["events"] = new JArray { Ev("x", ts) }
            };
            var built = BugMonitor.BuildEvictionAllowance(doc);
            check(built.PendingAny == 2 &&
                    built.PendingAnyLastTs == ts,
                "mon1107 dual: pre-ledger pending pool bounded");
        }
        finally { Cleanup(dir); }

        dir = FreshDir();
        try
        {
            string ts = "2026-12-24T00:00:00.000Z";
            DualMonitor.Record(Ev("torn-a", ts));
            string second = DualMonitor.SecondPath;
            var first = JObject.Parse(
                File.ReadAllLines(second)[0]);
            File.AppendAllText(second, "{partial-record\n");
            var after = Ev("torn-b", ts);
            after["dualSeq"] = 2;
            after["prevHash"] = "not-the-predecessor";
            after["hash"] = "deadbeef";
            File.AppendAllText(second, after.ToString(
                Newtonsoft.Json.Formatting.None) + "\n");
            var dual = DualMonitor.CompareAndExport(
                new JArray { Ev("torn-a", ts) });
            check((int)((JObject)dual["comparison"])
                    ["malformedSecondLines"] == 1,
                "mon1107 dual: mid-file torn prefix malformed");
        }
        finally { Cleanup(dir); }
    }

    private static void DualMismatchSingleAndForeignInflight(
        Action<bool, string> check)
    {
        string dir = FreshDir();
        try
        {
            string ts = "2026-12-24T00:00:00.000Z";
            DualMonitor.Record(Ev("mis-a", ts));
            var primaryEv = Ev("mis-a",
                "2026-12-24T02:00:00.000Z", "warning");
            var dual = DualMonitor.CompareAndExport(
                new JArray { primaryEv });
            check((int)((JObject)dual["comparison"])
                    ["mismatchCount"] == 1,
                "mon1107 dual: mismatch counted once per event");
        }
        finally { Cleanup(dir); }

        dir = FreshDir();
        try
        {
            // Foreign-session event 60s old, primary persist
            // still retrying: transient, not permanent.
            var ev = Ev("foreign-1", DateTime.UtcNow
                .AddSeconds(-60).ToString(
                    "yyyy-MM-ddTHH:mm:ss.fffZ"));
            ev["sessionId"] = "fedcba9876543210";
            DualMonitor.Record(ev);
            JArray used;
            var dual = DualMonitor.CompareDualStable(
                new JArray(), () => new JArray(), out used,
                new DualMonitor.EvictionAllowance(), null);
            var cmp = (JObject)dual["comparison"];
            check(cmp["transientOnlySecondCount"] != null &&
                    (long)cmp["transientOnlySecondCount"] == 1,
                "mon1107 dual: foreign in-flight 60s transient");
        }
        finally { Cleanup(dir); }
    }
}
