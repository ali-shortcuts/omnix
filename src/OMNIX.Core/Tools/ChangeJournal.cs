using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

namespace OMNIX.Core.Tools
{
    /// <summary>Review state of one journalled change (competitor pattern P3).</summary>
    public enum JournalState
    {
        /// <summary>Applied; waiting for the user's accept/reject.</summary>
        PendingReview = 0,
        Accepted = 1,
        /// <summary>Rejected and successfully reverted (that change only).</summary>
        Rejected = 2,
        /// <summary>Reject was attempted but the revert failed; change stands.</summary>
        RevertFailed = 3
    }

    /// <summary>How a journalled change can be reverted, if at all. Anything
    /// without a faithful before-snapshot is None: the UI then disables Reject
    /// and says why, instead of pretending an undo exists.</summary>
    public enum JournalRevertKind
    {
        None = 0,
        /// <summary>Restore captured Excel range cells (values/formulas/styles).</summary>
        ExcelRange = 1,
        /// <summary>Delete sheets this change created (table/database builds).</summary>
        ExcelNewSheets = 2,
        /// <summary>Replace the rewritten Word range text with the before text,
        /// only if the after text is still exactly in place.</summary>
        WordRangeText = 3,
        /// <summary>Restore a slide's speaker-notes text.</summary>
        PowerPointNotesText = 4,
        /// <summary>Delete the slide this change inserted (by slide id).</summary>
        PowerPointNewSlide = 5,
        /// <summary>Restore a shape's text (shape.text / table.cell_text).</summary>
        PowerPointShapeText = 6
    }

    /// <summary>One captured Excel cell: value/formula plus the style subset
    /// OMNIX writes can change (number format, font, fill). Borders, merged
    /// areas, validation, conditional formatting and objects are NOT captured;
    /// a revert restores exactly what is stored here and nothing more.</summary>
    public sealed class JournalCellSnapshot
    {
        public int Row;                 // absolute, 1-based
        public int Col;                 // absolute, 1-based
        public string Kind;             // empty|text|number|bool|formula|error
        public string Value;            // formula text, or invariant value text
        public string NumberFormat;
        public string FontName;
        public double FontSize;         // 0 = unknown/mixed
        public int Bold;                // -1 unknown, 0 no, 1 yes
        public int Italic;              // -1 unknown, 0 no, 1 yes
        public string FontColorOle;     // "" = automatic/unknown
        public string FillColorOle;     // "" = no fill/unknown
    }

    /// <summary>Before-state captured at preview time (before anything was
    /// written), sufficient to revert this one change later.</summary>
    public sealed class JournalSnapshot
    {
        public JournalRevertKind Kind;
        public string Sheet;                       // ExcelRange
        public string Address;                     // ExcelRange, A1
        public List<JournalCellSnapshot> Cells;    // ExcelRange
        public List<string> Sheets;                // ExcelNewSheets
        public int WordStart;                      // WordRangeText, char offset
        public string BeforeText;                  // Word/PowerPoint text kinds
        public string AfterText;                   // WordRangeText guard
        public int SlideIndex;                     // PowerPoint kinds, 1-based at capture
        public int SlideId;                        // PowerPointNewSlide, stable id
        public string ShapeName;                   // PowerPointShapeText
        public int TableRow;                       // PowerPointShapeText, 0 = shape text
        public int TableColumn;
        /// <summary>True when the target exceeded the capture cap: the entry is
        /// journalled for review but must not offer a partial revert.</summary>
        public bool Truncated;
    }

