using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Read-only citations: deterministic source references for content the
    /// model merely READ (read_document_section), plus safe parsing of any
    /// citation chip back into a navigation target. Navigation is reveal
    /// only — it reuses the adapters' existing read/inspect reveal paths and
    /// can never write, even in Edit mode. Targets are validated here, in
    /// pure logic, before any COM call: Excel addresses must be unqualified
    /// A1 (a qualified "[Book]Sheet!A1" could retarget to another workbook),
    /// Word paragraphs / PowerPoint slides must be bounded positive indexes.
    /// </summary>
    public static class ReadOnlyCitations
    {
        public sealed class NavigationTarget
        {
            public string ToolName;      // reveal tool the adapter already handles
            public string ArgumentsJson; // validated arguments for that reveal
        }

        /// <summary>Citation for one read_document_section call, derived from
        /// its validated arguments (never model prose). Empty when the call
        /// names no exact location — an honest no-citation beats an invented
        /// one. Host is the adapter host name ("Excel"/"Word"/"PowerPoint").</summary>
        public static List<CellCitation> Derive(string host, string argumentsJson)
        {
            var citations = new List<CellCitation>();
            JObject args;
            try { args = JObject.Parse(argumentsJson ?? "{}"); }
            catch { return citations; }

            if (string.Equals(host, "Excel", StringComparison.OrdinalIgnoreCase))
            {
                string sheet = Text(args, "sheet");
                int row = Int(args, "row", 1), col = Int(args, "column", 1);
                int rows = Int(args, "rows", 10), cols = Int(args, "columns", 8);
                if (string.IsNullOrWhiteSpace(sheet) || sheet.Length > 31
                    || row < 1 || row > 1048576 || col < 1 || col > 16384
                    || rows < 1 || rows > 100 || cols < 1 || cols > 32)
                    return citations;
                int endRow = Math.Min(1048576, row + rows - 1);
                int endCol = Math.Min(16384, col + cols - 1);
                string address = ColumnLetter(col) + row
                    + (endRow == row && endCol == col
                        ? "" : ":" + ColumnLetter(endCol) + endRow);
                citations.Add(new CellCitation
                {
                    Sheet = sheet.Trim(), Address = address,
                    Label = "Source", Kind = CitationKind.ReadOnlySource
                });
            }
            else if (string.Equals(host, "Word", StringComparison.OrdinalIgnoreCase))
            {
                int paragraph = Int(args, "paragraph", 0);
                if (paragraph >= 1 && paragraph <= 100000)
                    citations.Add(new CellCitation
                    {
                        Sheet = "¶" + paragraph.ToString(CultureInfo.InvariantCulture),
                        Address = null, Label = "Source",
                        Kind = CitationKind.ReadOnlySource
                    });
            }
            else if (string.Equals(host, "PowerPoint", StringComparison.OrdinalIgnoreCase))
            {
                int slide = Int(args, "slide", 0);
                int shape = Int(args, "shape", 0);
                if (slide >= 1 && slide <= 10000)
                    citations.Add(new CellCitation
                    {
                        Sheet = "Slide " + slide.ToString(CultureInfo.InvariantCulture)
                            + (shape >= 1 && shape <= 10000
                                ? " / shape " + shape.ToString(CultureInfo.InvariantCulture)
                                : ""),
                        Address = null, Label = "Source",
                        Kind = CitationKind.ReadOnlySource
                    });
            }
            return citations;
        }

        /// <summary>Parse a citation chip into a validated reveal target for
        /// the CURRENT host, or null when it cannot be navigated read-only
        /// here (other host's shape, stale/qualified/malformed target).
        /// Accepts both new read-only citations and the existing write
        /// citations ("Sheet"+A1, "Slide 3 / name", "¶4").</summary>
        public static NavigationTarget TryParseNavigation(
            HostType host, CellCitation citation)
        {
            if (citation == null || string.IsNullOrWhiteSpace(citation.Sheet))
                return null;
            string sheet = citation.Sheet.Trim();

            if (host == HostType.Excel)
            {
                if (string.IsNullOrWhiteSpace(citation.Address)
                    || !HostGuards.IsUnqualifiedRangeAddress(citation.Address)
                    || !HostGuards.IsValidWorksheetName(sheet))
                    return null;
                return new NavigationTarget
                {
                    ToolName = ToolNames.HighlightRange,
                    ArgumentsJson = new JObject
                    {
                        ["sheet"] = sheet,
                        ["address"] = citation.Address.Trim()
                    }.ToString(Newtonsoft.Json.Formatting.None)
                };
            }

            if (host == HostType.Word)
            {
                int paragraph;
                if (!TryParseParagraph(sheet, out paragraph)) return null;
                return new NavigationTarget
                {
                    ToolName = ToolNames.ReadDocumentSection,
                    ArgumentsJson = new JObject
                    {
                        ["paragraph"] = paragraph
                    }.ToString(Newtonsoft.Json.Formatting.None)
                };
            }

            if (host == HostType.PowerPoint)
            {
                int slide, shape;
                if (!TryParseSlide(sheet, out slide, out shape)) return null;
                var args = new JObject { ["slide"] = slide };
                if (shape >= 1) args["shape"] = shape;
                return new NavigationTarget
                {
                    ToolName = ToolNames.ReadDocumentSection,
                    ArgumentsJson = args.ToString(Newtonsoft.Json.Formatting.None)
                };
            }
            return null;
        }

        private static bool TryParseParagraph(string text, out int paragraph)
        {
            paragraph = 0;
            string t = text.Trim();
            if (t.StartsWith("¶")) t = t.Substring(1).Trim();
            else if (t.StartsWith("Paragraph ", StringComparison.OrdinalIgnoreCase))
                t = t.Substring("Paragraph ".Length).Trim();
            else return false;
            // Trailing notes ("¶4 notes") are labels, not targets.
            int space = t.IndexOf(' ');
            if (space >= 0) t = t.Substring(0, space);
            return int.TryParse(t, NumberStyles.None,
                       CultureInfo.InvariantCulture, out paragraph)
                   && paragraph >= 1 && paragraph <= 100000;
        }

        private static bool TryParseSlide(string text, out int slide, out int shape)
        {
            slide = 0; shape = 0;
            string t = text.Trim();
            if (!t.StartsWith("Slide ", StringComparison.OrdinalIgnoreCase))
                return false;
            t = t.Substring("Slide ".Length).Trim();
            string[] parts = t.Split('/');
            string slidePart = parts[0].Trim();
            int space = slidePart.IndexOf(' ');
            if (space >= 0) slidePart = slidePart.Substring(0, space);
            if (!int.TryParse(slidePart, NumberStyles.None,
                    CultureInfo.InvariantCulture, out slide)
                || slide < 1 || slide > 10000)
                return false;
            if (parts.Length > 1)
            {
                string shapePart = parts[1].Trim();
                // Only a numeric shape index is navigable; a shape NAME
                // ("Slide 3 / Title 1") still navigates to the slide.
                if (shapePart.StartsWith("shape ", StringComparison.OrdinalIgnoreCase))
                {
                    string n = shapePart.Substring("shape ".Length).Trim();
                    int parsed;
                    if (int.TryParse(n, NumberStyles.None,
                            CultureInfo.InvariantCulture, out parsed)
                        && parsed >= 1 && parsed <= 10000)
                        shape = parsed;
                }
            }
            return true;
        }

        internal static string ColumnLetter(int column)
        {
            string letters = "";
            int c = column;
            while (c > 0)
            {
                c--;
                letters = (char)('A' + c % 26) + letters;
                c /= 26;
            }
            return letters;
        }

        private static string Text(JObject obj, string key)
        {
            var token = obj[key];
            if (token == null || token.Type != JTokenType.String) return null;
            string value = token.ToString().Trim();
            return value.Length == 0 ? null : value;
        }

        private static int Int(JObject obj, string key, int fallback)
        {
            var token = obj[key];
            if (token == null) return fallback;
            int value;
            return int.TryParse(token.ToString(), NumberStyles.Integer,
                       CultureInfo.InvariantCulture, out value)
                ? value : fallback;
        }
    }
}
