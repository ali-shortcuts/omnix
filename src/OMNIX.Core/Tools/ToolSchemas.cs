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
                    P("sheet", "string", "Excel: exact new sheet name."),
                    P("title", "string", "Word/PowerPoint: document title."),
                    P("rtl", "boolean", "Right-to-left layout (default true)."),
                    P("startIndex", "integer", "PowerPoint: inspected 1-based slide index to start at."),
                    A("paragraphs", "object", "Word compiler input: [{text, role}] compiled into exact plan steps."),
                    A("sections", "object", "Word compiler input: [{heading, body}] with title, compiled into exact plan steps."),
                    A("slides", "object", "PowerPoint compiler input: [{title, body, notes}] with startIndex, compiled into exact plan steps.")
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
                    P("sheet", "string", "Excel sheet name."),
                    P("row", "integer", "Excel 1-based start row."),
                    P("column", "integer", "Excel 1-based start column."),
                    P("rows", "integer", "Excel rows to read (max 100)."),
                    P("columns", "integer", "Excel columns to read (max 32)."),
                    E("part", "Section part.", "cells", "objects", "notes"),
                    E("kind", "Excel object kind when part=objects.", "tables", "charts", "shapes"),
                    P("story", "string", "Word story: main, header, footer, comments, footnotes, endnotes, textframes."),
                    P("paragraph", "integer", "Word 1-based paragraph number to read (citation target)."),
                    P("start", "integer", "Word character start offset."),
                    P("count", "integer", "Word/PowerPoint characters or objects to read."),
                    P("slide", "integer", "PowerPoint 1-based slide number."),
                    P("shape", "integer", "PowerPoint 1-based shape number."),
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
                Props = new[] { P("slide", "integer", "1-based slide number.") } },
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
                Description = "Insert a PowerPoint slide.",
                Props = new[]
                {
                    P("index", "integer", "1-based insert position."),
                    R("title", "string", "Slide title."),
                    P("body", "string", "Slide body text.")
                } },
            new Tool { Name = ToolNames.AddSpeakerNotes,
                Description = "Add speaker notes to a PowerPoint slide.",
                Props = new[]
                {
                    R("slide", "integer", "1-based slide number."),
                    R("notes", "string", "Notes text.")
                } },
            new Tool { Name = ToolNames.HighlightRange,
                Description = "Highlight an Excel range.",
                Props = new[]
                {
                    R("sheet", "string", "Sheet name."),
                    R("address", "string", "Range address, e.g. A1:C5.")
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

        public static string DescriptionOf(string name)
        {
            var tool = Catalog.FirstOrDefault(t => string.Equals(
                t.Name, name, StringComparison.Ordinal));
            return tool != null ? tool.Description : "";
        }

        private static JObject Parameters(Tool tool)
        {
            var properties = new JObject();
            var required = new JArray();
            foreach (Prop prop in tool.Props)
            {
                var schema = new JObject();
                if (prop.Type != null) schema["type"] = prop.Type;
                if (prop.Enum != null)
                {
                    var values = new JArray();
                    foreach (string value in prop.Enum) values.Add(value);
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

        private static string Description(Tool tool)
        {
            return tool.Description +
                   " Execute exactly one OMNIX tool call per provider turn; do not issue parallel tool calls.";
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
            var tools = new JArray();
            foreach (Tool tool in Filtered(onlyNames))
                tools.Add(new JObject
                {
                    ["type"] = "function",
                    ["function"] = new JObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = Description(tool),
                        ["parameters"] = Parameters(tool)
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
            var tools = new JArray();
            foreach (Tool tool in Filtered(onlyNames))
                tools.Add(new JObject
                {
                    ["name"] = tool.Name,
                    ["description"] = Description(tool),
                    ["input_schema"] = Parameters(tool)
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

        private static JObject GeminiParameters(Tool tool)
        {
            var properties = new JObject();
            var required = new JArray();
            foreach (Prop prop in tool.Props)
            {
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
                        foreach (string value in prop.Enum) values.Add(value);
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
            var tools = new JArray();
            foreach (Tool tool in Filtered(onlyNames))
                tools.Add(new JObject
                {
                    ["name"] = tool.Name,
                    ["description"] = Description(tool),
                    ["parameters"] = GeminiParameters(tool)
                });
            return tools;
        }
    }
}
