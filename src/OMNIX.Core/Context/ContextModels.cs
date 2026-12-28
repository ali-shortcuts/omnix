using System;

namespace OMNIX.Core.Context
{
    public enum HostType
    {
        Excel,
        Word,
        PowerPoint
    }

    /// <summary>
    /// Standardized document state produced by each host adapter (spec Section 3, Layer 3).
    /// Every host funnels its data into this shared structure so the rest of OMNIX is host-agnostic.
    /// </summary>
    public sealed class OfficeContext
    {
        public HostType Host { get; set; }

        public string DocumentName { get; set; }
        public string DocumentPath { get; set; }

        /// <summary>Excel: worksheet name. PowerPoint: "Slide 3". Word: section/headline summary.</summary>
        public string ContainerName { get; set; }

        /// <summary>Excel: "$A$1:$F$50". Word/PPT: first words of selection.</summary>
        public string SelectionAddress { get; set; }
        public string SelectionText { get; set; }
        public int SheetIndex { get; set; }
        public int SheetCount { get; set; }
        public int ActiveRow { get; set; }
        public int ActiveColumn { get; set; }
        public string ActiveCellAddress { get; set; }
        public string ActiveCellValue { get; set; }
        public string ActiveCellFormula { get; set; }
        public string ColumnHeader { get; set; }
        public string RowLabel { get; set; }

        public string ExactLocationText()
        {
            if (Host != HostType.Excel) return SelectionAddress ?? "";
            return "workbook=" + (DocumentName ?? "") +
                "; sheet=" + (ContainerName ?? "") +
                " (" + SheetIndex + "/" + SheetCount + ")" +
                "; activeCell=" + (ActiveCellAddress ?? SelectionAddress ?? "") +
                "; column=" + ActiveColumn + "; row=" + ActiveRow +
                "; selection=" + (SelectionAddress ?? "") +
                "; value=" + (ActiveCellValue ?? "") +
                "; formula=" + (ActiveCellFormula ?? "") +
                "; columnHeader=" + (ColumnHeader ?? "") +
                "; rowLabel=" + (RowLabel ?? "");
        }

        public string ValuesPreview { get; set; }
        public string FormulasPreview { get; set; }
        public string NamedRanges { get; set; }
        public string HeadingsPreview { get; set; }
        public string ChartsInfo { get; set; }
        public string NotesPreview { get; set; }

        public int SlideCount { get; set; }
        public int CurrentSlideIndex { get; set; }
        public string SlideTitle { get; set; }

        public bool HasTrackChanges { get; set; }
        public int CommentCount { get; set; }

        public bool IsEmpty
        {
            get { return string.IsNullOrEmpty(DocumentName); }
        }

        /// <summary>Compact one-line summary for the context bar (spec Section 5).</summary>
        public string ContextBarText
        {
            get { return ContextBarTextFor(null, false); }
        }

        /// <summary>
        /// Context-bar text with the one non-brand word ("Slide") in the
        /// selected UI language: <paramref name="slideTemplate"/> is the
        /// localized "Slide {0}" / "اسلاید {0}" format (null = English).
        /// Host/document/sheet/address stay verbatim; the caller bidi-
        /// isolates the composed line for display.
        /// </summary>
        public string ContextBarTextFor(string slideTemplate, bool persianDigits)
        {
            if (IsEmpty) return "—";
            switch (Host)
            {
                case HostType.Excel:
                    return "Excel: " + DocumentName + " / " + (ContainerName ?? "?")
                         + ExactCellText(SelectionAddress, persianDigits) +
                         (string.IsNullOrEmpty(ActiveCellValue) ? "" :
                          " = " + ActiveCellValue);
                case HostType.Word:
                    return "Word: " + DocumentName
                         + (string.IsNullOrEmpty(SelectionAddress) ? "" : " / " + SelectionAddress);
                case HostType.PowerPoint:
                    string slide = CurrentSlideIndex > 0
                        ? " / " + (string.IsNullOrEmpty(slideTemplate)
                            ? "Slide " + CurrentSlideIndex
                            : Localization.BidiText.LocalizeDigits(
                                string.Format(slideTemplate, CurrentSlideIndex),
                                persianDigits))
                        : "";
                    return "PowerPoint: " + DocumentName + slide
                         + (string.IsNullOrEmpty(SelectionAddress) ? "" : " / " + SelectionAddress);
                default:
                    return DocumentName;
            }
        }
        private static string ExactCellText(string address, bool persian)
        {
            if (string.IsNullOrWhiteSpace(address)) return "";
            string a = address.Trim().Replace("$", "");
            var m = System.Text.RegularExpressions.Regex.Match(a,
                @"^([A-Za-z]+)([0-9]+)(?::([A-Za-z]+)([0-9]+))?$");
            if (!m.Success) return " / " + a;
            string col = m.Groups[1].Value.ToUpperInvariant();
            string row = Localization.BidiText.LocalizeDigits(m.Groups[2].Value, persian);
            string cell = col + m.Groups[2].Value;
            if (m.Groups[3].Success)
                cell += ":" + m.Groups[3].Value.ToUpperInvariant() + m.Groups[4].Value;
            return persian
                ? " / " + cell + " (ستون " + col + "، ردیف " + row + ")"
                : " / " + cell + " (column " + col + ", row " + row + ")";
        }
    }

