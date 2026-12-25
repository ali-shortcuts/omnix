using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;
using OMNIX.Core.Logging;

// Provider/agent/settings particle hunt (net0707, 2026-12-24 07:07):
// 0607 backlog -- whitespace heartbeat drip, AggregateException
// pre-send classification, BodyRetryAfter key priority, IsCompleteData
// quadratic reparse, known-secret redaction O(secrets x length).
// Mocked shapes only; no live provider.
public static class BughuntNet0707Tests
{
    // Stream that returns exactly one queued chunk per read, so drip
    // behaviour (one socket read at a time) is reproducible.
    private sealed class ChunkStream : Stream
    {
        private readonly Queue<byte[]> _chunks;
        public ChunkStream(params string[] chunks)
        {
            _chunks = new Queue<byte[]>(
                chunks.Select(c => Encoding.UTF8.GetBytes(c)));
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_chunks.Count == 0) return 0;
            byte[] chunk = _chunks.Dequeue();
            int n = Math.Min(count, chunk.Length);
            Array.Copy(chunk, 0, buffer, offset, n);
            return n;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset,
            int count, CancellationToken cancellationToken)
        {
            return Task.FromResult(Read(buffer, offset, count));
        }
        public override long Seek(long offset, SeekOrigin origin)
        { throw new NotSupportedException(); }
        public override void SetLength(long value)
        { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count)
        { throw new NotSupportedException(); }
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Whitespace-only drip must not heartbeat: a dead endpoint
        //    trickling spaces reset the stall watchdog forever (the
        //    partial line "only spacing so far" counted as protocol,
        //    and spaces after "data:" kept the head matching).
        {
            int beats = 0;
            SseLineReader.ReadDataLines(
                new ChunkStream(" ", "  ", "\t", "   "),
                CancellationToken.None, () => beats++).ToList();
            check(beats == 0,
                "net0707: whitespace-only drip earns no heartbeat");
            int beats2 = 0;
            var lines = SseLineReader.ReadDataLines(
                new ChunkStream("data: {\"a\":", "   ", "  ",
                    "1}\n\n"),
                CancellationToken.None, () => beats2++).ToList();
            // Real protocol bytes + blank-line dispatch heartbeat;
            // the two whitespace chunks in between add none.
            check(lines.Count == 1 && beats2 <= 3,
                "net0707: whitespace after data: adds no heartbeat");
            int beats3 = 0;
            SseLineReader.ReadNdjsonLines(
                new ChunkStream("  ", "\t "),
                CancellationToken.None, () => beats3++).ToList();
            check(beats3 == 0,
                "net0707: NDJSON whitespace drip earns no heartbeat");
        }

        // 2. AggregateException pre-send: net48 HttpClient can wrap
        //    the real DNS/connect failure as a non-first inner of an
        //    AggregateException; the single-chain walk missed it and
        //    a provably-unsent turn was never retried. A post-send
        //    inner anywhere still vetoes (fail closed).
        check(ProviderProtocol.IsPreSendTransportFailure(
                new AggregateException(new InvalidOperationException(),
                    new WebException("dns",
                        WebExceptionStatus.NameResolutionFailure))),
            "net0707: aggregate DNS inner is pre-send");
        check(ProviderProtocol.IsPreSendTransportFailure(
                new System.Net.Http.HttpRequestException("wrap",
                    new AggregateException(new InvalidOperationException(),
                        new SocketException(
                            (int)SocketError.ConnectionRefused)))),
            "net0707: nested aggregate refused is pre-send");
        check(!ProviderProtocol.IsPreSendTransportFailure(
                new AggregateException(
                    new WebException("dns",
                        WebExceptionStatus.NameResolutionFailure),
                    new SocketException(
                        (int)SocketError.ConnectionReset))),
            "net0707: post-send inner vetoes aggregate pre-send");
        check(!ProviderProtocol.IsPreSendTransportFailure(
                new AggregateException(new InvalidOperationException(),
                    new IOException("reset"))),
            "net0707: aggregate without pre-send evidence stays uncertain");