    /// <summary>
    /// One applied write, journalled with its exact target citations and
    /// before/after text. Pure data; host adapters capture snapshots and
    /// perform reverts, the store persists entries, the UI renders
    /// accept/reject per entry.
    /// </summary>
    public sealed class JournalEntry
    {
        public string Id;
        public DateTime TimestampUtc;
        public string Host;             // Excel | Word | PowerPoint
        public string ToolName;
        public string CapabilityId;     // execute_office_capability only
        public string Title;
        public string TargetLabel;      // deterministic, e.g. «Sheet» A1:B2 / Slide 3
        public string Before;           // capped preview text
        public string After;            // capped preview text
        public List<CellCitation> Citations;
        public JournalSnapshot Snapshot;
        public JournalState State;
        public string RevertError;

        public bool Reversible
        {
            get
            {
                return Snapshot != null && !Snapshot.Truncated &&
                       Snapshot.Kind != JournalRevertKind.None;
            }
        }

        /// <summary>Accept is a review decision only; the change already stands.</summary>
        public bool Accept()
        {
            if (State == JournalState.Accepted) return true;
            if (State == JournalState.Rejected) return false;
            State = JournalState.Accepted;
            RevertError = null;
            return true;
        }

        /// <summary>Record a reject attempt's outcome. A failed revert keeps
        /// the entry reviewable (the user may fix the blocker and retry, or
        /// accept); a successful one is terminal.</summary>
        public void MarkRejected(bool reverted, string error)
        {
            // Accepted/Rejected are both terminal review decisions (Accept
            // already refuses after Rejected; keep the guard symmetric).
            if (State == JournalState.Rejected || State == JournalState.Accepted) return;
            if (reverted)
            {
                State = JournalState.Rejected;
                RevertError = null;
            }
            else
            {
                State = JournalState.RevertFailed;
                RevertError = ChangeJournalStore.Cap(error, 500);
            }
        }
    }

    /// <summary>
    /// Deterministic target derivation for general (non-database) writes:
    /// exact sheet/range, slide/shape or paragraph citations computed from the
    /// validated tool arguments — never from model prose. Adapters may refine
    /// these with live COM facts (resolved sheet/slide); this is the floor
    /// that guarantees every write preview/journal entry carries a target chip
    /// and a before/after diff line where the arguments name a target.
    /// </summary>
    public static class WriteTargeting
    {
        public sealed class Target
        {
            public string Label;
            public List<CellCitation> Citations = new List<CellCitation>();
        }

        public static Target Derive(string host, string toolName, string argumentsJson)
        {
            var target = new Target();
            JObject root;
            try { root = JObject.Parse(argumentsJson ?? "{}"); }
            catch { return target; }
            JObject args = root;
            string capability = null;
            if (toolName == ToolNames.ExecuteOfficeCapability)
            {
                // A non-string capability must not throw here: Derive runs
                // inside the write-preview path and a cast failure would
                // fail an otherwise valid previewed write.
                capability = Text(root, "capability");
                args = root["args"] as JObject ?? root;
            }
            string sheet = Text(args, "sheet");
            string address = Text(args, "address");
            if (string.IsNullOrEmpty(address)) address = Text(args, "range");

            if (!string.IsNullOrEmpty(address))
            {
                string label = string.IsNullOrEmpty(sheet)
                    ? address : CellCitation.FormatSheetRange(sheet, address, false);
                target.Label = label;
                if (!string.IsNullOrEmpty(sheet))
                    target.Citations.Add(new CellCitation
                    {
                        Sheet = sheet,
                        Address = address,
                        Label = capability ?? toolName,
                        Kind = CitationKind.GeneralTarget
                    });
                return target;
            }
            if (toolName == ToolNames.CreateDataTable || capability == "worksheet.add")
            {
                string name = toolName == ToolNames.CreateDataTable
                    ? Text(root, "sheet") : Text(args, "name");
                if (!string.IsNullOrEmpty(name))
                {
                    target.Label = CellCitation.FormatSheetRange(name, "A1", false);
                    target.Citations.Add(new CellCitation
                    {
                        Sheet = name, Address = "A1",
                        Label = capability ?? toolName,
                        Kind = CitationKind.GeneralTarget
                    });
                }
                return target;
            }
            if (!string.IsNullOrEmpty(sheet))
            {
                target.Label = CellCitation.FormatSheetRange(sheet, "A1", false);
                target.Citations.Add(new CellCitation
                {
                    Sheet = sheet, Address = "A1",
                    Label = capability ?? toolName,
                    Kind = CitationKind.GeneralTarget
                });
                return target;
            }
            string slide = Text(args, "slide");
            if (toolName == ToolNames.InsertSlide) slide = Text(args, "index");
            int slideNumber;
            if (!string.IsNullOrEmpty(slide) &&
                int.TryParse(slide, out slideNumber) && slideNumber > 0)
            {
                slide = slideNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string shape = Text(args, "shape");
                target.Label = "Slide " + slide +
                    (string.IsNullOrEmpty(shape) ? "" : " / " + shape);
                target.Citations.Add(new CellCitation
                {
                    Sheet = target.Label, Address = null,
                    Label = capability ?? toolName,
                    Kind = CitationKind.GeneralTarget
                });
                return target;
            }
            string paragraph = Text(args, "paragraph");
            int paragraphNumber;
            if (!string.IsNullOrEmpty(paragraph) &&
                int.TryParse(paragraph, out paragraphNumber) && paragraphNumber > 0)
            {
                paragraph = paragraphNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
                target.Label = "¶" + paragraph;
                target.Citations.Add(new CellCitation
                {
                    Sheet = target.Label, Address = null,
                    Label = capability ?? toolName,
                    Kind = CitationKind.GeneralTarget
                });
                return target;
            }
            target.Label = capability ?? toolName;
            return target;
        }