    /// <summary>Pure host-input guards (no COM) shared by the adapters and
    /// capability engines, kept here so they are unit-testable off Windows.</summary>
    public static class HostGuards
    {
        /// <summary>Excel worksheet name rules (Microsoft Support, "Rename a
        /// worksheet"): 1-31 chars, none of : \ / ? * [ ], not blank, must
        /// not begin or end with an apostrophe, not the reserved name
        /// "History". Control characters are also refused by Excel.</summary>
        public static bool IsValidWorksheetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string n = name.Trim();
            if (n.Length < 1 || n.Length > 31) return false;
            if (n.IndexOfAny(new[] { ':', '\\', '/', '?', '*', '[', ']' }) >= 0) return false;
            if (n[0] == '\'' || n[n.Length - 1] == '\'') return false;
            foreach (char c in n)
                if (char.IsControl(c)) return false;
            // Bidi overrides/isolates/marks, BOM/soft-hyphen
            // and lone surrogates spoof the tab or break COM
            // conversion; DatabaseSpec/ExcelTableBuilder
            // already refuse them, capability create/rename/
            // copy must too. ZWNJ/ZWJ stay allowed.
            if (OMNIX.Core.Agent.Database.DatabaseSpecParser
                    .HasUnsafeText(n)) return false;
            if (string.Equals(n, "History", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        /// <summary>Excel defined-name / table-name rules (Microsoft, "Define
        /// and use names in formulas"; MS-XLSB XLNameWideString): 1-255
        /// chars, first char a letter (any script, e.g. Persian), "_" or
        /// "\", remaining chars letters/digits/period/underscore, never a
        /// cell reference (A1 or R1C1 form), never the single letters
        /// C/c/R/r, never a reserved print/filter name. Names outside the
        /// worksheet grid (e.g. XFE1) are not cell references and stay
        /// legal. Legacy Excel also accepted '?' and '\' after the first
        /// character; Microsoft's current syntax does not, and '?'
        /// doubles as a wildcard in criteria, so OMNIX deliberately
        /// stays fail-closed there (pinned db0707d26).</summary>
        public static bool IsValidDefinedName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string n = name.Trim();
            if (n.Length < 1 || n.Length > 255) return false;
            // Scalar-wise: char.IsLetter on a surrogate half
            // rejected every astral-plane letter/digit name
            // (Deseret, mathematical digits) Excel allows.
            // The 255 cap stays UTF-16 units, as stored.
            if (!(IsNameLetter(n, 0) || n[0] == '_' || n[0] == '\\'))
                return false;
            for (int i = ScalarLength(n, 0); i < n.Length;
                 i += ScalarLength(n, i))
                if (!(IsNameLetterOrDigit(n, i) ||
                      n[i] == '.' || n[i] == '_'))
                    return false;
            if (n.Length == 1 && (n[0] == 'C' || n[0] == 'c' || n[0] == 'R' || n[0] == 'r'))
                return false;
            if (IsA1CellReference(n) || IsR1C1Reference(n)) return false;
            if (string.Equals(n, "Print_Area", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "Print_Titles", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "_FilterDatabase", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        private static int ScalarLength(string n, int i)
        {
            return char.IsHighSurrogate(n[i]) && i + 1 < n.Length &&
                   char.IsLowSurrogate(n[i + 1]) ? 2 : 1;
        }

        private static bool IsNameLetter(string n, int i)
        {
            var category = System.Globalization.CharUnicodeInfo
                .GetUnicodeCategory(n, i);
            return category == System.Globalization.UnicodeCategory.UppercaseLetter ||
                   category == System.Globalization.UnicodeCategory.LowercaseLetter ||
                   category == System.Globalization.UnicodeCategory.TitlecaseLetter ||
                   category == System.Globalization.UnicodeCategory.ModifierLetter ||
                   category == System.Globalization.UnicodeCategory.OtherLetter;
        }

        private static bool IsNameLetterOrDigit(string n, int i)
        {
            return IsNameLetter(n, i) ||
                   System.Globalization.CharUnicodeInfo
                       .GetUnicodeCategory(n, i) ==
                   System.Globalization.UnicodeCategory.DecimalDigitNumber;
        }

        private static bool IsA1CellReference(string n)
        {
            int i = 0, column = 0;
            while (i < n.Length && ((n[i] >= 'A' && n[i] <= 'Z') || (n[i] >= 'a' && n[i] <= 'z')))
            {
                column = column * 26 + (char.ToUpperInvariant(n[i]) - 'A' + 1);
                i++;
                if (i > 3) return false;
            }
            if (i == 0 || i == n.Length) return false;
            long row = 0;
            for (; i < n.Length; i++)
            {
                if (n[i] < '0' || n[i] > '9') return false;
                row = row * 10 + (n[i] - '0');
                if (row > 1048576) return false;
            }
            return column >= 1 && column <= 16384 && row >= 1;
        }

        private static bool IsR1C1Reference(string n)
        {
            // R, C alone are handled above; R1C1, R1C, RC1, RC and the
            // C1R1 mirror are all refused by Excel.
            string u = n.ToUpperInvariant();
            int i = 0;
            if (u.Length < 2 || (u[0] != 'R' && u[0] != 'C')) return false;
            char first = u[0], second = first == 'R' ? 'C' : 'R';
            i = 1;
            while (i < u.Length && u[i] >= '0' && u[i] <= '9') i++;
            if (i >= u.Length || u[i] != second) return false;
            i++;
            while (i < u.Length && u[i] >= '0' && u[i] <= '9') i++;
            return i == u.Length;
        }

        /// <summary>Normalize Persian (U+06F0..06F9) and Arabic-Indic
        /// (U+0660..0669) digits, the Arabic decimal separator U+066B and
        /// thousands separator U+066C, and U+2212 minus to the Latin forms
        /// invariant parsers accept. Models answering in Persian routinely
        /// emit these in numeric tool arguments and A1 addresses; rejecting
        /// them made valid calls fail. Non-digit characters pass through.</summary>
        public static string NormalizeNumericText(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c >= '۰' && c <= '۹') sb.Append((char)('0' + (c - '۰')));
                else if (c >= '٠' && c <= '٩') sb.Append((char)('0' + (c - '٠')));
                else if (c == '٫') sb.Append('.');
                else if (c == '٬') { /* thousands separator: drop */ }
                else if (c == '−') sb.Append('-');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>Parse an integer tool argument tolerating Persian /
        /// Arabic-Indic digits and an integral float spelling ("2.0", as
        /// JSON numbers often arrive). Non-integral values still fail.</summary>
        public static bool TryParseIntArg(string raw, out int value)
        {
            value = 0;
            if (raw == null) return false;
            string text = NormalizeNumericText(raw.Trim());
            if (int.TryParse(text, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out value))
                return true;
            double d;
            if (double.TryParse(text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out d) &&
                !double.IsNaN(d) && !double.IsInfinity(d) &&
                d == Math.Truncate(d) && d >= int.MinValue && d <= int.MaxValue)
            {
                value = (int)d;
                return true;
            }
            return false;
        }

        /// <summary>Parse a double tool argument tolerating Persian /
        /// Arabic-Indic digits and separators.</summary>
        public static bool TryParseDoubleArg(string raw, out double value)
        {
            value = 0;
            if (raw == null) return false;
            // double.TryParse accepts "NaN"/"Infinity" spellings; a
            // model-emitted NaN width/opacity must fail parsing here
            // (TryParseIntArg already guards), not propagate into
            // COM property setters.
            return double.TryParse(NormalizeNumericText(raw.Trim()),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value) &&
                !double.IsNaN(value) && !double.IsInfinity(value);
        }

        /// <summary>True for an A1-style address/range with no sheet or workbook
        /// qualifier. A qualified address ("Other!A1", "[Book]Sheet!A1") passed to
        /// Worksheet.Range can silently retarget a write to a sheet other than
        /// the one named in the preview, so capability writes reject it; the
        /// target sheet travels in its own argument. Defined names are also
        /// rejected (they can point anywhere): letters/digits/$/:/. only, and
        /// the address must contain a digit or a whole-column/row colon form.</summary>
        public static bool IsUnqualifiedRangeAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return false;
            string a = address.Trim();
            if (a.Length > 128) return false;
            string[] parts = a.Split(':');
            if (parts.Length < 1 || parts.Length > 2) return false;
            foreach (string part in parts)
                if (!IsAddressPart(part)) return false;
            // A whole-column/row form needs both sides (A:A, 1:1); a lone
            // column or row letter/number is not a range Excel accepts here.
            if (parts.Length == 1 && !HasLetterAndDigit(parts[0])) return false;
            return true;
        }

        private static bool HasLetterAndDigit(string part)
        {
            bool letter = false, digit = false;
            foreach (char c in part)
            {
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) letter = true;
                if (c >= '0' && c <= '9') digit = true;
            }
            return letter && digit;
        }

        // [$]letters[$]digits | [$]letters | [$]digits, letters before digits.
        // Bounds are the real Excel grid (XFD = column 16384, row
        // 1048576): "A0", "XFE1" and "A1048577" previously passed
        // this guard and only failed later inside COM Range(),
        // after preview/confirmation had presented them as valid.
        private static bool IsAddressPart(string part)
        {
            if (part.Length == 0) return false;
            int i = 0;
            if (part[i] == '$') i++;
            int letters = 0, column = 0;
            while (i < part.Length && ((part[i] >= 'A' && part[i] <= 'Z') || (part[i] >= 'a' && part[i] <= 'z')))
            {
                column = column * 26 + (char.ToUpperInvariant(part[i]) - 'A' + 1);
                i++; letters++;
            }
            if (letters > 3 || column > 16384) return false;
            bool rowDollar = false;
            if (i < part.Length && part[i] == '$') { rowDollar = true; i++; }
            int digits = 0;
            long row = 0;
            while (i < part.Length && part[i] >= '0' && part[i] <= '9')
            {
                row = row * 10 + (part[i] - '0');
                i++; digits++;
            }
            if (digits > 7) return false;
            // "A$" (row dollar with no row) is not an address.
            if (rowDollar && digits == 0) return false;
            if (digits > 0 && (row < 1 || row > 1048576)) return false;
            return i == part.Length && (letters > 0 || digits > 0);
        }

        /// <summary>For worksheet.move: given the sheet's current one-based index,
        /// the desired one-based final position and the sheet count, returns the
        /// one-based index to pass as Worksheet.Move(Before:), or 0 when the
        /// sheet must move After the last sheet, or -1 when already in place.
        /// (Move(Before: Sheets[target]) alone lands one position short when
        /// moving right and can never reach the last position.)</summary>
        public static int WorksheetMoveBeforeIndex(int currentIndex, int targetIndex, int sheetCount)
        {
            if (sheetCount < 1 || currentIndex < 1 || currentIndex > sheetCount) return -1;
            int target = Math.Max(1, Math.Min(sheetCount, targetIndex));
            if (target == currentIndex) return -1;
            if (target == sheetCount) return 0;
            return currentIndex < target ? target + 1 : target;
        }
    }
}