        // 3. BodyRetryAfter priority matches parsed-JSON priority:
        //    second-valued keys beat millisecond keys regardless of
        //    document order (raw scan had retry_after_ms ahead of
        //    retry_after, so 500ms shadowed a real 30s).
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retry_after\":30,\"retry_after_ms\":500}") == 30,
            "net0707: retry_after beats later retry_after_ms");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retry_after_ms\":500,\"retry_after\":30}") == 30,
            "net0707: retry_after beats earlier retry_after_ms");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retryAfterMs\":500,\"retryAfter\":12}") == 12,
            "net0707: retryAfter beats retryAfterMs");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                "{\"retry_after\":\"soon\",\"retry_after_ms\":2000}") == 2,
            "net0707: invalid seconds value falls through to ms");

        // 4. Multi-line pretty JSON: completeness must not reparse
        //    the whole growing buffer per data line (quadratic).
        //    Correctness: one dispatch, braces/escapes inside strings
        //    do not fake balance, next chunk stays separate.
        {
            var sb = new StringBuilder();
            sb.Append("data: {\"choices\":[{\"delta\":{\"content\":\"");
            for (int i = 0; i < 4000; i++)
                sb.Append("data: abc}]{\\\"def\n");
            sb.Append("data: \"}}]}\n\n");
            sb.Append("data: {\"second\":true}\n\n");
            var watch = Stopwatch.StartNew();
            var lines = SseLineReader.ReadDataLines(
                new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString())),
                CancellationToken.None).ToList();
            watch.Stop();
            check(lines.Count == 2 &&
                  lines[1].Contains("\"second\""),
                "net0707: 4000-line pretty JSON dispatches once, next chunk separate");
            check(watch.ElapsedMilliseconds < 4000,
                "net0707: multi-line completeness is not quadratic (" +
                watch.ElapsedMilliseconds + "ms)");
        }

        // 5. Known-secret redaction: whitespace-split search must not
        //    rebuild the normalized text per registered secret form
        //    (O(secrets x length) on every log line). Correctness:
        //    split + exact + repeated occurrences all redacted.
        try
        {
            LogRedactor.ClearKnownSecretsForTests();
            for (int i = 0; i < 200; i++)
                LogRedactor.RegisterKnownSecret(
                    "sk-testsecret" + i.ToString("D4") + "-abcdefghij");
            var fillerBuilder = new StringBuilder();
            while (fillerBuilder.Length < 200 * 1024)
                fillerBuilder.Append("lorem ipsum dolor sit amet ");
            string filler = fillerBuilder.ToString();
            string text = filler +
                " split sk-testsecret0042-\n  abcdefghij end " +
                "exact sk-testsecret0007-abcdefghij " +
                "again sk-testsecret0042- abcdefghij done";
            var watch = Stopwatch.StartNew();
            string redacted = LogRedactor.Redact(text);
            watch.Stop();
            check(!redacted.Contains("testsecret0042") &&
                  !redacted.Contains("testsecret0007"),
                "net0707: split and exact known secrets redacted among many");
            check(watch.ElapsedMilliseconds < 4000,
                "net0707: known-secret redaction is not O(secrets x length) (" +
                watch.ElapsedMilliseconds + "ms)");
        }
        finally { LogRedactor.ClearKnownSecretsForTests(); }

        // 6. Pending model for an INVALID pending provider must not
        //    land on the currently selected provider (selected model
        //    stays); a model-only pending still applies.
        {
            var s = OmnixSettings.CreateDefaults();
            s.SelectedProviderId = "groq";
            s.Models["groq"] = "groq-own-model";
            s.PendingProviderId = "removed-provider";
            s.PendingModel = "foreign-model";
            ModelSelfAccess.ApplyPending(s);
            check(s.SelectedProviderId == "groq" &&
                  s.Models["groq"] == "groq-own-model" &&
                  s.PendingProviderId == null && s.PendingModel == null,
                "net0707: pending model of invalid provider dropped, selected stays");
            s.PendingModel = "groq-new-model";
            ModelSelfAccess.ApplyPending(s);
            check(s.Models["groq"] == "groq-new-model",
                "net0707: model-only pending still applies to selected provider");
        }

        // 7. Health cooldown key: endpoint path case is significant
        //    (tenant paths), scheme/host case is not. ProviderHealth
        //    is not compiled into this test host (WPF deps via
        //    OmnixErrors), so assert the source shape.
        {
            string health = "";
            string cwd = Directory.GetCurrentDirectory();
            for (int i = 0; i < 8 && cwd != null; i++)
            {
                string candidate = Path.Combine(cwd, "src", "OMNIX.Core",
                    "AiGateway", "ProviderHealth.cs");
                if (File.Exists(candidate))
                { health = File.ReadAllText(candidate); break; }
                cwd = Path.GetDirectoryName(cwd);
            }
            check(health.Contains("StableTag(path)") &&
                  !health.Contains("path.ToLowerInvariant()"),
                "net0707: health key preserves endpoint path case");
        }

        // 8. Duplicate fingerprint: distinct large integers must not
        //    collapse through double; respellings still match.
        check(DuplicateCallBreaker.Fingerprint("tool",
                  "{\"value\":9007199254740992}") !=
              DuplicateCallBreaker.Fingerprint("tool",
                  "{\"value\":9007199254740993}"),
            "net0707: fingerprint distinguishes large integers");
        check(DuplicateCallBreaker.Fingerprint("tool",
                  "{\"value\":-9007199254740993}") !=
              DuplicateCallBreaker.Fingerprint("tool",
                  "{\"value\":-9007199254740992}"),
            "net0707: fingerprint distinguishes negative large integers");
    }
}