        private static string Text(JObject obj, string key)
        {
            if (obj == null) return null;
            var token = obj[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            // Only scalar values can name a target; an object/array here is
            // malformed model output, not a sheet/slide name.
            if (token.Type != JTokenType.String &&
                token.Type != JTokenType.Integer &&
                token.Type != JTokenType.Float) return null;
            string value = token.ToString().Trim();
            return value.Length == 0 ? null : value;
        }
    }

    /// <summary>
    /// Persistent undo journal: %LOCALAPPDATA%\OMNIX\journal\changes.dat,
    /// DPAPI-protected for the current Windows user where available (the
    /// journal holds before-values from the user's documents, so it gets the
    /// same treatment as chat history; plaintext JSON only off-Windows, which
    /// is the test environment). Caps: at most <see cref="MaxEntries"/>
    /// entries, entries older than <see cref="MaxAgeDays"/> days dropped,
    /// before/after text and snapshot sizes capped per entry, whole file
    /// capped by dropping oldest decided entries first. Local only; never
    /// uploaded, never part of the anonymized learning pack.
    /// </summary>
    public sealed class ChangeJournalStore
    {
        public const int MaxEntries = 200;
        public const int MaxAgeDays = 90;
        public const int MaxSnapshotCells = 2000;
        public const int MaxBeforeAfterChars = 4000;
        public const int MaxCellValueChars = 4000;
        private const long MaxFileBytes = 4L * 1024 * 1024;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OMNIXJ01");
        private static readonly object Gate = new object();
        private static ChangeJournalStore _default;

        private readonly string _path;

        public ChangeJournalStore(string path) { _path = path; }

        public static ChangeJournalStore Default
        {
            get
            {
                lock (Gate)
                {
                    if (_default == null)
                    {
                        string dir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "OMNIX", "journal");
                        _default = new ChangeJournalStore(Path.Combine(dir, "changes.dat"));
                    }
                    return _default;
                }
            }
        }

        public static string Cap(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (max <= 0) return "…";
            if (text.Length <= max) return text;
            int cut = max;
            // Never leave a lone high surrogate at the cut (broken JSON/UI).
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut) + "…";
        }

