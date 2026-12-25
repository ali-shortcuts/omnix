using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Monitor-lane bug hunt 2026-12-24 10:37 Kabul.
internal static class BughuntMon1037Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1037-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        typeof(Logger).GetField("_baseDir",
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static)
            .SetValue(null, dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        BugMonitor.OverrideLogsDir = null;
        BugMonitorAudit.ResetForTests();
        DualMonitor.Reset();
        typeof(Logger).GetField("_baseDir",
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static)
            .SetValue(null, null);
        try { Directory.Delete(dir, true); } catch { }
    }

    public static void Run(Action<bool, string> check)
    {
        CountsTruncatedReconcile(check);
        ExportPhaseStatuses(check);
        PhaseTrackerKnownPhases(check);
        CollectDoubleClean(check);
        CollectTailAccounting(check);
        ChangeJournalHonesty(check);
        DualDroppedOverflow(check);
        RedactorPercentEmailAndNamespace(check);
        JournalMarkerRetry(check);
    }

    private static JObject Row(string ev, string status)
    {
        return new JObject
        {
            ["event"] = ev,
            ["traceId"] = "0123456789abcdef",
            ["host"] = "Excel",
            ["status"] = status,
            ["tsUtc"] = "2026-12-24T00:00:00.000Z"
        };
    }

    private static void CountsTruncatedReconcile(
        Action<bool, string> check)
    {
        // Two segments, each overflowing the 256-finding cap:
        // summary truncated-by-code must SUM segments (?? vs +
        // precedence discarded every segment after the first),
        // and per-code totals must reconcile with totalFindings.
        var rows = new List<JObject>();
        for (int seg = 0; seg < 2; seg++)
        {
            rows.Add(Row("request_start", "start"));
            for (int i = 0; i < 300; i++)
                rows.Add(Row("runtime_failure", "failed"));
            rows.Add(Row("request_complete", "completed"));
        }
        var report = DiagnosticReport.Analyze(rows);
        var summary = (JObject)report["summary"];
        int trunc = (int)summary["findingsTruncatedByCode"]
            ["recorded_failure"];
        check(trunc == 88,
            "mon1037 counts: truncated-by-code sums segments (" +
            trunc + ")");
        check((int)summary["recorded_failure"] +
                (int)summary["findingsTruncated"] ==
                (int)summary["totalFindings"] &&
            (int)summary["totalFindings"] == 600,
            "mon1037 counts: per-code + truncated == total");
    }

    private static void ExportPhaseStatuses(
        Action<bool, string> check)
    {
        // request_phase events carry the phase as status; every
        // KnownPhase must survive export Clean, not be stripped.
        foreach (string phase in RequestPhaseTracker.KnownPhases)
        {
            var report = DiagnosticReport.Analyze(
                new[] { Row("request_phase", phase) });
            var timeline = (JArray)((JObject)report["requests"][0])
                ["timeline"];
            check(timeline.Count == 1 &&
                    (string)timeline[0]["status"] == phase,
                "mon1037 export: phase status kept " + phase);
        }
    }

    private static void PhaseTrackerKnownPhases(
        Action<bool, string> check)
    {
        // AiGateway reports these phases; collapsing them to
        // context_read reset burst timing and lied in heartbeat.
        foreach (string phase in new[]
            { "alignment_guard", "execution_plan", "intent_route" })
        {
            var tracker = new RequestPhaseTracker();
            tracker.Transition(phase);
            check(tracker.Phase == phase &&
                    tracker.Diagnostic().Contains(
                        "waitingFor=") &&
                    !tracker.Diagnostic().Contains(
                        "waitingFor=context"),
                "mon1037 phases: " + phase + " not collapsed");
        }
    }

    private static void CollectDoubleClean(
        Action<bool, string> check)
    {
        // Collect Cleans, then Analyze re-Cleans: a particle
        // redacted on pass 1 (<redacted-phone>) failed the
        // pass-2 charset and vanished with no counter.
        string dir = FreshDir();
        try
        {
            Directory.CreateDirectory(Logger.LogsDir);
            var row = Row("request_phase", "streaming");
            row["stage"] = "+93700123456";
            File.WriteAllText(Path.Combine(Logger.LogsDir,
                "runtime-events.jsonl"),
                row.ToString(Newtonsoft.Json.Formatting.None) +
                "\n");
            var report = DiagnosticReport.Collect();
            var timeline = (JArray)((JObject)report["requests"][0])
                ["timeline"];
            check(timeline.Count == 1 &&
                    (string)timeline[0]["stage"] ==
                        "<redacted-phone>",
                "mon1037 collect: redacted particle survives " +
                "double Clean");
        }
        finally { Cleanup(dir); }
    }

    private static void CollectTailAccounting(
        Action<bool, string> check)
    {
        // >32MB file: head discard must be accounted as tail
        // truncation with discarded bytes, not conflated with
        // unreadable files and not silently uncounted.
        string dir = FreshDir();
        try
        {
            Directory.CreateDirectory(Logger.LogsDir);
            string path = Path.Combine(Logger.LogsDir,
                "runtime-events.jsonl");
            string filler = new string('x', 1000) + "\n";
            using (var writer = new StreamWriter(path))
            {
                for (int i = 0; i < 34000; i++)
                    writer.Write(filler);
                writer.Write(Row("request_start", "start")
                    .ToString(Newtonsoft.Json.Formatting.None));
                writer.Write("\n");
            }
            var report = DiagnosticReport.Collect();
            check((int?)report["tailTruncatedFiles"] == 1 &&
                    ((long?)report["discardedHeadBytes"] ?? 0) > 0 &&
                    (int?)report["unreadableOrTruncatedFiles"] == 0,
                "mon1037 collect: tail truncation accounted");
        }
        finally { Cleanup(dir); }
    }

    private static JournalEntry Entry(string id, DateTime ts)
    {
        return new JournalEntry
        {
            Id = id, TimestampUtc = ts, Host = "Excel",
            ToolName = "write_to_cell", Title = "t",
            State = JournalState.PendingReview,
            Snapshot = new JournalSnapshot()
        };
    }

    private static void ChangeJournalHonesty(
        Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1037-journal-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "changes.dat");
            var store = new ChangeJournalStore(path);
            // Capped-out entry must not report success.
            check(!store.Append(Entry("future",
                    DateTime.UtcNow.AddDays(2))) &&
                store.Load().Count == 0,
                "mon1037 journal: future entry append not success");
            check(store.Append(Entry("a", DateTime.UtcNow)) &&
                store.Append(Entry("b", DateTime.UtcNow)),
                "mon1037 journal: normal appends succeed");
            // Corrupt load must quarantine, not destroy history
            // silently on the next append.
            File.WriteAllText(path, "{corrupt!!!");
            check(store.Append(Entry("c", DateTime.UtcNow)),
                "mon1037 journal: append after corrupt succeeds");
            string[] quarantined = Directory.GetFiles(dir,
                "changes.dat.corrupt-*");
            check(quarantined.Length == 1 &&
                    File.ReadAllText(quarantined[0])
                        .Contains("corrupt"),
                "mon1037 journal: corrupt file quarantined");
            check(store.Load().Count == 1,
                "mon1037 journal: new entry kept after quarantine");
            // Snapshot caps must trim, not only flag.
            var huge = Entry("huge", DateTime.UtcNow);
            huge.Snapshot.TableBefore = new JournalPptTableState
            {
                CellTexts = Enumerable.Range(0, 400)
                    .Select(i => new string('y', 1000)).ToList(),
                RowHeights = Enumerable.Range(0, 900)
                    .Select(i => 1.0).ToList(),
                ColumnWidths = Enumerable.Range(0, 900)
                    .Select(i => 1.0).ToList()
            };
            huge.Snapshot.ChangedFields = Enumerable.Range(0, 90)
                .Select(i => "f" + i).ToList();
            var prepared = ChangeJournalStore.Prepare(huge);
            check(prepared.Snapshot.Truncated &&
                    prepared.Snapshot.TableBefore.CellTexts
                        .Sum(t => t.Length) <= 20000 &&
                    prepared.Snapshot.TableBefore.RowHeights
                        .Count <= 400 &&
                    prepared.Snapshot.TableBefore.ColumnWidths
                        .Count <= 400 &&
                    prepared.Snapshot.ChangedFields.Count <= 32,
                "mon1037 journal: snapshot caps actually trim");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void DualDroppedOverflow(
        Action<bool, string> check)
    {
        // DroppedIds.Clear() past 50k lost recovery accounting:
        // a later successful retry of a cleared id never
        // decremented unrecovered drops (permanent false
        // disagreement).
        string dir = FreshDir();
        try
        {
            var flags = System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static;
            var droppedIds = (HashSet<string>)typeof(DualMonitor)
                .GetField("DroppedIds", flags).GetValue(null);
            droppedIds.Add("old-1");
            for (int i = 0; i < 50000; i++)
                droppedIds.Add("seed-" + i);
            typeof(DualMonitor).GetField("_unrecoveredDrops",
                flags).SetValue(null, 50001);
            // Force a drop of a new id (mutex held elsewhere):
            // triggers the >50k clear.
            var held = new System.Threading.ManualResetEventSlim();
            var release =
                new System.Threading.ManualResetEventSlim();
            var holder = new System.Threading.Thread(
                (System.Threading.ThreadStart)delegate
                {
                    using (var mutex =
                        new System.Threading.Mutex(false,
                            DualMonitor.MutexName()))
                    {
                        mutex.WaitOne();
                        held.Set();
                        release.Wait(10000);
                        mutex.ReleaseMutex();
                    }
                });
            holder.Start();
            held.Wait(5000);
            DualMonitor.Record(Ev("new-1"));
            release.Set();
            holder.Join(5000);
            check(DualMonitor.UnrecoveredDroppedThisSession ==
                    50002,
                "mon1037 dual: overflow drop counted (" +
                DualMonitor.UnrecoveredDroppedThisSession + ")");
            DualMonitor.Record(Ev("old-1"));
            check(DualMonitor.UnrecoveredDroppedThisSession ==
                    50001,
                "mon1037 dual: cleared-id recovery decrements (" +
                DualMonitor.UnrecoveredDroppedThisSession + ")");
            DualMonitor.Record(Ev("new-1"));
            check(DualMonitor.UnrecoveredDroppedThisSession ==
                    50000,
                "mon1037 dual: new-id recovery decrements");
        }
        finally { Cleanup(dir); }
    }

    private static JObject Ev(string id)
    {
        return new JObject
        {
            ["id"] = id,
            ["sessionId"] = "0123456789abcdef",
            ["seq"] = 1,
            ["tsUtc"] = DateTime.UtcNow.ToString(
                "yyyy-MM-ddTHH:mm:ss.fffZ"),
            ["severity"] = "error",
            ["category"] = "test",
            ["operation"] = "probe_op",
            ["status"] = "failed",
            ["outcome"] = "failure",
            ["fingerprint"] = "fp-" + id,
            ["host"] = "Excel",
            ["traceId"] = "no-trace"
        };
    }

    private static void RedactorPercentEmailAndNamespace(
        Action<bool, string> check)
    {
        string encoded = LogRedactor.RedactForExport(
            "login ali%40example.com failed");
        check(!encoded.Contains("ali") &&
                encoded.Contains("<redacted-email>"),
            "mon1037 redact: percent-encoded email fully " +
            "redacted (" + encoded + ")");
        string ns = LogRedactor.RedactForExport(
            "System.IO.IOException: disk full");
        check(ns.Contains("System.IO.IOException"),
            "mon1037 redact: .NET namespace not eaten as host (" +
            ns + ")");
    }

    private static void JournalMarkerRetry(
        Action<bool, string> check)
    {
        // Sink-failure marker was single-try per sink with the
        // result ignored: a transient failure on the surviving
        // sink left the seq gap unmarked forever. Block the
        // journey sink, note failure, unblock, next journal
        // activity must retry the marker into journey.
        string dir = FreshDir();
        try
        {
            Directory.CreateDirectory(Logger.LogsDir);
            string journeyPath = Path.Combine(Logger.LogsDir,
                "runtime-journey.log");
            Directory.CreateDirectory(journeyPath);
            long seq = 810000000L +
                (DateTime.UtcNow.Ticks % 90000000L);
            RuntimeDiagnosticJournal.NoteSinkFailure(
                "probe_event", seq, true, false, true,
                "Excel", "abcdef0123456789");
            Directory.Delete(journeyPath);
            RuntimeDiagnosticJournal.NoteSinkFailure(
                "probe_event2", seq + 100, true, false, true,
                "Excel", "abcdef0123456789");
            string journey = File.Exists(journeyPath)
                ? File.ReadAllText(journeyPath) : "";
            check(journey.Contains("journal_sink_failure") &&
                    journey.Contains(seq.ToString()),
                "mon1037 journal: failed marker retried into " +
                "recovered sink");
        }
        finally { Cleanup(dir); }
    }
}
