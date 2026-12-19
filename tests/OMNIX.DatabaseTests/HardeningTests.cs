using System;
using System.IO;
using System.Linq;
using System.Threading;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;

// Area-A hardening tests: installer compatibility gate (C# mirror of
// installer/runtime-policy.iss CompatGateDecision), diagnostic-export
// URL redaction, log-writer failure modes (locked / disk-full / rotation
// race / concurrency) and the WPF dispatcher handled-policy.
internal static class HardeningTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        CompatGateTests();
        ExportRedactionTests();
        LogWriterTests();
        DispatcherPolicyTests();
    }

    private static void CompatGateTests()
    {
        // Windows boundary: 10240 = Windows 10 RTM.
        Eq(CompatGateDecision.BlockWindowsTooOld,
            CompatibilityGate.Evaluate(10239, 16, false), "gate: win build 10239 blocked");
        Eq(CompatGateDecision.BlockWindowsTooOld,
            CompatibilityGate.Evaluate(9600, 16, false), "gate: win8.1 blocked");
        Eq(CompatGateDecision.BlockWindowsTooOld,
            CompatibilityGate.Evaluate(0, 16, false), "gate: unknown windows fails closed");
        Eq(CompatGateDecision.Allow,
            CompatibilityGate.Evaluate(10240, 15, false), "gate: win10 RTM + office2013 allowed");
        Eq(CompatGateDecision.Allow,
            CompatibilityGate.Evaluate(22631, 16, false), "gate: win11 + office365 allowed");
        // Office boundary: 15 = Office 2013.
        Eq(CompatGateDecision.BlockOfficeTooOld,
            CompatibilityGate.Evaluate(22631, 14, true), "gate: office2010 only blocked");
        Eq(CompatGateDecision.BlockOfficeTooOld,
            CompatibilityGate.Evaluate(22631, 12, true), "gate: office2007 only blocked");
        Eq(CompatGateDecision.BlockOfficeNotFound,
            CompatibilityGate.Evaluate(22631, 0, false), "gate: no office blocked as not-found");
        Eq(CompatGateDecision.BlockOfficeTooOld,
            CompatibilityGate.Evaluate(22631, 0, true), "gate: older-only evidence blocked as too-old");
        // Older side-by-side: warn, never block, never register older.
        Eq(CompatGateDecision.AllowWithOlderOfficeWarning,
            CompatibilityGate.Evaluate(19045, 16, true), "gate: 365 + older side-by-side warns");
        Eq(CompatGateDecision.AllowWithOlderOfficeWarning,
            CompatibilityGate.Evaluate(10240, 15, true), "gate: 2013 + older side-by-side warns");
        // Windows block takes precedence over Office state.
        Eq(CompatGateDecision.BlockWindowsTooOld,
            CompatibilityGate.Evaluate(7601, 14, true), "gate: windows precedence");
        Check(CompatibilityGate.IsWindowsSupported(10240) &&
              !CompatibilityGate.IsWindowsSupported(10239), "gate: windows predicate boundary");
        Check(CompatibilityGate.IsOfficeSupported(15) &&
              !CompatibilityGate.IsOfficeSupported(14), "gate: office predicate boundary");

        // Path evidence parsing (mirrors OfficeMajorFromPath in the .iss).
        Eq(16, CompatibilityGate.OfficeMajorFromPath(
            @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE"), "gate: path root Office16");
        Eq(15, CompatibilityGate.OfficeMajorFromPath(
            @"C:\Program Files (x86)\Microsoft Office\Office15\WINWORD.EXE"), "gate: path Office15");
        Eq(14, CompatibilityGate.OfficeMajorFromPath(
            @"C:\Program Files\Microsoft Office\Office14\POWERPNT.EXE"), "gate: path Office14 older");
        Eq(0, CompatibilityGate.OfficeMajorFromPath(
            @"D:\Apps\Microsoft Office\EXCEL.EXE"), "gate: path custom folder unknown");
        Eq(0, CompatibilityGate.OfficeMajorFromPath(
            @"C:\Office16Backup\EXCEL.EXE"), "gate: path Office16Backup not a match");
        Eq(16, CompatibilityGate.OfficeMajorFromPath(
            "C:/Program Files/Microsoft Office/root/Office16/EXCEL.EXE"), "gate: path forward slashes");
        Eq(15, CompatibilityGate.OfficeMajorFromPath(
            "\"C:\\Microsoft Office\\office15\\WINWORD.EXE\""), "gate: path quoted lowercase");
        Eq(0, CompatibilityGate.OfficeMajorFromPath(""), "gate: path empty");
        Eq(0, CompatibilityGate.OfficeMajorFromPath(null), "gate: path null");

        Eq(16, CompatibilityGate.OfficeMajorFromVersion("16.0.17928.20114"), "gate: version 16.0.x");
        Eq(15, CompatibilityGate.OfficeMajorFromVersion("15.0"), "gate: version 15.0");
        Eq(0, CompatibilityGate.OfficeMajorFromVersion(""), "gate: version empty");
        Eq(0, CompatibilityGate.OfficeMajorFromVersion("abc"), "gate: version garbage");

        // Environment readiness now includes the Windows gate + fa/en hint.
        var ready = new EnvironmentInfo
        {
            OfficeVersionRaw = "16.0", WindowsBuild = 10240,
            DotNet48OrLater = true, VstoRuntimePresent = true
        };
        Check(ready.IsReady, "gate: env ready at win10 RTM boundary");
        ready.WindowsBuild = 9600;
        Check(!ready.IsReady, "gate: env not ready on win8.1");
        Check(ready.SelfCheckHints(false).Any(h => h.Contains("Windows 10")),
            "gate: env windows hint en");
        Check(ready.SelfCheckHints(true).Any(h => h.Contains("Windows 10")),
            "gate: env windows hint fa");
    }

    private static void ExportRedactionTests()
    {
        string dirty = "POST https://user:pass@api.secret-example.com:8443/v1/chat/completions?key=zzz#frag failed; " +
            "mirror http://192.168.1.10:11434/api/tags; " +
            "file:///C:/Users/ali/Documents/book.xlsx; " +
            "see //internal.example.net/share/path end";
        string clean = LogRedactor.RedactForExport(dirty);
        Check(clean.Contains("https://<redacted>"), "export-redact: https scheme only", clean);
        Check(clean.Contains("http://<redacted>"), "export-redact: http scheme only", clean);
        Check(clean.Contains("file://<redacted>"), "export-redact: file scheme only", clean);
        Check(clean.Contains("//<redacted>"), "export-redact: protocol-relative stripped", clean);
        foreach (string leak in new[]
                 { "secret-example", "api.", "v1/chat", "user:pass", "8443",
                   "192.168", "11434", "ali", "book.xlsx", "internal.example", "share/path", "zzz" })
            Check(!clean.Contains(leak), "export-redact: no leak <" + leak + ">", clean);
        Eq("plain text, no url", LogRedactor.RedactForExport("plain text, no url"),
            "export-redact: plain text untouched");
        Eq("", LogRedactor.RedactForExport(null), "export-redact: null safe");

        // Structured errors feed the export: scheme only there too.
        string line = LogRedactor.StructuredError("Excel", "16.0", "provider_call",
            "System.Net.Http.HttpRequestException", -1,
            "failed https://custom.endpoint.example/v1/models?api_key=abc123456789",
            "at X (https://custom.endpoint.example/stack)");
        Check(line.Contains("https://<redacted>"), "export-redact: structured scheme kept", line);
        Check(!line.Contains("custom.endpoint") && !line.Contains("/v1/models") &&
              !line.Contains("abc123456789"), "export-redact: structured host/path/key gone", line);

        // Local-only redaction still keeps the host (useful on the machine)
        // but drops the query string.
        string local = LogRedactor.Redact("https://api.example.com/v1?api_key=zzz123456789");
        Check(local.Contains("api.example.com") && !local.Contains("zzz123456789"),
            "export-redact: local log keeps host, drops query", local);
    }

    private static void LogWriterTests()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-hardening-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(dir, "sub", "test.log");
            Check(LogFileWriter.TryAppend(path, "hello\n"), "logwriter: append creates dirs");
            Check(LogFileWriter.TryAppend(path, "world\n"), "logwriter: second append");
            Eq("hello\nworld\n", File.ReadAllText(path), "logwriter: content intact");

            // Disk-full / locked / unauthorized: bounded retries, false, no throw.
            int attempts = 0;
            bool ok = LogFileWriter.TryAppend(path, "x\n", (p, t) =>
            {
                attempts++;
                throw new IOException("There is not enough space on the disk.");
            });
            Check(!ok && attempts == 3, "logwriter: disk-full drops line after retries",
                "attempts=" + attempts);
            attempts = 0;
            ok = LogFileWriter.TryAppend(path, "x\n", (p, t) =>
            {
                attempts++;
                throw new UnauthorizedAccessException("read-only");
            });
            Check(!ok && attempts == 3, "logwriter: unauthorized drops line after retries");

            // Logs folder cannot be created (a file sits in the way).
            string blocker = Path.Combine(dir, "blocker");
            File.WriteAllText(blocker, "x");
            Check(!LogFileWriter.TryAppend(Path.Combine(blocker, "test.log"), "x\n"),
                "logwriter: uncreatable dir drops line, no throw");
            Check(!LogFileWriter.TryAppend(null, "x"), "logwriter: null path safe");
            Check(!LogFileWriter.TryAppend(path, null), "logwriter: null text safe");

            // Locked file: another process holds it exclusively.
            string lockedPath = Path.Combine(dir, "locked.log");
            File.WriteAllText(lockedPath, "seed\n");
            using (new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                bool threw = false;
                bool appended = true;
                try { appended = LogFileWriter.TryAppend(lockedPath, "during-lock\n"); }
                catch { threw = true; }
                Check(!threw, "logwriter: locked file never throws");
                Check(!appended, "logwriter: locked file line dropped (not queued into Office)");
            }
            Check(LogFileWriter.TryAppend(lockedPath, "after-lock\n"),
                "logwriter: appends again after lock released");

            // Rotation: over-cap file rotates, backups shift, oldest drops.
            string rot = Path.Combine(dir, "rotate.log");
            File.WriteAllText(rot + ".1", "gen1");
            File.WriteAllText(rot + ".2", "gen2");
            File.WriteAllText(rot + ".3", "gen3");
            using (var fs = new FileStream(rot, FileMode.Create, FileAccess.Write))
                fs.SetLength(LogRedactor.MaxLogBytes + 1);
            Check(LogFileWriter.TryAppend(rot, "fresh\n"), "logwriter: append after rotation");
            Eq("fresh\n", File.ReadAllText(rot), "logwriter: rotated file starts fresh");
            Check(new FileInfo(rot + ".1").Length == LogRedactor.MaxLogBytes + 1,
                "logwriter: old content is backup .1");
            Eq("gen1", File.ReadAllText(rot + ".2"), "logwriter: backup .1 shifted to .2");
            Eq("gen2", File.ReadAllText(rot + ".3"), "logwriter: backup .2 shifted to .3");

            // Rotation race: backup .1 locked by another process. The writer
            // must not throw and must not lose the line into an exception.
            string race = Path.Combine(dir, "race.log");
            File.WriteAllText(race + ".1", "locked-gen");
            using (var fs = new FileStream(race, FileMode.Create, FileAccess.Write))
                fs.SetLength(LogRedactor.MaxLogBytes + 1);
            using (new FileStream(race + ".1", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                bool threw = false;
                try { LogFileWriter.TryAppend(race, "race-line\n"); }
                catch { threw = true; }
                Check(!threw, "logwriter: rotation race never throws");
            }
            Check(File.ReadAllText(race).Contains("race-line"),
                "logwriter: rotation race still appends the line");

            // Concurrent writers (threads here; Office hosts are processes
            // serialized by the same named mutex): every line survives whole.
            string conc = Path.Combine(dir, "conc.log");
            var threads = new Thread[8];
            for (int t = 0; t < threads.Length; t++)
            {
                int id = t;
                threads[t] = new Thread(() =>
                {
                    for (int i = 0; i < 25; i++)
                        LogFileWriter.TryAppend(conc, "w" + id + "-" + i + "\n");
                });
            }
            foreach (var thread in threads) thread.Start();
            foreach (var thread in threads) thread.Join();
            string[] lines = File.ReadAllLines(conc);
            Eq(200, lines.Length, "logwriter: concurrent appends all land");
            Check(lines.Distinct().Count() == 200, "logwriter: concurrent lines whole/unique");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void DispatcherPolicyTests()
    {
        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

        DispatcherExceptionPolicy.Reset();
        Check(DispatcherExceptionPolicy.ShouldMarkHandled(
            new InvalidOperationException("layout"), now), "dispatcher: ordinary UI ex handled");
        Check(!DispatcherExceptionPolicy.ShouldMarkHandled(null, now),
            "dispatcher: null not handled");

        DispatcherExceptionPolicy.Reset();
        Check(!DispatcherExceptionPolicy.ShouldMarkHandled(new OutOfMemoryException(), now),
            "dispatcher: OOM not handled");
        Check(!DispatcherExceptionPolicy.ShouldMarkHandled(new AccessViolationException(), now),
            "dispatcher: access violation not handled");
        Check(!DispatcherExceptionPolicy.ShouldMarkHandled(new TypeLoadException("x"), now),
            "dispatcher: type load not handled");
        Check(!DispatcherExceptionPolicy.ShouldMarkHandled(new DllNotFoundException("x"), now),
            "dispatcher: dll not found not handled");
        Check(!DispatcherExceptionPolicy.ShouldMarkHandled(
            new InvalidOperationException("wrap", new OutOfMemoryException()), now),
            "dispatcher: fatal inner not handled");
        Check(!DispatcherExceptionPolicy.ShouldMarkHandled(
            new System.Runtime.InteropServices.COMException("oom", unchecked((int)0x8007000E)), now),
            "dispatcher: COM E_OUTOFMEMORY not handled");
        Check(DispatcherExceptionPolicy.ShouldMarkHandled(
            new System.Runtime.InteropServices.COMException("busy", unchecked((int)0x80010001)), now),
            "dispatcher: ordinary COM busy handled");

        // Repeat loop: same exception handled a few times, then surfaces.
        DispatcherExceptionPolicy.Reset();
        var loop = new InvalidOperationException("same layout loop");
        for (int i = 1; i <= DispatcherExceptionPolicy.MaxHandledRepeats; i++)
            Check(DispatcherExceptionPolicy.ShouldMarkHandled(loop, now.AddSeconds(i)),
                "dispatcher: repeat " + i + " handled");
        Check(!DispatcherExceptionPolicy.ShouldMarkHandled(loop, now.AddSeconds(10)),
            "dispatcher: repeat loop stops being handled");
        Check(DispatcherExceptionPolicy.ShouldMarkHandled(loop, now.AddMinutes(2)),
            "dispatcher: handled again after window");

        // Flood of distinct exceptions also stops being swallowed.
        DispatcherExceptionPolicy.Reset();
        bool allHandled = true;
        for (int i = 0; i < DispatcherExceptionPolicy.MaxHandledTotal; i++)
            allHandled &= DispatcherExceptionPolicy.ShouldMarkHandled(
                new InvalidOperationException("distinct " + i), now.AddSeconds(1));
        Check(allHandled, "dispatcher: distinct flood within budget handled");
        Check(!DispatcherExceptionPolicy.ShouldMarkHandled(
            new InvalidOperationException("one too many"), now.AddSeconds(2)),
            "dispatcher: flood over budget not handled");
        DispatcherExceptionPolicy.Reset();
    }
}
