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
        /// <summary>Excel worksheet name rules: 1-31 chars, none of : \ / ? * [ ],
        /// not blank, not the reserved name "History".</summary>
        public static bool IsValidWorksheetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string n = name.Trim();
            if (n.Length < 1 || n.Length > 31) return false;
            if (n.IndexOfAny(new[] { ':', '\\', '/', '?', '*', '[', ']' }) >= 0) return false;
            if (string.Equals(n, "History", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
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
        private static bool IsAddressPart(string part)
        {
            if (part.Length == 0) return false;
            int i = 0;
            if (part[i] == '$') i++;
            int letters = 0;
            while (i < part.Length && ((part[i] >= 'A' && part[i] <= 'Z') || (part[i] >= 'a' && part[i] <= 'z'))) { i++; letters++; }
            if (letters > 3) return false;
            if (i < part.Length && part[i] == '$') i++;
            int digits = 0;
            while (i < part.Length && part[i] >= '0' && part[i] <= '9') { i++; digits++; }
            if (digits > 7) return false;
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