        /// <summary>Normalize an entry for storage: ids, timestamps, caps.
        /// An over-cap snapshot is kept as evidence but marked truncated so
        /// no partial revert is ever offered.</summary>
        public static JournalEntry Prepare(JournalEntry entry)
        {
            if (entry == null) return null;
            if (string.IsNullOrEmpty(entry.Id))
                entry.Id = Guid.NewGuid().ToString("N");
            if (entry.TimestampUtc == default(DateTime))
                entry.TimestampUtc = DateTime.UtcNow;
            entry.Before = Cap(entry.Before, MaxBeforeAfterChars);
            entry.After = Cap(entry.After, MaxBeforeAfterChars);
            entry.Title = Cap(entry.Title, 300);
            entry.TargetLabel = Cap(entry.TargetLabel, 300);
            if (entry.Citations != null && entry.Citations.Count > 60)
                entry.Citations = entry.Citations.Take(60).ToList();
            var snapshot = entry.Snapshot;
            if (snapshot != null)
            {
                if (snapshot.Cells != null)
                {
                    if (snapshot.Cells.Count > MaxSnapshotCells)
                    {
                        snapshot.Truncated = true;
                        snapshot.Cells = snapshot.Cells.Take(MaxSnapshotCells).ToList();
                    }
                    foreach (var cell in snapshot.Cells)
                        if (cell != null)
                        {
                            // A capped cell value is a partial snapshot:
                            // reverting it would restore truncated text/a
                            // broken formula, so it must disable Reject
                            // exactly like the cell-count cap does.
                            if (cell.Value != null && cell.Value.Length > MaxCellValueChars)
                                snapshot.Truncated = true;
                            cell.Value = Cap(cell.Value, MaxCellValueChars);
                        }
                }
                if ((snapshot.BeforeText != null && snapshot.BeforeText.Length > 20000) ||
                    (snapshot.AfterText != null && snapshot.AfterText.Length > 20000))
                    snapshot.Truncated = true;
                snapshot.BeforeText = Cap(snapshot.BeforeText, 20000);
                snapshot.AfterText = Cap(snapshot.AfterText, 20000);
                if (snapshot.Sheets != null && snapshot.Sheets.Count > 40)
                {
                    snapshot.Truncated = true;
                    snapshot.Sheets = snapshot.Sheets.Take(40).ToList();
                }
            }
            return entry;
        }

        /// <summary>Append one applied change and persist. Best-effort: a
        /// journal failure must never fail the write that already happened,
        /// so IO errors are swallowed and reported by the return value.</summary>
        public bool Append(JournalEntry entry)
        {
            if (entry == null) return false;
            lock (Gate)
            {
                try
                {
                    var entries = LoadLocked();
                    entries.Add(Prepare(entry));
                    SaveLocked(ApplyCaps(entries, DateTime.UtcNow));
                    return true;
                }
                catch { return false; }
            }
        }

