using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Per-tool native function schemas for providers (the Copilot/Claude/
    /// OpenAI pattern: one typed function per tool, not one wrapper whose
    /// free-form "args" object weak models must guess from prompt prose).
    ///
    /// Design constraints, deliberately conservative:
    /// - Exactly the hard whitelist (ToolNames.AllWhitelisted), nothing else.
    ///   A test pins catalog == whitelist so a new tool cannot ship without
    ///   a schema, and a schema cannot invent a tool.
    /// - Permissive: additionalProperties stays true and "required" lists
    ///   only what the executor truly needs. Provider-side schema
    ///   validation must never reject a call OMNIX itself would accept
    ///   (extra fields, host-specific args); the executor remains the
    ///   authority and its errors drive the gateway repair loop.
    /// - Deep/free-form arguments (build_database spec, execution-plan
    ///   steps, capability args) stay typed as object/array with a
    ///   description pointing at the governing prompt/skill section;
    ///   duplicating those grammars here would drift from their parsers.
    /// - Gemini gets the same per-tool declarations in its dialect
    ///   (uppercase types, no additionalProperties field). Its schema has
    ///   no "any" type, so any-typed cell values (write_to_cell value,
    ///   create_data_table row cells) use anyOf string/number/boolean
    ///   (+object for {formula}/{date} cells) with nullable, preserving
    ///   JSON types instead of forcing strings that would change Excel
    ///   types. A gateway that rejects anyOf earns the text-protocol
    ///   fallback (native_tools_unsupported), never a silent type change.
    /// Pure data/builders: no HTTP, no Settings, unit-tested directly.
    /// </summary>
    public static class ToolSchemas
    {
        private sealed class Prop
        {
            public string Name;
            public string Type;        // string|integer|number|boolean|object|array|null = any JSON value
            public string Description;
            public string[] Enum;
            public string ItemsType;   // for arrays; null = any
            public bool Required;
            public string Hosts;       // null = all; else csv of excel/word/powerpoint
        }

        private sealed class Tool
        {
            public string Name;
            public string Description;
            public Prop[] Props;
        }

        private static Prop P(string name, string type, string description)
        {
            return new Prop { Name = name, Type = type, Description = description };
        }

        private static Prop R(string name, string type, string description)
        {
            return new Prop { Name = name, Type = type, Description = description, Required = true };
        }

        private static Prop E(string name, string description, params string[] values)
        {
            return new Prop { Name = name, Type = "string", Description = description, Enum = values };
        }

        private static Prop A(string name, string itemsType, string description, bool required = false)
        {
            return new Prop
            {
                Name = name, Type = "array", ItemsType = itemsType,
                Description = description, Required = required
            };
        }

        // Host-scoped prop: the schema builders drop it on
        // hosts where it can never apply (Word paragraphs in
        // an Excel round). Validation/canonicalization still
        // see the full catalog, so a model sending the prop
        // anyway gets the same executor behaviour as before.
        private static Prop H(Prop prop, string hosts)
        {
            prop.Hosts = hosts;
            return prop;
        }

        private static readonly Tool[] Catalog =
        {
            new Tool { Name = ToolNames.LoadSkill,
                Description = "Load the matching OMNIX skill (checklist + worked examples) before building. Mandatory before build_database/create_data_table/insert_slide.",
                Props = new[] { R("domain", "string", "Skill id or domain term, e.g. afghan-business, excel-database, fuel, طلا فروشی.") } },
            new Tool { Name = ToolNames.GetOfficeTemplate,
                Description = "Get a typed Office template plan (Excel: gold, gold_shop, inventory, invoice; Word: report, letter, meeting; PowerPoint: briefing, training, sales).",
                Props = new[]
                {
                    P("name", "string", "Template name (omit on the compiler inputs below)."),
                    H(P("sheet", "string", "Excel: exact new sheet name."), "excel"),
                    H(P("title", "string", "Word/PowerPoint: document title."), "word,powerpoint"),
                    H(P("rtl", "boolean", "Right-to-left layout (default true)."), "word,powerpoint"),
                    H(P("startIndex", "integer", "PowerPoint: inspected 1-based slide index to start at."), "powerpoint"),
                    H(A("paragraphs", "object", "Word compiler input: [{text, role}] compiled into exact plan steps."), "word"),
                    H(A("sections", "object", "Word compiler input: [{heading, body}] with title, compiled into exact plan steps."), "word"),
                    H(A("slides", "object", "PowerPoint compiler input: [{title, body, notes}] with startIndex, compiled into exact plan steps."), "powerpoint")
                } },
            new Tool { Name = ToolNames.SubmitExecutionPlan,
                Description = "Submit the execution plan with verifiable steps before a multi-step Office build.",
                Props = new[]
                {
                    A("steps", "object", "Plan steps; each step object follows the execution-plan format in the system prompt.", true),
                    P("append", "boolean", "True: append these steps to the existing plan (segmented long builds) instead of replacing it.")
                } },
            new Tool { Name = ToolNames.VerifyExecutionPlan,
                Description = "Verify every submitted plan step against the real document state.",
                Props = new Prop[0] },
            new Tool { Name = ToolNames.ReadOfficeAccess,
                Description = "Inspect measured Office read-only/protection state. Never claim missing write access without this.",
                Props = new Prop[0] },
            new Tool { Name = ToolNames.SearchConversation,
                Description = "Search saved conversation turns for this document.",
                Props = new[] { R("query", "string", "Search text.") } },
            new Tool { Name = ToolNames.SearchOfficeReference,
                Description = "Search the built-in Office reference (educational names/links, not execution powers).",
                Props = new[]
                {
                    E("host", "Office host.", "Excel", "Word", "PowerPoint"),
                    R("query", "string", "Search text."),
                    P("offset", "integer", "Result page offset (default 0).")
                } },
            new Tool { Name = ToolNames.ReadDocumentMap,
                Description = "List document containers (sheets/sections/slides) in pages; follow nextOffset.",
                Props = new[] { P("offset", "integer", "Page offset (default 0).") } },
            new Tool { Name = ToolNames.ReadDocumentSection,
                Description = "Read one bounded document section. Excel cells: sheet,row,column,rows,columns. Excel objects: sheet,part=objects,kind. Word: story,start,count. PowerPoint: slide,shape or part=notes.",
                Props = new[]
                {
                    H(P("sheet", "string", "Excel sheet name."), "excel"),
                    H(P("row", "integer", "Excel 1-based start row."), "excel"),
                    H(P("column", "integer", "Excel 1-based start column."), "excel"),
                    H(P("rows", "integer", "Excel rows to read (max 100)."), "excel"),
                    H(P("columns", "integer", "Excel columns to read (max 32)."), "excel"),
                    H(E("part", "Section part.", "cells", "objects", "notes"), "excel,powerpoint"),
                    H(E("kind", "Excel object kind when part=objects.", "tables", "charts", "shapes"), "excel"),
                    H(P("story", "string", "Word story: main, header, footer, comments, footnotes, endnotes, textframes."), "word"),
                    H(P("paragraph", "integer", "Word 1-based paragraph number to read (citation target)."), "word"),
                    H(P("start", "integer", "Word character start offset."), "word"),
                    H(P("count", "integer", "Word/PowerPoint characters or objects to read."), "word,powerpoint"),
                    H(P("slide", "integer", "PowerPoint 1-based slide number."), "powerpoint"),
                    H(P("shape", "integer", "PowerPoint 1-based shape number."), "powerpoint"),
                    P("offset", "integer", "Paging offset for object lists.")
                } },
            new Tool { Name = ToolNames.ReadSelection,
                Description = "Read the current Office selection.",
                Props = new Prop[0] },
            new Tool { Name = ToolNames.ReadDocument,
                Description = "Read a bounded extract of the whole document (Excel/Word).",
                Props = new Prop[0] },
            new Tool { Name = ToolNames.ReadPresentation,
                Description = "Read a bounded extract of the whole presentation (PowerPoint).",
                Props = new Prop[0] },
            new Tool { Name = ToolNames.SearchDocument,
                Description = "Search the active workbook/document/presentation for a literal term (Excel: all sheets, values and formulas; Word: text snippets; PowerPoint: shape/table/notes text). Returns bounded locations/snippets, not the whole file. Query max 200 characters; max_results defaults to 8, capped at 20.",
                Props = new[]
                {
                    R("query", "string", "Literal search term (max 200 characters). Wildcards are treated literally."),
                    P("max_results", "integer", "Maximum locations to return (default 8, max 20).")
                } },
            new Tool { Name = ToolNames.CaptureChartAsImage,
                Description = "Capture an Excel chart as an image for Vision inspection.",
                Props = new[] { P("chart", "string", "Chart name (empty = first chart).") } },
            new Tool { Name = ToolNames.CaptureSlideAsImage,
                Description = "Capture a PowerPoint slide as an image for Vision inspection.",
                Props = new[] { P("slide", "integer", "1-based slide number, 1-10000 (omit = current slide).") } },
            new Tool { Name = ToolNames.CaptureCurrentViewAsImage,
                Description = "Capture the current Office view/selection as an image for Vision inspection.",
                Props = new Prop[0] },
            new Tool { Name = ToolNames.ListOfficeCapabilities,
                Description = "Discover implemented advanced Office capabilities for the active host, in pages, each with its exact Ribbon tab/group/control and args. Search by capability, tab, group or control name before claiming a feature is unavailable.",
                Props = new[]
                {
                    P("query", "string", "Capability search text (empty = all)."),
                    P("offset", "integer", "Page offset (default 0).")
                } },
            new Tool { Name = ToolNames.ShowOfficeTool,
                Description = "Office map + governed exact-tab access: with tab+control (or an exact control/capability/tab query) activates that exact native Ribbon tab in the real Office window and returns the control's properties/options, status and wired execution path (execute_office_capability id or tool). The Ribbon button is never ExecuteMso-clicked or simulated; run the wired capability/tool to do the work. With a non-exact query, searches the full tab/group/control map in pages. Controls marked not-implemented/excluded have no execution path - say so, never invent one.",
                Props = new[]
                {
                    P("tab", "string", "Exact Ribbon tab name, e.g. Data, Insert, Review, Transitions."),
                    P("control", "string", "Exact Ribbon control name, e.g. Sort, PivotTable, Track Changes."),
                    P("query", "string", "Exact control/capability/tab to show, or search text for the map."),
                    P("offset", "integer", "Map search page offset (default 0).")
                } },
            new Tool { Name = ToolNames.ListOmnixTools,
                Description = "List/inspect every OMNIX tool available to you, with read/write governance. Use before claiming a tool is unavailable.",
                Props = new[] { P("query", "string", "Optional tool search text.") } },
            new Tool { Name = ToolNames.ReadOmnixSettings,
                Description = "Read OMNIX general settings, providers/models (apiKeyConfigured only, never keys), skills and tools.",
                Props = new Prop[0] },
            new Tool { Name = ToolNames.CreateDataTable,
                Description = "Create ONE new styled Excel sheet/table. Title defaults header to row 4 (data from row 5); without title header is row 1. Limits: 1-24 headers, 0-50 rows, <=512 cells. Cell values: text/number/boolean/null, or {formula,numberFormat} / {date,numberFormat} objects; primitive strings stay literal text.",
                Props = new[]
                {
                    R("sheet", "string", "New sheet name."),
                    A("headers", "string", "Column headers.", true),
                    A("rows", "array", "Data rows; each row is an array of cell values."),
                    P("title", "string", "Optional framed title above the table."),
                    P("startRow", "integer", "Optional 1-based header row."),
                    P("uniqueName", "boolean", "True: keep an existing sheet and use a fresh suffixed name.")
                } },
            new Tool { Name = ToolNames.WriteToCell,
                Description = "Write one Excel cell. JSON numbers/booleans stay real Excel values; strings stay literal text.",
                Props = new[]
                {
                    R("sheet", "string", "Sheet name."),
                    R("address", "string", "Cell address, e.g. B2."),
                    R("value", null, "Cell value: text, number, boolean or null.")
                } },
            new Tool { Name = ToolNames.InsertFormula,
                Description = "Insert an Excel formula into one cell.",
                Props = new[]
                {
                    R("sheet", "string", "Sheet name."),
                    R("address", "string", "Cell address, e.g. B2."),
                    R("formula", "string", "Formula, e.g. =SUM(A1:A10).")
                } },
            new Tool { Name = ToolNames.RewriteSelectedText,
                Description = "Replace the selected Word text.",
                Props = new[] { R("text", "string", "Replacement text.") } },
            new Tool { Name = ToolNames.InsertSlide,
                Description = "Insert a PowerPoint slide. Title or body (at least one with visible text); a body-only or title-only slide is valid.",
                Props = new[]
                {
                    P("index", "integer", "1-based insert position, 1-10000 (omit = append at end)."),
                    P("title", "string", "Slide title (max 500 characters; omit for a body-only slide)."),
                    P("body", "string", "Slide body text, max 20000 characters (omit for a title-only slide).")
                } },
            new Tool { Name = ToolNames.AddSpeakerNotes,
                Description = "Set (replace) the speaker notes of a PowerPoint slide; existing notes are overwritten. To keep them, use execute_office_capability notes.append instead.",
                Props = new[]
                {
                    R("slide", "integer", "1-based slide number, 1-10000."),
                    R("notes", "string", "Notes text, max 20000 characters.")
                } },
            new Tool { Name = ToolNames.HighlightRange,
                Description = "Highlight an Excel range (optional fill color, default yellow).",
                Props = new[]
                {
                    R("sheet", "string", "Sheet name."),
                    R("address", "string", "Range address, e.g. A1:C5."),
                    P("color", "string", "Highlight fill color #RRGGBB (default yellow).")
                } },
            new Tool { Name = ToolNames.FormatRange,
                Description = "Format an Excel range (font, fill, alignment, number format, wrap, border, autofit).",
                Props = new[]
                {
                    R("sheet", "string", "Sheet name."),
                    R("address", "string", "Range address, e.g. A1:C5."),
                    P("fontName", "string", "Font name."),
                    P("fontSize", "number", "Font size in points."),
                    P("bold", "boolean", "Bold."),
                    P("italic", "boolean", "Italic."),
                    P("underline", "boolean", "Underline."),
                    P("fontColor", "string", "Font color #RRGGBB."),
                    P("fillColor", "string", "Fill color #RRGGBB."),
                    E("horizontalAlignment", "Horizontal alignment.", "general", "left", "center", "right"),
                    E("verticalAlignment", "Vertical alignment.", "top", "center", "bottom"),
                    P("numberFormat", "string", "Excel number format, e.g. #,##0."),
                    P("wrapText", "boolean", "Wrap text."),
                    E("border", "Border style.", "none", "thin"),
                    P("autofitColumns", "boolean", "Auto-fit column widths."),
                    P("autofitRows", "boolean", "Auto-fit row heights.")
                } },
            new Tool { Name = ToolNames.ExecuteOfficeCapability,
                Description = "Execute one catalogued advanced Office capability (discover exact ids/args and Ribbon location with list_office_capabilities or show_office_tool first; the exact native tab is activated for the real operation). Only catalogued capabilities exist.",
                Props = new[]
                {
                    R("capability", "string", "Exact capability id from list_office_capabilities."),
                    R("args", "object", "Arguments for that capability, per its catalog entry.")
                } },
            new Tool { Name = ToolNames.BuildDatabase,
                Description = "Build a multi-sheet Excel database from a template or spec. Call load_skill first and follow its checklist/examples exactly. For novel domains use spec.compose with primitive ids from load_skill.",
                Props = new[]
                {
                    P("template", "string", "Template id from the loaded skill, when one fits."),
                    P("spec", "object", "Database spec object per the loaded skill / system prompt grammar."),
                    P("sheetSuffix", "string", "Optional suffix for created sheet names.")
                } },
            new Tool { Name = ToolNames.UpdateOmnixSettings,
                Description = "Change OMNIX general settings after user confirmation: providerId/model (next request), language fa/en, agentMode Ask/Plan/Full access, speed Slow/Normal/Fast/Instant, theme, privacy, teachingMode, visionOverride, businessLocale, skillId/auto. Never API keys/secrets.",
                Props = new[] { R("changes", "object", "Settings changes object with only the fields listed in the description.") } }
        };

        /// <summary>Catalog tool names, for the whitelist-parity test.</summary>
        public static IReadOnlyList<string> Names
        {
            get { return Catalog.Select(t => t.Name).ToList(); }
        }

        // Prompt size (Ali v0.3 log: 32-51k chars/round): the
        // full 31-schema catalog is ~19k chars and rides on
        // EVERY native round, uncounted by ChatRequestBudgeter
        // (system 32k + history 16k caps). Tools that only
        // exist on another host (insert_slide in Excel,
        // write_to_cell in Word) can never execute there —
        // the system prompt already host-scopes its prose —
        // so native rounds offer only the active host's
        // schemas. Cross-host compiler/plan/discovery tools
        // stay offered everywhere; text-protocol parsing and
        // the whitelist are unchanged, so a model naming an
        // unoffered tool still gets the exact repair path.
        private static readonly string[] ExcelOnlyTools =
        {
            ToolNames.CreateDataTable, ToolNames.WriteToCell,
            ToolNames.InsertFormula, ToolNames.HighlightRange,
            ToolNames.FormatRange, ToolNames.BuildDatabase,
            ToolNames.CaptureChartAsImage
        };

        private static readonly string[] WordOnlyTools =
        {
            ToolNames.RewriteSelectedText
        };

        private static readonly string[] PowerPointOnlyTools =
        {
            ToolNames.InsertSlide, ToolNames.AddSpeakerNotes,
            ToolNames.ReadPresentation,
            ToolNames.CaptureSlideAsImage
        };

        public static List<string> NamesForHost(
            OMNIX.Core.Context.HostType host)
        {
            var excluded = new HashSet<string>(
                StringComparer.Ordinal);
            if (host != OMNIX.Core.Context.HostType.Excel)
                foreach (string name in ExcelOnlyTools)
                    excluded.Add(name);
            if (host != OMNIX.Core.Context.HostType.Word)
                foreach (string name in WordOnlyTools)
                    excluded.Add(name);
            if (host != OMNIX.Core.Context.HostType.PowerPoint)
            {
                foreach (string name in PowerPointOnlyTools)
                    excluded.Add(name);
            }
            else
            {
                // PowerPoint reads via read_presentation /
                // read_document_section; read_document is the
                // Excel/Word extract.
                excluded.Add(ToolNames.ReadDocument);
            }
            return Catalog.Select(t => t.Name)
                .Where(n => !excluded.Contains(n)).ToList();
        }

        // Argument names the executor accepts as aliases for a
        // schema property; validation must not reject a call the
        // executor would run (load_skill skill/query, address
        // range). Aliases satisfy presence and type alike.
        private static readonly Dictionary<string, string[]>
            PropertyAliases = new Dictionary<string, string[]>
            {
                { "domain", new[] { "skill", "query" } },
                { "address", new[] { "range" } },
                { "formula", new[] { "value" } },
                // PowerPoint respellings canonicalization lands
                // on these props: raw validation (named-JSON /
                // YAML / query-string shapes judge args before
                // NormalizeCall) must see the same call, or
                // {heading:"x"} insert_slide read as a blank
                // slide and {slideNumber:2,speakerNotes:"x"}
                // as missing both required props.
                { "title", new[] { "slideTitle", "heading" } },
                { "body", new[] { "slideBody", "content" } },
                { "notes", new[] { "speakerNotes",
                    "speaker_notes", "text", "content" } },
                { "slide", new[] { "slideNumber",
                    "slide_number", "slideIndex" } },
                { "index", new[] { "slide", "position",
                    "slideIndex", "slide_number", "slideNumber",
                    "insertAt", "atIndex" } },
                { "startIndex", new[] { "start_index",
                    "startSlide", "start_slide" } },
                // Cycle12 respellings canonicalization lands
                // on these props; raw validation must see
                // the same call (capability id, notes text,
                // rewrite content, write text, capability
                // arguments) instead of missing_required.
                { "capability", new[] { "id",
                    "capabilityId", "capability_id" } },
                { "args", new[] { "arguments", "params",
                    "parameters" } },
                { "value", new[] { "text" } },
                { "text", new[] { "content", "value" } }
            };

        /// <summary>Canonicalize weak-model argument respellings
        /// in place, exactly once before validation: whitespace-
        /// padded top-level keys (" sheet ") land on the trimmed
        /// key (an exact trimmed key already present wins), a
        /// stringified object/array prop (steps:"[{...}]") is
        /// unwrapped one JSON layer when it parses to the
        /// declared type, and an enum prop is trimmed to its
        /// exact declared casing (empty optional enum = omitted,
        /// removed). Literal string props are never touched.
        /// Returns true when anything changed. Idempotent.</summary>
        private static readonly Dictionary<string, string[]>
            ArgumentKeyAliases =
            new Dictionary<string, string[]>
            {
                { "sheet", new[] { "sheetName", "sheet_name",
                    "worksheet", "worksheetName",
                    "worksheet_name", "tab", "tab_name",
                    "tabName" } },
                { "address", new[] { "cellAddress",
                    "cell_address", "rangeAddress",
                    "range_address", "cell", "cell_ref",
                    "cellRef", "range_ref", "rangeRef",
                    "target_cell", "targetCell", "target",
                    "location", "position", "ref", "addr",
                    "destination", "range" } },
                { "value", new[] { "cellValue", "cell_value",
                    "new_value", "newValue", "val",
                    "content", "text" } },
                { "formula", new[] { "formulaText",
                    "formula_text", "expression", "eq",
                    "value" } },
                { "headers", new[] { "columns", "columnNames",
                    "column_names", "header", "fields",
                    "column_headers" } },
                { "query", new[] { "searchText", "search_text",
                    "searchTerm", "q", "keyword", "term" } },
                { "domain", new[] { "skill", "skill_id",
                    "skillId", "query" } },
                { "title", new[] { "slideTitle", "heading" } },
                { "body", new[] { "slideBody", "content" } },
                { "notes", new[] { "speakerNotes",
                    "speaker_notes", "text", "content" } },
                { "slide", new[] { "slideNumber",
                    "slide_number", "slideIndex" } },
                // insert_slide position respellings: {slide:3}
                // was silently ignored and the slide appended
                // at the end instead of position 3. Only lands
                // on tools with an index prop (insert_slide).
                { "index", new[] { "slide", "position",
                    "slideIndex", "slide_number", "slideNumber",
                    "insertAt", "atIndex" } },
                { "startIndex", new[] { "start_index",
                    "startSlide", "start_slide" } },
                { "text", new[] { "replacementText",
                    "replacement_text", "newText", "content",
                    "value" } },
                // Ignored-but-valid respellings (cycle12):
                // each passed schema while the executor read
                // only the canonical key, so the requested
                // color/template/capability silently never
                // applied. Alias landing + the conflicting-
                // alias check above judge them exactly.
                { "fontColor", new[] { "color", "textColor",
                    "font_color" } },
                { "fillColor", new[] { "backgroundColor",
                    "background", "fill", "fill_color",
                    "bgColor" } },
                { "color", new[] { "fillColor",
                    "backgroundColor", "background", "fill",
                    "highlightColor" } },
                { "template", new[] { "templateId",
                    "template_id", "templateName" } },
                { "capability", new[] { "id",
                    "capabilityId", "capability_id" } },
                { "args", new[] { "arguments", "params",
                    "parameters" } },
            };

        private static readonly Dictionary<string, string>
            EnumSynonyms = new Dictionary<string, string>
            {
                { "centre", "center" }, { "middle", "center" },
                { "solid", "thin" }, { "single", "thin" },
                { "table", "tables" }, { "chart", "charts" },
                { "shape", "shapes" }, { "cell", "cells" },
                { "object", "objects" }, { "note", "notes" },
                { "justify", "general" },
                { "automatic", "general" }
            };

        public static bool CanonicalizeArguments(string name,
            JObject args)
        {
            if (args == null) return false;
            bool changed = false;
            foreach (var prop in args.Properties().ToList())
            {
                // Fullwidth/homoglyph key (sh\u0435et) folds
                // to the same key the executor looks up;
                // trimming alone left it missing_required.
                string trimmed =
                    ToolCallParser.FoldKey(prop.Name);
                if (trimmed.Length == 0 ||
                    trimmed == prop.Name) continue;
                var value = prop.Value;
                prop.Remove();
                changed = true;
                if (args[trimmed] == null)
                    args[trimmed] = value;
            }
            var tool = Catalog.FirstOrDefault(t => string.Equals(
                t.Name, name, StringComparison.Ordinal));
            if (tool == null) return changed;
            // Camel/snake respellings weak models use for the
            // same argument (sheetName, cell_address,
            // rangeAddress, cellValue): land on the schema
            // key only when that prop exists on this tool and
            // is not already present, so a literal extra field
            // is never reinterpreted on a tool without it.
            foreach (var pair in ArgumentKeyAliases)
            {
                // address is a virtual prop on a section
                // read (converted to coordinates by the
                // parser), so its aliases land there too.
                if (!tool.Props.Any(pr => pr.Name == pair.Key) &&
                    !(pair.Key == "address" &&
                      name == ToolNames.ReadDocumentSection))
                    continue;
                // Direct key presence only: FindValue also
                // resolves PropertyAliases (formula->value,
                // address->range), which would block the
                // rename that canonicalizes exactly those.
                if (args.Properties().Any(pr =>
                        string.Equals(pr.Name, pair.Key,
                            StringComparison.OrdinalIgnoreCase) &&
                        pr.Value.Type != JTokenType.Null))
                    continue;
                foreach (string alias in pair.Value)
                {
                    // An alias that is itself a prop of this
                    // tool (columns on a section read) keeps
                    // its own meaning.
                    if (tool.Props.Any(pr => string.Equals(
                            pr.Name, alias,
                            StringComparison.OrdinalIgnoreCase)))
                        continue;
                    JToken aliasValue = FindValue(args, alias);
                    if (aliasValue == null) continue;
                    string actual = null;
                    foreach (var candidate in args.Properties())
                        if (object.ReferenceEquals(
                                candidate.Value, aliasValue))
                        { actual = candidate.Name; break; }
                    if (actual == null) break;
                    args.Remove(actual);
                    args[pair.Key] = aliasValue;
                    changed = true;
                    break;
                }
            }
            // One-edit typo key instead of the exact prop
            // (adress/shet/valu): land on the unique prop it
            // respells when that prop is absent; beside the
            // exact prop it stays for validation to repair
            // (two different targets, never silently pick).
            foreach (var prop in args.Properties().ToList())
            {
                if (IsKnownArgKey(tool, name, prop.Name))
                    continue;
                string folded =
                    ToolCallParser.FoldKey(prop.Name);
                var candidates = tool.Props
                    .Where(pr => IsOneEditTypo(folded,
                        pr.Name) &&
                        FindValue(args, pr.Name) == null)
                    .Select(pr => pr.Name).ToList();
                if (candidates.Count != 1) continue;
                var typoValue = prop.Value;
                prop.Remove();
                args[candidates[0]] = typoValue;
                changed = true;
            }
            // Padded / zero-width sheet name (" S ") is the
            // same sheet respelled; Excel sheet names never
            // carry leading/trailing space, and the lookup
            // otherwise failed after confirmation.
            JToken sheetToken = FindValue(args, "sheet");
            if (sheetToken != null &&
                sheetToken.Type == JTokenType.String)
            {
                string cleanedSheet = ((string)sheetToken)
                    .Replace("\u200b", "")
                    .Replace("\ufeff", "")
                    .Replace("\u200c", "")
                    .Replace("\u200d", "").Trim();
                if (cleanedSheet != (string)sheetToken)
                {
                    foreach (var candidate in
                             args.Properties().ToList())
                        if (object.ReferenceEquals(
                                candidate.Value, sheetToken))
                            args[candidate.Name] =
                                cleanedSheet;
                    changed = true;
                }
            }
            // Address respellings on Excel write/range tools
            // (fullwidth/Dari digits, $A$1, R1C1, matching
            // sheet prefix, whole column) rewrite to the
            // canonical unqualified A1 form the executor
            // requires; a mismatched sheet prefix or an
            // unparseable address stays for schema repair.
            if (tool.Props.Any(pr => pr.Name == "address"))
            {
                JToken addressToken = FindValue(args,
                    "address");
                if (addressToken != null &&
                    addressToken.Type == JTokenType.String)
                {
                    int aRow, aCol, aRows, aCols;
                    string aSheet;
                    if (ToolCallParser.TryParseA1Range(
                            (string)addressToken,
                            out aRow, out aCol, out aRows,
                            out aCols, out aSheet))
                    {
                        string sheetName = sheetToken != null &&
                            sheetToken.Type ==
                                JTokenType.String
                            ? ((string)sheetToken).Trim()
                            : null;
                        if (aSheet == null ||
                            string.IsNullOrWhiteSpace(
                                sheetName) ||
                            string.Equals(aSheet, sheetName,
                                StringComparison
                                    .OrdinalIgnoreCase))
                        {
                            string canonicalAddress =
                                ColumnLetters(aCol) + aRow;
                            if (aRows > 1 || aCols > 1)
                                canonicalAddress += ":" +
                                    ColumnLetters(
                                        aCol + aCols - 1) +
                                    (aRow + aRows - 1);
                            if (canonicalAddress !=
                                (string)addressToken)
                            {
                                foreach (var candidate in
                                         args.Properties()
                                             .ToList())
                                    if (object.ReferenceEquals(
                                            candidate.Value,
                                            addressToken))
                                        args[candidate.Name] =
                                            canonicalAddress;
                                changed = true;
                            }
                            if (aSheet != null &&
                                string.IsNullOrWhiteSpace(
                                    sheetName) &&
                                FindValue(args, "sheet") ==
                                    null)
                            {
                                args["sheet"] = aSheet;
                                changed = true;
                            }
                        }
                    }
                }
            }
            // Table/settings respellings that span several
            // props (headers string + row width, row objects
            // + header order, startCell + startRow, flat
            // settings fields + changes wrapper).
            if (name == ToolNames.CreateDataTable &&
                CanonicalizeTableArgs(args))
                changed = true;
            if (name == ToolNames.UpdateOmnixSettings &&
                CanonicalizeFlatSettings(args))
                changed = true;
            foreach (Prop prop in tool.Props)
            {
                JToken value = FindValue(args, prop.Name);
                if (value == null ||
                    value.Type == JTokenType.Null) continue;
                string actualKey = null;
                foreach (var candidate in args.Properties())
                    if (object.ReferenceEquals(candidate.Value,
                            value))
                    { actualKey = candidate.Name; break; }
                if (actualKey == null) continue;
                if ((prop.Type == "object" ||
                     prop.Type == "array") &&
                    value.Type == JTokenType.String)
                {
                    string text = ((string)value).Trim();
                    string opener = prop.Type == "object"
                        ? "{" : "[";
                    if (!text.StartsWith(opener,
                            StringComparison.Ordinal)) continue;
                    try
                    {
                        JToken parsed = OMNIX.Core.AiGateway.Http
                            .ProviderProtocol
                            .ParseTokenBounded(text);
                        if ((prop.Type == "object" &&
                             parsed.Type == JTokenType.Object) ||
                            (prop.Type == "array" &&
                             parsed.Type == JTokenType.Array))
                        {
                            args[actualKey] = parsed;
                            changed = true;
                        }
                    }
                    catch { /* stays string: schema repair */ }
                    continue;
                }
                if (prop.Type == "boolean" &&
                    value.Type != JTokenType.Boolean)
                {
                    // 1/0 and yes/no (en/fa) are the same boolean
                    // respelled; the executor's bool.TryParse
                    // would silently default them instead.
                    bool? coerced = null;
                    if (value.Type == JTokenType.Integer)
                    {
                        long n;
                        if (long.TryParse(value.ToString(
                                Newtonsoft.Json.Formatting.None),
                                System.Globalization.NumberStyles
                                    .Integer,
                                System.Globalization.CultureInfo
                                    .InvariantCulture, out n))
                        {
                            if (n == 1) coerced = true;
                            else if (n == 0) coerced = false;
                        }
                    }
                    else if (value.Type == JTokenType.String)
                    {
                        string word = ((string)value).Trim()
                            .ToLowerInvariant();
                        // Dari بلی/آری and Pashto هو are the
                        // yes a Kabul model emits; نخیر/نی the
                        // no. بله/نه alone left those exact
                        // booleans in schema repair.
                        if (word == "yes" || word == "y" ||
                            word == "on" || word == "1" ||
                            word == "t" || word == "بله" ||
                            word == "بلی" || word == "آری" ||
                            word == "هو")
                            coerced = true;
                        else if (word == "no" || word == "n" ||
                                 word == "off" || word == "0" ||
                                 word == "f" || word == "نه" ||
                                 word == "نخیر" || word == "نی")
                            coerced = false;
                    }
                    if (coerced.HasValue)
                    {
                        args[actualKey] = coerced.Value;
                        changed = true;
                    }
                    continue;
                }
                if (prop.Enum != null &&
                    value.Type == JTokenType.String)
                {
                    string text = ((string)value).Trim();
                    if (text.Length == 0 && !prop.Required)
                    {
                        args.Remove(actualKey);
                        changed = true;
                        continue;
                    }
                    string exact = prop.Enum.FirstOrDefault(e =>
                        string.Equals(e, text,
                            StringComparison.OrdinalIgnoreCase));
                    if (exact == null)
                    {
                        // Enum synonyms weak models emit
                        // (centre/solid/table/cell): land on
                        // the declared value only when this
                        // prop's enum actually contains it.
                        string synonym;
                        if (EnumSynonyms.TryGetValue(
                                text.ToLowerInvariant(),
                                out synonym))
                            exact = prop.Enum.FirstOrDefault(
                                e => string.Equals(e, synonym,
                                    StringComparison
                                        .OrdinalIgnoreCase));
                    }
                    if (exact != null && exact != (string)value)
                    {
                        args[actualKey] = exact;
                        changed = true;
                    }
                }
                // fontSize:"12pt" is the same number with its
                // unit respelled; the executor number parser
                // rejected it after confirmation.
                if (prop.Type == "number" &&
                    value.Type == JTokenType.String)
                {
                    string text = ((string)value).Trim();
                    if (text.EndsWith("pt",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        double ptValue;
                        if (Util.LocalizedNumber.TryParseDouble(
                                text.Substring(0,
                                    text.Length - 2).Trim(),
                                out ptValue))
                        {
                            args[actualKey] = ptValue;
                            changed = true;
                        }
                    }
                }
                // Color respellings (red / FF0000 / #F00 /
                // rgb(255,0,0), Dari names too) are the same
                // #RRGGBB the adapter requires; it threw
                // after the confirmation round on each.
                if ((prop.Name == "fontColor" ||
                     prop.Name == "fillColor" ||
                     prop.Name == "color") &&
                    value.Type == JTokenType.String)
                {
                    string colorWord =
                        ((string)value).Trim();
                    if (colorWord.Equals("none",
                            StringComparison.OrdinalIgnoreCase) ||
                        colorWord.Equals("transparent",
                            StringComparison.OrdinalIgnoreCase) ||
                        colorWord.Equals("auto",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        args.Remove(actualKey);
                        changed = true;
                        continue;
                    }
                    string canonicalColor =
                        CanonicalColor((string)value);
                    if (canonicalColor != null &&
                        canonicalColor != (string)value)
                    {
                        args[actualKey] = canonicalColor;
                        changed = true;
                    }
                }
                // Formula respellings weak/Dari models emit:
                // missing leading '=' ("SUM(B1:B2)"), the
                // text-marker apostrophe ("'=SUM(...)"),
                // European ';' separators, Dari function
                // names (جمع/میانگین/اگر...) and Dari digits.
                // Each previously burned repair (no '=') or
                // passed schema and threw / showed #NAME? in
                // Excel (';' and Dari names). Only a formula-
                // shaped string is touched; plain text stays
                // for schema repair.
                if (prop.Name == "formula" &&
                    value.Type == JTokenType.String)
                {
                    string canonicalFormula =
                        CanonicalFormula((string)value);
                    if (canonicalFormula != null &&
                        canonicalFormula != (string)value)
                    {
                        args[actualKey] =
                            canonicalFormula;
                        changed = true;
                    }
                }
                // Scalar wrapped one layer too deep
                // (value:{"value":5} / value:[5] /
                // value:{"text":"x"}): the same cell value
                // respelled; schema rejected it as
                // wrong_type and burned repair. Only a sole
                // scalar wrapper unwraps, never a real
                // object/array intent.
                if (prop.Name == "value" &&
                    name == ToolNames.WriteToCell &&
                    (value.Type == JTokenType.Object ||
                     value.Type == JTokenType.Array))
                {
                    JToken scalar = null;
                    var wrappedObject = value as JObject;
                    var wrappedArray = value as JArray;
                    if (wrappedObject != null &&
                        wrappedObject.Count == 1)
                    {
                        foreach (var inner in
                                 wrappedObject.Properties())
                            if (inner.Name.Equals("value",
                                    StringComparison
                                        .OrdinalIgnoreCase) ||
                                inner.Name.Equals("text",
                                    StringComparison
                                        .OrdinalIgnoreCase) ||
                                inner.Name.Equals("content",
                                    StringComparison
                                        .OrdinalIgnoreCase))
                                scalar = inner.Value;
                    }
                    else if (wrappedArray != null &&
                             wrappedArray.Count == 1)
                        scalar = wrappedArray[0];
                    if (scalar != null &&
                        scalar.Type != JTokenType.Object &&
                        scalar.Type != JTokenType.Array)
                    {
                        args[actualKey] =
                            scalar.DeepClone();
                        changed = true;
                    }
                }
                // Numeric token for a string prop (sheet:123,
                // title:2024) is the same text respelled;
                // any-typed value props are never touched.
                if (prop.Type == "string" &&
                    prop.Enum == null &&
                    (value.Type == JTokenType.Integer ||
                     value.Type == JTokenType.Float))
                {
                    double numericValue = (double)value;
                    if (!double.IsNaN(numericValue) &&
                        !double.IsInfinity(numericValue))
                    {
                        args[actualKey] = value.ToString(
                            Newtonsoft.Json.Formatting.None);
                        changed = true;
                    }
                }
                // Section-read column as letters ("B"/"AA")
                // is the same coordinate respelled; schema
                // rejected it as wrong_type and burned
                // repair on an exact read. Columns (count)
                // stays numeric: "C" there is ambiguous.
                if (prop.Name == "column" &&
                    name == ToolNames.ReadDocumentSection &&
                    value.Type == JTokenType.String)
                {
                    int columnNumber;
                    if (TryColumnLetters((string)value,
                            out columnNumber))
                    {
                        args[actualKey] = columnNumber;
                        changed = true;
                    }
                }
                // Numeric header items (headers:[2024,...])
                // are the same header text respelled.
                if (prop.Type == "array" &&
                    prop.ItemsType == "string" &&
                    value.Type == JTokenType.Array)
                {
                    var array = (JArray)value;
                    for (int i = 0; i < array.Count; i++)
                    {
                        JToken item = array[i];
                        if (item.Type != JTokenType.Integer &&
                            item.Type != JTokenType.Float)
                            continue;
                        double itemValue = (double)item;
                        if (double.IsNaN(itemValue) ||
                            double.IsInfinity(itemValue))
                            continue;
                        array[i] = item.ToString(
                            Newtonsoft.Json.Formatting.None);
                        changed = true;
                    }
                }
            }
            return changed;
        }

        // Excel column letters -> 1-based number (A=1,
        // XFD=16384); anything else is not a column.
        private static bool TryColumnLetters(string raw,
            out int column)
        {
            column = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string letters = raw.Trim();
            if (letters.Length < 1 || letters.Length > 3)
                return false;
            int value = 0;
            foreach (char ch in letters)
            {
                char upper = char.ToUpperInvariant(ch);
                if (upper < 'A' || upper > 'Z') return false;
                value = value * 26 + (upper - 'A' + 1);
            }
            if (value < 1 || value > 16384) return false;
            column = value;
            return true;
        }

        // Formula-looking cell text: "=SUM(...)" plus the
        // Lotus/Excel respellings "+SUM(...)", "-A1",
        // "@SUM(...)" a weak model emits through
        // write_to_cell. Stored as literal text each
        // silently never calculates; schema refuses into
        // repair teaching insert_formula. Plain signed
        // numbers/phones ("-5", "+937...") and mentions
        // ("@ali") stay literal text.
        private static bool IsFormulaLikeText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return false;
            string text = raw.TrimStart();
            if (text.StartsWith("=",
                    StringComparison.Ordinal))
                return true;
            return System.Text.RegularExpressions.Regex
                .IsMatch(text,
                    @"^(?:[+\-](?:[A-Za-z_][A-Za-z0-9_.]{0,64}" +
                    @"\s{0,8}\(|\$?[A-Za-z]{1,3}\$?[0-9]+" +
                    @"\s{0,8}(?:$|[-+*/^&<>=:(),]))|" +
                    @"@[A-Za-z_][A-Za-z0-9_.]{0,64}\s{0,8}\()");
        }

        // Headers as one delimited string ("Name,Qty" /
        // "Name;Qty" / Dari comma) split only when the
        // parts are distinct nonempty names AND match the
        // row width (or no rows judge it): a one-column
        // header containing a comma ("Last, First" with
        // 1-wide rows) is never guessed into two columns.
        private static string[] SplitHeaderString(
            string raw, JArray rows)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string text = raw.Trim();
            if (text.StartsWith("[",
                    StringComparison.Ordinal))
                return null; // stringified array: prop loop
            string[] parts = text.Split(
                new[] { ',', ';', '\u060C' });
            if (parts.Length < 2 || parts.Length > 24)
                return null;
            var seen = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = parts[i].Trim();
                if (parts[i].Length == 0 ||
                    parts[i].Length > 100 ||
                    !seen.Add(parts[i]))
                    return null;
            }
            if (rows != null && rows.Count > 0)
            {
                var firstArray = rows[0] as JArray;
                var firstObject = rows[0] as JObject;
                if (firstArray != null &&
                    firstArray.Count != parts.Length)
                    return null;
                if (firstObject != null &&
                    firstObject.Count > parts.Length)
                    return null;
            }
            return parts;
        }

        // Effective header names from an array or a
        // splittable delimited string, else null.
        private static List<string> EffectiveHeaders(
            JObject args)
        {
            JToken token = FindValue(args, "headers");
            var array = token as JArray;
            if (array != null)
            {
                var names = new List<string>();
                foreach (JToken item in array)
                {
                    if (item.Type != JTokenType.String)
                        return null;
                    names.Add(((string)item).Trim());
                }
                return names;
            }
            if (token != null &&
                token.Type == JTokenType.String)
            {
                string[] parts = SplitHeaderString(
                    (string)token,
                    FindValue(args, "rows") as JArray);
                if (parts != null)
                    return new List<string>(parts);
            }
            return null;
        }

        // Row objects keyed by header name are the same
        // rows respelled, only when every key is a header
        // (an extra key would silently drop data) and
        // every row is an object (mixed shapes repair).
        private static bool RowsAreHeaderObjects(
            JArray rows, List<string> headers)
        {
            if (rows == null || headers == null ||
                rows.Count == 0)
                return false;
            foreach (JToken rowToken in rows)
            {
                var row = rowToken as JObject;
                if (row == null) return false;
                foreach (var field in row.Properties())
                    if (!headers.Any(h => string.Equals(h,
                            field.Name.Trim(),
                            StringComparison
                                .OrdinalIgnoreCase)))
                        return false;
            }
            return true;
        }

        private static bool CanonicalizeTableArgs(
            JObject args)
        {
            bool changed = false;
            var rows = FindValue(args, "rows") as JArray;
            JToken headersToken = FindValue(args,
                "headers");
            if (headersToken != null &&
                headersToken.Type == JTokenType.String)
            {
                string[] parts = SplitHeaderString(
                    (string)headersToken, rows);
                if (parts != null)
                {
                    foreach (var candidate in
                             args.Properties().ToList())
                        if (object.ReferenceEquals(
                                candidate.Value,
                                headersToken))
                            args[candidate.Name] =
                                new JArray(parts);
                    changed = true;
                }
            }
            List<string> headers = EffectiveHeaders(args);
            if (rows != null && headers != null &&
                RowsAreHeaderObjects(rows, headers))
            {
                var converted = new JArray();
                foreach (JToken rowToken in rows)
                {
                    var row = (JObject)rowToken;
                    var cells = new JArray();
                    foreach (string header in headers)
                    {
                        JToken cell = null;
                        foreach (var field in
                                 row.Properties())
                            if (string.Equals(header,
                                    field.Name.Trim(),
                                    StringComparison
                                        .OrdinalIgnoreCase))
                            { cell = field.Value; break; }
                        cells.Add(cell == null
                            ? (JToken)JValue.CreateNull()
                            : cell.DeepClone());
                    }
                    converted.Add(cells);
                }
                foreach (var candidate in
                         args.Properties().ToList())
                    if (object.ReferenceEquals(
                            candidate.Value, rows))
                        args[candidate.Name] = converted;
                changed = true;
            }
            // startCell "A3" is startRow 3 respelled; the
            // executor read only startRow, so the table
            // silently landed at the default row. A
            // non-A column or a conflicting startRow stays
            // for schema repair (never silently moved).
            foreach (string key in new[] { "startCell",
                         "start_cell", "anchor" })
            {
                JToken cellToken = null;
                string actualKey = null;
                foreach (var candidate in args.Properties())
                    if (string.Equals(candidate.Name, key,
                            StringComparison
                                .OrdinalIgnoreCase))
                    {
                        cellToken = candidate.Value;
                        actualKey = candidate.Name;
                        break;
                    }
                if (cellToken == null ||
                    cellToken.Type != JTokenType.String)
                    continue;
                int r, c, rs, cs;
                string cellSheet;
                if (!ToolCallParser.TryParseA1Range(
                        (string)cellToken, out r, out c,
                        out rs, out cs, out cellSheet) ||
                    c != 1 || rs != 1 || cs != 1)
                    continue;
                JToken startRow = FindValue(args,
                    "startRow");
                int startRowValue;
                if (startRow == null ||
                    startRow.Type == JTokenType.Null)
                {
                    args["startRow"] = r;
                    args.Remove(actualKey);
                    changed = true;
                }
                else if (TryIntValue(startRow,
                             out startRowValue) &&
                         startRowValue == r)
                {
                    args.Remove(actualKey);
                    changed = true;
                }
            }
            return changed;
        }

        private static readonly string[]
            FlatSettingsFields =
            {
                "providerId", "model", "language",
                "agentMode", "speed", "theme", "privacy",
                "teachingMode", "visionOverride",
                "businessLocale", "skillId"
            };

        // Flat settings fields ({language:"fa"}) are the
        // changes object respelled: the executor already
        // accepted the flat root, schema burned repair on
        // missing changes first. Wrap only known fields;
        // a secret-shaped key never wraps (it must stay
        // refused, never silently ignored beside changes).
        private static bool HasFlatSettingsField(
            JObject args)
        {
            bool found = false;
            foreach (var prop in args.Properties())
            {
                string lower = prop.Name.ToLowerInvariant();
                if (lower.IndexOf("key",
                        StringComparison.Ordinal) >= 0 ||
                    lower.IndexOf("secret",
                        StringComparison.Ordinal) >= 0 ||
                    lower.IndexOf("token",
                        StringComparison.Ordinal) >= 0 ||
                    lower.IndexOf("password",
                        StringComparison.Ordinal) >= 0)
                    return false;
                if (FlatSettingsFields.Any(f =>
                        string.Equals(f, prop.Name,
                            StringComparison
                                .OrdinalIgnoreCase)))
                    found = true;
            }
            return found;
        }

        private static bool CanonicalizeFlatSettings(
            JObject args)
        {
            JToken changes = FindValue(args, "changes");
            if (changes != null &&
                changes.Type != JTokenType.Null)
                return false;
            if (!HasFlatSettingsField(args)) return false;
            var wrapped = new JObject();
            foreach (var prop in args.Properties().ToList())
            {
                string field = FlatSettingsFields
                    .FirstOrDefault(f => string.Equals(f,
                        prop.Name,
                        StringComparison.OrdinalIgnoreCase));
                if (field == null) continue;
                wrapped[field] = prop.Value.DeepClone();
                args.Remove(prop.Name);
            }
            if (wrapped.Count == 0) return false;
            args["changes"] = wrapped;
            return true;
        }

        private static readonly Dictionary<string, string>
            DariFormulaFunctions =
            new Dictionary<string, string>
            {
                { "جمع", "SUM" }, { "میانگین", "AVERAGE" },
                { "شمارش", "COUNT" }, { "تعداد", "COUNT" },
                { "حداکثر", "MAX" }, { "بیشترین", "MAX" },
                { "حداقل", "MIN" }, { "کمترین", "MIN" },
                { "اگر", "IF" }, { "گرد", "ROUND" },
                { "امروز", "TODAY" }, { "اکنون", "NOW" },
                { "ضرب", "PRODUCT" }, { "توان", "POWER" },
                { "جذر", "SQRT" }, { "قدرمطلق", "ABS" }
            };

        // Canonical Excel formula, or null when the text is
        // not formula-shaped (schema repair judges it).
        // String literals and quoted sheet names are never
        // rewritten; ';' inside an array constant {} is a
        // row separator and stays.
        private static string CanonicalFormula(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string formula = raw.Trim();
            if (formula.StartsWith("'=",
                    StringComparison.Ordinal))
                formula = formula.Substring(1);
            bool hasEquals = formula.StartsWith("=",
                StringComparison.Ordinal);
            string body = hasEquals
                ? formula.Substring(1).TrimStart()
                : formula;
            if (body.Length == 0) return null;
            if (!hasEquals)
            {
                bool functionShape =
                    System.Text.RegularExpressions.Regex
                        .IsMatch(body,
                            @"^[A-Za-z_][A-Za-z0-9_.]*\s*\(") ||
                    DariFormulaFunctions.Keys.Any(fn =>
                        body.StartsWith(fn + "(",
                            StringComparison.Ordinal) ||
                        body.StartsWith(fn + " (",
                            StringComparison.Ordinal));
                bool cellShape =
                    System.Text.RegularExpressions.Regex
                        .IsMatch(body,
                            @"^\$?[A-Za-z]{1,3}\$?[0-9]+\s*[-+*/^&<>=:]");
                if (!functionShape && !cellShape)
                    return null;
            }
            var sb = new System.Text.StringBuilder();
            sb.Append('=');
            int braceDepth = 0;
            for (int i = 0; i < body.Length; i++)
            {
                char ch = body[i];
                if (ch == '"' || ch == '\'')
                {
                    // Copy the quoted span verbatim
                    // ("" and '' are escaped quotes).
                    sb.Append(ch);
                    i++;
                    for (; i < body.Length; i++)
                    {
                        sb.Append(body[i]);
                        if (body[i] == ch)
                        {
                            if (i + 1 < body.Length &&
                                body[i + 1] == ch)
                            { sb.Append(body[++i]); continue; }
                            break;
                        }
                    }
                    continue;
                }
                if (ch == '{') braceDepth++;
                else if (ch == '}' && braceDepth > 0)
                    braceDepth--;
                if (ch >= '\u06F0' && ch <= '\u06F9')
                { sb.Append((char)('0' + ch - '\u06F0')); continue; }
                if (ch >= '\u0660' && ch <= '\u0669')
                { sb.Append((char)('0' + ch - '\u0660')); continue; }
                if (ch == '\uFF08') { sb.Append('('); continue; }
                if (ch == '\uFF09') { sb.Append(')'); continue; }
                if (ch == '\uFF0C') { sb.Append(','); continue; }
                if ((ch == ';' || ch == '\uFF1B') &&
                    braceDepth == 0)
                { sb.Append(','); continue; }
                bool replaced = false;
                foreach (var pair in DariFormulaFunctions)
                {
                    if (i + pair.Key.Length < body.Length &&
                        string.Compare(body, i, pair.Key, 0,
                            pair.Key.Length,
                            StringComparison.Ordinal) == 0)
                    {
                        int after = i + pair.Key.Length;
                        while (after < body.Length &&
                               body[after] == ' ')
                            after++;
                        if (after < body.Length &&
                            (body[after] == '(' ||
                             body[after] == '\uFF08'))
                        {
                            sb.Append(pair.Value);
                            i += pair.Key.Length - 1;
                            replaced = true;
                            break;
                        }
                    }
                }
                if (!replaced) sb.Append(ch);
            }
            string result = sb.ToString();
            return result == raw ? null : result;
        }

        /// <summary>Positional args array (args:["S","A1",5])
        /// mapped onto the required properties in catalog
        /// order — only when the count matches exactly and the
        /// mapped object passes schema validation, so an
        /// ambiguous/short array is never guessed into a write
        /// and stays on the bounded repair path.</summary>
        public static bool TryMapPositional(string name,
            JArray positional, out JObject mapped)
        {
            mapped = null;
            var tool = Catalog.FirstOrDefault(t => string.Equals(
                t.Name, name, StringComparison.Ordinal));
            if (tool == null || positional == null) return false;
            var required = tool.Props.Where(p => p.Required)
                .ToList();
            // insert_slide title/body are individually optional
            // now; positional ["Title"] / ["Title","Body"] was
            // the old required-title mapping and stays exact.
            if (name == ToolNames.InsertSlide &&
                (positional.Count == 1 || positional.Count == 2))
                required = tool.Props
                    .Where(p => p.Name == "title" ||
                        (positional.Count == 2 &&
                         p.Name == "body")).ToList();
            if (required.Count == 0 ||
                positional.Count != required.Count) return false;
            var candidate = new JObject();
            for (int i = 0; i < required.Count; i++)
                candidate[required[i].Name] =
                    positional[i].DeepClone();
            string error;
            if (!ValidateArguments(name,
                    candidate.ToString(
                        Newtonsoft.Json.Formatting.None),
                    out error))
                return false;
            mapped = candidate;
            return true;
        }

        /// <summary>Validate model arguments against the tool's
        /// schema BEFORE execution (required present, JSON types,
        /// enum membership). Permissive by design: extra
        /// properties pass, any-typed values pass, numbers accept
        /// integral floats for integer. A failure is a precise,
        /// machine-readable reason for the bounded repair turn —
        /// never a half-specified execution. Unknown tool names
        /// fail here too; the whitelist remains the authority.</summary>
        public static bool ValidateArguments(string name,
            string argumentsJson, out string error)
        {
            error = null;
            var tool = Catalog.FirstOrDefault(t => string.Equals(
                t.Name, name, StringComparison.Ordinal));
            if (tool == null)
            {
                // Name is model text: bound it before it rides
                // into logs, journals and repair turns.
                string shown = name ?? "";
                if (shown.Length > 64)
                    shown = shown.Substring(0, 64) + "...";
                error = "schema:unknown_tool:" + shown;
                return false;
            }
            if (argumentsJson != null &&
                argumentsJson.Length > 256 * 1024)
            {
                error = "schema:args_too_large";
                return false;
            }
            // Parser sentinels name their exact failure;
            // without this the repair turn taught
            // "missing_required:sheet" for a duplicate-key
            // or truncated call whose sheet was present.
            if (argumentsJson != null)
            {
                string sentinel = argumentsJson.Trim();
                if (sentinel == "{\"__duplicate_key\":true}")
                {
                    error = "schema:duplicate_key";
                    return false;
                }
                if (sentinel == "{\"__truncated\":true}")
                {
                    error = "schema:truncated_arguments";
                    return false;
                }
                if (sentinel == "{\"__malformed\":true}")
                {
                    error = "schema:malformed_arguments";
                    return false;
                }
                if (sentinel ==
                    ToolCallParser.ArgsTooLargeSentinel)
                {
                    error = "schema:args_too_large";
                    return false;
                }
            }
            // Bare NaN/Infinity parses (Newtonsoft) as the
            // strings "NaN"/"Infinity": a numeric intent
            // would silently write literal text. Reject into
            // bounded repair; quoted "NaN" stays legitimate.
            if (ToolCallParser.ContainsBareNonFinite(
                    argumentsJson) ||
                ToolCallParser.ContainsOverflowNumber(
                    argumentsJson))
            {
                error = "schema:non_finite_number";
                return false;
            }
            // Duplicate keys: last-wins silently picked one
            // of two sheets/values. Ambiguous, repair it.
            if (ToolCallParser.HasDuplicateKeys(argumentsJson))
            {
                error = "schema:duplicate_key";
                return false;
            }
            JObject args;
            try
            {
                // Bounded, date-literal parse (same as every other
                // model-JSON path): plain JObject.Parse recurses
                // unbounded on nested brackets and can turn a
                // date-like sheet/header string into a Date token
                // that then fails the string type check.
                args = string.IsNullOrWhiteSpace(argumentsJson)
                    ? new JObject()
                    : OMNIX.Core.AiGateway.Http.ProviderProtocol
                        .ParseObjectBounded(argumentsJson);
            }
            catch
            {
                error = "schema:args_not_json_object";
                return false;
            }
            // Conflicting alias beside its canonical prop
            // (address A1 + range B2, sheet S + sheetName
            // Other): one silently won and the write/read
            // landed on the other target. Same value twice
            // is harmless; different values repair.
            foreach (var pair in ArgumentKeyAliases)
            {
                if (!tool.Props.Any(pr => pr.Name == pair.Key) &&
                    !(pair.Key == "address" &&
                      name == ToolNames.ReadDocumentSection))
                    continue;
                JToken canonicalValue = FindValue(args,
                    pair.Key);
                if (canonicalValue == null ||
                    canonicalValue.Type == JTokenType.Null)
                    continue;
                foreach (string alias in pair.Value)
                {
                    if (tool.Props.Any(pr => string.Equals(
                            pr.Name, alias,
                            StringComparison.OrdinalIgnoreCase)))
                        continue;
                    JToken aliasValue = FindValue(args, alias);
                    if (aliasValue == null ||
                        aliasValue.Type == JTokenType.Null)
                        continue;
                    if (!string.Equals(
                            canonicalValue.ToString(
                                Newtonsoft.Json.Formatting.None),
                            aliasValue.ToString(
                                Newtonsoft.Json.Formatting.None),
                            StringComparison.Ordinal))
                    {
                        error = "schema:conflicting_alias:" +
                            pair.Key;
                        return false;
                    }
                }
            }
            // Safety-intent keys the executor does not
            // implement (dryRun/overwrite:false/confirm:
            // false/previewOnly): silently ignoring them
            // performed the exact write the model said to
            // preview or not overwrite. Repair teaches that
            // no such switch exists. A one-edit typo key
            // beside its exact prop with a different value
            // (adress:B2 beside address:A1) is the same
            // silent-wrong-target shape. Benign extra keys
            // (note etc.) stay permissive as before.
            foreach (var prop in args.Properties())
            {
                if (prop.Value.Type == JTokenType.Null)
                    continue;
                string folded =
                    ToolCallParser.FoldKey(prop.Name);
                if (new[]
                    {
                        "dryRun", "dry_run", "overwrite",
                        "confirm", "confirmation",
                        "skipConfirmation",
                        "skip_confirmation", "previewOnly",
                        "preview_only", "noWrite",
                        "no_write"
                    }.Any(k => string.Equals(k, folded,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    error = "schema:unknown_key:" + folded;
                    return false;
                }
                if (IsKnownArgKey(tool, name, prop.Name))
                    continue;
                foreach (Prop schemaProp in tool.Props)
                {
                    if (!IsOneEditTypo(folded,
                            schemaProp.Name))
                        continue;
                    JToken exactValue = FindValue(args,
                        schemaProp.Name);
                    if (exactValue != null &&
                        exactValue.Type != JTokenType.Null &&
                        !string.Equals(
                            exactValue.ToString(
                                Newtonsoft.Json.Formatting
                                    .None),
                            prop.Value.ToString(
                                Newtonsoft.Json.Formatting
                                    .None),
                            StringComparison.Ordinal))
                    {
                        error = "schema:unknown_key:" +
                            folded;
                        return false;
                    }
                }
            }
            // Explicitly empty highlight color is a silent
            // no-op/default the model did not ask for;
            // omitted color keeps its documented yellow.
            if (name == ToolNames.HighlightRange)
            {
                JToken colorValue = FindValue(args,
                    "color");
                if (colorValue != null &&
                    colorValue.Type == JTokenType.String &&
                    string.IsNullOrWhiteSpace(
                        (string)colorValue))
                {
                    error = "schema:bad_color:color";
                    return false;
                }
            }
            // Excel write/range tools: the executor requires
            // an unqualified A1 address (single cell for
            // write/formula) and throws in PrepareWrite
            // AFTER the confirmation round. Judge it here
            // so the bounded repair turn teaches the shape:
            // a range address on a one-cell write, an
            // other-sheet prefix, or garbage address text
            // never reaches confirmation.
            if (name == ToolNames.WriteToCell ||
                name == ToolNames.InsertFormula ||
                name == ToolNames.HighlightRange ||
                name == ToolNames.FormatRange)
            {
                JToken addressToken = FindValue(args,
                    "address");
                if (addressToken != null &&
                    addressToken.Type == JTokenType.String &&
                    !string.IsNullOrWhiteSpace(
                        (string)addressToken))
                {
                    int r, c, rs, cs;
                    string addrSheet;
                    if (!ToolCallParser.TryParseA1Range(
                            (string)addressToken,
                            out r, out c, out rs, out cs,
                            out addrSheet))
                    {
                        error = "schema:bad_address:address";
                        return false;
                    }
                    JToken sheetToken = FindValue(args,
                        "sheet");
                    string sheetName = sheetToken != null &&
                        sheetToken.Type == JTokenType.String
                        ? ((string)sheetToken).Trim() : null;
                    if (addrSheet != null &&
                        !string.IsNullOrWhiteSpace(sheetName) &&
                        !string.Equals(addrSheet, sheetName,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        error = "schema:bad_address:address";
                        return false;
                    }
                    if ((name == ToolNames.WriteToCell ||
                         name == ToolNames.InsertFormula) &&
                        (rs != 1 || cs != 1))
                    {
                        error = "schema:bad_address:address";
                        return false;
                    }
                }
            }
            // write_to_cell value is text/number/boolean/
            // null; an object/array value threw in
            // PrepareWrite after confirmation.
            if (name == ToolNames.WriteToCell)
            {
                JToken valueToken = FindValue(args, "value");
                if (valueToken != null &&
                    (valueToken.Type == JTokenType.Object ||
                     valueToken.Type == JTokenType.Array))
                {
                    error = "schema:wrong_type:value:" +
                        "expected_scalar";
                    return false;
                }
                // Formula-looking text: write_to_cell stores
                // strings as literal text, so "=SUM(B1:B2)"
                // silently never calculates (the table plan
                // validator already refuses the same shape).
                // Repair teaches insert_formula instead.
                if (valueToken != null &&
                    valueToken.Type == JTokenType.String &&
                    IsFormulaLikeText((string)valueToken))
                {
                    error = "schema:bad_value:value:" +
                        "formula_text_use_insert_formula";
                    return false;
                }
            }
            // insert_formula formula must begin with '=';
            // the executor threw after confirmation.
            if (name == ToolNames.InsertFormula)
            {
                JToken formulaToken = FindValue(args,
                    "formula");
                if (formulaToken != null &&
                    formulaToken.Type == JTokenType.String &&
                    !string.IsNullOrWhiteSpace(
                        (string)formulaToken))
                {
                    string formula =
                        ((string)formulaToken).Trim();
                    if (!formula.StartsWith("=",
                            StringComparison.Ordinal))
                    {
                        error = "schema:bad_formula:formula";
                        return false;
                    }
                    // External-workbook / blocked-function /
                    // overlong formulas and unbalanced
                    // parens/quotes threw in PrepareWrite
                    // after confirmation with no repair turn.
                    // Judge them here, where bounded repair
                    // can teach the exact shape.
                    try
                    {
                        OMNIX.Core.Security.OfficeWriteSafety
                            .ValidateExcelFormula(formula);
                    }
                    catch (ArgumentException)
                    {
                        error = "schema:bad_formula:formula";
                        return false;
                    }
                    if (!FormulaBalanced(formula))
                    {
                        error = "schema:bad_formula:formula:" +
                            "unbalanced";
                        return false;
                    }
                    // Self-reference (=A1+1 in A1,
                    // =SUM(A1:A10) in A1): Excel shows a
                    // circular-reference error and the cell
                    // never calculates -- a silent wrong
                    // write reported as success. Repair
                    // teaches a non-circular range.
                    JToken targetToken = FindValue(args,
                        "address");
                    JToken targetSheet = FindValue(args,
                        "sheet");
                    if (targetToken != null &&
                        targetToken.Type ==
                            JTokenType.String &&
                        FormulaReferencesCell(formula,
                            (string)targetToken,
                            targetSheet != null &&
                            targetSheet.Type ==
                                JTokenType.String
                                ? (string)targetSheet
                                : null))
                    {
                        error = "schema:bad_formula:" +
                            "formula:circular";
                        return false;
                    }
                }
            }
            // Sheet name must be a legal
            // Excel sheet name (1-31 chars, none of
            // \ / ? * [ ] :); an illegal name threw in the
            // COM builder after the sheet-creation round.
            // Same legality on every Excel sheet tool: a
            // 32-char or apostrophe-led sheet can never
            // exist, so a write/format naming one only
            // failed after the confirmation round.
            if (name == ToolNames.CreateDataTable ||
                name == ToolNames.WriteToCell ||
                name == ToolNames.InsertFormula ||
                name == ToolNames.HighlightRange ||
                name == ToolNames.FormatRange)
            {
                JToken sheetToken = FindValue(args, "sheet");
                if (sheetToken != null &&
                    sheetToken.Type == JTokenType.String)
                {
                    string sheetName =
                        ((string)sheetToken).Trim();
                    if (sheetName.Length > 31 ||
                        sheetName.IndexOfAny(
                            new[] { '\\', '/', '?', '*',
                                    '[', ']', ':' }) >= 0 ||
                        sheetName.StartsWith("'",
                            StringComparison.Ordinal) ||
                        sheetName.EndsWith("'",
                            StringComparison.Ordinal) ||
                        sheetName.Equals("History",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        error = "schema:bad_sheet_name:sheet";
                        return false;
                    }
                }
            }
            // create_data_table shape mirrors the table
            // plan validator (distinct nonempty headers,
            // ragged-row and size caps, formula-looking
            // cell text): those threw in PrepareWrite
            // after confirmation; schema refusal earns
            // the bounded repair turn instead. Nothing
            // the plan validator accepts is refused here.
            if (name == ToolNames.CreateDataTable)
            {
                var headers = FindValue(args, "headers")
                    as JArray;
                if (headers != null)
                {
                    if (headers.Count < 1 ||
                        headers.Count > 24)
                    {
                        error = "schema:out_of_range:headers";
                        return false;
                    }
                    var seenHeaders = new HashSet<string>(
                        StringComparer.OrdinalIgnoreCase);
                    foreach (JToken header in headers)
                    {
                        if (header.Type != JTokenType.String)
                            continue; // item type judged below
                        string headerText =
                            ((string)header).Trim();
                        if (headerText.Length == 0 ||
                            headerText.Length > 100 ||
                            !seenHeaders.Add(headerText))
                        {
                            error = "schema:bad_headers:headers";
                            return false;
                        }
                    }
                }
                var rows = FindValue(args, "rows") as JArray;
                // Delimited headers string / header-keyed
                // row objects canonicalize before execution;
                // raw validation (named/YAML dialects) must
                // judge the same call, not refuse it here.
                List<string> effectiveHeaders =
                    EffectiveHeaders(args);
                int headerCount = headers != null
                    ? headers.Count
                    : effectiveHeaders != null
                        ? effectiveHeaders.Count : -1;
                if (rows != null)
                {
                    if (rows.Count > 50 ||
                        (headerCount > 0 &&
                         (rows.Count + 1) * headerCount > 512))
                    {
                        error = "schema:out_of_range:rows";
                        return false;
                    }
                    bool objectRows = RowsAreHeaderObjects(
                        rows, effectiveHeaders);
                    foreach (JToken rowToken in rows)
                    {
                        var row = rowToken as JArray;
                        if (row == null && !objectRows)
                        {
                            error = "schema:bad_rows:rows";
                            return false;
                        }
                        if (row != null && headerCount > 0 &&
                            row.Count != headerCount)
                        {
                            error = "schema:bad_rows:rows";
                            return false;
                        }
                        IEnumerable<JToken> cells = row != null
                            ? (IEnumerable<JToken>)row
                            : ((JObject)rowToken).Properties()
                                .Select(f => f.Value);
                        foreach (JToken cell in cells)
                            if (cell.Type == JTokenType.String &&
                                IsFormulaLikeText(
                                    (string)cell))
                            {
                                error = "schema:bad_rows:" +
                                    "formula_text";
                                return false;
                            }
                    }
                }
                JToken startRowToken = FindValue(args,
                    "startRow");
                int startRowValue;
                if (startRowToken != null &&
                    startRowToken.Type != JTokenType.Null &&
                    TryIntValue(startRowToken,
                        out startRowValue) &&
                    (startRowValue < 1 || startRowValue > 100))
                {
                    error = "schema:out_of_range:startRow";
                    return false;
                }
                // startCell the canonicalizer could not land
                // (non-A column, range, garbage, or a
                // conflicting startRow) must repair here:
                // it previously passed and the table landed
                // at the default row/column silently.
                foreach (string cellKey in new[] {
                             "startCell", "start_cell",
                             "anchor" })
                {
                    JToken cellToken = null;
                    foreach (var candidate in
                             args.Properties())
                        if (string.Equals(candidate.Name,
                                cellKey,
                                StringComparison
                                    .OrdinalIgnoreCase))
                        { cellToken = candidate.Value; break; }
                    if (cellToken == null ||
                        cellToken.Type == JTokenType.Null)
                        continue;
                    int cr, cc, crs, ccs;
                    string cellSheet;
                    if (cellToken.Type !=
                            JTokenType.String ||
                        !ToolCallParser.TryParseA1Range(
                            (string)cellToken, out cr,
                            out cc, out crs, out ccs,
                            out cellSheet) ||
                        cc != 1 || crs != 1 || ccs != 1 ||
                        cr < 1 || cr > 100)
                    {
                        error =
                            "schema:bad_start_cell:startCell";
                        return false;
                    }
                    if (startRowToken != null &&
                        startRowToken.Type !=
                            JTokenType.Null &&
                        TryIntValue(startRowToken,
                            out startRowValue) &&
                        startRowValue != cr)
                    {
                        error =
                            "schema:conflicting_alias:" +
                            "startRow";
                        return false;
                    }
                }
            }
            // format_range fontSize/color bounds mirror the
            // adapter (6-72pt, #RRGGBB): past them the call
            // passed schema, burned confirmation, then
            // threw with no repair. Named/bare colors are
            // canonicalized before validation on the parse
            // path; a direct caller still gets refused.
            if (name == ToolNames.FormatRange ||
                name == ToolNames.HighlightRange)
            {
                JToken fontSizeToken = FindValue(args,
                    "fontSize");
                double fontSizeValue;
                if (fontSizeToken != null &&
                    fontSizeToken.Type != JTokenType.Null &&
                    TryDoubleValue(fontSizeToken,
                        out fontSizeValue) &&
                    (fontSizeValue < 6 || fontSizeValue > 72))
                {
                    error = "schema:out_of_range:fontSize";
                    return false;
                }
                foreach (string colorKey in
                         name == ToolNames.HighlightRange
                             ? new[] { "color" }
                             : new[] { "fontColor",
                                       "fillColor" })
                {
                    JToken colorToken = FindValue(args,
                        colorKey);
                    if (colorToken == null ||
                        colorToken.Type != JTokenType.String ||
                        string.IsNullOrWhiteSpace(
                            (string)colorToken))
                        continue;
                    string color =
                        ((string)colorToken).Trim();
                    bool hex = color.Length == 7 &&
                        color[0] == '#';
                    if (hex)
                        foreach (char ch in color.Substring(1))
                            if (!Uri.IsHexDigit(ch))
                                hex = false;
                    if (!hex)
                    {
                        error = "schema:bad_color:" + colorKey;
                        return false;
                    }
                }
            }
            // Section-read coordinates: non-positive or
            // past-the-grid values were clamped by the
            // reader into a wrong-range read reported as
            // success. Page-size caps stay the reader's
            // (a whole-column address legitimately derives
            // rows past the page cap and pages).
            if (name == ToolNames.ReadDocumentSection)
            {
                foreach (var bound in new[]
                         {
                             new[] { "row", "1", "1048576" },
                             new[] { "column", "1", "16384" },
                             new[] { "rows", "1", null },
                             new[] { "columns", "1", null },
                             new[] { "paragraph", "1", null },
                             new[] { "start", "0", null },
                             new[] { "count", "1", null },
                             new[] { "offset", "0", null }
                         })
                {
                    JToken token = FindValue(args, bound[0]);
                    int boundValue;
                    if (token == null ||
                        token.Type == JTokenType.Null ||
                        !TryIntValue(token, out boundValue))
                        continue;
                    int min = int.Parse(bound[1],
                        System.Globalization.CultureInfo
                            .InvariantCulture);
                    int max = bound[2] == null
                        ? int.MaxValue
                        : int.Parse(bound[2],
                            System.Globalization.CultureInfo
                                .InvariantCulture);
                    if (boundValue < min || boundValue > max)
                    {
                        error = "schema:out_of_range:" +
                            bound[0];
                        return false;
                    }
                }
            }
            // A section read whose ONLY targeting is an
            // unparseable address ("MyRange", "A4:I") used to
            // pass schema (address is an extra prop) and the
            // reader silently fell back to A1 defaults — a
            // wrong-range read reported as success. Reject it
            // into bounded repair; an address beside real
            // coordinates/slide/story targeting stays an
            // ignored extra, as before.
            if (name == ToolNames.ReadDocumentSection)
            {
                JToken addressToken = FindValue(args, "address") ??
                    FindValue(args, "range") ??
                    FindValue(args, "cell");
                bool hasTargeting =
                    FindValue(args, "row") != null ||
                    FindValue(args, "column") != null ||
                    FindValue(args, "slide") != null ||
                    FindValue(args, "story") != null ||
                    FindValue(args, "part") != null ||
                    FindValue(args, "paragraph") != null ||
                    FindValue(args, "shape") != null;
                if (!hasTargeting && addressToken != null &&
                    addressToken.Type == JTokenType.String &&
                    !string.IsNullOrWhiteSpace(
                        (string)addressToken))
                {
                    int r, c, rs, cs;
                    string addrSheet;
                    if (!ToolCallParser.TryParseA1Range(
                            (string)addressToken,
                            out r, out c, out rs, out cs,
                            out addrSheet))
                    {
                        error = "schema:bad_address:address";
                        return false;
                    }
                    // Sheet prop vs address prefix naming
                    // different sheets: ambiguous target.
                    JToken sheetToken = FindValue(args,
                        "sheet");
                    string sheetName = sheetToken != null &&
                        sheetToken.Type == JTokenType.String
                        ? ((string)sheetToken).Trim() : null;
                    if (addrSheet != null &&
                        !string.IsNullOrWhiteSpace(sheetName) &&
                        !string.Equals(addrSheet, sheetName,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        error = "schema:bad_address:address";
                        return false;
                    }
                }
            }
            // insert_slide: title/body are individually optional
            // (compiler emits body-only slides with title:""), but
            // a slide with neither visible title nor body is a
            // blank-slide write the model did not ask for. The
            // adapter's own bounds (index 1-10000, title 500,
            // body 20000) are schema-checked here too: past them
            // the call passed validation, burned the confirmation
            // round, then threw in PrepareWrite with no repair.
            if (name == ToolNames.InsertSlide)
            {
                JToken titleToken = FindValue(args, "title");
                JToken bodyToken = FindValue(args, "body");
                bool hasTitle = titleToken != null &&
                    titleToken.Type == JTokenType.String &&
                    WordLane.HasVisibleText((string)titleToken);
                bool hasBody = bodyToken != null &&
                    bodyToken.Type == JTokenType.String &&
                    WordLane.HasVisibleText((string)bodyToken);
                if (!hasTitle && !hasBody)
                {
                    error = "schema:missing_required:title_or_body";
                    return false;
                }
                if (titleToken != null &&
                    titleToken.Type == JTokenType.String &&
                    ((string)titleToken).Length > 500)
                {
                    error = "schema:too_long:title";
                    return false;
                }
                if (bodyToken != null &&
                    bodyToken.Type == JTokenType.String &&
                    ((string)bodyToken).Length > 20000)
                {
                    error = "schema:too_long:body";
                    return false;
                }
                // Every position respelling canonicalization
                // lands on index (insertAt/atIndex/slide_number/
                // slideNumber were unchecked: {insertAt:0}
                // passed schema, canonicalized to index 0 and
                // threw after confirmation).
                foreach (string indexKey in new[]
                    { "index", "slide", "position", "slideIndex",
                      "slide_number", "slideNumber", "insertAt",
                      "atIndex" })
                {
                    JToken indexToken = null;
                    foreach (var prop in args.Properties())
                        if (string.Equals(prop.Name, indexKey,
                                StringComparison
                                    .OrdinalIgnoreCase))
                        { indexToken = prop.Value; break; }
                    int indexValue;
                    if (indexToken != null &&
                        indexToken.Type != JTokenType.Null &&
                        TryIntValue(indexToken, out indexValue) &&
                        (indexValue < 1 || indexValue > 10000))
                    {
                        error = "schema:out_of_range:index";
                        return false;
                    }
                }
            }
            // add_speaker_notes REPLACES the notes: slide 0/-1
            // resolved to no slide only after confirmation, and
            // invisible-only notes (a lone ZWNJ passes the
            // whitespace check below) silently erased real notes.
            // FindValue resolves the slideNumber/speakerNotes
            // respellings, so aliases are bounded identically.
            if (name == ToolNames.AddSpeakerNotes)
            {
                JToken slideToken = FindValue(args, "slide");
                int slideValue;
                if (slideToken != null &&
                    slideToken.Type != JTokenType.Null &&
                    TryIntValue(slideToken, out slideValue) &&
                    (slideValue < 1 || slideValue > 10000))
                {
                    error = "schema:out_of_range:slide";
                    return false;
                }
                JToken notesToken = FindValue(args, "notes");
                if (notesToken != null &&
                    notesToken.Type == JTokenType.String)
                {
                    string notes = (string)notesToken;
                    if (notes.Length > 20000)
                    {
                        error = "schema:too_long:notes";
                        return false;
                    }
                    if (!WordLane.HasVisibleText(notes))
                    {
                        error = "schema:empty_required:notes";
                        return false;
                    }
                }
            }
            // capture_slide_as_image: an explicit slide 0/-1
            // silently captured the ACTIVE slide (adapter treats
            // <1 as current) and reported success for the wrong
            // slide; >10000 can never exist. Omit = current.
            // read_document_section slide/shape and the deck
            // compiler startIndex threw in the adapter/compiler
            // with no bounded repair; schema-refuse them here.
            if (name == ToolNames.CaptureSlideAsImage ||
                name == ToolNames.ReadDocumentSection ||
                name == ToolNames.GetOfficeTemplate)
            {
                string[] bounded = name ==
                        ToolNames.GetOfficeTemplate
                    ? new[] { "startIndex", "start_index",
                              "startSlide", "start_slide" }
                    : name == ToolNames.CaptureSlideAsImage
                        ? new[] { "slide", "slideNumber",
                                  "slide_number", "slideIndex" }
                        : new[] { "slide", "slideNumber",
                                  "slide_number", "slideIndex",
                                  "shape" };
                int maxBound = name ==
                    ToolNames.GetOfficeTemplate ? 9997 : 10000;
                foreach (string key in bounded)
                {
                    JToken token = FindValue(args, key);
                    int boundValue;
                    if (token != null &&
                        token.Type != JTokenType.Null &&
                        TryIntValue(token, out boundValue) &&
                        (boundValue < 1 || boundValue > maxBound))
                    {
                        error = "schema:out_of_range:" +
                            (key == "shape" ? "shape"
                             : key.StartsWith("start",
                                   StringComparison.Ordinal)
                                 ? "startIndex" : "slide");
                        return false;
                    }
                }
            }
            if (name == ToolNames.GetOfficeTemplate)
            {
                // Conflicting compiler inputs passed schema
                // (each key valid alone) and threw in
                // OfficePlaybooks.Template with no bounded
                // repair: a canned name beside own content,
                // paragraphs beside sections, a title beside
                // paragraphs/slides (silently dropped there),
                // Word content beside slides, and host-foreign
                // keys beside compiler content (rtl with
                // slides, startIndex with sections/paragraphs,
                // sheet with any compiler content). Null means
                // absent, exactly as the compiler reads it.
                // Name the key to remove.
                Func<string, bool> hasKey = key =>
                {
                    JToken token = FindValue(args, key);
                    return token != null &&
                        token.Type != JTokenType.Null;
                };
                bool hasSlides = hasKey("slides");
                bool hasSections = hasKey("sections");
                bool hasParagraphs = hasKey("paragraphs");
                bool hasContent = hasSlides || hasSections ||
                    hasParagraphs;
                string conflict =
                    hasKey("name") && hasContent ? "name" :
                    hasParagraphs && hasSections ? "sections" :
                    hasSlides && (hasSections || hasParagraphs)
                        ? (hasSections ? "sections" : "paragraphs") :
                    hasKey("title") &&
                        (hasParagraphs || hasSlides) ? "title" :
                    hasSlides && hasKey("rtl") ? "rtl" :
                    (hasSections || hasParagraphs) &&
                        hasKey("startIndex") ? "startIndex" :
                    hasContent && hasKey("sheet") ? "sheet" :
                    null;
                if (conflict != null)
                {
                    error = "schema:conflicting_key:" + conflict;
                    return false;
                }
                // A template call with neither a canned name
                // nor compiler content ({}, {title} alone,
                // {rtl} alone, {startIndex} alone, {sheet}
                // alone) passed schema and threw in
                // OfficePlaybooks.Template with no repair;
                // an unknown canned name and host-foreign
                // keys beside a canned name (startIndex
                // beside a Word report, rtl beside a
                // PowerPoint briefing, title beside an Excel
                // gold) threw the same way, as did an Excel
                // canned name with no sheet and a PowerPoint
                // canned name with no startIndex. Judge the
                // canned shape here: the name itself names
                // its host, so the foreign-key set is exact.
                JToken nameToken = FindValue(args, "name");
                bool hasName = nameToken != null &&
                    nameToken.Type != JTokenType.Null;
                if (!hasName && !hasContent)
                {
                    error = "schema:missing_required:name";
                    return false;
                }
                if (hasName)
                {
                    if (nameToken.Type != JTokenType.String ||
                        !WordLane.HasVisibleText(
                            (string)nameToken))
                    {
                        error = "schema:bad_enum:name";
                        return false;
                    }
                    string canned = ((string)nameToken).Trim()
                        .ToLowerInvariant();
                    string[] foreign =
                        canned == "gold" ||
                        canned == "gold_shop" ||
                        canned == "inventory" ||
                        canned == "invoice"
                            ? new[] { "title", "rtl",
                                      "startIndex" }
                        : canned == "report" ||
                          canned == "letter" ||
                          canned == "meeting"
                            ? new[] { "startIndex", "sheet" }
                        : canned == "briefing" ||
                          canned == "training" ||
                          canned == "sales"
                            ? new[] { "rtl", "sheet" }
                            : null;
                    if (foreign == null)
                    {
                        error = "schema:bad_enum:name";
                        return false;
                    }
                    foreach (string key in foreign)
                        if (hasKey(key))
                        {
                            error =
                                "schema:conflicting_key:" + key;
                            return false;
                        }
                    bool excelCanned = foreign.Length == 3;
                    bool pptCanned = canned == "briefing" ||
                        canned == "training" ||
                        canned == "sales";
                    if (excelCanned && !hasKey("sheet"))
                    {
                        error =
                            "schema:missing_required:sheet";
                        return false;
                    }
                    if (pptCanned && !hasKey("startIndex"))
                    {
                        error =
                            "schema:missing_required:startIndex";
                        return false;
                    }
                    // Canned title bound (1-200, no control
                    // characters) threw in the template
                    // builder; sections titles are judged
                    // below, canned titles were not.
                    JToken cannedTitle = FindValue(args,
                        "title");
                    if (cannedTitle != null &&
                        cannedTitle.Type == JTokenType.String)
                    {
                        string titleText =
                            (string)cannedTitle;
                        if (titleText.Length > 200)
                        {
                            error = "schema:too_long:title";
                            return false;
                        }
                        if (titleText.IndexOf('\t') >= 0 ||
                            BadCompilerText(titleText, false))
                        {
                            error =
                                "schema:wrong_type:title";
                            return false;
                        }
                    }
                }
                // rtl:"true" passes the boolean prop type
                // (bool.TryParse shape) and the canonicalizer
                // leaves it a string, then the compiler
                // throws "rtl must be boolean" with no repair.
                // yes/no/1/0 shapes are canonicalized to real
                // booleans before validation in the live path,
                // so only the true/false string is refused.
                JToken rtlToken = FindValue(args, "rtl");
                if (rtlToken != null &&
                    rtlToken.Type == JTokenType.String)
                {
                    string rtlWord = ((string)rtlToken).Trim()
                        .ToLowerInvariant();
                    if (rtlWord == "true" || rtlWord == "false")
                    {
                        error = "schema:wrong_type:rtl";
                        return false;
                    }
                }
                // startIndex:2.0 passes the integer prop type
                // (integral float) but the compiler's
                // StartIndex accepts only integer/localized
                // string tokens and throws. Refuse the float
                // shape here; "۲" stays legal.
                JToken startFloat = FindValue(args, "startIndex");
                if (startFloat != null &&
                    startFloat.Type == JTokenType.Float)
                {
                    error = "schema:wrong_type:startIndex";
                    return false;
                }
                JToken slidesToken = FindValue(args, "slides");
                if (slidesToken != null &&
                    slidesToken.Type == JTokenType.Array)
                {
                    var slides = (JArray)slidesToken;
                    if (slides.Count == 0)
                    {
                        error = "schema:empty_required:slides";
                        return false;
                    }
                    JToken startToken =
                        FindValue(args, "startIndex");
                    int startValue;
                    if (startToken == null ||
                        startToken.Type == JTokenType.Null)
                    {
                        error =
                            "schema:missing_required:startIndex";
                        return false;
                    }
                    if (TryIntValue(startToken, out startValue) &&
                        startValue >= 1 &&
                        startValue + slides.Count - 1 > 10000)
                    {
                        error = "schema:out_of_range:startIndex";
                        return false;
                    }
                    // Compiled-step cap, mirroring the deck
                    // compiler (one insert_slide step per
                    // slide plus one notes step per
                    // visible-notes slide, 240 max) and the
                    // sections/paragraphs caps below: a
                    // 241-slide deck passed schema and threw
                    // in DocumentCompiler with no repair.
                    long notesFloor = 0;
                    foreach (JToken item in slides)
                    {
                        var slideObj = item as JObject;
                        if (slideObj == null) continue;
                        foreach (var field in
                            slideObj.Properties())
                            if (string.Equals(field.Name,
                                    "notes",
                                    StringComparison
                                        .OrdinalIgnoreCase) &&
                                field.Value.Type ==
                                    JTokenType.String &&
                                WordLane.HasVisibleText(
                                    (string)field.Value))
                                notesFloor++;
                    }
                    if (slides.Count + notesFloor >
                        PlanLimits.MaxCompiledPlanSteps)
                    {
                        error = "schema:out_of_range:slides";
                        return false;
                    }
                    foreach (JToken item in slides)
                    {
                        var slide = item as JObject;
                        // A non-object slide ("x", 42, null)
                        // passed schema and threw in the
                        // compiler; judge the shape here.
                        if (slide == null)
                        {
                            error = "schema:wrong_type:slides";
                            return false;
                        }
                        string slideTitle = null, slideBody = null;
                        var seenFields =
                            new System.Collections.Generic
                                .HashSet<string>(
                                    StringComparer
                                        .OrdinalIgnoreCase);
                        foreach (var field in slide.Properties())
                        {
                            // Case-variant duplicates (title +
                            // Title) and non-text fields threw
                            // in the compiler; judge them here.
                            if (!seenFields.Add(field.Name))
                            {
                                error = "schema:duplicate_key";
                                return false;
                            }
                            // Unknown slide field (note,
                            // layout, heading): the compiler
                            // refuses it by name even when
                            // null; schema silently dropped
                            // it, so a mistyped notes key
                            // lost the notes with no repair.
                            if (!string.Equals(field.Name,
                                    "title",
                                    StringComparison
                                        .OrdinalIgnoreCase) &&
                                !string.Equals(field.Name,
                                    "body",
                                    StringComparison
                                        .OrdinalIgnoreCase) &&
                                !string.Equals(field.Name,
                                    "notes",
                                    StringComparison
                                        .OrdinalIgnoreCase))
                            {
                                error =
                                    "schema:unknown_key:slides";
                                return false;
                            }
                            if (field.Value.Type ==
                                JTokenType.Null) continue;
                            if (field.Value.Type !=
                                JTokenType.String)
                            {
                                error =
                                    "schema:wrong_type:slides";
                                return false;
                            }
                            string text = (string)field.Value;
                            if (BadCompilerText(text, true))
                            {
                                error =
                                    "schema:wrong_type:slides";
                                return false;
                            }
                            if (string.Equals(field.Name,
                                    "title",
                                    StringComparison
                                        .OrdinalIgnoreCase))
                            {
                                slideTitle = text;
                                if (text.Length > 500)
                                {
                                    error =
                                        "schema:too_long:slides";
                                    return false;
                                }
                            }
                            else if (string.Equals(field.Name,
                                    "body",
                                    StringComparison
                                        .OrdinalIgnoreCase))
                            {
                                slideBody = text;
                                if (text.Length > 10000)
                                {
                                    error =
                                        "schema:too_long:slides";
                                    return false;
                                }
                            }
                            else if (string.Equals(field.Name,
                                    "notes",
                                    StringComparison
                                        .OrdinalIgnoreCase))
                            {
                                if (text.Length > 20000)
                                {
                                    error =
                                        "schema:too_long:slides";
                                    return false;
                                }
                            }
                        }
                        if (!WordLane.HasVisibleText(slideTitle) &&
                            !WordLane.HasVisibleText(slideBody))
                        {
                            error =
                                "schema:empty_required:slides";
                            return false;
                        }
                    }
                }
                // Word compiler inputs had no schema judging
                // at all (slides were judged, sections/
                // paragraphs were not): empty/non-object/
                // unknown-key/missing-field/bad-role inputs
                // passed validation and threw in
                // DocumentCompiler with no bounded repair.
                // Mirror the compiler: sections need a
                // visible title (playbook cap 200) plus
                // heading+body visible text <=4000 each,
                // 1+2n steps inside the 240 compiled cap;
                // paragraphs need text<=4000 and role
                // title/heading/body, count <=240.
                JToken sectionsToken = FindValue(args,
                    "sections");
                if (sectionsToken != null &&
                    sectionsToken.Type == JTokenType.Array)
                {
                    var sections = (JArray)sectionsToken;
                    if (sections.Count == 0)
                    {
                        error = "schema:empty_required:sections";
                        return false;
                    }
                    JToken titleToken = FindValue(args,
                        "title");
                    if (titleToken == null ||
                        titleToken.Type == JTokenType.Null ||
                        (titleToken.Type == JTokenType.String &&
                         !WordLane.HasVisibleText(
                             (string)titleToken)))
                    {
                        error = "schema:missing_required:title";
                        return false;
                    }
                    if (titleToken.Type == JTokenType.String &&
                        ((string)titleToken).Length > 200)
                    {
                        error = "schema:too_long:title";
                        return false;
                    }
                    if (titleToken.Type == JTokenType.String &&
                        (((string)titleToken).IndexOf('\t') >= 0 ||
                         BadCompilerText(
                             (string)titleToken, false)))
                    {
                        error = "schema:wrong_type:title";
                        return false;
                    }
                    if (1 + 2L * sections.Count > 240)
                    {
                        error =
                            "schema:out_of_range:sections";
                        return false;
                    }
                    foreach (JToken item in sections)
                    {
                        var section = item as JObject;
                        if (section == null)
                        {
                            error =
                                "schema:wrong_type:sections";
                            return false;
                        }
                        string heading = null, sectionBody = null;
                        var seenFields =
                            new System.Collections.Generic
                                .HashSet<string>(
                                    StringComparer
                                        .OrdinalIgnoreCase);
                        foreach (var field in
                            section.Properties())
                        {
                            if (!seenFields.Add(field.Name))
                            {
                                error = "schema:duplicate_key";
                                return false;
                            }
                            bool isHeading = string.Equals(
                                field.Name, "heading",
                                StringComparison
                                    .OrdinalIgnoreCase);
                            bool isBody = string.Equals(
                                field.Name, "body",
                                StringComparison
                                    .OrdinalIgnoreCase);
                            if (!isHeading && !isBody)
                            {
                                error =
                                    "schema:unknown_key:sections";
                                return false;
                            }
                            if (field.Value.Type !=
                                JTokenType.String)
                            {
                                error =
                                    "schema:wrong_type:sections";
                                return false;
                            }
                            string text = (string)field.Value;
                            if (BadCompilerText(text, false))
                            {
                                error =
                                    "schema:wrong_type:sections";
                                return false;
                            }
                            if (text.Length > 4000)
                            {
                                error =
                                    "schema:too_long:sections";
                                return false;
                            }
                            if (isHeading) heading = text;
                            else sectionBody = text;
                        }
                        if (!WordLane.HasVisibleText(heading) ||
                            !WordLane.HasVisibleText(sectionBody))
                        {
                            error =
                                "schema:empty_required:sections";
                            return false;
                        }
                    }
                }
                JToken paragraphsToken = FindValue(args,
                    "paragraphs");
                if (paragraphsToken != null &&
                    paragraphsToken.Type == JTokenType.Array)
                {
                    var paragraphs = (JArray)paragraphsToken;
                    if (paragraphs.Count == 0)
                    {
                        error =
                            "schema:empty_required:paragraphs";
                        return false;
                    }
                    if (paragraphs.Count > 240)
                    {
                        error =
                            "schema:out_of_range:paragraphs";
                        return false;
                    }
                    foreach (JToken item in paragraphs)
                    {
                        var paragraph = item as JObject;
                        if (paragraph == null)
                        {
                            error =
                                "schema:wrong_type:paragraphs";
                            return false;
                        }
                        string text = null, role = null;
                        var seenFields =
                            new System.Collections.Generic
                                .HashSet<string>(
                                    StringComparer
                                        .OrdinalIgnoreCase);
                        foreach (var field in
                            paragraph.Properties())
                        {
                            if (!seenFields.Add(field.Name))
                            {
                                error = "schema:duplicate_key";
                                return false;
                            }
                            bool isText = string.Equals(
                                field.Name, "text",
                                StringComparison
                                    .OrdinalIgnoreCase);
                            bool isRole = string.Equals(
                                field.Name, "role",
                                StringComparison
                                    .OrdinalIgnoreCase);
                            if (!isText && !isRole)
                            {
                                error =
                                    "schema:unknown_key:paragraphs";
                                return false;
                            }
                            if (field.Value.Type !=
                                JTokenType.String)
                            {
                                error =
                                    "schema:wrong_type:paragraphs";
                                return false;
                            }
                            if (isText)
                                text = (string)field.Value;
                            else
                                role = (string)field.Value;
                        }
                        if (!WordLane.HasVisibleText(text))
                        {
                            error =
                                "schema:empty_required:paragraphs";
                            return false;
                        }
                        if (BadCompilerText(text, false))
                        {
                            error =
                                "schema:wrong_type:paragraphs";
                            return false;
                        }
                        if (text.Length > 4000)
                        {
                            error =
                                "schema:too_long:paragraphs";
                            return false;
                        }
                        string normalizedRole = (role ?? "")
                            .Trim().ToLowerInvariant();
                        if (normalizedRole != "title" &&
                            normalizedRole != "heading" &&
                            normalizedRole != "body")
                        {
                            error =
                                "schema:bad_enum:paragraphs";
                            return false;
                        }
                    }
                }
            }
            foreach (Prop prop in tool.Props)
            {
                JToken value = FindValue(args, prop.Name);
                bool present = value != null &&
                    value.Type != JTokenType.Null;
                if (!present)
                {
                    // Explicit null satisfies a required any-typed
                    // value (write_to_cell value:null clears the
                    // cell); for typed props it is missing.
                    // Flat settings fields canonicalize into
                    // changes; raw validation sees the same
                    // call instead of missing_required.
                    if (prop.Required &&
                        !(prop.Type == null && value != null) &&
                        !(name ==
                              ToolNames.UpdateOmnixSettings &&
                          prop.Name == "changes" &&
                          HasFlatSettingsField(args)))
                    {
                        error = "schema:missing_required:" +
                            prop.Name;
                        return false;
                    }
                    continue;
                }
                if (prop.Type != null &&
                    !TypeMatches(prop.Type, value) &&
                    !CanonicalizableTypeShape(name, prop,
                        value, args))
                {
                    error = "schema:wrong_type:" + prop.Name +
                        ":expected_" + prop.Type;
                    return false;
                }
                // Array items are typed too: headers [2024] cast
                // to (string) inside the COM builder after the
                // sheet existed, and steps ["x"] reached the
                // plan gate — both belong in bounded repair.
                if (prop.Type == "array" &&
                    prop.ItemsType != null &&
                    value.Type == JTokenType.Array)
                {
                    foreach (JToken item in (JArray)value)
                    {
                        if (!TypeMatches(prop.ItemsType, item) &&
                            !(name ==
                                  ToolNames.CreateDataTable &&
                              prop.Name == "rows" &&
                              item.Type ==
                                  JTokenType.Object &&
                              RowsAreHeaderObjects(
                                  (JArray)value,
                                  EffectiveHeaders(args))))
                        {
                            error = "schema:wrong_item_type:" +
                                prop.Name + ":expected_" +
                                prop.ItemsType;
                            return false;
                        }
                    }
                }
                // Empty optional enum is "omitted" (nullable-
                // schema models emit it); padded enum text is
                // the same value. CanonicalizeArguments already
                // normalizes both; validation stays tolerant so
                // a direct caller never burns repair on them.
                if (prop.Enum != null &&
                    value.Type == JTokenType.String &&
                    ((string)value).Trim().Length > 0 &&
                    !prop.Enum.Any(e => string.Equals(e,
                        ((string)value).Trim(),
                        StringComparison.OrdinalIgnoreCase)))
                {
                    error = "schema:bad_enum:" + prop.Name;
                    return false;
                }
                if (prop.Required && prop.Type == "string" &&
                    value.Type == JTokenType.String &&
                    string.IsNullOrWhiteSpace((string)value))
                {
                    error = "schema:empty_required:" + prop.Name;
                    return false;
                }
            }
            return true;
        }

        // Compiler text the DocumentCompiler/WordParagraphWriter
        // refuse at compile time (control characters beyond
        // tab — plus newline only where slide text allows it —
        // bidi-spoof marks, unpaired surrogates) passed schema
        // on visible-text/length alone and threw with no
        // bounded repair, leaving the model to guess which
        // field carried the invisible character.
        private static bool BadCompilerText(string text,
            bool allowNewlines)
        {
            if (text == null) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((char.IsHighSurrogate(c) &&
                     (i + 1 >= text.Length ||
                      !char.IsLowSurrogate(text[i + 1]))) ||
                    (char.IsLowSurrogate(c) &&
                     (i == 0 ||
                      !char.IsHighSurrogate(text[i - 1]))))
                    return true;
                if (WordLane.IsBidiSpoof(c)) return true;
                if (char.IsControl(c) && c != '\t' &&
                    !(allowNewlines &&
                      (c == '\n' || c == '\r')))
                    return true;
            }
            return false;
        }

        private static string ColumnLetters(int column)
        {
            string letters = "";
            while (column > 0)
            {
                column--;
                letters = (char)('A' + column % 26) + letters;
                column /= 26;
            }
            return letters;
        }

        private static JToken FindValue(JObject args, string name)
        {
            var exact = args[name];
            if (exact != null) return exact;
            foreach (var prop in args.Properties())
                if (string.Equals(
                        ToolCallParser.FoldKey(prop.Name), name,
                        StringComparison.OrdinalIgnoreCase))
                    return prop.Value;
            string[] aliases;
            if (PropertyAliases.TryGetValue(name, out aliases))
                foreach (string alias in aliases)
                {
                    var token = args[alias];
                    if (token != null) return token;
                    foreach (var prop in args.Properties())
                        if (string.Equals(
                                ToolCallParser.FoldKey(
                                    prop.Name), alias,
                                StringComparison
                                    .OrdinalIgnoreCase))
                            return prop.Value;
                }
            return null;
        }

        // One-edit typo of a schema prop (adress/shet/valu,
        // including transposition): weak models emit these
        // beside or instead of the exact key. Instead-of
        // lands in canonicalization; beside-with-a-
        // different-value repairs in validation -- either
        // way the typo is never silently ignored while the
        // write lands on the other target.
        private static bool IsOneEditTypo(string key,
            string prop)
        {
            string a = key.ToLowerInvariant();
            string b = prop.ToLowerInvariant();
            if (a == b || a.Length < 4) return false;
            if (Math.Abs(a.Length - b.Length) > 1)
                return false;
            if (a.Length == b.Length)
            {
                int diffs = 0, first = -1, second = -1;
                for (int i = 0; i < a.Length; i++)
                    if (a[i] != b[i])
                    {
                        if (first < 0) first = i;
                        else second = i;
                        diffs++;
                    }
                if (diffs == 1) return true;
                return diffs == 2 && second == first + 1 &&
                    a[first] == b[second] &&
                    a[second] == b[first];
            }
            string longer = a.Length > b.Length ? a : b;
            string shorter = a.Length > b.Length ? b : a;
            int x = 0, y = 0, skipped = 0;
            while (x < longer.Length && y < shorter.Length)
            {
                if (longer[x] == shorter[y]) { x++; y++; }
                else { x++; skipped++; }
            }
            return skipped <= 1;
        }

        private static bool IsKnownArgKey(Tool tool,
            string name, string key)
        {
            string folded = ToolCallParser.FoldKey(key);
            if (tool.Props.Any(pr => string.Equals(pr.Name,
                    folded, StringComparison
                        .OrdinalIgnoreCase)))
                return true;
            foreach (var pair in ArgumentKeyAliases)
            {
                if (!tool.Props.Any(pr => pr.Name ==
                        pair.Key) &&
                    !(pair.Key == "address" &&
                      name == ToolNames.ReadDocumentSection))
                    continue;
                if (pair.Value.Any(alias => string.Equals(
                        alias, folded, StringComparison
                            .OrdinalIgnoreCase)))
                    return true;
            }
            foreach (var pair in PropertyAliases)
                if (tool.Props.Any(pr => pr.Name ==
                        pair.Key) &&
                    pair.Value.Any(alias => string.Equals(
                        alias, folded, StringComparison
                            .OrdinalIgnoreCase)))
                    return true;
            // Virtual/host keys other layers judge exactly.
            return new[]
            {
                "address", "range", "cell", "startCell",
                "start_cell", "anchor", "body", "data",
                "request", "tool", "name", "function",
                "jsonrpc", "type", "id", "index", "role"
            }.Any(k => string.Equals(k, folded,
                StringComparison.OrdinalIgnoreCase));
        }

        // Integer value of a token the integer type check would
        // accept (JSON integer, integral float, localized digit
        // string); false when it is not an integer at all, so the
        // range checks above never mask the wrong_type refusal.
        private static bool TryIntValue(JToken value, out int result)
        {
            result = 0;
            if (value.Type == JTokenType.Integer)
            {
                long exact;
                if (!long.TryParse(
                        value.ToString(
                            Newtonsoft.Json.Formatting.None),
                        System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out exact) ||
                    exact < int.MinValue || exact > int.MaxValue)
                    return false;
                result = (int)exact;
                return true;
            }
            if (value.Type == JTokenType.Float)
            {
                double d = (double)value;
                if (d != Math.Floor(d) || double.IsNaN(d) ||
                    double.IsInfinity(d) ||
                    d < int.MinValue || d > int.MaxValue)
                    return false;
                result = (int)d;
                return true;
            }
            return value.Type == JTokenType.String &&
                Util.LocalizedNumber.TryParseInteger(
                    (string)value, out result);
        }

        // Numeric value of a token the number type check
        // would accept (JSON number or localized digit
        // string); false when not numeric at all, so range
        // checks never mask the wrong_type refusal.
        private static bool TryDoubleValue(JToken value,
            out double result)
        {
            result = 0;
            if (value.Type == JTokenType.Integer ||
                value.Type == JTokenType.Float)
            {
                result = (double)value;
                return !double.IsNaN(result) &&
                    !double.IsInfinity(result);
            }
            return value.Type == JTokenType.String &&
                Util.LocalizedNumber.TryParseDouble(
                    (string)value, out result);
        }

        // Balanced parens/brackets/quotes outside string
        // literals and quoted sheet names, no trailing
        // operator: Excel refuses each at Apply, after
        // confirmation. Omitted arguments (=IF(A1>0,1,))
        // are legal Excel and stay valid.
        // True when a formula references its own target
        // cell (directly, through a range, or a whole
        // column/row) on the same sheet. Quoted strings
        // and other-sheet references never count; function
        // names (LOG10() are not cell references.
        private static bool FormulaReferencesCell(
            string formula, string address, string sheet)
        {
            int tRow, tCol, tRows, tCols;
            string targetSheet;
            if (!ToolCallParser.TryParseA1Range(address,
                    out tRow, out tCol, out tRows,
                    out tCols, out targetSheet) ||
                tRows != 1 || tCols != 1)
                return false;
            string ownSheet = (sheet ?? targetSheet ?? "")
                .Trim();
            // Blank out string literals ("" escaped).
            var chars = formula.ToCharArray();
            bool inString = false;
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] == '"')
                {
                    if (inString && i + 1 < chars.Length &&
                        chars[i + 1] == '"')
                    { chars[i] = ' '; chars[i + 1] = ' '; i++; continue; }
                    inString = !inString;
                    chars[i] = ' ';
                }
                else if (inString) chars[i] = ' ';
            }
            string text = new string(chars);
            var refs = OMNIX.Core.Util.RegexGuard.MatchList(
                text,
                @"(?:('(?:[^']|'')+'|[A-Za-z0-9_\u0600-\u06FF]+)!)?(\$?[A-Za-z]{1,3}\$?[0-9]{1,7}|\$?[A-Za-z]{1,3}|\$?[0-9]{1,7})(?::(\$?[A-Za-z]{1,3}\$?[0-9]{1,7}|\$?[A-Za-z]{1,3}|\$?[0-9]{1,7}))?");
            foreach (System.Text.RegularExpressions.Match
                         match in refs)
            {
                // Function name / identifier tail: a ref
                // glued to a letter, digit, underscore, dot
                // or opening paren after it is not a cell.
                int after = match.Index + match.Length;
                if (after < text.Length &&
                    (text[after] == '(' ||
                     char.IsLetterOrDigit(text[after]) ||
                     text[after] == '_' ||
                     text[after] == '.'))
                    continue;
                if (match.Index > 0 &&
                    (char.IsLetterOrDigit(
                         text[match.Index - 1]) ||
                     text[match.Index - 1] == '_' ||
                     text[match.Index - 1] == '.'))
                    continue;
                string refSheet = match.Groups[1].Value
                    .Trim().Trim('\'')
                    .Replace("''", "'");
                if (refSheet.Length > 0 &&
                    ownSheet.Length > 0 &&
                    !string.Equals(refSheet, ownSheet,
                        StringComparison
                            .OrdinalIgnoreCase))
                    continue;
                string left = match.Groups[2].Value;
                string right = match.Groups[3].Value;
                // A bare number/word alone (5, TRUE) is not
                // a reference; column/row forms need ':'.
                if (right.Length == 0 &&
                    !System.Text.RegularExpressions.Regex
                        .IsMatch(left,
                            @"^\$?[A-Za-z]{1,3}\$?[0-9]+$"))
                    continue;
                int r1, c1, rs1, cs1;
                string ignoredSheet;
                string rangeText = right.Length > 0
                    ? left + ":" + right : left;
                if (!ToolCallParser.TryParseA1Range(
                        rangeText, out r1, out c1,
                        out rs1, out cs1,
                        out ignoredSheet))
                    continue;
                if (tRow >= r1 && tRow < r1 + rs1 &&
                    tCol >= c1 && tCol < c1 + cs1)
                    return true;
            }
            return false;
        }

        private static bool FormulaBalanced(string formula)
        {
            int parens = 0, brackets = 0;
            bool inString = false, inSheetQuote = false;
            char lastCode = '\0';
            for (int i = 0; i < formula.Length; i++)
            {
                char ch = formula[i];
                if (inString)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < formula.Length &&
                            formula[i + 1] == '"') i++;
                        else inString = false;
                    }
                    continue;
                }
                if (inSheetQuote)
                {
                    if (ch == '\'')
                    {
                        if (i + 1 < formula.Length &&
                            formula[i + 1] == '\'') i++;
                        else inSheetQuote = false;
                    }
                    continue;
                }
                if (ch == '"') { inString = true; lastCode = ch; continue; }
                if (ch == '\'') { inSheetQuote = true; lastCode = ch; continue; }
                if (char.IsWhiteSpace(ch)) continue;
                if (ch == '(') parens++;
                else if (ch == ')')
                {
                    if (--parens < 0) return false;
                }
                else if (ch == '[') brackets++;
                else if (ch == ']')
                {
                    if (--brackets < 0) return false;
                }
                lastCode = ch;
            }
            if (inString || inSheetQuote ||
                parens != 0 || brackets != 0)
                return false;
            return "+-*/^&=<> ,;:(".IndexOf(lastCode) < 0;
        }

        private static readonly Dictionary<string, string>
            NamedColors = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase)
            {
                { "red", "#FF0000" }, { "green", "#008000" },
                { "blue", "#0000FF" }, { "black", "#000000" },
                { "white", "#FFFFFF" }, { "yellow", "#FFFF00" },
                { "orange", "#FFA500" }, { "purple", "#800080" },
                { "gray", "#808080" }, { "grey", "#808080" },
                { "pink", "#FFC0CB" }, { "brown", "#A52A2A" },
                { "cyan", "#00FFFF" }, { "magenta", "#FF00FF" },
                { "gold", "#FFD700" }, { "silver", "#C0C0C0" },
                { "navy", "#000080" }, { "teal", "#008080" },
                { "maroon", "#800000" }, { "olive", "#808000" },
                { "lime", "#00FF00" }, { "aqua", "#00FFFF" },
                { "fuchsia", "#FF00FF" },
                // Dari color names a Kabul model emits.
                { "قرمز", "#FF0000" }, { "سبز", "#008000" },
                { "آبی", "#0000FF" }, { "سیاه", "#000000" },
                { "سفید", "#FFFFFF" }, { "زرد", "#FFFF00" },
                { "نارنجی", "#FFA500" }, { "بنفش", "#800080" },
                { "خاکستری", "#808080" }, { "صورتی", "#FFC0CB" },
                { "طلایی", "#FFD700" }
            };

        // #RRGGBB canonical form of a color respelling, or
        // null when it is not a color we can name exactly
        // (schema then refuses it into bounded repair).
        private static string CanonicalColor(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string value = raw.Trim();
            string named;
            if (NamedColors.TryGetValue(value, out named))
                return named;
            string hex = value.StartsWith("#",
                StringComparison.Ordinal)
                ? value.Substring(1) : value;
            if ((hex.Length == 3 || hex.Length == 6) &&
                hex.All(ch => Uri.IsHexDigit(ch)))
            {
                if (hex.Length == 3)
                    hex = string.Concat(hex[0], hex[0],
                        hex[1], hex[1], hex[2], hex[2]);
                return "#" + hex.ToUpperInvariant();
            }
            // rgb(255, 0, 0) CSS form.
            if (value.StartsWith("rgb(",
                    StringComparison.OrdinalIgnoreCase) &&
                value.EndsWith(")",
                    StringComparison.Ordinal))
            {
                string[] parts = value.Substring(4,
                    value.Length - 5).Split(',');
                if (parts.Length != 3) return null;
                var rgb = new int[3];
                for (int i = 0; i < 3; i++)
                    if (!int.TryParse(parts[i].Trim(),
                            System.Globalization.NumberStyles
                                .Integer,
                            System.Globalization.CultureInfo
                                .InvariantCulture,
                            out rgb[i]) ||
                        rgb[i] < 0 || rgb[i] > 255)
                        return null;
                return string.Format(
                    System.Globalization.CultureInfo
                        .InvariantCulture,
                    "#{0:X2}{1:X2}{2:X2}",
                    rgb[0], rgb[1], rgb[2]);
            }
            return null;
        }

        // Shapes CanonicalizeArguments lands exactly, so
        // raw validation (named-JSON/YAML dialects judge
        // before NormalizeCall) must not refuse them as
        // wrong_type: column letters, delimited headers.
        private static bool CanonicalizableTypeShape(
            string name, Prop prop, JToken value,
            JObject args)
        {
            int columnNumber;
            if (name == ToolNames.ReadDocumentSection &&
                prop.Name == "column" &&
                value.Type == JTokenType.String &&
                TryColumnLetters((string)value,
                    out columnNumber))
                return true;
            if (name == ToolNames.CreateDataTable &&
                prop.Name == "headers" &&
                value.Type == JTokenType.String &&
                SplitHeaderString((string)value,
                    FindValue(args, "rows") as JArray) !=
                    null)
                return true;
            return false;
        }

        private static bool TypeMatches(string type, JToken value)
        {
            switch (type)
            {
                case "string":
                    return value.Type == JTokenType.String;
                case "boolean":
                    // Executor bool.TryParse(args.Get(...))
                    // accepts "true"/"false" strings; schema
                    // must not burn a repair round on them.
                    bool parsedBool;
                    return value.Type == JTokenType.Boolean ||
                        (value.Type == JTokenType.String &&
                         bool.TryParse(((string)value).Trim(),
                             out parsedBool));
                case "object":
                    return value.Type == JTokenType.Object;
                case "array":
                    return value.Type == JTokenType.Array;
                case "number":
                    if (value.Type == JTokenType.Integer ||
                        value.Type == JTokenType.Float)
                        return true;
                    // fontSize:"12" / "۱۲" — executor parses
                    // the string form, so accept it here.
                    double parsedDouble;
                    return value.Type == JTokenType.String &&
                        Util.LocalizedNumber.TryParseDouble(
                            (string)value, out parsedDouble);
                case "integer":
                    if (value.Type == JTokenType.Integer)
                    {
                        // Beyond int range the executor's
                        // Integer() throws; repair, don't execute.
                        long exact;
                        return long.TryParse(
                                value.ToString(
                                    Newtonsoft.Json.Formatting.None),
                                System.Globalization.NumberStyles
                                    .Integer,
                                System.Globalization.CultureInfo
                                    .InvariantCulture, out exact) &&
                            exact >= int.MinValue &&
                            exact <= int.MaxValue;
                    }
                    if (value.Type == JTokenType.Float)
                    {
                        double d = (double)value;
                        return d == Math.Floor(d) &&
                            !double.IsNaN(d) &&
                            !double.IsInfinity(d) &&
                            d >= int.MinValue &&
                            d <= int.MaxValue;
                    }
                    // Localized digit strings ("۱۶", "1,000",
                    // "5.0") are coerced by the executor's
                    // Integer() via LocalizedNumber; the old
                    // invariant-only parse rejected exactly the
                    // Dari-context shape and burned repair.
                    int parsedInt;
                    return value.Type == JTokenType.String &&
                        Util.LocalizedNumber.TryParseInteger(
                            (string)value, out parsedInt);
                default:
                    return true;
            }
        }

        /// <summary>Exact expected call shape for the repair
        /// turn, built from the same catalog the native schemas
        /// come from: required properties with their types.</summary>
        public static string RepairHint(string name)
        {
            var tool = Catalog.FirstOrDefault(t => string.Equals(
                t.Name, name, StringComparison.Ordinal));
            if (tool == null)
                return "Use one exact whitelisted OMNIX tool name.";
            // insert_slide has no single required prop (title
            // OR body); an empty-args hint would repair into a
            // blank slide the schema then refuses again.
            var required = (name == ToolNames.InsertSlide
                    ? new[] { "\"title\":<string>",
                              "\"body\":<string>" }
                    : tool.Props.Where(p => p.Required)
                        .Select(p => "\"" + p.Name + "\":<" +
                            (p.Type ?? "value") + ">").ToArray());
            return "Expected exactly: ```omnix_tool\n{\"tool\":\"" +
                tool.Name + "\",\"args\":{" +
                string.Join(",", required) + "}}\n```";
        }

        public static string DescriptionOf(string name)
        {
            var tool = Catalog.FirstOrDefault(t => string.Equals(
                t.Name, name, StringComparison.Ordinal));
            return tool != null ? tool.Description : "";
        }

        // Host inferred from the offered name set (the
        // gateway offers NamesForHost(host)): write_to_cell
        // only exists in Excel, rewrite_selected_text only
        // in Word, insert_slide only in PowerPoint. A full
        // or single-tool set stays unscoped.
        private static string HostOf(ICollection<string> names)
        {
            if (names == null) return null;
            bool excel = names.Contains(ToolNames.WriteToCell);
            bool word = names.Contains(
                ToolNames.RewriteSelectedText);
            bool ppt = names.Contains(ToolNames.InsertSlide);
            if (excel && !word && !ppt) return "excel";
            if (word && !excel && !ppt) return "word";
            if (ppt && !excel && !word) return "powerpoint";
            return null;
        }

        // read_document_section part values are host-bound:
        // objects exist only in Excel, notes only in
        // PowerPoint; offering all three everywhere invited
        // a part the host reader rejects.
        private static string[] EnumForHost(Prop prop,
            string host)
        {
            if (host == null || prop.Name != "part" ||
                prop.Enum == null)
                return prop.Enum;
            if (host == "excel")
                return new[] { "cells", "objects" };
            if (host == "powerpoint")
                return new[] { "notes" };
            return new[] { "cells" };
        }

        private static bool PropForHost(Prop prop, string host)
        {
            return host == null || prop.Hosts == null ||
                prop.Hosts.Split(',').Contains(host);
        }

        // Descriptions that only restate the prop name/type
        // ("Bold.", "Sheet name.", "Search text.") cost
        // ~20 chars each on every round and teach the model
        // nothing the name does not; defaults, ranges and
        // formats stay.
        private static bool TrivialDescription(Prop prop)
        {
            switch (prop.Description)
            {
                case "Sheet name.": case "Excel sheet name.":
                case "New sheet name.": case "Search text.":
                case "Bold.": case "Italic.":
                case "Underline.": case "Wrap text.":
                case "Auto-fit column widths.":
                case "Auto-fit row heights.":
                case "Font name.": case "Column headers.":
                case "Replacement text.":
                case "Slide body text.":
                case "Notes text.": case "Office host.":
                case "Section part.":
                case "Horizontal alignment.":
                case "Vertical alignment.":
                case "Border style.":
                case "Optional tool search text.":
                case "Capability search text (empty = all).":
                case "Page offset (default 0).":
                case "Result page offset (default 0).":
                case "Map search page offset (default 0).":
                case "Paging offset for object lists.":
                    return true;
                default:
                    return false;
            }
        }

        private static JObject Parameters(Tool tool,
            string host = null)
        {
            var properties = new JObject();
            var required = new JArray();
            foreach (Prop prop in tool.Props)
            {
                if (!PropForHost(prop, host)) continue;
                var schema = new JObject();
                if (prop.Type != null) schema["type"] = prop.Type;
                if (prop.Enum != null)
                {
                    var values = new JArray();
                    foreach (string value in
                             EnumForHost(prop, host))
                        values.Add(value);
                    schema["enum"] = values;
                }
                if (prop.Type == "array")
                {
                    schema["items"] = prop.ItemsType == null
                        ? new JObject()
                        : prop.ItemsType == "object"
                            ? new JObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JObject(),
                                ["additionalProperties"] = true
                            }
                            : new JObject { ["type"] = prop.ItemsType };
                }
                if (prop.Type == "object")
                {
                    // Strict gateways (NIM/Cloudflare-style validators)
                    // reject an object schema with no properties member.
                    schema["properties"] = new JObject();
                    schema["additionalProperties"] = true;
                }
                if (!TrivialDescription(prop))
                    schema["description"] = prop.Description;
                properties[prop.Name] = schema;
                if (prop.Required) required.Add(prop.Name);
            }
            var parameters = new JObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["additionalProperties"] = true
            };
            if (required.Count > 0) parameters["required"] = required;
            return parameters;
        }

        private static string Description(Tool tool,
            string host = null)
        {
            // Prompt size: a suffix repeated on every schema
            // cost ~0.5-2.3k chars per round; the system
            // prompt already states the one-call rule in
            // full, so no suffix rides here. Host-scoped
            // tools also drop the other hosts' clauses.
            string text = tool.Description;
            if (host != null &&
                tool.Name == ToolNames.ReadDocumentSection)
                text = host == "excel"
                    ? "Read one bounded Excel section. Cells: sheet,row,column,rows,columns. Objects: sheet,part=objects,kind."
                    : host == "word"
                        ? "Read one bounded Word section: story,start,count (or paragraph)."
                        : "Read one bounded PowerPoint section: slide,shape or part=notes.";
            else if (host != null &&
                tool.Name == ToolNames.GetOfficeTemplate)
                text = host == "excel"
                    ? "Get a typed Excel template plan (gold, gold_shop, inventory, invoice)."
                    : host == "word"
                        ? "Get a typed Word template plan (report, letter, meeting)."
                        : "Get a typed PowerPoint template plan (briefing, training, sales).";
            return text;
        }

        // Speed lane: a capability probe only ever asks for ONE tool
        // (read_office_access), yet it used to ship all 31 schemas
        // (~19k chars) per model — 33 models meant ~627k chars of
        // schema prefill on slow/free endpoints before any answer.
        // A non-null name filter builds only those schemas; null
        // keeps the full catalog for real Office turns. Filtering
        // never widens the whitelist: unknown names match nothing.
        private static IEnumerable<Tool> Filtered(ICollection<string> onlyNames)
        {
            if (onlyNames == null) return Catalog;
            var wanted = new HashSet<string>(onlyNames, StringComparer.Ordinal);
            return Catalog.Where(t => wanted.Contains(t.Name)).ToList();
        }

        /// <summary>OpenAI-compatible tools array (also the Ollama shape).</summary>
        public static JArray BuildOpenAiTools()
        {
            return BuildOpenAiTools(null);
        }

        public static JArray BuildOpenAiTools(ICollection<string> onlyNames)
        {
            string host = HostOf(onlyNames);
            var tools = new JArray();
            foreach (Tool tool in Filtered(onlyNames))
                tools.Add(new JObject
                {
                    ["type"] = "function",
                    ["function"] = new JObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = Description(tool, host),
                        ["parameters"] = Parameters(tool, host)
                    }
                });
            return tools;
        }

        /// <summary>Anthropic tools array (input_schema dialect).</summary>
        public static JArray BuildAnthropicTools()
        {
            return BuildAnthropicTools(null);
        }

        public static JArray BuildAnthropicTools(ICollection<string> onlyNames)
        {
            string host = HostOf(onlyNames);
            var tools = new JArray();
            foreach (Tool tool in Filtered(onlyNames))
                tools.Add(new JObject
                {
                    ["name"] = tool.Name,
                    ["description"] = Description(tool, host),
                    ["input_schema"] = Parameters(tool, host)
                });
            return tools;
        }

        // Gemini Schema dialect: uppercase type names, no
        // additionalProperties (unknown fields are rejected), anyOf for
        // any-typed values. Object props stay free-form (no properties),
        // matching the permissive contract of the other dialects.
        private static JObject GeminiAnyValue(bool allowObject)
        {
            var options = new JArray(
                new JObject { ["type"] = "STRING" },
                new JObject { ["type"] = "NUMBER" },
                new JObject { ["type"] = "BOOLEAN" });
            if (allowObject) options.Add(new JObject
            {
                ["type"] = "OBJECT",
                ["properties"] = new JObject()
            });
            return new JObject
            {
                ["anyOf"] = options,
                ["nullable"] = true
            };
        }

        private static JObject GeminiParameters(Tool tool,
            string host = null)
        {
            var properties = new JObject();
            var required = new JArray();
            foreach (Prop prop in tool.Props)
            {
                if (!PropForHost(prop, host)) continue;
                JObject schema;
                if (prop.Type == null)
                {
                    // Any JSON value (write_to_cell value): keep the exact
                    // JSON type through anyOf instead of forcing a string.
                    schema = GeminiAnyValue(false);
                }
                else
                {
                    schema = new JObject { ["type"] = prop.Type.ToUpperInvariant() };
                    if (prop.Type == "object")
                        schema["properties"] = new JObject();
                    if (prop.Enum != null)
                    {
                        var values = new JArray();
                        foreach (string value in
                                 EnumForHost(prop, host))
                            values.Add(value);
                        schema["enum"] = values;
                    }
                    if (prop.Type == "array")
                    {
                        // rows: array of row arrays whose cells are any-typed
                        // (incl. {formula}/{date} objects); other arrays use
                        // their declared item type.
                        schema["items"] = prop.ItemsType == "array"
                            ? new JObject
                            {
                                ["type"] = "ARRAY",
                                ["items"] = GeminiAnyValue(true)
                            }
                            : prop.ItemsType == null
                                ? GeminiAnyValue(true)
                                : prop.ItemsType == "object"
                                    ? new JObject
                                    {
                                        ["type"] = "OBJECT",
                                        ["properties"] = new JObject()
                                    }
                                    : new JObject { ["type"] = prop.ItemsType.ToUpperInvariant() };
                    }
                }
                if (!TrivialDescription(prop))
                    schema["description"] = prop.Description;
                properties[prop.Name] = schema;
                if (prop.Required) required.Add(prop.Name);
            }
            var parameters = new JObject
            {
                ["type"] = "OBJECT",
                ["properties"] = properties
            };
            if (required.Count > 0) parameters["required"] = required;
            return parameters;
        }

        /// <summary>Gemini functionDeclarations array (one per whitelisted
        /// tool), to embed as tools:[{functionDeclarations:[...]}].</summary>
        public static JArray BuildGeminiTools()
        {
            return BuildGeminiTools(null);
        }

        public static JArray BuildGeminiTools(ICollection<string> onlyNames)
        {
            string host = HostOf(onlyNames);
            var tools = new JArray();
            foreach (Tool tool in Filtered(onlyNames))
                tools.Add(new JObject
                {
                    ["name"] = tool.Name,
                    ["description"] = Description(tool, host),
                    ["parameters"] = GeminiParameters(tool, host)
                });
            return tools;
        }
    }
}
