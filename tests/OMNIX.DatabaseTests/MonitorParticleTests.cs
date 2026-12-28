using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Bug-hunt lane MONITOR 2026-12-22 (18:07 run): particle flaws past
// the three text findings (empty header, monotonic clock, RecordRich
// redaction) — fingerprint built before status existed, breadcrumb
// queue retaining full chat text, severity case bypass, wrong-typed
// existing document poisoning every persist, document-order
// chronology, truncation honesty at caps, JSONL slicing.
internal static class MonitorParticleTests
{
    public static void Run(Action<bool, string> check)
    {
        check(BugMonitor.NormalizeSeverity("Error") == "error" &&
              BugMonitor.NormalizeSeverity(" warn ") == "warning" &&
              BugMonitor.NormalizeSeverity("FATAL") == "fatal" &&
              BugMonitor.NormalizeSeverity("bogus") == "warning" &&
              BugMonitor.NormalizeSeverity(null) == "warning",
            "particle: severity normalized to closed set");
        check(BugMonitor.SafeString(new JValue(123)) == null &&
              BugMonitor.SafeLong(new JValue("abc"), 7) == 7 &&
              BugMonitor.SafeLong(new JValue("42"), 7) == 42 &&
              !BugMonitor.SafeBool(new JValue("yes")) &&
              BugMonitor.SafeBool(new JValue(true)) &&
              BugMonitor.SafeString(new JValue(
                  new DateTime(2026, 12, 22, 1, 2, 3,
                      DateTimeKind.Utc))) ==
                  "2026-12-22T01:02:03.000Z",
            "particle: wrong-typed fields degrade, never throw");
        DateTime local = new DateTime(2026, 12, 22, 12, 0, 0,
            DateTimeKind.Local);
        check(BugMonitor.FormatUtc(local) ==
              BugMonitor.FormatUtc(local.ToUniversalTime()),
            "particle: FormatUtc converts Local kind before Z label");
        check(Logger.MaxJsonLineChars >= 65536,
            "particle: JSONL cap fits a full rich chat particle");

        string root = FindRoot();
        string chat = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs"));
        check(chat.Contains("_activityElapsedMs.RemoveAt(0)") &&
              chat.Contains("_chronologyViolationGen") &&
              chat.Contains("if (_busy && _stopWatch == null)"),
            "particle: activity probe capped, chronology once, stop watch busy-only");
        string logger = File.ReadAllText(Path.Combine(root,
            "src/OMNIX.Core/Logging/Logger.cs"));
        check(logger.Contains("MaxJsonLineChars") &&
              !logger.Contains("Redact(Cap(json"),
            "particle: JSONL never sliced mid-string");

        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-particle-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            string path = BugMonitor.BugFilePath;

            // Distinct statuses of one operation are distinct
            // failures, not repeats of each other.
            BugMonitor.RecordStructured("warning", "tool", "probe_op",
                "failed_a", "probe summary", "stage=a", 0, null,
                "Excel", "16.0", "t1", true);
            BugMonitor.RecordStructured("warning", "tool", "probe_op",
                "failed_b", "probe summary", "stage=b", 0, null,
                "Excel", "16.0", "t1", true);
            // Identical identity repeat: stage is fingerprint
            // identity in the merged monitor (distinct stage
            // failures must not dedupe into each other), so a
            // repeat carries the same stage as the first.
            BugMonitor.RecordStructured("warning", "tool", "probe_op",
                "failed_a", "probe summary", "stage=a", 0, null,
                "Excel", "16.0", "t1", true);
            // Round-18 coalescing (intended merged behaviour):
            // a warning repeat whose fingerprint is already
            // persisted defers like info instead of rewriting
            // the whole document per repeat; it lands on the
            // deferred timer / next synchronous persist /
            // FlushPending / export. Flush before reading the
            // file, exactly as export does.
            BugMonitor.FlushPending();
            JArray events = (JArray)JObject.Parse(
                File.ReadAllText(path))["events"];
            int probe = 0, probeRepeat = 0;
            foreach (JObject ev in events)
                if ((string)ev["operation"] == "probe_op")
                {
                    probe++;
                    probeRepeat = Math.Max(probeRepeat,
                        (int?)ev["repeatCount"] ?? 1);
                }
            check(probe == 2 && probeRepeat >= 2,
                "particle: fingerprint separates status, dedupes repeat");

            // Uppercase severity still gets failure treatment.
            BugMonitor.RecordStructured("Error", "ui", "case_op",
                "failed", "case summary", null, 0, null,
                "Excel", "16.0", "t1", true);
            JObject caseEv = LastEvent(path, "case_op");
            check(caseEv != null &&
                  (string)caseEv["severity"] == "error" &&
                  caseEv["breadcrumbs"] is JArray,
                "particle: Error severity normalized with breadcrumbs");

            // Rich cap + truncation honesty + surrogate-safe cut.
            string big = new string('a', 31999) + "\U0001F600" +
                new string('b', 5000);
            BugMonitor.RecordRich("warning", "chat", "big_chat",
                "recorded", "big", null, "Excel", "16.0", "t1",
                "chatText", big, 10, false, null, null, null, null);
            JObject bigEv = LastEvent(path, "big_chat");
            string stored = (string)bigEv["chatText"];
            check((bool)bigEv["truncated"] &&
                  (int)bigEv["recordedChars"] == stored.Length &&
                  stored.Length <= 32000 &&
                  (int)bigEv["originalChars"] >= big.Length &&
                  !char.IsHighSurrogate(stored[stored.Length - 1]),
                "particle: rich cap honest, recordedChars exact, no lone surrogate");
            bool crumbHasText = false;
            foreach (JObject crumb in BugMonitor.BreadcrumbSnapshot(50))
                if (crumb["chatText"] != null) crumbHasText = true;
            check(!crumbHasText,
                "particle: breadcrumbs never carry chat text");

            // Wrong-typed existing document must not poison persist.
            File.WriteAllText(path,
                "{\"schema\":1,\"kind\":\"omnix-bug-monitor\"," +
                "\"droppedEvents\":\"5\",\"dedupedEvents\":true," +
                "\"events\":[{\"severity\":123,\"category\":\"tool\"," +
                "\"operation\":\"old_op\",\"status\":\"failed\"," +
                "\"truncated\":\"yes\",\"durationMs\":\"abc\"," +
                "\"repeatCount\":\"x\",\"tsUtc\":\"2026-12-22T00:00:00.000Z\"}]}");
            check(BugMonitor.RecordStructured("error", "ui",
                    "after_poison", "failed", "still records", null, 0,
                    null, "Excel", "16.0", "t1", true),
                "particle: record after wrong-typed document accepted");
            JObject healed = JObject.Parse(File.ReadAllText(path));
            check(LastEvent(path, "after_poison") != null &&
                  healed["summary"] != null,
                "particle: wrong-typed document healed, summary rebuilt");

            // Document-order chronology: a future-stamped existing
            // event floors the next append, with skew recorded.
            string future = BugMonitor.FormatUtc(
                DateTime.UtcNow.AddHours(2));
            File.WriteAllText(path,
                "{\"schema\":1,\"kind\":\"omnix-bug-monitor\",\"events\":[" +
                "{\"severity\":\"info\",\"category\":\"ui\"," +
                "\"operation\":\"future_op\",\"status\":\"recorded\"," +
                "\"tsUtc\":\"" + future + "\"}]}");
            BugMonitor.OverrideLogsDir = dir; // reset session clock
            BugMonitor.RecordStructured("warning", "ui", "clamped_op",
                "failed", "clamped", null, 0, null,
                "Excel", "16.0", "t1", true);
            JObject clamped = LastEvent(path, "clamped_op");
            // JObject.Parse turns tsUtc into a Date token; compare
            // instants, not culture-formatted strings.
            // Future floor capped at now+slack (mon2207): clamped
            // with skew recorded, never frozen at +2h.
            check(clamped != null &&
                  (DateTime)clamped["tsUtc"] <
                      DateTime.Parse(future,
                          System.Globalization.CultureInfo.InvariantCulture,
                          System.Globalization.DateTimeStyles.RoundtripKind)
                          .AddMinutes(-30) &&
                  ((long?)clamped["clockSkewMs"] ?? 0) < 0,
                "particle: append clamped to capped floor with clockSkewMs");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static JObject LastEvent(string path, string operation)
    {
        JObject found = null;
        foreach (JObject ev in
            (JArray)JObject.Parse(File.ReadAllText(path))["events"])
            if ((string)ev["operation"] == operation) found = ev;
        return found;
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName,
                    "src/OMNIX.Core/Logging/BugMonitor.cs")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}
