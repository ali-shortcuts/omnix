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
            try { args = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}"); }
            catch { return citations; }

            if (string.Equals(host, "Excel", StringComparison.OrdinalIgnoreCase))
            {
                string sheet = Text(args, "sheet");
                int row = Int(args, "row", 1), col = Int(args, "column", 1);
                int rows = Int(args, "rows", 10), cols = Int(args, "columns", 8);
                if (!HostGuards.IsValidWorksheetName(sheet)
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
                else if (args["paragraph"] == null || args["paragraph"].Type == JTokenType.Null)
                {
                    // The real Word read is {story,start,count}: deriving
                    // only from a paragraph argument (which the schema
                    // never sends) meant Word reads never got a chip.
                    string story = NormalizeWordStory(Text(args, "story") ?? "main");
                    if (story != null)
                    {
                        string label = "Word " + story;
                        if (args["start"] != null && args["start"].Type != JTokenType.Null)
                        {
                            int start = Int(args, "start", -1);
                            int count = Int(args, "count", 4000);
                            if (start < 0 || start > 100000000
                                || count < 1 || count > 4000)
                                return citations;
                            label += " chars " + start.ToString(CultureInfo.InvariantCulture)
                                + "-" + (start + count).ToString(CultureInfo.InvariantCulture);
                        }
                        citations.Add(new CellCitation
                        {
                            Sheet = label, Address = null, Label = "Source",
                            Kind = CitationKind.ReadOnlySource
                        });
                    }
                }
            }
            else if (string.Equals(host, "PowerPoint", StringComparison.OrdinalIgnoreCase))
            {
                int slide = Int(args, "slide", 0);
                int shape = Int(args, "shape", 0);
                bool notes = string.Equals(Text(args, "part"), "notes",
                    StringComparison.OrdinalIgnoreCase);
                if (slide >= 1 && slide <= 10000)
                    citations.Add(new CellCitation
                    {
                        Sheet = "Slide " + slide.ToString(CultureInfo.InvariantCulture)
                            + (notes ? " notes"
                                : shape >= 1 && shape <= 10000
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
                string story; int start, count;
                if (TryParseWordStory(sheet, out story, out start, out count))
                {
                    var storyArgs = new JObject { ["story"] = story };
                    if (start >= 0)
                    {
                        storyArgs["start"] = start;
                        storyArgs["count"] = count;
                    }
                    return new NavigationTarget
                    {
                        ToolName = ToolNames.ReadDocumentSection,
                        ArgumentsJson = storyArgs.ToString(
                            Newtonsoft.Json.Formatting.None)
                    };
                }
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
                int slide, shape; bool notes;
                if (!TryParseSlide(sheet, out slide, out shape, out notes)) return null;
                var args = new JObject { ["slide"] = slide };
                if (notes) args["part"] = "notes";
                else if (shape >= 1) args["shape"] = shape;
                return new NavigationTarget
                {
                    ToolName = ToolNames.ReadDocumentSection,
                    ArgumentsJson = args.ToString(Newtonsoft.Json.Formatting.None)
                };
            }
            return null;
        }

        /// <summary>Canonical Word story name, or null. Aliases match the
        /// tool schema ("header"/"footer") and the adapter's own
        /// normalization (underscores/hyphens/case ignored).</summary>
        internal static string NormalizeWordStory(string story)
        {
            string name = (story ?? "").Trim().Replace("_", "").Replace("-", "")
                .ToLowerInvariant();
            switch (name)
            {
                case "main": return "main";
                case "footnotes": return "footnotes";
                case "endnotes": return "endnotes";
                case "comments": return "comments";
                case "textframes": return "textframes";
                case "header":
                case "primaryheader": return "primaryheader";
                case "footer":
                case "primaryfooter": return "primaryfooter";
                case "firstpageheader": return "firstpageheader";
                case "firstpagefooter": return "firstpagefooter";
                case "evenheader": return "evenheader";
                case "evenfooter": return "evenfooter";
                default: return null;
            }
        }

        private static bool TryParseWordStory(string text, out string story,
                                              out int start, out int count)
        {
            story = null; start = -1; count = 4000;
            string t = text.Trim();
            if (!t.StartsWith("Word ", StringComparison.OrdinalIgnoreCase))
                return false;
            string rest = t.Substring("Word ".Length).Trim();
            string[] parts = rest.Split(new[] { ' ' },
                StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;
            story = NormalizeWordStory(parts[0]);
            if (story == null) return false;
            if (parts.Length == 1) return true;
            if (parts.Length != 3
                || !string.Equals(parts[1], "chars", StringComparison.OrdinalIgnoreCase))
                return false;
            string[] range = parts[2].Split('-');
            int end;
            if (range.Length != 2
                || !int.TryParse(range[0], NumberStyles.None,
                       CultureInfo.InvariantCulture, out start)
                || !int.TryParse(range[1], NumberStyles.None,
                       CultureInfo.InvariantCulture, out end)
                || start < 0 || start > 100000000 || end <= start
                || end - start > 4000)
                return false;
            count = end - start;
            return true;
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

        private static bool TryParseSlide(string text, out int slide, out int shape,
                                          out bool notes)
        {
            slide = 0; shape = 0; notes = false;
            string t = text.Trim();
            if (!t.StartsWith("Slide ", StringComparison.OrdinalIgnoreCase))
                return false;
            t = t.Substring("Slide ".Length).Trim();
            string[] parts = t.Split('/');
            string slidePart = parts[0].Trim();
            int space = slidePart.IndexOf(' ');
            if (space >= 0)
            {
                // "Slide 3 notes" (read citation and journal target
                // alike) must reveal the notes, not shape 1.
                notes = string.Equals(slidePart.Substring(space + 1).Trim(),
                    "notes", StringComparison.OrdinalIgnoreCase);
                slidePart = slidePart.Substring(0, space);
            }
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