        /// <summary>Persist a review-state change for an existing entry.</summary>
        public bool UpdateState(JournalEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id)) return false;
            lock (Gate)
            {
                try
                {
                    var entries = LoadLocked();
                    int index = entries.FindIndex(e => e.Id == entry.Id);
                    if (index < 0) entries.Add(Prepare(entry));
                    else entries[index] = Prepare(entry);
                    SaveLocked(ApplyCaps(entries, DateTime.UtcNow));
                    return true;
                }
                catch { return false; }
            }
        }

        public List<JournalEntry> Load()
        {
            lock (Gate)
            {
                try { return ApplyCaps(LoadLocked(), DateTime.UtcNow); }
                catch { return new List<JournalEntry>(); }
            }
        }

        /// <summary>Age + count caps. When over the count cap, oldest decided
        /// (accepted/rejected) entries go first so pending review survives.</summary>
        public static List<JournalEntry> ApplyCaps(List<JournalEntry> entries, DateTime nowUtc)
        {
            if (entries == null) return new List<JournalEntry>();
            var kept = entries
                .Where(e => e != null && (nowUtc - e.TimestampUtc).TotalDays <= MaxAgeDays)
                .OrderBy(e => e.TimestampUtc)
                .ToList();
            while (kept.Count > MaxEntries)
            {
                int decided = kept.FindIndex(e =>
                    e.State == JournalState.Accepted || e.State == JournalState.Rejected);
                kept.RemoveAt(decided >= 0 ? decided : 0);
            }
            return kept;
        }

        private List<JournalEntry> LoadLocked()
        {
            if (!File.Exists(_path)) return new List<JournalEntry>();
            // Bounded read: a corrupt/foreign huge file must not OOM the
            // add-in on every append. Saves cap at MaxFileBytes, so
            // anything far beyond that is not a journal we wrote.
            if (new FileInfo(_path).Length > MaxFileBytes * 4)
                return new List<JournalEntry>();
            byte[] raw = File.ReadAllBytes(_path);
            if (raw.Length == 0) return new List<JournalEntry>();
            string json;
            if (StartsWith(raw, Magic))
            {
                byte[] plain = Dpapi.Unprotect(raw.Skip(Magic.Length).ToArray());
                if (plain == null) return new List<JournalEntry>();
                json = Encoding.UTF8.GetString(plain);
            }
            else json = Encoding.UTF8.GetString(raw);
            var entries = JsonConvert.DeserializeObject<List<JournalEntry>>(json);
            return entries ?? new List<JournalEntry>();
        }

        private void SaveLocked(List<JournalEntry> entries)
        {
            // Whole-file cap: shrink by dropping oldest decided, then oldest.
            string json = JsonConvert.SerializeObject(entries);
            while (Encoding.UTF8.GetByteCount(json) > MaxFileBytes && entries.Count > 1)
            {
                int decided = entries.FindIndex(e =>
                    e.State == JournalState.Accepted || e.State == JournalState.Rejected);
                entries.RemoveAt(decided >= 0 ? decided : 0);
                json = JsonConvert.SerializeObject(entries);
            }
            byte[] plain = Encoding.UTF8.GetBytes(json);
            byte[] payload = plain;
            byte[] protectedBytes = Dpapi.Protect(plain);
            if (protectedBytes != null)
                payload = Magic.Concat(protectedBytes).ToArray();
            else if (Dpapi.IsWindows)
                // DPAPI failed on Windows: the journal holds before-values
                // from user documents and must never silently fall back
                // to plaintext. Append/UpdateState report the failure.
                throw new IOException("DPAPI protection unavailable; journal not written in plaintext.");

            string dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = _path + ".tmp";
            File.WriteAllBytes(tmp, payload);
            if (File.Exists(_path)) File.Replace(tmp, _path, null);
            else File.Move(tmp, _path);
        }

        private static bool StartsWith(byte[] raw, byte[] prefix)
        {
            if (raw.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++)
                if (raw[i] != prefix[i]) return false;
            return true;
        }

        /// <summary>Current-user DPAPI via crypt32 P/Invoke so the pure-logic
        /// test build (net8, any OS) compiles the same file; off-Windows it
        /// returns null and the store falls back to plain JSON (tests only —
        /// real installs are Windows/Office by definition).</summary>
        private static class Dpapi
        {
            private static readonly byte[] Entropy =
                Encoding.UTF8.GetBytes("OMNIX::journal::v1::DPAPI");

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct DataBlob
            {
                public int Size;
                public IntPtr Data;
            }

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
                    return Environment.OSVersion.Platform == PlatformID.Win32NT ||
                           Environment.OSVersion.Platform == PlatformID.Win32Windows;
                }
            }

            public static byte[] Protect(byte[] plain)
            {
                return Crypt(plain, true);
            }

            public static byte[] Unprotect(byte[] cipher)
            {
                return Crypt(cipher, false);
            }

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
                        ? CryptProtectData(ref inBlob, "OMNIX change journal",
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
