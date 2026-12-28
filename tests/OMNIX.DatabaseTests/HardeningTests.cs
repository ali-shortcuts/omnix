using System;
using System.IO;
using System.Linq;
using System.Threading;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;
using OMNIX.Core.Ui;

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
        SystemCardCacheHardeningTests();
        BackgroundObserverTests();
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
        string dirty = "POST https://user:" + "pass@api.secret-example.com:8443/v1/chat/completions?key=zzz#frag failed; " +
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

            // Sink-side redaction (v0.2 CodeQL cleartext-storage):
            // TryAppend must not trust callers to have redacted.
            string sinkCanary = "QwErTy12345678UiOpAsDf87654321Gh";
            LogRedactor.RegisterKnownSecret(sinkCanary);
            try
            {
                string sinkPath = Path.Combine(dir, "sink.log");
                Check(LogFileWriter.TryAppend(sinkPath,
                        "bare " + sinkCanary + " api_key=zzz123456789\n"),
                    "logwriter: sink-redacted append succeeds");
                string sinkText = File.ReadAllText(sinkPath);
                Check(!sinkText.Contains(sinkCanary) &&
                        sinkText.Contains("<redacted-key>"),
                    "logwriter: registered secret never reaches disk", sinkText);
                Check(!sinkText.Contains("zzz123456789"),
                    "logwriter: api_key assignment redacted at sink", sinkText);
                Check(LogRedactor.ContainsKnownSecret("x " + sinkCanary) &&
                        LogRedactor.ContainsKnownSecret(
                            new string('a', 4096) + sinkCanary) &&
                        !LogRedactor.ContainsKnownSecret(
                            "x " + sinkCanary.Substring(0, 20)) &&
                        !LogRedactor.ContainsKnownSecret(sinkText),
                    "logwriter: ContainsKnownSecret detects verbatim secret");
                // Protect barrier (CodeQL cleartext-storage fix):
                // every persisted byte is the return of a
                // Protect*ForStorage method that redacts or
                // verifies secret-free, fail-closed.
                string protectedLine = LogRedactor
                    .ProtectSinkTextForStorage(
                        "password=" + sinkCanary + " ok\n");
                Check(!protectedLine.Contains(sinkCanary) &&
                        protectedLine.EndsWith("\n"),
                    "protect: sink text redacts password assignment",
                    protectedLine);
                string protectedJson = LogRedactor
                    .ProtectSinkTextForStorage(
                        "{\"event\":\"x\",\"apiKey\":\"" +
                        sinkCanary + "\"}\n");
                Check(!protectedJson.Contains(sinkCanary) &&
                        protectedJson.Contains("\"event\":\"x\""),
                    "protect: sink JSON redacts per value",
                    protectedJson);
                string cleanRecord =
                    "{\"seq\":1,\"hash\":\"" +
                    new string('a', 64) +
                    "\",\"prevHash\":\"" +
                    new string('b', 64) + "\"}";
                Eq(cleanRecord, LogRedactor
                        .ProtectStructuredRecordForStorage(
                            cleanRecord),
                    "protect: structured record byte-exact when clean");
                Check(LogRedactor
                        .ProtectStructuredRecordForStorage(
                            "{\"seq\":2,\"detail\":\"" +
                            sinkCanary + "\"}") == null,
                    "protect: structured record with secret refused");
                string cleanDoc = "{\"events\":[]}";
                Eq(cleanDoc, LogRedactor
                        .ProtectDocumentTextForStorage(cleanDoc),
                    "protect: clean document byte-identical");
                string dirtyDoc = "{\"events\":[{\"chatText\":\"" +
                    sinkCanary + "\"}]}";
                string protectedDoc = LogRedactor
                    .ProtectDocumentTextForStorage(dirtyDoc);
                Check(!protectedDoc.Contains(sinkCanary),
                    "protect: document secret re-redacted",
                    protectedDoc);
                Check(LogRedactor.ContainsKnownSecretVerbatim(
                        "x " + sinkCanary) &&
                    !LogRedactor.ContainsKnownSecretVerbatim(
                        "x clean"),
                    "protect: verbatim gate detects registered secret");
                string structuredPath = Path.Combine(dir,
                    "structured.jsonl");
                Check(!LogFileWriter.TryAppendStructured(
                        structuredPath,
                        "{\"seq\":3,\"detail\":\"" +
                        sinkCanary + "\"}\n") &&
                    !File.Exists(structuredPath),
                    "protect: structured sink drops secret record");
                string protectedExport = LogRedactor
                    .ProtectExportTextForStorage(
                        "{\"enrichment\":{\"apiKey\":\"" +
                        sinkCanary + "\"}}");
                Check(!protectedExport.Contains(sinkCanary) &&
                        protectedExport.Contains("enrichment"),
                    "protect: export enrichment re-redacted whole",
                    protectedExport);
                Eq("entity", OMNIX.Core.Agent.Database.RecipeMemory
                        .SanitizeKey(sinkCanary, "entity"),
                    "protect: secret-shaped recipe key falls back");
            }
            finally { LogRedactor.ClearKnownSecretsForTests(); }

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

    // Area B (thread affinity / error handling): the About system-card
    // cache must survive hostile loaders, and fire-and-forget background
    // work must never fault its observer.
    private static void SystemCardCacheHardeningTests()
    {
        string key = SystemCardCache.KeyFor("en", "Excel");
        string[] hit;

        // Loader returning a null task: faults, nothing cached, retry works.
        {
            var cache = new SystemCardCache();
            int calls = 0;
            Func<System.Threading.Tasks.Task<string[]>> loader = () =>
            {
                calls++;
                if (calls == 1) return null;
                return System.Threading.Tasks.Task.FromResult(new[] { "card", "" });
            };
            bool threw = false;
            try { cache.GetOrLoadAsync(key, loader).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { threw = true; }
            Check(threw, "cache-hardening: null-task loader faults");
            Check(!cache.TryGet(key, out hit),
                "cache-hardening: null-task failure not cached");
            Eq("card", cache.GetOrLoadAsync(key, loader).GetAwaiter().GetResult()[0],
                "cache-hardening: retry after null task succeeds");
        }

        // Malformed result (short array): returned but never cached.
        {
            var cache = new SystemCardCache();
            int calls = 0;
            Func<System.Threading.Tasks.Task<string[]>> loader = () =>
            {
                calls++;
                return System.Threading.Tasks.Task.FromResult(
                    calls == 1 ? new[] { "only-one" } : new[] { "card", "hints" });
            };
            Eq(1, cache.GetOrLoadAsync(key, loader).GetAwaiter().GetResult().Length,
                "cache-hardening: malformed result returned to waiter");
            Check(!cache.TryGet(key, out hit),
                "cache-hardening: malformed result not cached");
            Eq("hints", cache.GetOrLoadAsync(key, loader).GetAwaiter().GetResult()[1],
                "cache-hardening: malformed result retries detection");
            Check(cache.TryGet(key, out hit),
                "cache-hardening: well-formed retry cached");
        }

        // Null key normalizes instead of poisoning the entry.
        {
            var cache = new SystemCardCache();
            cache.GetOrLoadAsync(null, () =>
                System.Threading.Tasks.Task.FromResult(new[] { "card", "" }))
                .GetAwaiter().GetResult();
            Check(cache.TryGet(null, out hit) && hit[0] == "card",
                "cache-hardening: null key round-trips");
            Check(cache.TryGet("", out hit),
                "cache-hardening: null key normalized to empty");
        }

        // Loader re-entering the cache (same key) must not deadlock or
        // recurse: it receives the pending task, and returning it faults
        // cleanly instead of self-awaiting forever.
        {
            var cache = new SystemCardCache();
            Func<System.Threading.Tasks.Task<string[]>> reentrant = null;
            reentrant = () => cache.GetOrLoadAsync(key, reentrant);
            bool threw = false;
            try { cache.GetOrLoadAsync(key, reentrant).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { threw = true; }
            Check(threw, "cache-hardening: re-entrant loader faults, no deadlock");
            Check(!cache.TryGet(key, out hit),
                "cache-hardening: re-entrant failure not cached");
        }

        // Loader that reads/invalidates the cache while running: invoked
        // outside the lock, so no stall; invalidate wins, result uncached.
        {
            var cache = new SystemCardCache();
            var result = cache.GetOrLoadAsync(key, () =>
            {
                string[] ignored;
                cache.TryGet(key, out ignored);
                cache.Invalidate();
                return System.Threading.Tasks.Task.FromResult(new[] { "card", "" });
            }).GetAwaiter().GetResult();
            Eq("card", result[0], "cache-hardening: loader may re-enter cache reads");
            Check(!cache.TryGet(key, out hit),
                "cache-hardening: invalidate during load prevents caching");
        }

        // Superseded load: a slow load for key A finishing after key B
        // must not evict B's entry.
        {
            var cache = new SystemCardCache();
            string keyB = SystemCardCache.KeyFor("fa", "Excel");
            var gate = new System.Threading.Tasks.TaskCompletionSource<string[]>();
            var slowA = cache.GetOrLoadAsync(key, () => gate.Task);
            cache.GetOrLoadAsync(keyB, () =>
                System.Threading.Tasks.Task.FromResult(new[] { "fa-card", "" }))
                .GetAwaiter().GetResult();
            gate.SetResult(new[] { "en-card", "" });
            Eq("en-card", slowA.GetAwaiter().GetResult()[0],
                "cache-hardening: superseded waiter still gets its result");
            Check(cache.TryGet(keyB, out hit) && hit[0] == "fa-card",
                "cache-hardening: newer entry survives superseded completion");
            Check(!cache.TryGet(key, out hit),
                "cache-hardening: superseded result not cached");
        }

        // Concurrent waiters share one failure; failure is not cached.
        {
            var cache = new SystemCardCache();
            var gate = new System.Threading.Tasks.TaskCompletionSource<string[]>();
            int loads = 0;
            Func<System.Threading.Tasks.Task<string[]>> loader =
                () => { loads++; return gate.Task; };
            var a = cache.GetOrLoadAsync(key, loader);
            var b = cache.GetOrLoadAsync(key, loader);
            gate.SetException(new InvalidOperationException("detect failed"));
            int faults = 0;
            try { a.GetAwaiter().GetResult(); } catch (InvalidOperationException) { faults++; }
            try { b.GetAwaiter().GetResult(); } catch (InvalidOperationException) { faults++; }
            Eq(2, faults, "cache-hardening: both waiters observe shared failure");
            Eq(1, loads, "cache-hardening: shared failure loaded once");
            Check(!cache.TryGet(key, out hit),
                "cache-hardening: shared failure not cached");
        }
    }

    private static void BackgroundObserverTests()
    {
        // Null task: no-op, completes, no error callback.
        {
            int errors = 0;
            BackgroundTaskObserver.Observe(null, "probe",
                (op, ex) => errors++).GetAwaiter().GetResult();
            Eq(0, errors, "observer: null task is a no-op");
        }

        // Faulted task: reported once with its operation, observer completes.
        {
            string seenOp = null;
            Exception seenEx = null;
            var faulted = System.Threading.Tasks.Task.Run(() =>
            {
                throw new InvalidOperationException("probe down");
            });
            BackgroundTaskObserver.Observe(faulted, "local probe",
                (op, ex) => { seenOp = op; seenEx = ex; })
                .GetAwaiter().GetResult();
            Eq("local probe", seenOp, "observer: fault reports operation");
            Check(seenEx is InvalidOperationException,
                "observer: fault reports exception");
        }

        // Cancelled task: not an error.
        {
            int errors = 0;
            var cts = new System.Threading.CancellationTokenSource();
            cts.Cancel();
            var cancelled = System.Threading.Tasks.Task.Run(() =>
            {
                cts.Token.ThrowIfCancellationRequested();
            }, cts.Token);
            BackgroundTaskObserver.Observe(cancelled, "probe",
                (op, ex) => errors++).GetAwaiter().GetResult();
            Eq(0, errors, "observer: cancellation is not an error");
            cts.Dispose();
        }

        // Throwing error callback cannot fault the observer.
        {
            var faulted = System.Threading.Tasks.Task.Run(() =>
            {
                throw new InvalidOperationException("probe down");
            });
            bool completed = true;
            try
            {
                BackgroundTaskObserver.Observe(faulted, "probe",
                    (op, ex) => { throw new InvalidOperationException("logger down"); })
                    .GetAwaiter().GetResult();
            }
            catch { completed = false; }
            Check(completed, "observer: throwing callback still completes");
        }

        // Successful task: no error callback.
        {
            int errors = 0;
            BackgroundTaskObserver.Observe(
                System.Threading.Tasks.Task.FromResult(0), "probe",
                (op, ex) => errors++).GetAwaiter().GetResult();
            Eq(0, errors, "observer: success stays silent");
        }
    }
}
