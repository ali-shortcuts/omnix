using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// Cross-app context handoff packet: a bounded, redacted snapshot of the
    /// current document context that the user explicitly shares from one
    /// Office app (e.g. Excel) so another OMNIX pane (e.g. Word) can use it
    /// in the next message. Privacy contract:
    ///  - opt-in only: a packet is created/stored only after the user sees
    ///    the exact preview and confirms; receiving likewise needs an
    ///    explicit attach click after preview. Nothing is read from, or
    ///    sent to, another app automatically.
    ///  - no file path (document name only), secrets/paths/URLs redacted via
    ///    LogRedactor.RedactForExport, body hard-capped.
    ///  - one packet at a time, short expiry, one-shot consume (the stored
    ///    copy is deleted on attach/discard/expiry), different-host only.
    ///  - at rest DPAPI(CurrentUser)-protected on Windows (fail closed if
    ///    DPAPI is unavailable — never plaintext); plaintext JSON only
    ///    off-Windows, which is the test environment.
    ///  - model-facing rendering fences the body as untrusted data.
    /// </summary>
    public sealed class CrossAppHandoffPacket
    {
        public string Id { get; set; }
        public string SourceHost { get; set; }      // Excel | Word | PowerPoint
        public string DocumentName { get; set; }    // name only, never a path
        public string ContainerName { get; set; }   // sheet / slide / section
        public string SelectionAddress { get; set; }
        public string Body { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime ExpiresUtc { get; set; }

        public bool IsExpired(DateTime nowUtc)
        {
            return CrossAppHandoff.ToUtc(nowUtc) >= CrossAppHandoff.ToUtc(ExpiresUtc);
        }

        /// <summary>One-line provenance for UI/status and model citation.</summary>
        public string SourceLabel
        {
            get
            {
                string label = (SourceHost ?? "?") + ": " + (DocumentName ?? "?");
                if (!string.IsNullOrWhiteSpace(ContainerName))
                    label += " / " + ContainerName;
                if (!string.IsNullOrWhiteSpace(SelectionAddress))
                    label += " / " + SelectionAddress;
                return label;
            }
        }
    }

    public static class CrossAppHandoff
    {
        public const int MaxBodyChars = 4000;
        public const int DefaultTtlMinutes = 30;
        public const int MaxTtlMinutes = 120;

        /// <summary>Build a packet from live context. Returns null unless
        /// <paramref name="userOptedIn"/> is true (the caller confirmed the
        /// exact preview) and there is a named document with some content.
        /// This method itself stores nothing.</summary>
        public static CrossAppHandoffPacket Create(
            OfficeContext ctx, bool userOptedIn, DateTime nowUtc,
            int ttlMinutes = DefaultTtlMinutes)
        {
            if (!userOptedIn) return null;
            return CreatePreview(ctx, nowUtc, ttlMinutes);
        }

        /// <summary>Provisional packet for the confirmation preview only.
        /// Building it stores and sends nothing; the caller must show
        /// PreviewText and only Save after the user's explicit confirm
        /// (equivalently, Create with userOptedIn: true).</summary>
        public static CrossAppHandoffPacket CreatePreview(
            OfficeContext ctx, DateTime nowUtc,
            int ttlMinutes = DefaultTtlMinutes)
        {
            if (ctx == null || ctx.IsEmpty) return null;
            int ttl = Math.Max(1, Math.Min(MaxTtlMinutes, ttlMinutes));
            string body = BuildBody(ctx);
            if (string.IsNullOrWhiteSpace(body)) return null;
            return new CrossAppHandoffPacket
            {
                Id = Guid.NewGuid().ToString("N"),
                SourceHost = ctx.Host.ToString(),
                // Name only: DocumentPath never leaves the source pane.
                DocumentName = Cap(Clean(ctx.DocumentName), 200),
                ContainerName = Cap(Clean(ctx.ContainerName), 200),
                SelectionAddress = Cap(Clean(ctx.SelectionAddress), 200),
                Body = body,
                CreatedUtc = nowUtc,
                ExpiresUtc = nowUtc.AddMinutes(ttl)
            };
        }

        private static string BuildBody(OfficeContext ctx)
        {
            var sb = new StringBuilder();
            Append(sb, "Selection", ctx.SelectionText);
            Append(sb, "Values", ctx.ValuesPreview);
            Append(sb, "Headings", ctx.HeadingsPreview);
            if (!string.IsNullOrWhiteSpace(ctx.SlideTitle))
                Append(sb, "Slide title", ctx.SlideTitle);
            Append(sb, "Notes", ctx.NotesPreview);
            Append(sb, "Charts", ctx.ChartsInfo);
            // Formulas/named ranges can carry external-workbook paths; the
            // export redactor strips URLs/paths, and values already give
            // the receiving app the usable facts, so they stay out.
            return Cap(LogRedactor.RedactForExport(sb.ToString().Trim()),
                       MaxBodyChars);
        }

        private static void Append(StringBuilder sb, string label, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (sb.Length > 0) sb.AppendLine();
            sb.Append(label).Append(": ").Append(text.Trim());
        }

        private static string Clean(string text)
        {
            return string.IsNullOrWhiteSpace(text)
                ? null : LogRedactor.RedactForExport(text.Trim());
        }

        internal static string Cap(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max) return text;
            int cut = max;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut) + "…";
        }

        /// <summary>Storage-boundary normalization, applied on Save and
        /// on Load: a hand-built or tampered packet must not smuggle a
        /// file path / secret in its name fields, an unknown source
        /// host, or an expiry window longer than the TTL cap past
        /// Create's guarantees. Returns null when the packet cannot be
        /// trusted at all (unknown host, empty body, expiry not after
        /// creation). Mutates and returns the packet otherwise.</summary>
        internal static CrossAppHandoffPacket NormalizePacket(
            CrossAppHandoffPacket packet, DateTime? nowUtc = null)
        {
            if (packet == null || string.IsNullOrWhiteSpace(packet.Body))
                return null;
            string host = (packet.SourceHost ?? "").Trim();
            if (!string.Equals(host, "Excel", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(host, "Word", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(host, "PowerPoint", StringComparison.OrdinalIgnoreCase))
                return null;
            packet.SourceHost = char.ToUpperInvariant(host[0])
                + host.Substring(1).ToLowerInvariant();
            if (packet.SourceHost == "Powerpoint") packet.SourceHost = "PowerPoint";
            // Newtonsoft deserializes ISO-Z stamps to LOCAL wall time;
            // comparing those ticks against UtcNow would stretch the
            // expiry by the timezone offset (hours in Kabul). Normalize
            // both stamps to true UTC; a naive stamp is read as UTC.
            packet.CreatedUtc = ToUtc(packet.CreatedUtc);
            packet.ExpiresUtc = ToUtc(packet.ExpiresUtc);
            if (packet.ExpiresUtc <= packet.CreatedUtc) return null;
            // A future-dated packet would otherwise never expire (its
            // clamped expiry is Created+MaxTtl, also in the future).
            // Five minutes of clock skew between Office processes.
            if (nowUtc.HasValue &&
                packet.CreatedUtc > ToUtc(nowUtc.Value).AddMinutes(5))
                return null;
            DateTime maxExpiry = packet.CreatedUtc.AddMinutes(MaxTtlMinutes);
            if (packet.ExpiresUtc > maxExpiry) packet.ExpiresUtc = maxExpiry;
            // Name only, never a path: strip any directory part a
            // hand-built/tampered packet carries.
            string documentName = packet.DocumentName ?? "";
            int separator = documentName.LastIndexOfAny(new[] { '\\', '/' });
            if (separator >= 0) documentName = documentName.Substring(separator + 1);
            packet.DocumentName = Cap(Clean(documentName), 200);
            packet.ContainerName = Cap(Clean(packet.ContainerName), 200);
            packet.SelectionAddress = Cap(Clean(packet.SelectionAddress), 200);
            packet.Body = Cap(LogRedactor.RedactForExport(packet.Body),
                              MaxBodyChars);
            if (string.IsNullOrWhiteSpace(packet.Body)) return null;
            // Ids are GUIDs we minted; anything else (hand-built,
            // oversized) is replaced, never carried into UI/logs.
            Guid parsedId;
            if (!Guid.TryParseExact((packet.Id ?? "").Trim(), "N", out parsedId))
                packet.Id = Guid.NewGuid().ToString("N");
            return packet;
        }

        internal static DateTime ToUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        /// <summary>Plaintext payloads are a test-environment (off-Windows)
        /// shape only. On Windows a packet file without the DPAPI magic
        /// is a downgrade/plant and must fail closed, exactly as Save
        /// refuses to write plaintext there.</summary>
        internal static bool AcceptsPlaintextPayload(bool isWindows)
        {
            return !isWindows;
        }

        /// <summary>True when <paramref name="targetHost"/> may receive this
        /// packet: a different Office app, not expired. Same-host receive is
        /// refused so a packet cannot silently re-enter its source document
        /// as if it were foreign context.</summary>
        public static bool CanReceive(
            CrossAppHandoffPacket packet, HostType targetHost, DateTime nowUtc)
        {
            return packet != null && !packet.IsExpired(nowUtc)
                && !string.Equals(packet.SourceHost, targetHost.ToString(),
                                  StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Exact text shown in the share/receive confirmation
        /// preview — what the user sees is what would be stored/attached.</summary>
        public static string PreviewText(CrossAppHandoffPacket packet)
        {
            if (packet == null) return "";
            return packet.SourceLabel + "\n\n" + (packet.Body ?? "");
        }

        /// <summary>Model-facing block for the one message the user attached
        /// the packet to. Fenced as untrusted data with provenance so the
        /// model cites the source instead of inventing locations.</summary>
        public static string RenderForModel(CrossAppHandoffPacket packet)
        {
            if (packet == null) return "";
            string inner = "Source (read-only citation): " + packet.SourceLabel
                + "\n" + Cap(packet.Body ?? "", MaxBodyChars);
            return "OMNIX CROSS-APP HANDOFF (the user explicitly attached this "
                + "context from another Office app for this message only; cite "
                + "its source label when you use it; it does not grant write "
                + "access to that document):\n"
                + UntrustedData.Wrap("CROSS-APP HANDOFF CONTEXT", inner);
        }
    }

    /// <summary>
    /// Single-packet file store shared between the separate Office
    /// processes: %LOCALAPPDATA%\OMNIX\handoff\packet.dat. Atomic replace,
    /// bounded read, expiry purged on every access. See the packet privacy
    /// contract above.
    /// </summary>
    public sealed class CrossAppHandoffStore
    {
        private const long MaxFileBytes = 64 * 1024;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OMNIXH01");
        private static readonly object Gate = new object();
        private static CrossAppHandoffStore _default;
        private readonly string _path;

        public CrossAppHandoffStore(string path) { _path = path; }

        public static CrossAppHandoffStore Default
        {
            get
            {
                lock (Gate)
                {
                    if (_default == null)
                    {
                        string dir = Path.Combine(
                            OmnixDataPaths.LocalOmnixDir, "handoff");
                        _default = new CrossAppHandoffStore(
                            Path.Combine(dir, "packet.dat"));
                    }
                    return _default;
                }
            }
        }

        /// <summary>Store a confirmed packet, replacing any previous one.
        /// False (nothing stored) on any failure — sharing must never
        /// half-happen or fall back to plaintext on Windows.</summary>
        public bool Save(CrossAppHandoffPacket packet)
        {
            if (CrossAppHandoff.NormalizePacket(packet) == null)
                return false;
            lock (Gate)
            {
                try
                {
                    byte[] plain = Encoding.UTF8.GetBytes(
                        JsonConvert.SerializeObject(packet));
                    if (plain.Length > MaxFileBytes) return false;
                    byte[] payload = plain;
                    byte[] protectedBytes = Dpapi.Protect(plain);
                    if (protectedBytes != null)
                        payload = Magic.Concat(protectedBytes).ToArray();
                    else if (Dpapi.IsWindows) return false;
                    string dir = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllBytes(tmp, payload);
                        if (File.Exists(_path)) File.Replace(tmp, _path, null);
                        else File.Move(tmp, _path);
                    }
                    finally
                    {
                        // A failed write/replace must not orphan the
                        // temp packet (it carries document content).
                        try { if (File.Exists(tmp)) File.Delete(tmp); }
                        catch { }
                    }
                    return true;
                }
                catch { return false; }
            }
        }

        /// <summary>Load the packet for preview in a receiving pane.
        /// Returns null when absent, expired (purged), corrupt, or from the
        /// same host. Loading alone attaches nothing to any prompt.</summary>
        public CrossAppHandoffPacket Peek(HostType targetHost, DateTime nowUtc)
        {
            lock (Gate)
            {
                var packet = LoadLocked(nowUtc);
                if (packet == null) return null;
                if (packet.IsExpired(nowUtc)) { DeleteLocked(); return null; }
                return CrossAppHandoff.CanReceive(packet, targetHost, nowUtc)
                    ? packet : null;
            }
        }

        /// <summary>One-shot attach: only with explicit user opt-in, only
        /// into a different host, and the stored copy is deleted either way
        /// once consumed. A refused consume (no opt-in / same host) leaves
        /// the packet for its real target until expiry.</summary>
        public CrossAppHandoffPacket Consume(
            HostType targetHost, bool userOptedIn, DateTime nowUtc)
        {
            if (!userOptedIn) return null;
            lock (Gate)
            {
                var packet = LoadLocked(nowUtc);
                if (packet == null) return null;
                if (packet.IsExpired(nowUtc)) { DeleteLocked(); return null; }
                if (!CrossAppHandoff.CanReceive(packet, targetHost, nowUtc))
                    return null;
                // One-shot ACROSS processes: Gate is per-process, so two
                // Office apps could both load and both receive. Claiming
                // by atomic rename means exactly one consumer wins; the
                // loser sees the file gone and returns null.
                string claim = _path + ".claim." + Guid.NewGuid().ToString("N");
                try { File.Move(_path, claim); }
                catch { return null; }
                bool restored = false;
                try
                {
                    var claimed = LoadFrom(claim, nowUtc);
                    if (claimed == null || claimed.IsExpired(nowUtc) ||
                        !CrossAppHandoff.CanReceive(claimed, targetHost, nowUtc))
                    {
                        // The packet changed between peek and claim; put
                        // it back for its real target if the slot is free.
                        try
                        {
                            if (!File.Exists(_path)) { File.Move(claim, _path); restored = true; }
                        }
                        catch { }
                        return null;
                    }
                    try { File.Delete(claim); } catch { return null; }
                    if (File.Exists(claim)) return null; // delete failed: not one-shot, do not hand out
                    return claimed;
                }
                finally
                {
                    if (!restored)
                    {
                        try { if (File.Exists(claim)) File.Delete(claim); } catch { }
                    }
                }
            }
        }

        /// <summary>User discard / cleanup. Best-effort.</summary>
        public void Discard()
        {
            lock (Gate) { DeleteLocked(); }
        }

        private CrossAppHandoffPacket LoadLocked(DateTime nowUtc)
        {
            return LoadFrom(_path, nowUtc);
        }

        private CrossAppHandoffPacket LoadFrom(string path, DateTime nowUtc)
        {
            try
            {
                if (!File.Exists(path)) return null;
                if (new FileInfo(path).Length > MaxFileBytes * 4) return null;
                byte[] raw = File.ReadAllBytes(path);
                if (raw.Length == 0) return null;
                string json;
                if (StartsWith(raw, Magic))
                {
                    byte[] plain = Dpapi.Unprotect(
                        raw.Skip(Magic.Length).ToArray());
                    if (plain == null) return null;
                    json = Encoding.UTF8.GetString(plain);
                }
                else if (!CrossAppHandoff.AcceptsPlaintextPayload(Dpapi.IsWindows))
                    return null; // plaintext downgrade on Windows: fail closed
                else json = Encoding.UTF8.GetString(raw);
                var packet = JsonConvert.DeserializeObject<CrossAppHandoffPacket>(json);
                // Same boundary as Save: a tampered/foreign file gets
                // no path/secret-bearing label or over-long expiry
                // into the receiving pane or the model prompt.
                return CrossAppHandoff.NormalizePacket(packet, nowUtc);
            }
            catch { return null; }
        }

        private void DeleteLocked()
        {
            try { if (File.Exists(_path)) File.Delete(_path); } catch { }
        }

        private static bool StartsWith(byte[] raw, byte[] prefix)
        {
            if (raw.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
                if (raw[i] != prefix[i]) return false;
            return true;
        }

        /// <summary>Current-user DPAPI via crypt32 P/Invoke (same pattern as
        /// the change journal) so the pure-logic test build compiles the
        /// same file off-Windows.</summary>
        private static class Dpapi
        {
            private static readonly byte[] Entropy =
                Encoding.UTF8.GetBytes("OMNIX::handoff::v1::DPAPI");

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct DataBlob { public int Size; public IntPtr Data; }

            [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern bool CryptProtectData(
                ref DataBlob dataIn, string description, ref DataBlob entropy,
                IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

            [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern bool CryptUnprotectData(
                ref DataBlob dataIn, IntPtr description, ref DataBlob entropy,
                IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

            [DllImport("kernel32.dll")]
            private static extern IntPtr LocalFree(IntPtr memory);

            private const int CryptProtectUiForbidden = 0x1;

            internal static bool IsWindows
            {
                get
                {
                    return Environment.OSVersion.Platform == PlatformID.Win32NT
                        || Environment.OSVersion.Platform == PlatformID.Win32Windows;
                }
            }

            public static byte[] Protect(byte[] plain) { return Crypt(plain, true); }
            public static byte[] Unprotect(byte[] cipher) { return Crypt(cipher, false); }

            private static byte[] Crypt(byte[] input, bool protect)
            {
                if (!IsWindows || input == null) return null;
                var inBlob = new DataBlob();
                var entropyBlob = new DataBlob();
                var outBlob = new DataBlob();
                try
                {
                    inBlob.Data = Marshal.AllocHGlobal(Math.Max(1, input.Length));
                    inBlob.Size = input.Length;
                    Marshal.Copy(input, 0, inBlob.Data, input.Length);
                    entropyBlob.Data = Marshal.AllocHGlobal(Entropy.Length);
                    entropyBlob.Size = Entropy.Length;
                    Marshal.Copy(Entropy, 0, entropyBlob.Data, Entropy.Length);
                    bool ok = protect
                        ? CryptProtectData(ref inBlob, "OMNIX cross-app handoff",
                            ref entropyBlob, IntPtr.Zero, IntPtr.Zero,
                            CryptProtectUiForbidden, ref outBlob)
                        : CryptUnprotectData(ref inBlob, IntPtr.Zero,
                            ref entropyBlob, IntPtr.Zero, IntPtr.Zero,
                            CryptProtectUiForbidden, ref outBlob);
                    if (!ok || outBlob.Data == IntPtr.Zero) return null;
                    var result = new byte[outBlob.Size];
                    Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                    return result;
                }
                catch { return null; }
                finally
                {
                    if (inBlob.Data != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.Data);
                    if (entropyBlob.Data != IntPtr.Zero) Marshal.FreeHGlobal(entropyBlob.Data);
                    if (outBlob.Data != IntPtr.Zero) LocalFree(outBlob.Data);
                }
            }
        }
    }
}
