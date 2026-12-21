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

        public bool IsExpired(DateTime nowUtc) { return nowUtc >= ExpiresUtc; }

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
                            Environment.GetFolderPath(
                                Environment.SpecialFolder.LocalApplicationData),
                            "OMNIX", "handoff");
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
            if (packet == null || string.IsNullOrWhiteSpace(packet.Body))
                return false;
            lock (Gate)
            {
                try
                {
                    // Re-cap/redact at the storage boundary: a hand-built
                    // packet must not smuggle an unbounded or secret-bearing
                    // body past Create's guarantees.
                    packet.Body = CrossAppHandoff.Cap(
                        LogRedactor.RedactForExport(packet.Body),
                        CrossAppHandoff.MaxBodyChars);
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
                    string tmp = _path + ".tmp";
                    File.WriteAllBytes(tmp, payload);
                    if (File.Exists(_path)) File.Replace(tmp, _path, null);
                    else File.Move(tmp, _path);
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
                var packet = LoadLocked();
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
                var packet = LoadLocked();
                if (packet == null) return null;
                if (packet.IsExpired(nowUtc)) { DeleteLocked(); return null; }
                if (!CrossAppHandoff.CanReceive(packet, targetHost, nowUtc))
                    return null;
                DeleteLocked();
                return packet;
            }
        }

        /// <summary>User discard / cleanup. Best-effort.</summary>
        public void Discard()
        {
            lock (Gate) { DeleteLocked(); }
        }

        private CrossAppHandoffPacket LoadLocked()
        {
            try
            {
                if (!File.Exists(_path)) return null;
                if (new FileInfo(_path).Length > MaxFileBytes * 4) return null;
                byte[] raw = File.ReadAllBytes(_path);
                if (raw.Length == 0) return null;
                string json;
                if (StartsWith(raw, Magic))
                {
                    byte[] plain = Dpapi.Unprotect(
                        raw.Skip(Magic.Length).ToArray());
                    if (plain == null) return null;
                    json = Encoding.UTF8.GetString(plain);
                }
                else json = Encoding.UTF8.GetString(raw);
                var packet = JsonConvert.DeserializeObject<CrossAppHandoffPacket>(json);
                if (packet == null || string.IsNullOrWhiteSpace(packet.Body)
                    || string.IsNullOrWhiteSpace(packet.SourceHost))
                    return null;
                packet.Body = CrossAppHandoff.Cap(packet.Body,
                    CrossAppHandoff.MaxBodyChars);
                return packet;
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
