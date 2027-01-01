using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Layer 7 — approved OMNIX v3 tool whitelist. Read tools expose bounded Office context only;
    /// write tools require explicit user preview/confirmation. No shell, registry, arbitrary file,
    /// process, or unrestricted system tool exists.
    /// </summary>
    public static class ToolNames
    {
        public const string GetOfficeTemplate = "get_office_template";
        // Read-only skill loader: the model MUST tool-call this before any
        // gated build (see SkillGate). Returns the matching skill slice
        // (checklist + Dari lexicon + worked examples), token-bounded.
        public const string LoadSkill = "load_skill";
        public const string SubmitExecutionPlan = "submit_execution_plan";
        public const string VerifyExecutionPlan = "verify_execution_plan";
        // read-only
        public const string ReadOfficeAccess = "read_office_access";
        public const string SearchConversation = "search_conversation";
        public const string SearchOfficeReference = "search_office_reference";
        public const string ReadDocumentMap = "read_document_map";
        public const string ReadDocumentSection = "read_document_section";
        public const string ReadSelection = "read_selection";
        public const string ReadDocument = "read_document";
        public const string ReadPresentation = "read_presentation";
        public const string SearchDocument = "search_document";
        public const string CaptureChartAsImage = "capture_chart_as_image";
        public const string CaptureSlideAsImage = "capture_slide_as_image";
        public const string CaptureCurrentViewAsImage = "capture_current_view_as_image";
        public const string ListOfficeCapabilities = "list_office_capabilities";
        // Governed exact-tab navigation: activates the real native Ribbon
        // tab for a mapped control and returns its wired execution path.
        // Navigation only (no document mutation, never ExecuteMso), so it
        // is a read tool; Ask mode still blocks it like every tool.
        public const string ShowOfficeTool = "show_office_tool";
        public const string ListOmnixTools = "list_omnix_tools";
        public const string ReadOmnixSettings = "read_omnix_settings";

        // write (user confirmation + native Office undo)
        public const string CreateDataTable = "create_data_table";
        public const string WriteToCell = "write_to_cell";
        public const string InsertFormula = "insert_formula";
        public const string RewriteSelectedText = "rewrite_selected_text";
        public const string InsertSlide = "insert_slide";
        public const string AddSpeakerNotes = "add_speaker_notes";
        public const string HighlightRange = "highlight_range";
        public const string FormatRange = "format_range";
        public const string ExecuteOfficeCapability = "execute_office_capability";
        public const string BuildDatabase = "build_database";
        public const string UpdateOmnixSettings = "update_omnix_settings";

        private static readonly HashSet<string> Whitelist = new HashSet<string>(StringComparer.Ordinal)
        {
            GetOfficeTemplate, LoadSkill, SubmitExecutionPlan, VerifyExecutionPlan, ReadOfficeAccess, SearchConversation, SearchOfficeReference, ReadDocumentMap, ReadDocumentSection, ReadSelection, ReadDocument, ReadPresentation, SearchDocument,
            CaptureChartAsImage, CaptureSlideAsImage, CaptureCurrentViewAsImage, ListOfficeCapabilities, ShowOfficeTool, ListOmnixTools, ReadOmnixSettings,
            CreateDataTable, WriteToCell, InsertFormula, RewriteSelectedText, InsertSlide, AddSpeakerNotes, HighlightRange, FormatRange, ExecuteOfficeCapability, BuildDatabase, UpdateOmnixSettings
        };

        private static readonly HashSet<string> WriteTools = new HashSet<string>(StringComparer.Ordinal)
        {
            CreateDataTable, WriteToCell, InsertFormula, RewriteSelectedText, InsertSlide, AddSpeakerNotes, HighlightRange, FormatRange, ExecuteOfficeCapability, BuildDatabase, UpdateOmnixSettings
        };

        public static bool IsWhitelisted(string name) { return !string.IsNullOrEmpty(name) && Whitelist.Contains(name); }
        public static bool IsWriteTool(string name) { return !string.IsNullOrEmpty(name) && WriteTools.Contains(name); }

        public static IReadOnlyList<string> AllWhitelisted
        {
            get { return Whitelist.OrderBy(x => x, StringComparer.Ordinal).ToList(); }
        }

        /// <summary>
        /// Conservative provider/tool-name normalization. It accepts common namespace wrappers and
        /// hyphenated names only when the final canonical name is already in the hard whitelist.
        /// This never expands the executable surface.
        /// </summary>
        public static string Normalize(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            // Trailing call punctuation / zero-width joiners are
            // respellings of the same name ("write_to_cell()",
            // "write_to_cell."), never a different tool.
            string value = name.Trim()
                .Replace("\u200b", "").Replace("\ufeff", "")
                .Replace("\u200c", "").Replace("\u200d", "")
                .TrimEnd('(', ')', '.', ';', ':', ' ')
                .Trim()
                // "`write_to_cell`" / "\"write_to_cell\"" quoted
                // in the name field is the same name wearing
                // markdown/JSON quoting, never a different tool.
                .Trim('`', '"', '\'', '\u201C', '\u201D',
                    '\u2018', '\u2019')
                .Trim();
            // Fullwidth ASCII name (ｗｒｉｔｅ＿ｔｏ＿ｃｅｌｌ)
            // is the same tool respelled; the envelope was
            // stripped as protocol while the name never
            // matched the whitelist: silent empty answer.
            var foldedName = new StringBuilder(value.Length);
            foreach (char ch in value)
                foldedName.Append(
                    ch >= '\uFF01' && ch <= '\uFF5E'
                        ? (char)(ch - 0xFEE0)
                        : ch == '\u3000' ? ' ' : ch);
            value = foldedName.ToString().Trim();
            // Cyrillic/Greek homoglyph name (wr\u0456te_to_cell,
            // write_t\u03BF_cell): the envelope stripped as
            // protocol while the name never matched the
            // whitelist -- silent empty answer, no repair.
            // Fold lookalikes; landing is still whitelist-only.
            value = FoldHomoglyphs(value);
            // Llama python_tag form names the call
            // write_to_cell.call(...): the .call suffix is
            // invocation syntax, not part of the tool name.
            if (value.EndsWith(".call",
                    StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0, value.Length - 5);
            string canonical = Canonical(value);
            if (canonical != null) return canonical;

            foreach (char separator in new[] { '.', '/', ':', '\\' })
            {
                int ix = value.LastIndexOf(separator);
                if (ix >= 0 && ix + 1 < value.Length)
                {
                    string tail = value.Substring(ix + 1).Trim();
                    canonical = Canonical(tail) ?? Canonical(tail.Replace('-', '_')) ??
                        Canonical(SnakeCase(tail));
                    if (canonical != null) return canonical;
                }
            }

            canonical = Canonical(value.Replace('-', '_'))
                ?? Canonical(SnakeCase(value))
                ?? Alias(value);
            if (canonical != null) return canonical;
            // Respelled separators / suffix (write__to__cell,
            // write.to.cell, write_to_cell_tool): same name
            // wearing doubled or dotted separators, landing
            // only on an already-whitelisted stem.
            string collapsed = System.Text.RegularExpressions
                .Regex.Replace(value.Replace('.', '_')
                    .Replace('-', '_'), "_+", "_")
                .Trim('_');
            canonical = Canonical(collapsed)
                ?? Canonical(SnakeCase(collapsed))
                ?? Alias(collapsed);
            if (canonical != null) return canonical;
            if (collapsed.EndsWith("_tool",
                    StringComparison.OrdinalIgnoreCase))
            {
                string stem = collapsed.Substring(0,
                    collapsed.Length - 5);
                canonical = Canonical(stem)
                    ?? Canonical(SnakeCase(stem)) ?? Alias(stem);
                if (canonical != null) return canonical;
            }
            // Version-suffixed respelling (write_to_cell_v2):
            // lands only when the stem is whitelisted.
            var versioned = System.Text.RegularExpressions
                .Regex.Match(value,
                    @"^(.+?)[_-]v[0-9]+$",
                    System.Text.RegularExpressions
                        .RegexOptions.IgnoreCase);
            if (versioned.Success)
            {
                string stem = versioned.Groups[1].Value;
                canonical = Canonical(stem)
                    ?? Canonical(stem.Replace('-', '_'))
                    ?? Canonical(SnakeCase(stem))
                    ?? Alias(stem);
                if (canonical != null) return canonical;
            }
            return value;
        }

        internal static string FoldHomoglyphs(string value)
        {
            if (string.IsNullOrEmpty(value)) return value ?? "";
            var sb = new StringBuilder(value.Length);
            foreach (char ch in value)
            {
                switch (ch)
                {
                    case '\u0430': case '\u03B1': sb.Append('a'); break;
                    case '\u0435': case '\u03B5': sb.Append('e'); break;
                    case '\u043E': case '\u03BF': sb.Append('o'); break;
                    case '\u0440': case '\u03C1': sb.Append('p'); break;
                    case '\u0441': sb.Append('c'); break;
                    case '\u0445': case '\u03C7': sb.Append('x'); break;
                    case '\u0443': sb.Append('y'); break;
                    case '\u0456': case '\u0454': sb.Append('i'); break;
                    case '\u0458': sb.Append('j'); break;
                    case '\u0455': sb.Append('s'); break;
                    case '\u04BB': sb.Append('h'); break;
                    case '\u043A': case '\u03BA': sb.Append('k'); break;
                    case '\u043C': sb.Append('m'); break;
                    case '\u043D': sb.Append('h'); break;
                    case '\u0442': case '\u03C4': sb.Append('t'); break;
                    case '\u0432': sb.Append('b'); break;
                    case '\u0410': sb.Append('A'); break;
                    case '\u0412': sb.Append('B'); break;
                    case '\u0415': sb.Append('E'); break;
                    case '\u041A': sb.Append('K'); break;
                    case '\u041C': sb.Append('M'); break;
                    case '\u041D': sb.Append('H'); break;
                    case '\u041E': sb.Append('O'); break;
                    case '\u0420': sb.Append('P'); break;
                    case '\u0421': sb.Append('C'); break;
                    case '\u0422': sb.Append('T'); break;
                    case '\u0425': sb.Append('X'); break;
                    case '\u0406': sb.Append('I'); break;
                    case '\u0408': sb.Append('J'); break;
                    case '\u0405': sb.Append('S'); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }

        // Models without native tool calling often rename tools in
        // camelCase ("writeToCell") or use a near-synonym. Map only
        // onto an already-whitelisted tool; anything else stays
        // unwhitelisted and is rejected by the gateway as before.
        private static string SnakeCase(string value)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch == '-' || ch == ' ') { sb.Append('_'); continue; }
                if (char.IsUpper(ch) && sb.Length > 0 &&
                    sb[sb.Length - 1] != '_')
                    sb.Append('_');
                sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        private static string Alias(string value)
        {
            string key = SnakeCase(value.Trim());
            int cut = Math.Max(key.LastIndexOf('.'),
                Math.Max(key.LastIndexOf('/'),
                    Math.Max(key.LastIndexOf(':'), key.LastIndexOf('\\'))));
            if (cut >= 0 && cut + 1 < key.Length)
                key = key.Substring(cut + 1);
            switch (key)
            {
                case "write_cell": case "set_cell": case "update_cell":
                    return WriteToCell;
                case "create_table": case "make_table":
                    return CreateDataTable;
                case "create_database": case "build_db":
                case "make_database": case "database_build":
                    return BuildDatabase;
                case "read_map": case "document_map":
                    return ReadDocumentMap;
                case "read_section": case "document_section":
                    return ReadDocumentSection;
                // The name weak models invent for a bounded Excel
                // read (Ali v0.3 log: bare {"tool":"read_range",
                // "args":{"sheet":"گزارش","address":"B1:B16"}} was
                // rejected as not-whitelisted and looped 3 rounds).
                // It is exactly read_document_section; the parser
                // converts address -> row/column/rows/columns.
                case "read_range": case "get_range":
                case "read_cells": case "read_cell":
                case "range_read": case "get_cell":
                case "get_cells":
                    return ReadDocumentSection;
                case "load_skills": case "get_skill":
                    return LoadSkill;
                case "list_capabilities": case "office_capabilities":
                    return ListOfficeCapabilities;
                case "office_map": case "read_office_map":
                case "show_tool": case "activate_tab":
                    return ShowOfficeTool;
                case "execute_capability": case "run_capability":
                    return ExecuteOfficeCapability;
                case "format_cell": case "format_cells":
                    return FormatRange;
                case "add_slide": case "create_slide":
                    return InsertSlide;
                case "verify_plan": case "check_execution_plan":
                    return VerifyExecutionPlan;
                case "submit_plan": return SubmitExecutionPlan;
                default: return null;
            }
        }

        // Case-insensitive match returning the exact whitelisted spelling;
        // providers that emit "Write_To_Cell" still land on the same tool.
        private static string Canonical(string value)
        {
            foreach (string known in Whitelist)
                if (string.Equals(known, value, StringComparison.OrdinalIgnoreCase))
                    return known;
            return null;
        }
    }

    /// <summary>
    /// Ask / Plan / Full access permission mode. Plan is 0 so existing
    /// settings files (no mode field) deserialize to the safe default:
    /// plan + preview + user confirmation before any write (database
    /// builds included) is applied. Ask is Q&amp;A only: no write and no
    /// tool/document/settings access at all. Full access (the former
    /// "Edit", enum value/name kept so saved settings stay valid) is
    /// governed access to every section: routine writes apply directly,
    /// high-risk/settings/destructive writes still confirm. The mode
    /// supersedes the legacy ConfirmEveryWrite setting.
    /// </summary>
    public enum AgentMode
    {
        Plan = 0,
        Ask = 1,
        Edit = 2
    }

    /// <summary>Pure mode policy, unit-tested without Office. Enforcement:
    /// ToolExecutor blocks EVERY tool in Ask, WorkspaceController's
    /// confirmation handler asks in Plan and auto-applies routine writes
    /// in Full access, AiGateway offers no tools/document context in Ask,
    /// redirects explicit build requests there, and states the mode in
    /// the prompt.</summary>
    public static class AgentModePolicy
    {
        /// <summary>True for history turns the tool loop injected
        /// (tool results, runtime repair directives). Ask is Q&amp;A
        /// only: those turns carry document/tool content and must
        /// never be re-sent as Ask history.</summary>
        public static bool IsToolLoopHistoryText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            // Invisible format chars (BOM/ZWSP/bidi marks) before
            // the marker hid tool-loop content from the Ask filter.
            string t = text.TrimStart(' ', '\t', '\r', '\n',
                '\uFEFF', '\u200B', '\u200E', '\u200F', '\u2060',
                '\u00AD', '\u061C');
            return t.StartsWith("OMNIX TOOL RESULT:",
                       StringComparison.Ordinal) ||
                   t.StartsWith("OMNIX RUNTIME",
                       StringComparison.Ordinal);
        }

        public static AgentMode Parse(string value)
        {
            // Exact names only: Enum.TryParse also accepts "2", which would
            // silently turn a corrupt/legacy numeric tag into Edit
            // (writes without confirmation).
            // Normalize joiners/space variants and Arabic y/k, then
            // collapse whitespace: "پرسش‌" (trailing ZWNJ) or
            // "Full  access" must not loosen/fall through to Plan.
            // Invisible format chars must never loosen Ask to Plan
            // ("Ask\u200B", BOM-Ask) or split Full access apart.
            // Structural wrapper strings are the same mode
            // name: '{"value":"Ask"}' / '["Ask"]' /
            // '{"mode":"..."}' fell through to Plan and
            // loosened Ask. Only a whole-string wrapper
            // unwraps; prose mentioning a mode does not.
            string structural = (value ?? "").Trim();
            if (structural.StartsWith("{", StringComparison.Ordinal) ||
                structural.StartsWith("[", StringComparison.Ordinal))
            {
                string cleaned = structural
                    .Replace('{', ' ').Replace('}', ' ')
                    .Replace('[', ' ').Replace(']', ' ')
                    .Replace('"', ' ').Replace(':', ' ')
                    .Replace('=', ' ').Replace(',', ' ');
                string[] tokens = cleaned.Split(
                    new[] { ' ', '\t', '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries);
                int skip = 0;
                while (skip < tokens.Length &&
                       (string.Equals(tokens[skip], "value",
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tokens[skip], "mode",
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tokens[skip], "name",
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tokens[skip], "agentmode",
                            StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tokens[skip], "agent",
                            StringComparison.OrdinalIgnoreCase)))
                    skip++;
                value = string.Join(" ", tokens, skip,
                    tokens.Length - skip);
            }
            string raw = (value ?? "")
                .Replace('\u200C', ' ').Replace('\u200D', ' ')
                .Replace('\u00A0', ' ').Replace('\u2009', ' ')
                .Replace('\u202F', ' ').Replace('\u2007', ' ')
                .Replace("\uFEFF", "").Replace("\u200B", "")
                .Replace("\u200E", "").Replace("\u200F", "")
                .Replace("\u2060", "").Replace("\u00AD", "")
                .Replace("\u061C", "")
                .Replace('ي', 'ی').Replace('ك', 'ک')
                // Hyphen/underscore spellings are the same mode
                // name: "ask-mode"/"ask_mode" loosened Ask to
                // Plan when they fell through unmatched.
                .Replace('-', ' ').Replace('_', ' ');
            string name = string.Join(" ", raw.Split(
                new[] { ' ', '\t', '\r', '\n', '\v', '\f' },
                StringSplitOptions.RemoveEmptyEntries));
            // Punctuation-wrapped exact name ("(Ask)", "Ask.",
            // "Full access.") is the same name: falling through
            // loosened Ask to Plan / lost Full access.
            name = name.Trim(' ', '(', ')', '[', ']', '{', '}',
                '<', '>', '"', '\'', '.', '!', '?', ':', ';',
                '\u00AB', '\u00BB', '\u201C', '\u201D',
                '\u2018', '\u2019');
            // Persian display names round-trip too: Parse(DisplayName)
            // must never loosen Ask ("پرسش") to Plan.
            if (string.Equals(name, "Ask", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Ask mode", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Q&A", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Q & A", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "question and answer", StringComparison.OrdinalIgnoreCase) ||
                // Read-only/chat-only spellings are Ask: falling
                // through to Plan loosened them to writes with
                // confirmation.
                string.Equals(name, "read only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "readonly", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "chat only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "question", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "questions", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "ask only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "answer only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no edits", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no write", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "view only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "look only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no changes", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no change", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do not edit", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "don't edit", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "qa", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "chat", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "chat mode", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no editing", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "explain only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "discuss only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "never edit", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no writing", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do not change", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "don't change", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do not write", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "don't write", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "never write", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no modifications", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "read only mode", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "chat only mode", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "don't modify", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do not modify", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "never modify", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do not execute", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "don't execute", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "never execute", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no execution", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do not touch", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "don't touch", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط بخوان", StringComparison.Ordinal) ||
                string.Equals(name, "فقط مشاهده", StringComparison.Ordinal) ||
                string.Equals(name, "بدون اجرا", StringComparison.Ordinal) ||
                string.Equals(name, "تغییر نده", StringComparison.Ordinal) ||
                string.Equals(name, "ننویس", StringComparison.Ordinal) ||
                string.Equals(name, "فقط خواندن", StringComparison.Ordinal) ||
                string.Equals(name, "never alter", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do not alter", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no alteration", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "never run", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do not run", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "observe only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "inspect only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "دست نزن", StringComparison.Ordinal) ||
                string.Equals(name, "اجرا نکن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط جواب", StringComparison.Ordinal) ||
                string.Equals(name, "بدون دستکاری", StringComparison.Ordinal) ||
                string.Equals(name, "فقط نگاه کن", StringComparison.Ordinal) ||
                string.Equals(name, "hands off", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no action", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "take no action", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do not apply", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "never apply", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no touching", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "هیچ کاری نکن", StringComparison.Ordinal) ||
                string.Equals(name, "کاری انجام نده", StringComparison.Ordinal) ||
                string.Equals(name, "دست نزنید", StringComparison.Ordinal) ||
                string.Equals(name, "فقط ببین", StringComparison.Ordinal) ||
                string.Equals(name, "بدون انجام کار", StringComparison.Ordinal) ||
                string.Equals(name, "فقط توضیح", StringComparison.Ordinal) ||
                string.Equals(name, "بدون نوشتن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط پاسخ", StringComparison.Ordinal) ||
                string.Equals(name, "بدون تغییر", StringComparison.Ordinal) ||
                string.Equals(name, "just look", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "just answer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "just explain", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no tools", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no tool use", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "look but do not touch", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط جواب بده", StringComparison.Ordinal) ||
                string.Equals(name, "هیچ تغییری نده", StringComparison.Ordinal) ||
                string.Equals(name, "بدون دست زدن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط نگاه", StringComparison.Ordinal) ||
                string.Equals(name, "questions only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "answer questions only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no actions", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "do nothing", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "only chat", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "just chat", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط چت", StringComparison.Ordinal) ||
                string.Equals(name, "هیچ کاری انجام نده", StringComparison.Ordinal) ||
                string.Equals(name, "فقط توضیح بده", StringComparison.Ordinal) ||
                string.Equals(name, "دستکاری نکن", StringComparison.Ordinal) ||
                string.Equals(name, "talk only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "converse only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no operations", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "leave it alone", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "answer me only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط حرف بزن", StringComparison.Ordinal) ||
                string.Equals(name, "هیچ عملی انجام نده", StringComparison.Ordinal) ||
                string.Equals(name, "فقط پاسخگو باش", StringComparison.Ordinal) ||
                string.Equals(name, "only answer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "just respond", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "respond only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no interference", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "دخالت نکن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط راهنمایی", StringComparison.Ordinal) ||
                string.Equals(name, "هیچ تغییری ایجاد نکن", StringComparison.Ordinal) ||
                string.Equals(name, "just talk", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "advise only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "guidance only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no meddling", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "reply only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط مشاوره", StringComparison.Ordinal) ||
                string.Equals(name, "فقط نظر بده", StringComparison.Ordinal) ||
                string.Equals(name, "دخالت نکنید", StringComparison.Ordinal) ||
                string.Equals(name, "only talk", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "no intervention", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "answer without changes", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط صحبت کن", StringComparison.Ordinal) ||
                string.Equals(name, "بدون دخالت", StringComparison.Ordinal) ||
                string.Equals(name, "هیچ دخالتی نکن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط پرسش", StringComparison.Ordinal) ||
                string.Equals(name, "بدون ویرایش", StringComparison.Ordinal) ||
                string.Equals(name, "پرسش", StringComparison.Ordinal) ||
                string.Equals(name, "حالت پرسش", StringComparison.Ordinal) ||
                string.Equals(name, "پرسش و پاسخ", StringComparison.Ordinal) ||
                string.Equals(name, "consult only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "suggest only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "recommend only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "analyze only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "review only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط پیشنهاد", StringComparison.Ordinal) ||
                string.Equals(name, "فقط راهنمایی کن", StringComparison.Ordinal) ||
                string.Equals(name, "describe only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "summarize only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "translate only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "answer questions", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط شرح بده", StringComparison.Ordinal) ||
                string.Equals(name, "فقط ترجمه کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط خلاصه کن", StringComparison.Ordinal) ||
                string.Equals(name, "clarify only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "define only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "teach only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "tutor only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط روشن کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط تعریف کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط آموزش بده", StringComparison.Ordinal) ||
                string.Equals(name, "interpret only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "paraphrase only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "illustrate only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "mentor only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط تفسیر کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط مثال بزن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط بازنویسی کن", StringComparison.Ordinal) ||
                string.Equals(name, "demonstrate only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "exemplify only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "coach only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "guide only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط نمونه بده", StringComparison.Ordinal) ||
                string.Equals(name, "فقط مربی باش", StringComparison.Ordinal) ||
                string.Equals(name, "counsel only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "instruct only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "lecture only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "narrate only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط نصیحت کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط سخنرانی کن", StringComparison.Ordinal) ||
                string.Equals(name, "brief only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "recap only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "outline only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "present only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط ارائه بده", StringComparison.Ordinal) ||
                string.Equals(name, "فقط جمع بندی کن", StringComparison.Ordinal) ||
                string.Equals(name, "pitch only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "report only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "announce only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "broadcast only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط گزارش بده", StringComparison.Ordinal) ||
                string.Equals(name, "فقط اعلام کن", StringComparison.Ordinal) ||
                string.Equals(name, "forecast only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "predict only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "critique only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "assess only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط پیش بینی کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط نقد کن", StringComparison.Ordinal) ||
                string.Equals(name, "evaluate only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "appraise only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "audit only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط ارزیابی کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط ممیزی کن", StringComparison.Ordinal) ||
                string.Equals(name, "verify only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "inspect only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "check only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط بررسی کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط وارسی کن", StringComparison.Ordinal) ||
                string.Equals(name, "validate only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "confirm only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "attest only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "certify only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط اعتبارسنجی کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط تأیید کن", StringComparison.Ordinal) ||
                string.Equals(name, "examine only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "scrutinize only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "peruse only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط موشکافی کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط مطالعه کن", StringComparison.Ordinal) ||
                string.Equals(name, "probe only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "survey only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "scan only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط پویش کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط کاوش کن", StringComparison.Ordinal) ||
                string.Equals(name, "explore only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "research only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "browse only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط جستجو کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط مرور کن", StringComparison.Ordinal) ||
                string.Equals(name, "search only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "inquire only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "query only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "فقط تحقیق کن", StringComparison.Ordinal) ||
                string.Equals(name, "فقط پرس وجو کن", StringComparison.Ordinal) ||
                string.Equals(name, "حالت پرسش و پاسخ", StringComparison.Ordinal))
                return AgentMode.Ask;
            if (string.Equals(name, "Edit", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Edit mode", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Full access", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Full access mode", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "FullAccess", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "full-access", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "full_access", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "دسترسی کامل", StringComparison.Ordinal) ||
                string.Equals(name, "حالت دسترسی کامل", StringComparison.Ordinal))
                return AgentMode.Edit;
            return AgentMode.Plan;
        }

        /// <summary>User/model-visible mode name. The Full access enum
        /// member stays "Edit" internally for saved-settings compat;
        /// nothing user-visible may call it Edit any more.</summary>
        public static string DisplayName(AgentMode mode, bool persian)
        {
            if (mode == AgentMode.Ask) return persian ? "پرسش" : "Ask";
            if (mode == AgentMode.Edit)
                return persian ? "دسترسی کامل" : "Full access";
            return persian ? "برنامه" : "Plan";
        }

        /// <summary>Ask mode is Q&amp;A only: EVERY whitelisted tool is
        /// blocked — writes, reads, load_skill, document/settings access
        /// and plan submit/verify alike. No access means no access.</summary>
        /// <summary>More restrictive of two modes (Ask &gt; Plan &gt;
        /// Full access). A request runs under the mode it STARTED in:
        /// switching to a looser mode mid-request (another pane/host,
        /// settings sync, model settings change) must not unlock tools
        /// or drop confirmations the starting mode required, and
        /// switching to Ask mid-request must stop writes at once.</summary>
        /// <summary>Unknown enum values (hand-edited/corrupt settings
        /// that bypassed ClampLimits, cast values) fail safe to Plan:
        /// never Ask (would silently break a working pane) and never
        /// Full access (writes without confirmation).</summary>
        public static AgentMode NormalizeMode(AgentMode mode)
        {
            return mode == AgentMode.Ask || mode == AgentMode.Edit
                ? mode : AgentMode.Plan;
        }

        public static AgentMode MoreRestrictive(AgentMode a, AgentMode b)
        {
            a = NormalizeMode(a);
            b = NormalizeMode(b);
            if (a == AgentMode.Ask || b == AgentMode.Ask)
                return AgentMode.Ask;
            if (a == AgentMode.Plan || b == AgentMode.Plan)
                return AgentMode.Plan;
            return AgentMode.Edit;
        }

        /// <summary>Write-freedom rank: Ask (no tools) &lt; Plan
        /// (preview + confirmation) &lt; Edit/Full access. The enum
        /// values are NOT in this order (Plan=0, Ask=1, Edit=2), so
        /// never compare modes numerically.</summary>
        public static int WriteRank(AgentMode mode)
        {
            if (mode == AgentMode.Ask) return 0;
            if (mode == AgentMode.Edit) return 2;
            return 1; // Plan
        }

        /// <summary>True when switching from one mode to another
        /// reduces write freedom (Edit-&gt;Plan/Ask, Plan-&gt;Ask).
        /// A tightening mid-request must take effect on the next
        /// write/stage; loosening never retroactively authorizes
        /// anything by itself.</summary>
        public static bool IsTightened(AgentMode from, AgentMode to)
        {
            return WriteRank(to) < WriteRank(from);
        }

        public static bool IsToolBlocked(AgentMode mode, string toolName)
        {
            // EVERY tool name in Ask, whitelisted or not: a future tool
            // reaching the executor before its whitelist entry lands
            // must still be blocked, never fall through as allowed.
            return mode == AgentMode.Ask;
        }

        /// <summary>Write subset of IsToolBlocked (kept for write-specific
        /// callers/tests).</summary>
        public static bool IsWriteBlocked(AgentMode mode, string toolName)
        {
            return mode == AgentMode.Ask &&
                   ToolNames.IsWriteTool(ToolNames.Normalize(toolName));
        }

        // First build-marker occurrence that is really an
        // imperative. A Persian marker is a substring of its
        // first-person form (مرتب کن inside مرتب کنم, بساز inside
        // بسازم): "چطور مرتب کنم؟ یک دیتابیس بساز" matched the
        // question's own verb first, so the question guard
        // suppressed the real imperative in the next sentence
        // (net0937). Skip marker+م (first person singular) and
        // keep searching; بسازیم/کنیم (let's) stays a request.
        private static int FindBuildMarker(string t, string marker,
            int start)
        {
            bool persian = marker.Length > 0 && marker[0] > '\u007F';
            int at = t.IndexOf(marker, start, StringComparison.Ordinal);
            while (at >= 0 && persian)
            {
                int after = at + marker.Length;
                bool firstPerson = after < t.Length &&
                    t[after] == 'م' &&
                    (after + 1 >= t.Length ||
                     !char.IsLetter(t[after + 1]));
                if (!firstPerson) break;
                at = after + 1 <= t.Length - marker.Length
                    ? t.IndexOf(marker, after + 1,
                        StringComparison.Ordinal)
                    : -1;
            }
            return at;
        }

        /// <summary>Explicit build/change request typed in Ask mode:
        /// the exact redirect the user must see (switch to Plan or Full
        /// access), or null for a genuine question, which Ask answers.
        /// Narrow imperative markers only — "how do I build a database?"
        /// is Q&amp;A and must still be answered, never redirected.</summary>
        public static string AskBuildRedirect(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            // ZWNJ/ZWJ/NBSP joiners are spaces for marker
            // matching: ایجاد\u200cکن / اضافه\u200cکن matched no
            // build marker and bypassed the Ask redirect,
            // exactly as Parse already normalizes mode names.
            string t = " " + text.Replace('ي', 'ی').Replace('ك', 'ک')
                .Replace('’', '\'').Replace('‘', '\'')
                .Replace('\u200C', ' ').Replace('\u200D', ' ')
                .Replace('\u00A0', ' ')
                .ToLowerInvariant().Trim() + " ";
            string[] questionMarkers =
            {
                "how do i", "how to", "how can i", "what is", "what does",
                "should i", "can i", "could i", "is it possible",
                "explain", "difference between", "why ", "چطور", "چگونه",
                "چیست", "چرا",
                "توضیح بده", "توضیح دهید", "آموزش", "فرق بین", "یعنی چه",
                "آیا"
            };
            int questionAt = -1;
            foreach (string q in questionMarkers)
            {
                int at = t.IndexOf(q, StringComparison.Ordinal);
                if (at >= 0 && (questionAt < 0 || at < questionAt))
                    questionAt = at;
            }
            string[] buildMarkers =
            {
                // Dari imperatives (Ali's phrasing: «دیتابیس بساز»).
                "بساز", "بسازی", "ساخته شود", "ایجاد کن", "درست کن",
                "اضافه کن", "حذف کن", "ویرایش کن", "تغییر بده", "پر کن",
                // English imperatives with a buildable object.
                "build a ", "build me", "build the ", "build it",
                "create a ", "create me", "create the ", "make me a",
                "make a database", "make a table", "generate a ",
                // Bare imperatives without an article ("Build
                // database for sales") are the same request.
                "build database", "build table",
                "create database", "create table",
                "make database", "make table",
                "generate database", "generate table",
                "add a column", "add a sheet", "add a table",
                // Bare verb+object without article ("add column",
                // "delete rows", "remove sheet") is the same
                // imperative; only the article forms redirected.
                "add column", "add sheet", "add table", "add row",
                "delete rows", "delete row", "delete column",
                "delete sheet", "insert row", "insert column",
                "remove sheet", "remove row", "remove column",
                "clear range", "clear cells", "rename sheet",
                "insert a ", "delete the ", "delete this", "edit the ",
                "edit this", "update the ", "format the ", "format this",
                // Design/setup/prepare/write-formula are the
                // same build request in other verbs; Persian
                // clitic forms (درستش کن) carry the object
                // pronoun inside the imperative.
                "design a ", "design the ", "set up a ",
                "set up the ", "prepare a report",
                "prepare the report", "write a formula",
                "write the formula",
                "درستش کن", "حذفش کن", "اضافه اش کن",
                "پرش کن", "ویرایشش کن", "تغییرش بده",
                // Sort/filter/merge/copy imperatives and fa
                // مرتب/فیلتر/ادغام/کپی/پاک کن are the same
                // edit request; only build verbs redirected.
                "sort the table", "sort rows", "sort the rows",
                "filter rows", "filter the table",
                "filter the rows", "merge cells", "merge the cells",
                "copy this sheet", "copy the sheet",
                "copy this table", "copy the table",
                "مرتب کن", "فیلتر کن", "ادغام کن", "کپی کن",
                "پاک کن",
                // Print/export/chart/save/hide/freeze are the
                // same edit request in other verbs; fa
                // چاپ/خروجی/ذخیره/رسم/منتقل/پنهان likewise.
                "print this", "print the ", "export the ",
                "export this", "make a chart", "draw a chart",
                "chart this", "save this workbook",
                "save the workbook", "hide rows",
                "hide the rows", "freeze panes",
                // Hide columns/this and fa clitic
                // پنهانش کن are the same edit request;
                // only hide rows / پنهان کن redirected.
                "hide columns", "hide the columns",
                "hide this", "hide the ",
                "چاپ کن", "خروجی بگیر", "ذخیره کن", "رسم کن",
                "منتقل کن", "پنهان کن", "پنهانش کن",
                // Move/group/pivot are the same edit request
                // in other verbs; fa جابه‌جا/گروه‌بندی/
                // دسته‌بندی likewise (ZWNJ normalized to
                // space above, so the spaced forms match).
                "move this", "move the ", "move rows",
                "move column", "group the ", "group rows",
                "group this", "pivot this", "pivot the ",
                "make a pivot", "create a pivot",
                "جابه جا کن", "گروه بندی کن", "دسته بندی کن",
                // Rename/protect/unprotect/unhide are the
                // same edit request; only "rename sheet"
                // redirected. fa تغییر نام/محافظت/قفل/
                // آشکار/نمایان likewise.
                "rename this", "rename the ",
                "protect this", "protect the ",
                "unprotect this", "unprotect the ",
                "unhide the ", "unhide rows", "unhide columns",
                "تغییر نام بده", "محافظت کن", "قفل کن",
                "آشکار کن", "نمایان کن",
                // Lock/unlock are the same edit request;
                // fa clitic قفلش کن likewise. fa unlock
                // (قفل ... باز کن, object between) is the
                // composite check below, not a marker.
                "lock this", "lock the ", "lock cells",
                "lock rows", "lock columns",
                "unlock this", "unlock the ",
                "unlock cells", "unlock rows",
                "unlock columns",
                "قفلش کن",
                // Unfreeze is the same edit request (only
                // "freeze panes" redirected, and unfreeze
                // panes matched it only by substring);
                // freeze rows/columns likewise. fa ثابت کن
                // (freeze) / آزاد کن (unfreeze/release) with
                // clitic forms; bare ثابت (دارایی ثابت,
                // fixed asset) has no کن and stays Q&A.
                "unfreeze panes", "unfreeze the ",
                "unfreeze rows", "unfreeze columns",
                "unfreeze this", "freeze rows",
                "freeze columns", "freeze the ",
                "freeze this",
                "ثابت کن", "ثابتش کن",
                "آزاد کن", "آزادش کن",
                // Unhide-this / show-hidden and fa clitic
                // آشکارش/نمایانش کن are the same edit
                // request; only unhide the/rows/columns
                // and آشکار/نمایان کن redirected.
                "unhide this", "show hidden",
                "show the hidden",
                "آشکارش کن", "نمایانش کن",
                // Outline/collapse/expand rows|columns|this
                // and fa clitic مرتبش/فیلترش/پاکش کن are
                // the same edit request; only sort/filter
                // and مرتب/فیلتر/پاک کن base forms
                // redirected. How-to guards still win.
                "outline rows", "outline columns",
                "outline the ", "outline this",
                "collapse rows", "collapse columns",
                "collapse the ", "collapse this",
                "expand rows", "expand columns",
                "expand the ", "expand this",
                "مرتبش کن", "فیلترش کن", "پاکش کن",
                // Subtotal imperatives and fa clitic
                // ادغامش/کپیش/چاپش کن are the same edit
                // request; only ادغام/کپی/چاپ کن base
                // forms redirected. How-to guards
                // still win.
                "add subtotal", "subtotal the ",
                "subtotal rows", "subtotal this",
                "ادغامش کن", "کپیش کن", "چاپش کن"
            };
            int buildAt = -1;
            foreach (string m in buildMarkers)
            {
                int at = FindBuildMarker(t, m, 0);
                if (at >= 0 && (buildAt < 0 || at < buildAt)) buildAt = at;
            }
            // fa unlock puts the object between قفل and
            // باز کن (قفل این شیت را باز کن / قفلش را باز
            // کن), so no fixed marker matches; قفل beside
            // باز کن in one request is the unlock
            // imperative. The question guard below still
            // suppresses چطور قفل ... باز کنم (question
            // marker first), and a bare باز کن (open it)
            // without قفل stays unredirected.
            {
                int lockAt = t.IndexOf("قفل",
                    StringComparison.Ordinal);
                if (lockAt >= 0 &&
                    t.IndexOf("باز کن",
                        StringComparison.Ordinal) >= 0 &&
                    (buildAt < 0 || lockAt < buildAt))
                    buildAt = lockAt;
            }
            // Adjective imperative ("Build sales database",
            // "Create monthly sales table"): verb + 1-3 modifier
            // words + buildable noun matched no marker.
            if (buildAt < 0)
            {
                string[] verbs = { "build", "create", "make",
                    "generate", "design", "prepare" };
                string[] nouns = { "database", "table", "sheet",
                    "workbook", "spreadsheet", "dashboard",
                    "report" };
                string[] words = t.Split(
                    new[] { ' ', '\t', '\r', '\n', ',', '.', '?',
                        '!', ';', ':', '(', ')' },
                    StringSplitOptions.RemoveEmptyEntries);
                int offset = 0;
                for (int w = 0; w < words.Length && buildAt < 0; w++)
                {
                    int at = t.IndexOf(words[w], offset,
                        StringComparison.Ordinal);
                    if (at >= 0) offset = at + words[w].Length;
                    if (Array.IndexOf(verbs, words[w]) < 0)
                        continue;
                    for (int k = w + 2;
                         k < words.Length && k <= w + 4; k++)
                        if (Array.IndexOf(nouns, words[k]) >= 0)
                        { buildAt = at; break; }
                }
            }
            if (buildAt < 0) return null;
            // Ability question to the assistant ("آیا می‌توانی
            // ... بسازی؟") is a build request, not Q&A; the
            // آیا marker suppressed it. First-person می‌توانم
            // stays a genuine question.
            if (questionAt >= 0 &&
                (t.IndexOf("می توانی", StringComparison.Ordinal) >= 0 ||
                 t.IndexOf("می توانید", StringComparison.Ordinal) >= 0) &&
                t.IndexOf("چطور", StringComparison.Ordinal) < 0 &&
                t.IndexOf("چگونه", StringComparison.Ordinal) < 0)
                questionAt = -1;
            // A negated imperative ("do not build a database;
            // explain sorting", fa نساز/نمی‌خواهم بسازی) is an
            // instruction Ask must answer, not a build request.
            // Only a negation in the same clause before the first
            // build marker counts; a later real build sentence
            // after a sentence boundary still redirects.
            {
                int clauseStart = 0;
                for (int i = buildAt - 1; i >= 0; i--)
                    if (t[i] == '.' || t[i] == '?' || t[i] == '!' ||
                        t[i] == '\u061F' || t[i] == '\n' || t[i] == ';' ||
                        t[i] == '\u061B')
                    { clauseStart = i + 1; break; }
                string before = t.Substring(clauseStart,
                    buildAt - clauseStart);
                string[] negations =
                {
                    "do not ", "don't ", "dont ", "never ", "not to ",
                    "no need to ", "نساز", "نمی خواهم", "نمی‌خواهم",
                    "لازم نیست", "نیازی نیست"
                };
                bool negatedBuild = false;
                foreach (string n in negations)
                {
                    int at = before.IndexOf(n,
                        StringComparison.Ordinal);
                    if (at < 0) continue;
                    // English negation scopes only its own verb:
                    // "do not explain, build a database" negates
                    // explain, not the later build. Count it
                    // only when nothing but filler stands
                    // between negation and build marker.
                    // Persian نمی‌خواهم ... بسازی is clause-wide.
                    bool persianNeg = n[0] > '\u007F';
                    if (persianNeg) { negatedBuild = true; break; }
                    string between = before.Substring(at + n.Length)
                        .Trim(' ', ',', ';');
                    if (between.Length == 0 ||
                        between == "please" || between == "ever" ||
                        between == "just" ||
                        between == "please ever")
                    { negatedBuild = true; break; }
                }
                if (negatedBuild)
                {
                    // Redirect only if another, unnegated build
                    // imperative follows in its own sentence.
                    bool laterBuild = false;
                    foreach (string m in buildMarkers)
                    {
                        int at = FindBuildMarker(t, m, buildAt + 1);
                        if (at < 0) continue;
                        for (int i = buildAt; i < at; i++)
                            if (t[i] == '.' || t[i] == '?' ||
                                t[i] == '!' || t[i] == '\u061F' ||
                                t[i] == '\n' || t[i] == ';' ||
                                t[i] == '\u061B')
                            { laterBuild = true; break; }
                        // Contrasted imperative in the same clause
                        // ("do not build X, but build Y instead"):
                        // the negation scopes to the first build
                        // only, the second is a real request.
                        if (!laterBuild)
                        {
                            string between = t.Substring(
                                buildAt, at - buildAt);
                            if (between.IndexOf(" but ",
                                    StringComparison.Ordinal) >= 0 ||
                                between.IndexOf("اما",
                                    StringComparison.Ordinal) >= 0 ||
                                between.IndexOf("به جایش",
                                    StringComparison.Ordinal) >= 0 ||
                                between.IndexOf("در عوض",
                                    StringComparison.Ordinal) >= 0)
                                laterBuild = true;
                        }
                        if (laterBuild) break;
                    }
                    if (!laterBuild) return null;
                }
            }
            // First-person self-build ("I want to build a
            // database, how do I start?", fa می‌خواهم بسازم)
            // is a genuine question: the build marker is the
            // user's own verb (بسازم contains بساز), and the
            // question marker follows it, so neither the
            // question nor negation guard suppressed it.
            // "I want YOU to build" / بسازی stay requests.
            {
                int clauseStart = 0;
                for (int i = buildAt - 1; i >= 0; i--)
                    if (t[i] == '.' || t[i] == '?' || t[i] == '!' ||
                        t[i] == '\u061F' || t[i] == '\n' ||
                        t[i] == ';' || t[i] == '\u061B')
                    { clauseStart = i + 1; break; }
                string beforeBuild = t.Substring(clauseStart,
                    buildAt - clauseStart).TrimEnd();
                bool selfBuild =
                    beforeBuild.EndsWith("want to",
                        StringComparison.Ordinal) ||
                    beforeBuild.EndsWith("need to",
                        StringComparison.Ordinal) ||
                    beforeBuild.EndsWith("going to",
                        StringComparison.Ordinal) ||
                    (t.IndexOf("بسازم", StringComparison.Ordinal) ==
                         buildAt &&
                     (beforeBuild.IndexOf("می خواهم",
                          StringComparison.Ordinal) >= 0 ||
                      t.IndexOf("چطور",
                          StringComparison.Ordinal) >= 0 ||
                      t.IndexOf("چگونه",
                          StringComparison.Ordinal) >= 0));
                if (selfBuild) return null;
            }
            // A question marker suppresses the redirect only for a
            // genuine question. "Build X and explain it" (build first)
            // and "explain, then build X" (explicit sequence) are
            // build requests Ask must redirect, not silently answer.
            // A sentence boundary between the question and the build
            // imperative means the build is its own request ("How do
            // I sort? Build a database"): the question marker only
            // suppresses its own sentence.
            bool buildOwnSentence = false;
            if (questionAt >= 0 && questionAt < buildAt)
                for (int i = questionAt; i < buildAt; i++)
                    if (t[i] == '.' || t[i] == '?' || t[i] == '!' ||
                        t[i] == '\u061F' || t[i] == '\n' || t[i] == ';' ||
                        t[i] == '\u061B')
                    { buildOwnSentence = true; break; }
            // Comma clause starting with the imperative
            // ("do not explain, build a database") is its own
            // request; "explain how to build..." has no comma
            // directly before the build verb.
            if (!buildOwnSentence && questionAt >= 0 &&
                questionAt < buildAt && buildAt >= 2 &&
                t.Substring(0, buildAt).TrimEnd()
                    .EndsWith(",", StringComparison.Ordinal))
                buildOwnSentence = true;
            if (questionAt >= 0 && questionAt < buildAt &&
                !buildOwnSentence)
            {
                string[] sequenceMarkers =
                {
                    "then build", "then create", "and then build",
                    "سپس بساز", "بعد بساز", "سپس ایجاد", "بعد ایجاد"
                };
                bool sequenced = false;
                foreach (string m in sequenceMarkers)
                    if (t.IndexOf(m, StringComparison.Ordinal) >= 0)
                    { sequenced = true; break; }
                if (!sequenced) return null;
            }
            bool persian = false;
            foreach (char c in text)
                if (c >= '\u0600' && c <= '\u06FF') { persian = true; break; }
            return persian
                ? "حالت «پرسش» فقط برای پرسش و پاسخ است؛ در این حالت چیزی ساخته یا تغییر داده نمی‌شود و به سند دسترسی نیست. برای ساخت، حالت را به «برنامه» (طرح و پیش‌نمایش، بعد تأیید شما) یا «دسترسی کامل» تغییر دهید و دوباره بفرستید."
                : "Ask mode is Q&A only — nothing is built or changed here and there is no document access. To build it, switch the mode to Plan (plan + preview, then your confirmation) or Full access and send it again.";
        }

        /// <summary>Stale-Ask refusal: the model claims Ask mode /
        /// Q&amp;A-only / "cannot write, switch to Plan" although the
        /// CURRENT mode is Plan or Full access (an earlier Ask turn in
        /// history, or the Ask redirect text, is being parroted back).
        /// Detection only — the gateway additionally requires a
        /// mutation request with no write attempted before it spends
        /// a bounded mode-restating repair turn, so a genuine answer
        /// about the modes is never hijacked. Requires a mode claim
        /// or switch instruction TOGETHER WITH a cannot/refusal (or
        /// the switch instruction itself, which is the refusal);
        /// a bare mention of Ask mode, or "no need to switch", is
        /// not a refusal.</summary>
        public static bool IsStaleAskRefusal(string text, AgentMode currentMode)
        {
            if (currentMode == AgentMode.Ask ||
                string.IsNullOrWhiteSpace(text)) return false;
            // Fold Arabic-script variants, ZWNJ (نمی‌توانم -> نمی توانم)
            // and quote marks («پرسش» -> پرسش) so fa/en phrasing
            // matches one marker list.
            string folded = text.Replace('ي', 'ی').Replace('ك', 'ک')
                .Replace('\u200C', ' ')
                .Replace("«", "").Replace("»", "")
                .Replace("'", "").Replace("’", "")
                .ToLowerInvariant();
            // Punctuation -> space so cannot-markers can be
            // space-padded ("cant" must not match "significant",
            // "in ask" must not match "in asking").
            var foldedSb = new StringBuilder(folded.Length + 2);
            foldedSb.Append(' ');
            foreach (char c in folded)
                foldedSb.Append(".,;:!?()[]{}،؟؛".IndexOf(c) >= 0 ? ' ' : c);
            foldedSb.Append(' ');
            string t = foldedSb.ToString();
            string[] negatedSwitch =
            {
                "no need to switch", "dont need to switch",
                "do not need to switch", "not need to switch",
                "نیازی به تغییر حالت نیست", "لازم نیست حالت را",
                "نیازی نیست حالت را"
            };
            // Strip the negated phrases themselves: a global
            // disable let "no need to switch providers, but switch
            // to Plan mode" hide a real switch instruction, while
            // "no need to switch to Plan" must stay a non-refusal
            // (stripping leaves no switch marker behind).
            foreach (string m in negatedSwitch)
                t = t.Replace(m, " ");
            string[] switchMarkers =
            {
                "switch to plan", "switch to full access",
                "switch the mode", "switch mode to",
                "change the mode", "change mode to",
                "select plan mode", "choose plan mode",
                "set the mode to plan", "enable plan mode",
                "turn on plan mode",
                "حالت را به برنامه", "حالت را به دسترسی کامل",
                "حالت را تغییر", "به حالت برنامه",
                "به حالت دسترسی کامل", "حالت برنامه را انتخاب",
                "حالت را روی برنامه", "مود را به برنامه",
                "مود را تغییر"
            };
            bool switchInstruction = false;
            foreach (string m in switchMarkers)
                    if (t.IndexOf(m, StringComparison.Ordinal) >= 0)
                    { switchInstruction = true; break; }
            string[] askClaims =
            {
                "ask mode", " in ask ", "q&a only", "q & a only",
                "question-and-answer only", "only answer questions",
                "can only answer",
                "حالت پرسش", "حالت سوال", "فقط پرسش و پاسخ",
                "فقط به پرسش"
            };
            bool askClaim = false;
            foreach (string m in askClaims)
                if (t.IndexOf(m, StringComparison.Ordinal) >= 0)
                { askClaim = true; break; }
            string[] cannotMarkers =
            {
                " cannot ", " cant ", " can not ", " unable to ",
                " not able to ", " no write access ",
                "نمی توانم", "نمیتوانم", "نمی توان", "قادر نیستم",
                "اجازه ندارم", "دسترسی نوشتن ندارم",
                "دسترسی ویرایش ندارم", "امکان ساخت نیست",
                "امکان تغییر نیست", "نمی شود بسازم",
                "نمی شود تغییر"
            };
            bool cannot = false;
            foreach (string m in cannotMarkers)
                if (t.IndexOf(m, StringComparison.Ordinal) >= 0)
                { cannot = true; break; }
            return switchInstruction || (askClaim && cannot);
        }

        /// <summary>Plan: confirm every write, database builds included.
        /// Full access: confirm only high-risk writes (see IsHighRisk).
        /// Ask: no tool ever reaches confirmation (blocked earlier).</summary>
        public static bool RequiresConfirmation(AgentMode mode, string toolName)
        {
            return RequiresConfirmation(mode, toolName, null);
        }

        // Risk tiers: destructive / irreversible / password-setting /
        // external-file / document-wide operations confirm in EVERY mode
        // except Ask (blocked). Edit auto-applies only routine writes.
        // Exact capability ids that confirm even in Edit mode:
        // destructive, document-wide, password/protection, external-file,
        // external-refresh, overwrite/merge/hide operations (union of the
        // security and old-core audits). Matched against the DECODED
        // capability id (see IsHighRisk), never raw JSON text, which both
        // missed ids like range.clear_contents and false-positived on
        // user text containing words such as "delete" or "password".
        private static readonly HashSet<string> HighRiskCapabilities =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "workbook.protect_structure", "workbook.unprotect", "worksheet.protect",
                "worksheet.unprotect", "worksheet.delete", "worksheet.visibility",
                "range.clear_all", "range.clear_contents", "range.clear_formats",
                "range.delete_rows", "range.delete_columns", "range.find_replace",
                "range.remove_duplicates", "range.copy", "range.copy_values",
                "range.fill_down", "range.fill_right", "sort.range",
                "filter.clear", "validation.clear", "conditional.clear",
                "name.define", "name.delete", "table.delete",
                "chart.delete", "note.delete", "shape.delete",
                "slide.delete", "bookmark.delete", "comment.delete_all",
                // bookmark.add replaces (deletes) a same-name bookmark;
                // single comment/footnote/endnote deletes are equally
                // irreversible. All confirm even in Edit.
                "bookmark.add", "comment.delete_one", "footnote.delete",
                "endnote.delete",
                "content_control.delete", "table.delete_row", "table.delete_column",
                "review.accept_all", "review.reject_all", "review.accept_selection",
                "review.reject_selection", "review.accept_one", "review.reject_one",
                "review.track_changes", "text.find_replace",
                "header.set", "footer.set", "header.first_page",
                "footer.first_page", "header.even_page", "footer.even_page",
                "style.modify", "content_control.set_text",
                "selection.direction", "page.header_footer_sides",
                "transition.apply_all", "picture.insert",
                "hyperlink.remove_selection", "animation.clear",
                "notes.clear", "notes.set", "goal_seek",
                "fields.update", "toc.update", "pivot.refresh",
                "workbook.calculate_full", "worksheet.calculate", "print_area.clear", "selection.clear_formatting",
                "range.merge", "range.unmerge", "table.merge_cells",
                "table.resize", "range.hide_rows", "range.hide_columns",
                "slide.layout", "presentation.size", "page.header_footer",
                // Executable equivalents of listed twins: layout by
                // name, document-wide page size, hide slide.
                "slide.layout_by_name", "page.size", "slide.hidden",
                // Expanded Excel catalog (ExcelCapabilityPlan HighRisk):
                // overwriting transforms, row insertion/deletion, hiding
                // filters, calculated-column overwrite, protection and
                // calculation-mode changes confirm even in Edit mode.
                "range.transpose", "range.text_to_columns", "range.fill_up",
                "range.fill_left", "range.fill_series", "range.trim_text",
                "range.change_case", "range.normalize_digits",
                "range.fill_blanks", "range.delete_blank_rows",
                "range.subtotal", "range.advanced_filter", "sort.multi",
                "filter.remove", "table.calculated_column",
                "name.define_sheet", "protection.allow_edit",
                "protection.allow_edit_delete", "calc.mode",
                "print_titles.clear",
                // Hide/overwrite/external Word+PPT ops confirm too
                // (worksheet.visibility and notes.clear already did),
                // plus document-wide / hiding / structural siblings
                // that auto-applied in Full access (net0837): section
                // page setup and header/footer modes, style rewrite,
                // row/column insertion, ungrouping, worksheet
                // move/rename/copy, row-hiding filters, print
                // area/titles overwrites.
                "slide.hidden", "shape.visible", "notes.set",
                "hyperlink.add", "bookmark.add", "table.split_cell",
                "shape.group", "shape.ungroup", "slide.move",
                "header.even_page", "footer.even_page",
                "page.odd_even_headers", "page.first_page_different",
                "page.size", "page.margins", "page.orientation",
                "page.scale", "page.fit", "page.setup", "page.columns",
                "style.modify", "range.insert_rows",
                "range.insert_columns", "outline.ungroup_rows",
                "outline.ungroup_columns", "worksheet.move",
                "worksheet.rename", "worksheet.copy", "name.visible",
                "note.visible", "filter.apply",
                "filter.by_color", "filter.custom", "filter.top_items",
                "selection.case", "print_area.set",
                "print_titles.rows", "print_titles.columns", "shape.text"
            };

        public static bool IsHighRisk(string toolName, string argumentsJson)
        {
            bool capabilityTool = string.Equals(
                ToolNames.Normalize(toolName),
                ToolNames.ExecuteOfficeCapability, StringComparison.Ordinal);
            // The capability id must be read from the parsed JSON: a raw
            // substring scan is bypassed by JSON string escapes
            // ("worksheet\u002edelete") that the engines decode back to
            // the destructive id after this check.
            string capability = null;
            bool hasPassword = false;
            try
            {
                var root = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}");
                var token = root["capability"];
                if (token != null && token.Type == JTokenType.String)
                    capability = ((string)token).Trim().ToLowerInvariant();
                // Any non-empty password property at any depth confirms.
                // Numeric/bool values count too: the capability engine
                // stringifies them (CapabilityArgs.S), so password:1234
                // sets a real password.
                hasPassword = root.Descendants().OfType<JProperty>().Any(p =>
                    (p.Name.IndexOf("password",
                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                     p.Name.IndexOf("passphrase",
                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                     string.Equals(p.Name, "pwd",
                        StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(p.Name, "passwd",
                        StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(p.Name, "pass_word",
                        StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(p.Name, "pass_phrase",
                        StringComparison.OrdinalIgnoreCase)) &&
                    p.Value != null &&
                    ((p.Value.Type == JTokenType.String &&
                      ((string)p.Value).Length > 0) ||
                     p.Value.Type == JTokenType.Integer ||
                     p.Value.Type == JTokenType.Float ||
                     p.Value.Type == JTokenType.Boolean));
            }
            catch
            {
                // Unparseable arguments cannot be proven routine; Edit
                // must not auto-apply what it cannot classify.
                return capabilityTool ||
                       ToolNames.IsWriteTool(ToolNames.Normalize(toolName));
            }
            if (hasPassword) return true;
            // Settings changes always confirm, even in Edit mode.
            if (string.Equals(ToolNames.Normalize(toolName),
                    ToolNames.UpdateOmnixSettings, StringComparison.Ordinal))
                return true;
            if (capability != null && capability.Length > 0)
                return HighRiskCapabilities.Contains(capability) ||
                       capability.IndexOf("delete", StringComparison.Ordinal) >= 0 ||
                       capability.IndexOf("protect", StringComparison.Ordinal) >= 0;
            // Fail closed: a capability-less capability write is unknown.
            return capabilityTool;
        }

        public static bool RequiresConfirmation(
            AgentMode mode, string toolName, string argumentsJson)
        {
            // Normalize first (namespaced/camelCase provider names):
            // IsHighRisk already did, but this gate returned false
            // before reaching it, so Plan confirmation and Full-access
            // high-risk confirmation were skippable by name shape.
            if (!ToolNames.IsWriteTool(ToolNames.Normalize(toolName)))
                return false;
            mode = NormalizeMode(mode);
            if (mode == AgentMode.Plan) return true;
            if (mode == AgentMode.Edit)
                return IsHighRisk(toolName, argumentsJson);
            return false;
        }

        /// <summary>False when the mode tightened after confirmation
        /// in a way that now requires a confirmation the earlier
        /// auto-apply never gave (Edit routine write, then user
        /// switches to Plan during pace/stages): the write must stop
        /// and be re-previewed, not apply on the stale auto-approval.
        /// An explicit Plan/high-risk approval stays valid.</summary>
        public static bool ConfirmationStillValid(AgentMode modeAtConfirmation,
            AgentMode currentMode, string toolName, string argumentsJson)
        {
            // No confirmation can ever have been given in Ask (every
            // tool is blocked there): an Ask-era "approval" is stale
            // state and must not validate a later write.
            if (NormalizeMode(modeAtConfirmation) == AgentMode.Ask &&
                ToolNames.IsWriteTool(ToolNames.Normalize(toolName)))
                return false;
            // Tightening TO Ask voids any earlier approval too:
            // RequiresConfirmation(Ask) is false (blocked earlier),
            // which read as "still valid" here.
            if (NormalizeMode(currentMode) == AgentMode.Ask &&
                ToolNames.IsWriteTool(ToolNames.Normalize(toolName)))
                return false;
            return !(RequiresConfirmation(currentMode, toolName, argumentsJson) &&
                     !RequiresConfirmation(modeAtConfirmation, toolName,
                         argumentsJson));
        }

        public static string BlockedText(string toolName)
        {
            return "ASK MODE — Q&A only, nothing was changed and no access " +
                   "was given. The user selected Ask mode, so " + toolName +
                   " is blocked (every tool is: writes, reads, skills, " +
                   "document and settings access). Answer the question in " +
                   "words only; if the user asked to build or change " +
                   "something, tell them to switch to Plan or Full access " +
                   "mode. Do not retry any tool. " +
                   "/ حالت پرسش فقط برای پرسش و پاسخ است؛ چیزی تغییر نکرد و دسترسی داده نشد. برای ساخت یا تغییر، حالت را به «برنامه» یا «دسترسی کامل» تغییر دهید.";
        }

        /// <summary>System-prompt rule naming the active mode.</summary>
        public static string PromptRule(AgentMode mode)
        {
            switch (mode)
            {
                case AgentMode.Ask:
                    return "MODE RULE (Ask, Q&A only): the user selected Ask mode. " +
                           "You have NO tools and NO access: no writes, no document/" +
                           "settings/skill reads, nothing. Answer questions in words " +
                           "only, from the conversation. If the user asks to build, " +
                           "create or change anything (a database included), do not " +
                           "attempt it: tell them to switch to Plan or Full access mode.";
                case AgentMode.Edit:
                    return "CURRENT MODE OVERRIDE: Full access is active NOW; ignore any earlier Ask/Plan statement in history. MODE RULE (Full access): the user selected Full access " +
                           "mode — governed access to every section (Excel, Word, " +
                           "PowerPoint, database, templates, OMNIX settings). Routine " +
                           "writes apply without a confirmation dialog; destructive, " +
                           "document-wide, password/protection, external-file and " +
                           "settings writes still confirm first (governed, never " +
                           "unrestricted). Still inspect first, make the smallest " +
                           "correct change, and verify by reading back.";
                default:
                    return "CURRENT MODE OVERRIDE: Plan is active NOW; ignore any earlier Ask statement in history. MODE RULE (Plan): the user selected Plan mode. Plan the " +
                           "work, then build it — a database included — only after " +
                           "confirmation: every write shows a preview and needs the " +
                           "user's approval before it is applied; if the user cancels, " +
                           "do not retry without asking why.";
            }
        }
    }

    /// <summary>
    /// Execution-plan step bounds, shared by ExecutionPlan (COM-side)
    /// and the pure tests. A model-authored plan is capped at 36 steps
    /// (12 initial + appends) so a weak model cannot queue an unbounded
    /// job; a deterministically compiled plan (database engine) may run
    /// to 240 stages because code authored every step. A Stop
    /// checkpoint must therefore resume up to the compiled bound: the
    /// old resume path re-imposed the 36-step model bound (and the
    /// 60,000-char model-plan size cap), so every interrupted database
    /// build over 36 stages silently failed to resume at all.
    /// </summary>
    public static class PlanLimits
    {
        public const int MaxInitialModelSteps = 12;
        public const int MaxModelPlanSteps = 36;
        public const int MaxCompiledPlanSteps = 240;
        public const int MaxCheckpointSteps = MaxCompiledPlanSteps;
        public const int MaxModelPlanChars = 60000;
        public const int MaxCheckpointChars = 400000;

        public static bool IsResumableStepCount(int steps)
        {
            return steps >= 1 && steps <= MaxCheckpointSteps;
        }
    }

    /// <summary>What a gated build tool needs loaded before it may run.</summary>
    public sealed class SkillRequirement
    {
        public string ToolName;
        /// <summary>Skill named in the gate instruction / auto-loaded.</summary>
        public string PreferredId;
        /// <summary>Any one of these loaded skills satisfies the gate.</summary>
        public string[] AcceptableIds;
    }

    public enum SkillGateDecision
    {
        Allow,
        /// <summary>Recoverable: nothing built; call load_skill first.</summary>
        RejectLoadFirst,
        /// <summary>Bound reached: OMNIX auto-loaded the skill into this
        /// result; nothing built yet, retry the build now.</summary>
        AutoLoadAndRetry
    }

    /// <summary>
    /// Per-request skill-gate state. The gateway resets it at request start;
    /// load_skill (model-called or auto-loaded) marks skills here. Pure
    /// logic, unit-tested without Office.
    /// </summary>
    public sealed class SkillGateState
    {
        private readonly HashSet<string> _loaded =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Rejections are counted per requirement (tool + preferred
        // skill): a model rejected twice for insert_slide must not
        // auto-load-and-retry its first build_database in the same
        // request, and a domain change gets its own bounded chances.
        private readonly Dictionary<string, int> _rejectionsByRequirement =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public int Rejections
        {
            get { return _rejectionsByRequirement.Values.Sum(); }
        }

        public void Reset()
        {
            _loaded.Clear();
            _rejectionsByRequirement.Clear();
        }

        public void MarkLoaded(string skillId)
        {
            if (!string.IsNullOrWhiteSpace(skillId)) _loaded.Add(skillId.Trim());
        }

        public bool IsSatisfied(SkillRequirement requirement)
        {
            return requirement == null ||
                   (requirement.AcceptableIds != null &&
                    requirement.AcceptableIds.Any(id => id != null && _loaded.Contains(id)));
        }

        /// <summary>First acceptable skill actually loaded (for diagnostics;
        /// skill id/version only, never user data).</summary>
        public string LoadedAcceptable(SkillRequirement requirement)
        {
            if (requirement == null || requirement.AcceptableIds == null) return null;
            return requirement.AcceptableIds.FirstOrDefault(id => id != null && _loaded.Contains(id));
        }

        public SkillGateDecision Check(SkillRequirement requirement)
        {
            if (IsSatisfied(requirement)) return SkillGateDecision.Allow;
            string key = (requirement.ToolName ?? "") + "|" +
                         (requirement.PreferredId ?? "");
            int count;
            _rejectionsByRequirement.TryGetValue(key, out count);
            if (count < SkillGate.MaxGateRejections)
            {
                _rejectionsByRequirement[key] = count + 1;
                return SkillGateDecision.RejectLoadFirst;
            }
            // Bounded auto-recovery for weak models that ignore the
            // instruction: load it for them (content rides in this tool
            // result, so they still read it before building), then allow.
            MarkLoaded(requirement.PreferredId);
            return SkillGateDecision.AutoLoadAndRetry;
        }
    }

    /// <summary>
    /// Skill-via-tool-call enforcement. The model must invoke load_skill
    /// (tool-calling section) and follow the skill's worked examples before
    /// building; gated builder tools are blocked until the matching skill
    /// is loaded in this request.
    ///
    /// Gated (builders): build_database, create_data_table, insert_slide,
    /// document-scale rewrite_selected_text (&gt;400 chars), and builder
    /// capabilities (table.add/create/insert — the per-host table builders —
    /// chart.create/insert, pivot.create, slide.add). Exempt (small edits,
    /// gating would only add a round):
    /// write_to_cell, insert_formula, format_range, highlight_range,
    /// add_speaker_notes, short rewrite_selected_text, all other
    /// capabilities and every read tool.
    ///
    /// Fail-open only when no skill packs exist at all (broken install must
    /// not brick builds); with packs present the gate is fail-closed but
    /// recoverable and bounded (see SkillGateState.Check).
    /// </summary>
    public static class SkillGate
    {
        public const int MaxGateRejections = 0; // Ali bug file 2026-12-21: each rejection burned a ~40-55s slow-model round; auto-load immediately
        public const int LongRewriteChars = 400;
        /// <summary>Slice render cap (single source: SkillSelector).</summary>
        public const int MaxSliceChars = Agent.SkillSelector.DefaultMaxChars;

        private static readonly HashSet<string> BuilderCapabilities =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "table.add", "table.create", "table.insert",
              "chart.create", "chart.insert", "pivot.create", "slide.add" };

        // build_database templates that are Afghan-domain businesses: they
        // require afghan-business even if the request text was vague.
        private static readonly HashSet<string> AfghanTemplates =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "fuel_station", "gold_shop", "grocery", "pharmacy",
              "mobile_shop", "restaurant", "shop",
              "gov_payroll", "correspondence", "warehouse" };

        // Domain/alias -> skill id, ordered: specific domains before generic
        // host words so "gold shop database" resolves to afghan-business.
        // Afghan domain aliases are single-sourced in AfghanIntent (see
        // Resolve/IsAfghanDomain); only non-domain money words live here.
        private static readonly string[][] Aliases =
        {
            new[] { "قرض", "فاکتور", "afghan", "عریضه", "دفتر نقدی",
                    "دارایی ثابت", "رخصتی", "تدارکات", "خیاطی",
                    "کتابخانه", "لابراتوار" },
            new[] { "formula", "فرمول" },
            new[] { "powerpoint", "deck", "slide", "presentation", "سلاید",
                    "اسلاید", "ارائه", "پاورپوینت" },
            new[] { "word", "letter", "document", "contract", "paragraph",
                    "نامه", "سند", "اسناد", "قرارداد", "پاراگراف", "متن", "ورد" },
            new[] { "database", "دیتابیس", "records", "school", "مکتب",
                    "clinic", "کلینیک", "payroll", "معاش", "attendance",
                    "حاضری", "excel", "اکسل", "table", "جدول", "chart",
                    "نمودار", "pivot", "پیوت" },
        };
        private static readonly string[] AliasSkillIds =
        {
            "afghan-business", "excel-formulas", "powerpoint-deck",
            "word-document", "excel-database"
        };
        private static readonly Agent.SkillSelector.PreparedTrigger[][]
            PreparedAliases = Aliases
                .Select(row => row.Select(
                    Agent.SkillSelector.PrepareTrigger).ToArray()).ToArray();

        public static bool RequiresSkill(string toolName, string argumentsJson)
        {
            switch (toolName)
            {
                case ToolNames.BuildDatabase:
                case ToolNames.CreateDataTable:
                case ToolNames.InsertSlide:
                    return true;
                case ToolNames.RewriteSelectedText:
                    return ToolArguments.Parse(argumentsJson).Get("text", "").Length > LongRewriteChars;
                case ToolNames.ExecuteOfficeCapability:
                    return BuilderCapabilities.Contains(
                        ToolArguments.Parse(argumentsJson).Get("capability", "").Trim());
                default:
                    return false;
            }
        }

        /// <summary>Requirement for a tool call, or null when exempt or no
        /// packs are installed (fail-open, see class summary).</summary>
        public static SkillRequirement RequirementFor(
            IList<Agent.SkillPack> packs, Agent.SkillHost host,
            string toolName, string argumentsJson, string requestText)
        {
            if (packs == null || packs.Count == 0) return null;
            if (!RequiresSkill(toolName, argumentsJson)) return null;

            string capability = ToolArguments.Parse(argumentsJson).Get("capability", "").Trim().ToLowerInvariant();
            // Resolve Dari/transliterated template names too: a vague
            // request + {"template":"تانگ تیل"} must still require the
            // Afghan lexicon skill, not slip through on excel-database.
            // A compose/primitive build is likewise Afghan-domain by
            // construction (Dari digits, قرض, Jalali): excel-database
            // alone must not satisfy it, or a weak model invents
            // primitive ids without seeing the composition digits.
            string rawTemplate =
                ToolArguments.Parse(argumentsJson).Get("template", "").Trim();
            string chosenTemplate = Agent.Database.AfghanIntent
                .ResolveTemplateName(rawTemplate);
            bool afghan = IsAfghanDomain(packs, host, requestText) ||
                          HasAfghanArgumentSignal(argumentsJson) ||
                          AfghanTemplates.Contains(rawTemplate) ||
                          (chosenTemplate != null &&
                           AfghanTemplates.Contains(chosenTemplate)) ||
                          (toolName == ToolNames.BuildDatabase &&
                           UsesComposition(argumentsJson));

            string preferred;
            string[] acceptable;
            // Host builders map to the host skill first: chart.insert exists
            // in Word/PowerPoint (not Excel), table.insert is Word's table
            // builder and table.create is Excel's — gating them to an Excel
            // skill in Word/PowerPoint would be unloadable there.
            if (toolName == ToolNames.InsertSlide || capability == "slide.add" ||
                (host == Agent.SkillHost.PowerPoint &&
                 (capability == "table.add" || capability == "chart.insert")))
            {
                preferred = "powerpoint-deck";
                acceptable = new[] { "powerpoint-deck" };
            }
            else if (toolName == ToolNames.RewriteSelectedText ||
                     (host == Agent.SkillHost.Word &&
                      (capability == "table.insert" || capability == "chart.insert")))
            {
                preferred = "word-document";
                acceptable = new[] { "word-document" };
            }
            else if (afghan)
            {
                // Afghan domain build: the Dari lexicon/examples are the
                // point; excel-database alone does not satisfy the gate.
                preferred = "afghan-business";
                acceptable = new[] { "afghan-business" };
            }
            else if (capability.StartsWith("chart.", StringComparison.OrdinalIgnoreCase) ||
                     capability.StartsWith("pivot.", StringComparison.OrdinalIgnoreCase))
            {
                preferred = "excel-database";
                acceptable = new[] { "excel-database", "excel-formulas", "afghan-business" };
            }
            else
            {
                preferred = "excel-database";
                acceptable = new[] { "excel-database", "afghan-business" };
            }

            // Only host-compatible packs can satisfy the gate: load_skill
            // refuses host-incompatible skills, so requiring one (e.g.
            // powerpoint-deck for insert_slide attempted in Excel) would
            // dead-end the model until auto-load. With none compatible the
            // gate fails open and the executor's own host check reports the
            // real problem ("tool not supported by <host>").
            acceptable = acceptable
                .Where(id => packs.Any(p =>
                    string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase) &&
                    (p.Host == Agent.SkillHost.Any || p.Host == host)))
                .ToArray();
            if (acceptable.Length == 0)
            {
                // An Afghan/compose build whose afghan-business pack was
                // removed or re-hosted away must not fail open ungated:
                // the generic Excel builder skill still has to load first.
                // (Wrong-host slide/document builders keep failing open so
                // the executor's host check reports the real problem.)
                bool excelBuilder = host == Agent.SkillHost.Excel &&
                    (toolName == ToolNames.BuildDatabase ||
                     toolName == ToolNames.CreateDataTable);
                var fallback = excelBuilder
                    ? packs.FirstOrDefault(p =>
                        string.Equals(p.Id, "excel-database",
                            StringComparison.OrdinalIgnoreCase) &&
                        (p.Host == Agent.SkillHost.Any || p.Host == host))
                    : null;
                if (fallback == null) return null;
                preferred = fallback.Id;
                acceptable = new[] { fallback.Id };
            }
            if (!acceptable.Contains(preferred)) preferred = acceptable[0];
            return new SkillRequirement
            {
                ToolName = toolName,
                PreferredId = preferred,
                AcceptableIds = acceptable
            };
        }

        private static bool IsAfghanDomain(
            IList<Agent.SkillPack> packs, Agent.SkillHost host, string requestText)
        {
            if (string.IsNullOrWhiteSpace(requestText)) return false;
            if (!packs.Any(p => p.Id == "afghan-business")) return false;
            var detected = Agent.Database.AfghanIntent.Detect(requestText);
            // Afghan-domain businesses + known no-template domains need the
            // lexicon; generic school/clinic/attendance templates do not
            // (excel-database satisfies those gates).
            if (detected.IsKnownDomain &&
                (detected.Template == null || AfghanTemplates.Contains(detected.Template)))
                return true;
            return Agent.SkillSelector.ScoreAll(packs, host, requestText)
                .Any(s => s.Pack.Id == "afghan-business");
        }

        /// <summary>Primary pack of a selection. In Excel an Afghan-domain
        /// pack outranks the generic host pack (it carries the Dari
        /// lexicon + build examples, and every Excel gate accepts it).
        /// In Word/PowerPoint the host pack must win over the Any-host
        /// afghan-business pack: insert_slide/long-rewrite gates accept
        /// only the host skill, so auto-loading afghan-business for e.g.
        /// "اسلاید فروش" or "نامه قرض" left the first build rejected.</summary>
        public static Agent.SkillPack Primary(
            IList<Agent.SkillPack> selected, Agent.SkillHost host)
        {
            if (selected == null || selected.Count == 0) return null;
            if (host == Agent.SkillHost.Excel)
            {
                var afghan = selected.FirstOrDefault(p => p.Id == "afghan-business");
                if (afghan != null) return afghan;
            }
            else
            {
                var hostPack = selected.FirstOrDefault(p => p.Host == host);
                if (hostPack != null) return hostPack;
            }
            return selected[0];
        }

        /// <summary>
        /// Primary + second skill for auto-load / domain load_skill: a
        /// request often needs two packs (Excel Afghan database =
        /// afghan-business + excel-database; Word Afghan letter =
        /// word-document + afghan-business lexicon). Loading only the
        /// primary left the second checklist/lexicon behind and the gate
        /// still passed, so the gap was invisible. Order: Primary first,
        /// then the highest-ranked remaining selected pack.
        /// </summary>
        public static List<Agent.SkillPack> OrderedForAutoLoad(
            IList<Agent.SkillPack> selected, Agent.SkillHost host)
        {
            var ordered = new List<Agent.SkillPack>();
            var primary = Primary(selected, host);
            if (primary == null) return ordered;
            ordered.Add(primary);
            var second = selected.FirstOrDefault(p =>
                !string.Equals(p.Id, primary.Id, StringComparison.OrdinalIgnoreCase));
            if (second != null) ordered.Add(second);
            return ordered;
        }

        public static Agent.SkillPack Secondary(
            IList<Agent.SkillPack> selected, Agent.SkillHost host)
        {
            var ordered = OrderedForAutoLoad(selected, host);
            return ordered.Count > 1 ? ordered[1] : null;
        }

        /// <summary>
        /// Resolves a load_skill argument: skill id ("afghan-business"),
        /// domain term ("تانگ تیل", "fuel", "طلا فروشی") or empty (detect
        /// from the request). Host-incompatible packs never resolve.
        /// Returns null when nothing matches.
        /// </summary>
        public static Agent.SkillPack Resolve(
            IList<Agent.SkillPack> packs, Agent.SkillHost host,
            string query, string requestText)
        {
            if (packs == null || packs.Count == 0) return null;
            var compatible = packs.Where(p =>
                p.Host == Agent.SkillHost.Any || p.Host == host).ToList();
            if (compatible.Count == 0) return null;

            string q = (query ?? "").Trim();
            if (q.Length == 0)
                return Primary(Agent.SkillSelector.Select(packs, host, requestText), host);

            string normalizedId = q.ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
            var byId = compatible.FirstOrDefault(p =>
                string.Equals(p.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
            if (byId != null) return byId;

            // Typo'd pack id ("afghan-busines", "excel-databse"): the
            // unique nearest host-compatible id within edit distance 2
            // resolves instead of dead-ending the weak model.
            Agent.SkillPack nearest = null;
            int nearestDistance = 3;
            bool nearestTied = false;
            foreach (var pack in compatible)
            {
                int limit = pack.Id.Length >= 8 ? 2 : 1;
                if (Math.Abs(normalizedId.Length - pack.Id.Length) > limit)
                    continue;
                int d = Agent.SkillSelector.EditDistance(
                    normalizedId, pack.Id, limit);
                if (d == 0 || d > limit) continue;
                if (d < nearestDistance)
                {
                    nearestDistance = d; nearest = pack;
                    nearestTied = false;
                }
                else if (d == nearestDistance) nearestTied = true;
            }
            if (nearest != null && !nearestTied) return nearest;

            // Afghan domain term (تانگ تیل / tang tel / gold shop / …):
            // single-source lexicon decides, before generic aliases.
            var afghan = compatible.FirstOrDefault(p => p.Id == "afghan-business");
            if (afghan != null &&
                (Agent.Database.AfghanIntent.ResolveTemplateName(q) != null ||
                 Agent.Database.AfghanIntent.Detect(q).IsKnownDomain))
                return afghan;

            var preparedQuery = Agent.SkillSelector.PrepareRequest(q);
            string lowered = preparedQuery.Normalized;
            for (int i = 0; i < Aliases.Length; i++)
            {
                if (!PreparedAliases[i].Any(a =>
                        Agent.SkillSelector.TriggerMatchesPrepared(
                            a, preparedQuery))) continue;
                var aliased = compatible.FirstOrDefault(p => p.Id == AliasSkillIds[i]);
                if (aliased != null) return aliased;
            }

            // Trigger / title / task-type match, longest trigger wins.
            Agent.SkillPack best = null;
            int bestScore = 0;
            foreach (var pack in compatible)
            {
                int score = 0;
                foreach (var trigger in Agent.SkillSelector.PreparedTriggers(pack))
                {
                    if (Agent.SkillSelector.TriggerMatchesPrepared(
                            trigger, preparedQuery) ||
                        (lowered.Length >= 3 &&
                         trigger.Normalized.Contains(lowered)))
                        score = Math.Max(score, trigger.OriginalLength);
                }
                if (pack.TaskTypes.Any(t => string.Equals(t, q, StringComparison.OrdinalIgnoreCase)))
                    score = Math.Max(score, 20);
                if (score > bestScore) { bestScore = score; best = pack; }
            }
            if (best != null) return best;

            return Primary(Agent.SkillSelector.Select(packs, host, q), host);
        }

        /// <summary>Strong Afghan/gov signals inside the build
        /// arguments themselves (headings a weak model already wrote:
        /// بست/وارده/تحویلخانه/قرض/افغانی...). A vague request plus a
        /// Dari gov table must still load afghan-business first;
        /// generic Dari words (تاریخ/نام) alone do not trigger it.</summary>
        private static readonly string[] AfghanArgumentTerms =
        {
            "بست", "قدم", "وارده", "صادره", "مکتوب", "تحویلخانه",
            "تدارکات", "تخصیص", "رخصتی", "عریضه", "دفتر نقدی",
            "دارایی ثابت", "تذکره", "قرض", "باقی‌مانده", "افغانی",
            "دالر", "معاش دولتی", "قابل تادیه", "تانگ تیل",
            "طلا فروشی", "دواخانه", "خوراکه"
        };

        internal static bool HasAfghanArgumentSignal(string argumentsJson)
        {
            if (string.IsNullOrWhiteSpace(argumentsJson)) return false;
            string normalized =
                Agent.SkillSelector.NormalizeText(argumentsJson);
            string joined = normalized.Replace(" ", "");
            string padded = " " + normalized + " ";
            return AfghanArgumentTerms.Any(term =>
            {
                string t = Agent.SkillSelector.NormalizeText(term);
                // Short terms are whole words only: بسته‌بندی is not
                // بست and مقدمه is not قدم.
                return t.Replace(" ", "").Length <= 3
                    ? padded.Contains(" " + t + " ")
                    : joined.Contains(t.Replace(" ", ""));
            });
        }

        /// <summary>True when build_database arguments compose from
        /// primitives, in every weak-model wrapper: spec.compose /
        /// spec.primitives (array or comma string), top-level
        /// compose/primitives, spec.entities[].primitive, or a
        /// stringified spec. Structured parse only — the word
        /// "primitive" in a label never triggers it.</summary>
        internal static bool UsesComposition(string argumentsJson)
        {
            try
            {
                var args = ToolArguments.Parse(argumentsJson);
                if (IsComposeValue(args.Token("compose")) ||
                    IsComposeValue(args.Token("primitives"))) return true;
                var spec = args.Token("spec") as JObject;
                if (spec == null)
                {
                    string specText = args.Get("spec", "");
                    if (!string.IsNullOrWhiteSpace(specText))
                        spec = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(specText);
                }
                if (spec == null) return false;
                if (IsComposeValue(spec["compose"]) ||
                    IsComposeValue(spec["primitives"])) return true;
                var entities = spec["entities"] as JArray;
                return entities != null && entities.OfType<JObject>()
                    .Any(e => e["primitive"] != null);
            }
            catch { return false; }
        }

        private static bool IsComposeValue(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return false;
            var array = token as JArray;
            if (array != null) return array.Count > 0;
            if (token.Type == JTokenType.String)
                return !string.IsNullOrWhiteSpace((string)token);
            return token is JObject;
        }

        /// <summary>Primary + second skill slice inside ONE budget: the
        /// separator counts against the cap (primary 2/3 + separator +
        /// second 1/3 used to return ~2,645 chars for a 2,600 cap, so
        /// every two-skill load_skill broke its token budget).</summary>
        public static string RenderOrderedSlices(
            IList<Agent.SkillPack> ordered, string query, bool persian,
            int maxChars = MaxSliceChars)
        {
            if (ordered == null || ordered.Count == 0) return "";
            if (ordered.Count == 1)
                return RenderSlice(ordered[0], query, persian, maxChars);
            const string separator =
                "\n\nSECOND SKILL (also loaded for this request):\n";
            // RenderSlice floors at 400 chars: below ~900 total the
            // primary alone is the only slice that fits the budget.
            if (maxChars < 900)
                return RenderSlice(ordered[0], query, persian, maxChars);
            int primaryBudget = maxChars * 2 / 3;
            int secondBudget = maxChars - primaryBudget - separator.Length;
            if (secondBudget < 400)
            {
                secondBudget = 400;
                primaryBudget = maxChars - separator.Length - secondBudget;
            }
            return RenderSlice(ordered[0], query, persian, primaryBudget) +
                   separator +
                   RenderSlice(ordered[1], query, persian, secondBudget);
        }

        public static string CatalogText(IList<Agent.SkillPack> packs, Agent.SkillHost host)
        {
            if (packs == null) return "";
            return string.Join(", ", packs
                .Where(p => p.Host == Agent.SkillHost.Any || p.Host == host)
                .Select(p => p.Id).ToArray());
        }

        public static string RejectionText(SkillRequirement requirement)
        {
            return "SKILL REQUIRED — nothing was built. Before " + requirement.ToolName +
                   ", call load_skill {\"domain\":\"" + requirement.PreferredId +
                   "\"} first, read its checklist and worked examples, then retry " +
                   requirement.ToolName + " copying the matching example exactly " +
                   "(headings, formulas, design, Dari terms). Do not invent structure. " +
                   "/ اول مهارت را با load_skill بارگذاری کن و طبق مثال‌هایش بساز.";
        }

        public static string AutoLoadText(SkillRequirement requirement, string slice)
        {
            return "SKILL AUTO-LOADED — nothing was built yet. You tried " +
                   requirement.ToolName + " without loading the skill, so OMNIX " +
                   "loaded it for you:\n" + slice +
                   "\nNow retry " + requirement.ToolName +
                   " once, following the examples above exactly.";
        }

        /// <summary>Slice budget inside an AutoLoadText result: the
        /// wrapper counts against the same cap (rendering at
        /// MaxSliceChars-200 used to overflow it).</summary>
        public static int AutoLoadSliceBudget(SkillRequirement requirement)
        {
            return Math.Max(400,
                MaxSliceChars - AutoLoadText(requirement, "").Length);
        }

        /// <summary>
        /// Token-bounded skill slice for load_skill: strict checklist,
        /// Dari lexicon (inside the pack instructions), verify/forbidden
        /// checks and worked examples — examples are reserved first and
        /// never dropped for the cap (unlike the prompt-section render);
        /// instruction lines are domain-sliced to fit. Result never
        /// exceeds maxChars.
        /// </summary>
        public static string RenderSlice(
            Agent.SkillPack pack, string query, bool persian,
            int maxChars = MaxSliceChars)
        {
            if (pack == null) return "";
            if (maxChars < 400) maxChars = 400;
            var keywords = DomainKeywords(query);
            // Keyword-hit counts are recomputed for the same strings by
            // ordering, filtering and line scoring; cache per render and
            // pre-join keywords once instead of per (line x keyword).
            var keywordForms = keywords
                .Select(k => new KeyValuePair<string, string>(
                    k, k.Replace(" ", ""))).ToList();
            var hitCache = new Dictionary<string, int>(StringComparer.Ordinal);
            Func<string, int> hits = text =>
            {
                int cached;
                if (text != null && hitCache.TryGetValue(text, out cached))
                    return cached;
                int count = KeywordHits(text, keywordForms);
                if (text != null) hitCache[text] = count;
                return count;
            };

            string header = "SKILL LOADED [" + pack.Id + " v" + pack.DisplayVersion +
                            " — " + pack.Title(persian) +
                            "] Follow this checklist and its examples EXACTLY; " +
                            "do not invent headings, formulas, terms or design. " +
                            "مهارت بارگذاری شد؛ دقیقاً طبق مثال‌ها بساز.";
            string footer = "Next: call the build tool once, copying the matching " +
                            "example's structure, formulas and design.";

            var examples = (pack.Examples ?? new string[0])
                .OrderByDescending(e => hits(e))
                .ToList();
            if (keywords.Count > 0 && examples.Count > 1 &&
                examples.Any(e => hits(e) > 0))
                examples = examples.Where(e => hits(e) > 0)
                    .Take(2).ToList();
            // Forbidden checks are never dropped for the cap; other checks
            // yield first. This guarantees the ممنوعه rules survive slicing.
            var allChecks = (pack.Checks ?? new string[0]).ToList();
            var checks = allChecks
                .OrderByDescending(c => IsForbiddenCheck(c) ? 1 : 0).ToList();
            // Deep reference lines (references/*.md, text only) compete by
            // domain relevance for leftover budget after instructions.
            var refLines = new List<string>();
            if (pack.References != null)
                foreach (var kv in pack.References.OrderBy(k => k.Key, StringComparer.Ordinal))
                    foreach (string line in ReferenceLines(kv.Value ?? ""))
                        if (hits(line) > 0)
                            refLines.Add(line);
            refLines = refLines
                .OrderByDescending(l => hits(l))
                .Take(6).ToList();

            // Reserve header + checks + examples + footer; instructions get
            // whatever budget remains, domain-relevant lines first.
            // +200 reserves the custom-spec skeleton summary line and the
            // section headings; without it the final tail-cut ate the
            // footer (and part of the last example) on tight budgets.
            int reserved = header.Length + footer.Length + 260 +
                           checks.Sum(c => c.Length + 3) +
                           examples.Sum(e => e.Length + 3);
            while (reserved > maxChars - 300 && examples.Count > 1)
            {
                // Drop the least domain-relevant example only as last resort.
                reserved -= examples[examples.Count - 1].Length + 3;
                examples.RemoveAt(examples.Count - 1);
            }
            while (reserved > maxChars - 300 && checks.Count > 1 &&
                   !IsForbiddenCheck(checks[checks.Count - 1]))
            {
                reserved -= checks[checks.Count - 1].Length + 3;
                checks.RemoveAt(checks.Count - 1);
            }
            // Still over: non-forbidden checks yield, then the longest
            // example is shortened (never dropped whole, never at the
            // expense of a forbidden check or the footer).
            while (reserved > maxChars && checks.Count > 1 &&
                   !IsForbiddenCheck(checks[checks.Count - 1]))
            {
                reserved -= checks[checks.Count - 1].Length + 3;
                checks.RemoveAt(checks.Count - 1);
            }
            while (reserved > maxChars && examples.Count > 0)
            {
                int longest = 0;
                for (int i = 1; i < examples.Count; i++)
                    if (examples[i].Length > examples[longest].Length) longest = i;
                int excess = reserved - maxChars;
                int keep = examples[longest].Length - excess - 1;
                if (keep < 100) break;
                reserved -= examples[longest].Length - keep;
                examples[longest] =
                    examples[longest].Substring(0, keep).TrimEnd() + "…";
            }
            // Reserve room for the top domain reference lines: they
            // carry the exact gov register headings (دفتر نقدی/عریضه)
            // and used to be squeezed out entirely by generic
            // instruction lines after the packs grew (dbskill slice
            // regression: new gov terms never surfaced).
            int refReserve = refLines.Take(2).Sum(l => l.Length + 6);
            int instructionBudget = Math.Max(0,
                maxChars - reserved - refReserve);

            // Prepared instruction lines cached per Instructions string
            // (split/trim/normalize/join once per pack, not per render).
            // Clone the array: the truncation branch below rewrites a
            // line in place and must not corrupt the cached copy.
            var preparedLines = PreparedInstructionLines(pack.Instructions ?? "");
            var lines = (string[])preparedLines.Lines.Clone();
            var kept = new bool[lines.Length];
            var lineScores = new int[lines.Length];
            for (int i = 0; i < lines.Length; i++)
                lineScores[i] = LineScore(lines[i], i,
                    KeywordHitsNormalized(preparedLines.Normalized[i],
                        preparedLines.Joined[i], keywordForms));
            // Exact domain-phrase bonus: token hits alone let generic
            // lines mentioning دفتر/بساز outrank the one line that
            // governs دفتر نقدی + عریضه. A line containing an exact
            // multi-word domain phrase (or a rare domain noun from
            // the query) is pinned ahead of generic checklist lines.
            var detectedForSlice = Agent.Database.AfghanIntent.Detect(query);
            var phrases = new List<string>();
            if (!string.IsNullOrEmpty(detectedForSlice.DomainFa))
                phrases.Add(detectedForSlice.DomainFa);
            foreach (string token in Agent.SkillSelector.NormalizeText(query ?? "")
                         .Split(new[] { ' ', ',', '،' },
                             StringSplitOptions.RemoveEmptyEntries))
                if (token.Length >= 4 && token != "دیتابیس" &&
                    token != "بساز" && !phrases.Contains(token))
                    phrases.Add(token);
            for (int i = 0; i < lines.Length; i++)
            {
                string joinedLine = preparedLines.Joined[i];
                foreach (string phrase in phrases)
                {
                    string joinedPhrase = Agent.SkillSelector
                        .NormalizeText(phrase).Replace(" ", "");
                    if (joinedPhrase.Length >= 4 &&
                        joinedLine.Contains(joinedPhrase))
                        lineScores[i] += 10;
                }
            }
            int used = 0;
            foreach (int i in lines
                         .Select((line, index) => index)
                         .OrderByDescending(i => lineScores[i])
                         .ThenBy(i => i))
            {
                string line = lines[i];
                if (used + line.Length + 1 <= instructionBudget)
                {
                    kept[i] = true;
                    used += line.Length + 1;
                }
                else if (lineScores[i] >= 6 &&
                         instructionBudget - used > 160 &&
                         line.IndexOf("\"entities\"", StringComparison.Ordinal) < 0)
                {
                    lines[i] = line.Substring(0, instructionBudget - used - 2).TrimEnd() + "…";
                    kept[i] = true;
                    used = instructionBudget;
                }
            }

            var sb = new StringBuilder();
            sb.AppendLine(header);
            sb.AppendLine("Checklist:");
            bool skeletonDropped = false;
            for (int i = 0; i < lines.Length; i++)
            {
                if (kept[i]) sb.AppendLine(lines[i]);
                else if (lines[i].IndexOf("\"entities\"", StringComparison.Ordinal) >= 0)
                    skeletonDropped = true;
            }
            if (skeletonDropped)
                sb.AppendLine("Custom spec (no template fits): keys ASCII snake_case, " +
                              "Dari labels with units, computed fields are formulas " +
                              "({qty}*{rate}, {total}-{paid}) omitted from sample rows.");
            sb.AppendLine("Verify — any failed check is a forbidden mistake:");
            foreach (string check in checks) sb.AppendLine("- " + check);
            if (examples.Count > 0)
            {
                sb.AppendLine("Examples — copy this pattern:");
                foreach (string example in examples) sb.AppendLine("- " + example);
            }
            foreach (string refLine in refLines)
            {
                if (sb.Length + refLine.Length + footer.Length + 16 > maxChars) break;
                sb.AppendLine("Ref: " + refLine);
            }
            sb.Append(footer);

            string result = sb.ToString();
            if (result.Length > maxChars)
            {
                int cut = result.LastIndexOf('\n', maxChars - 1);
                result = result.Substring(0, cut > 200 ? cut : maxChars - 1).TrimEnd() + "…";
            }
            return result;
        }

        private static bool IsForbiddenCheck(string check)
        {
            return check != null &&
                (check.IndexOf("FORBIDDEN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 check.IndexOf("No forbidden", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 check.IndexOf("ممنوع", StringComparison.Ordinal) >= 0 ||
                 check.IndexOf("NEVER", StringComparison.Ordinal) >= 0);
        }

        private static int LineScore(string line, int index, int keywordHits)
        {
            int score = Math.Min(12, keywordHits * 4);
            if (index < 2) score += 2;
            if (line.IndexOf("NEVER", StringComparison.Ordinal) >= 0 ||
                line.IndexOf("ALWAYS", StringComparison.Ordinal) >= 0 ||
                line.IndexOf("mandatory", StringComparison.OrdinalIgnoreCase) >= 0)
                score += 2;
            if (line.IndexOf("build_database", StringComparison.Ordinal) >= 0 ||
                line.IndexOf("template", StringComparison.OrdinalIgnoreCase) >= 0)
                score += 2;
            // The long JSON spec skeleton only rides along if budget remains
            // after the rules; a short summary replaces it otherwise.
            if (line.IndexOf("\"entities\"", StringComparison.Ordinal) >= 0) score -= 6;
            return score;
        }

        private static int KeywordHits(string text,
            List<KeyValuePair<string, string>> keywordForms)
        {
            if (string.IsNullOrEmpty(text) || keywordForms.Count == 0) return 0;
            string lowered = Agent.SkillSelector.NormalizeText(text);
            return KeywordHitsNormalized(lowered,
                lowered.Replace(" ", ""), keywordForms);
        }

        private static int KeywordHitsNormalized(string lowered, string joined,
            List<KeyValuePair<string, string>> keywordForms)
        {
            if (keywordForms.Count == 0) return 0;
            int count = 0;
            foreach (var form in keywordForms)
                if (lowered.Contains(form.Key) || joined.Contains(form.Value))
                    count++;
            return count;
        }

        // Weak-key caches: entries die with the pack text that keyed
        // them, so user-pack reloads cannot leak or serve stale lines
        // (new text is a new key).
        private sealed class PreparedLines
        {
            public string[] Lines;
            public string[] Normalized;
            public string[] Joined;
        }

        private static readonly ConditionalWeakTable<string, PreparedLines>
            InstructionLineCache =
                new ConditionalWeakTable<string, PreparedLines>();
        private static readonly ConditionalWeakTable<string, string[]>
            ReferenceLineCache =
                new ConditionalWeakTable<string, string[]>();

        private static PreparedLines PreparedInstructionLines(string instructions)
        {
            return InstructionLineCache.GetValue(instructions, text =>
            {
                var lines = text.Split('\n').Select(l => l.Trim())
                    .Where(l => l.Length > 0).ToArray();
                var prepared = new PreparedLines
                {
                    Lines = lines,
                    Normalized = new string[lines.Length],
                    Joined = new string[lines.Length]
                };
                for (int i = 0; i < lines.Length; i++)
                {
                    prepared.Normalized[i] =
                        Agent.SkillSelector.NormalizeText(lines[i]);
                    prepared.Joined[i] =
                        prepared.Normalized[i].Replace(" ", "");
                }
                return prepared;
            });
        }

        private static string[] ReferenceLines(string referenceText)
        {
            return ReferenceLineCache.GetValue(referenceText, text =>
                text.Split('\n').Select(l => l.Trim())
                    .Where(l => l.Length >= 12).ToArray());
        }

        private static readonly string[][] SupplementaryKeywords =
        {
            new[] { "gold_shop", "اجرت", "عیار", "مثقال", "گرام" },
            new[] { "grocery", "کیلو", "سیر", "کارتن" },
            new[] { "clinic", "مریض", "patient" },
            new[] { "gov_payroll", "قابل", "تادیه" },
            new[] { "shop", "فروش", "قرض", "مشتری", "انبار" },
            new[] { "school", "متعلم", "صنف" },
        };
        private static readonly string[][] NonDatabaseDomains =
        {
            new[] { "نامه", "رسمی", "عریضه", "letter", "امضا", "مهر" },
            new[] { "صورت", "جلسه", "minutes", "فیصله" },
            new[] { "آموزش", "درس", "تدریس", "training", "lesson" },
        };

        // Alias words come from the finite AfghanIntent lexicon, so
        // their normalized tokens cache safely (bounded, cleared if a
        // future caller feeds it arbitrary words).
        private static readonly Dictionary<string, string[]> AliasTokenCache =
            new Dictionary<string, string[]>(StringComparer.Ordinal);
        private static readonly object AliasTokenGate = new object();

        private static string[] AliasTokens(string word)
        {
            lock (AliasTokenGate)
            {
                string[] tokens;
                if (AliasTokenCache.TryGetValue(word, out tokens)) return tokens;
                if (AliasTokenCache.Count >= 512) AliasTokenCache.Clear();
                tokens = Agent.SkillSelector.NormalizeText(word)
                    .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                AliasTokenCache[word] = tokens;
                return tokens;
            }
        }

        private static List<string> DomainKeywords(string query)
        {
            var keywords = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string q = Agent.SkillSelector.NormalizeText((query ?? "").Trim());
            if (q.Length == 0) return keywords;
            foreach (string token in q.Split(new[] { ' ', ',', '،', '/', '-' },
                         StringSplitOptions.RemoveEmptyEntries))
                if (token.Length >= 2 && seen.Add(token)) keywords.Add(token);

            // Expand a domain term to its lexicon so the slice keeps the
            // lines that govern that domain. Domain aliases are
            // single-sourced in AfghanIntent; only supplementary
            // non-alias words (units, اجرت/عیار, …) live here. One
            // Detect serves both the expansion and the template below.
            var detected = Agent.Database.AfghanIntent.Detect(query);
            foreach (string word in
                     Agent.Database.AfghanIntent.KeywordsForDetected(detected))
                foreach (string token in AliasTokens(word))
                    if (token.Length >= 2 && seen.Add(token))
                        keywords.Add(token);
            foreach (string[] row in SupplementaryKeywords)
                if (detected.Template == row[0])
                    for (int i = 1; i < row.Length; i++)
                        if (seen.Add(row[i])) keywords.Add(row[i]);
            // Non-database domains have no AfghanIntent template.
            foreach (string[] domain in NonDatabaseDomains)
                if (domain.Any(k => q.Contains(k)))
                    foreach (string word in domain)
                        if (seen.Add(word)) keywords.Add(word);
            return keywords;
        }

    }

    public sealed class ToolCall
    {
        public string Name { get; set; }
        public string ArgumentsJson { get; set; }
        // Code-generated deterministic build (gateway only; the model
        // tool-call parser never sets this). Bypasses the model spec
        // retry budget: a weak model that burned its 3 spec attempts
        // must not block the code build that rescues the request.
        public bool DeterministicRescue { get; set; }
        // Parser salvaged a structurally truncated call. A
        // truncated READ may execute; a truncated write/plan
        // is flagged so the gateway rejects it into the
        // bounded repair turn and never executes it
        // half-specified (named-tag and JSON envelopes alike).
        public bool SalvagedTruncated { get; set; }
    }

    public sealed class ToolResult
    {
        public bool Success { get; set; }
        public string ContentForModel { get; set; }
        public string UiNote { get; set; }
        public byte[] CapturedPng { get; set; }
        // A contract rejection occurred before preview/apply. It is not a native write failure.
        public bool WriteNotStarted { get; set; }
        // The user explicitly cancelled at confirmation. Unlike recoverable
        // WriteNotStarted rejections (skill gate, plan rejection), this is
        // terminal: the gateway must never pressure the model to retry.
        public bool WriteCancelledByUser { get; set; }
        // Skill gate auto-loaded the required skill and marked it loaded;
        // nothing was built, but an immediate retry of the SAME call now
        // passes the gate. Deterministic callers must retry once instead
        // of treating this as a generic not-started failure (the model
        // path retries via the tool result text; code callers cannot).
        public bool SkillGateAutoLoaded { get; set; }
        public bool AppliedButUnverified { get; set; }
        public int AppliedWrites { get; set; }
        public int VerifiedWrites { get; set; }
        public int FailedWrites { get; set; }
        // Code-generated sheet/range citations for what was built (build_database).
        // UI may render these as clickable chips via CitationNavigator; null otherwise.
        public List<Agent.Database.CellCitation> Citations { get; set; }
        // Undo-journal entry for this applied write (accept/reject review in
        // the pane); null for reads and writes that never applied.
        public JournalEntry JournalEntry { get; set; }
        // Final result-card summary (sheets/formulas/checks) in both UI
        // languages; rendered after the live build, never before it.
        public string ResultSummaryFa { get; set; }
        public string ResultSummaryEn { get; set; }
        // Short user-facing failure text fa/en. ContentForModel keeps
        // the full diagnostic (stage ids, plan status) for repair;
        // the user must never see that dump.
        public string UserTextFa { get; set; }
        public string UserTextEn { get; set; }

        public static ToolResult Ok(string contentForModel, string uiNote = null)
        {
            return new ToolResult { Success = true, ContentForModel = contentForModel, UiNote = uiNote };
        }

        public static ToolResult Fail(string contentForModel)
        {
            return new ToolResult { Success = false, ContentForModel = contentForModel };
        }
    }

    /// <summary>How a write confirmation may be presented. Safe new-sheet
    /// database builds and routine writes confirm compactly INSIDE the
    /// bottom composer (never a modal preview wall); destructive or
    /// existing-data changes keep an explicit modal confirmation.</summary>
    public enum WriteSafety
    {
        Routine = 0,
        SafeNewSheets = 1,
        DestructiveExisting = 2
    }

    public static class ConfirmationPresentation
    {
        /// <summary>True when a before-snapshot was captured but is
        /// evidence-only (truncated / no revert kind): Reject can
        /// never undo this write. Previously such a write applied
        /// with no preview warning at all — and a routine one even
        /// auto-applied in Full access — while only the journal
        /// entry afterwards admitted Reject was unavailable.</summary>
        public static bool IsEvidenceOnly(WritePreview preview)
        {
            return preview != null && preview.JournalSnapshot != null &&
                (preview.JournalSnapshot.Truncated ||
                 preview.JournalSnapshot.Kind == JournalRevertKind.None);
        }

        public const string IrreversibleWarningEn =
            "Warning: this change cannot be undone afterwards " +
            "(no faithful before-state could be captured, so Reject " +
            "will be unavailable).";
        public const string IrreversibleWarningFa =
            "هشدار: این تغییر بعداً برگردانده نمی‌شود " +
            "(وضعیت قبلی به‌طور کامل ثبت نشد، پس رد کردن ممکن نیست).";

        /// <summary>Make an evidence-only preview honest BEFORE
        /// apply: escalate to the explicit modal and put the
        /// irreversible warning in the visible summary (both
        /// languages) and details. Idempotent; returns true when
        /// the preview is evidence-only. Reversible previews are
        /// left untouched.</summary>
        public static bool ApplyIrreversibleWarning(WritePreview preview)
        {
            if (!IsEvidenceOnly(preview)) return false;
            preview.Safety = WriteSafety.DestructiveExisting;
            if ((preview.SummaryEn ?? "").IndexOf(
                    IrreversibleWarningEn, StringComparison.Ordinal) < 0)
                preview.SummaryEn = string.IsNullOrEmpty(preview.SummaryEn)
                    ? IrreversibleWarningEn
                    : preview.SummaryEn + "\n" + IrreversibleWarningEn;
            if ((preview.SummaryFa ?? "").IndexOf(
                    IrreversibleWarningFa, StringComparison.Ordinal) < 0)
                preview.SummaryFa = string.IsNullOrEmpty(preview.SummaryFa)
                    ? IrreversibleWarningFa
                    : preview.SummaryFa + "\n" + IrreversibleWarningFa;
            if ((preview.DetailsEn ?? "").IndexOf(
                    IrreversibleWarningEn, StringComparison.Ordinal) < 0)
                preview.DetailsEn = string.IsNullOrEmpty(preview.DetailsEn)
                    ? IrreversibleWarningEn
                    : preview.DetailsEn + "\n" + IrreversibleWarningEn;
            if ((preview.DetailsFa ?? "").IndexOf(
                    IrreversibleWarningFa, StringComparison.Ordinal) < 0)
                preview.DetailsFa = string.IsNullOrEmpty(preview.DetailsFa)
                    ? IrreversibleWarningFa
                    : preview.DetailsFa + "\n" + IrreversibleWarningFa;
            return true;
        }

        /// <summary>Confirmation decision for a prepared preview:
        /// the mode policy, plus evidence-only writes confirm in
        /// every mode that can write (Full access included).</summary>
        public static bool RequiresConfirmation(
            AgentMode mode, WritePreview preview)
        {
            if (preview == null) return true;
            if (mode == AgentMode.Edit && IsEvidenceOnly(preview))
                return true;
            return AgentModePolicy.RequiresConfirmation(
                mode, preview.ToolName, preview.ArgumentsJson);
        }

        public static bool UseInlineComposer(WritePreview preview)
        {
            if (preview == null) return false;
            if (preview.Safety == WriteSafety.DestructiveExisting) return false;
            // Evidence-only (irreversible) writes stay explicit-modal
            // even if a preview forgot to classify itself.
            if (IsEvidenceOnly(preview)) return false;
            // High-risk capability writes stay explicit-modal even if a
            // preview forgot to classify itself.
            if (AgentModePolicy.IsHighRisk(preview.ToolName, preview.ArgumentsJson))
                return false;
            return true;
        }
    }

    /// <summary>One code-resolved database build: a ready template, a
    /// novel-domain composition, or the generic Afghan database.
    /// Args is the exact build_database argument object.</summary>
    public sealed class DeterministicBuild
    {
        public JObject Args;
        public string Kind;        // template | compose | generic
        public string Template;    // template kind only
        public string[] ComposeIds;
        public string Source;      // current | history | generic
        public string DomainFa;
        public string Label
        {
            get
            {
                return Kind == "template" ? Template
                    : Kind + ":" + string.Join("+", ComposeIds ?? new string[0]);
            }
        }
    }

    /// <summary>Deterministic database build eligibility: a clear
    /// database-build Excel request, never Ask mode, never after a
    /// write was attempted (no duplicates). A known template is NOT
    /// required any more: Ali's real-Excel bug file (2026-12-22) had
    /// generic «دیتابیس بساز» requests where template=none made every
    /// rescue path not_eligible, so no model (Nemotron length-truncated,
    /// Qwen text-only) ever built anything. Code now resolves template
    /// -> novel-domain compose -> generic compose, so the live build
    /// succeeds regardless of model text/length/tool behaviour.</summary>
    public static class DeterministicFallback
    {
        public static bool Eligible(AgentMode mode, string host,
            bool mutationRequested, bool writeAttempted, string template)
        {
            return mode != AgentMode.Ask && mutationRequested &&
                   !writeAttempted && !string.IsNullOrWhiteSpace(template) &&
                   string.Equals(host, "Excel", StringComparison.OrdinalIgnoreCase);
        }

        public static bool EligibleBuild(AgentMode mode, string host,
            bool mutationRequested, bool writeAttempted,
            DeterministicBuild build)
        {
            return mode != AgentMode.Ask && mutationRequested &&
                   !writeAttempted && build != null && build.Args != null &&
                   string.Equals(host, "Excel", StringComparison.OrdinalIgnoreCase);
        }

        private static string Norm(string text)
        {
            return " " + (text ?? "").Replace('ي', 'ی').Replace('ك', 'ک')
                .Replace('\u200c', ' ').ToLowerInvariant() + " ";
        }

        private static bool HasAny(string normalized, params string[] markers)
        {
            return markers.Any(m => normalized.IndexOf(m,
                StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Explicit database-build intent in the user's own
        /// words (current turn, or a continuation of a recent domain /
        /// database turn). Questions about databases and generic cell
        /// edits are NOT build requests and must never be hijacked
        /// into a database build.</summary>
        public static bool IsDatabaseBuildRequest(string currentText,
            IEnumerable<string> recentUserTexts)
        {
            if (string.IsNullOrWhiteSpace(currentText)) return false;
            string text = Norm(currentText);
            if (HasAny(text, "نساز", "چیزی نساز", "do not build",
                    "don't build", "هیچ تغییری نده", "فقط بررسی کن",
                    "فقط بخوان", "read only", "review only"))
                return false;
            bool buildVerb = HasAny(text,
                "بساز", "ساخته شود", "ایجاد کن", "ایجاد شود", "درست کن",
                "آماده کن", "build", "create", "generate", "construct",
                "make me", "make a", "make an");
            bool databaseNoun = HasAny(text,
                "دیتابیس", "دیتا بیس", "database", "data base");
            bool systemNoun = HasAny(text, "سیستم", "system");
            var detected = Agent.Database.AfghanIntent.Detect(currentText);
            bool domain = detected.IsKnownDomain;
            bool want = HasAny(text, "میخواهم", "می خواهم", "لازم دارم",
                "i need", "i want", "برایم", "برای من");
            bool question = HasAny(text, "چیست", "چطور", "چگونه", "چرا",
                "what is", "how do", "how to", "why ", "?",
                "؟");
            if (buildVerb && (databaseNoun || domain ||
                    (systemNoun && (domain || want))))
                return true;
            // «دیتابیس دکان» / «برای دکانم دیتابیس می‌خواهم»: noun +
            // domain (or explicit want) is a build request even
            // without the verb; a bare question is not.
            if (databaseNoun && (domain || want) && !(question && !want))
                return true;
            if (databaseNoun && buildVerb) return true;
            // Continuation («حالا بساز») of a recent database/domain turn.
            if (IsContinuationBuild(currentText, recentUserTexts))
                return true;
            if (buildVerb && recentUserTexts != null)
            {
                var recent = recentUserTexts
                    .Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                for (int i = recent.Count - 1, scanned = 0;
                     i >= 0 && scanned < 6; i--, scanned++)
                {
                    string prior = Norm(recent[i]);
                    if (HasAny(prior, "دیتابیس", "database") &&
                        Agent.Database.AfghanIntent.Detect(recent[i])
                            .IsKnownDomain)
                        return true;
                }
            }
            return false;
        }

        /// <summary>Database-context request: a strict build
        /// request, OR a follow-up mutation on the database built
        /// earlier in this conversation (fix the dashboard zeros,
        /// add a column, correct a formula). Ali v0.3 log: those
        /// follow-ups ran with databaseBuild=False, so they lost
        /// the database prompt section, the no-drop monitor build
        /// session and rescue eligibility. This flag only widens
        /// context/prompt/rescue-eligibility: TryResolveBuild
        /// still re-checks the strict build intent, so a fix
        /// request can never be hijacked into a template rebuild.
        /// Questions and read-only/negative turns stay false.</summary>
        public static bool IsDatabaseContextRequest(
            string currentText,
            IEnumerable<string> recentUserTexts)
        {
            if (IsDatabaseBuildRequest(currentText, recentUserTexts))
                return true;
            if (string.IsNullOrWhiteSpace(currentText) ||
                recentUserTexts == null)
                return false;
            string text = Norm(currentText);
            if (HasAny(text, "نساز", "چیزی نساز", "do not build",
                    "don't build", "هیچ تغییری نده", "فقط بررسی کن",
                    "فقط بخوان", "read only", "review only",
                    "چیست", "چطور", "چگونه", "چرا", "what is",
                    "how do", "how to", "why "))
                return false;
            bool artifact = HasAny(text,
                "دیتابیس", "database", "داشبورد", "dashboard",
                "گزارش", "شیت", "sheet", "جدول", "table",
                "ستون", "column", "ردیف", "row", "فرمول",
                "formula", "اجناس", "مشتریان", "فروش", "مصارف",
                "فهرست‌ها", "فهرست ها", "موجودی", "باقی‌مانده",
                "باقی مانده", "قرض", "مجموع", "total");
            bool change = HasAny(text,
                "اصلاح", "درست کن", "تغییر", "اضافه", "حذف",
                "پاک کن", "به‌روز", "به روز", "تکمیل", "مرتب",
                "fix", "change", "add", "remove", "delete",
                "update", "correct", "complete");
            if (!artifact || !change) return false;
            var recent = recentUserTexts
                .Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            for (int i = recent.Count - 1, scanned = 0;
                 i >= 0 && scanned < 6; i--, scanned++)
            {
                string prior = Norm(recent[i]);
                if (HasAny(prior, "دیتابیس", "database") ||
                    Agent.Database.AfghanIntent.Detect(recent[i])
                        .IsKnownDomain)
                    return true;
            }
            return false;
        }

        /// <summary>Resolve the code build for a database request.
        /// Deterministic-first (rescue=false) still yields to the model
        /// for custom-detail / over-long requests so their columns are
        /// honoured; rescue=true (model already failed: text-only,
        /// finish_length, malformed tool, provider error, no model)
        /// always resolves something buildable — template, novel
        /// compose, or the generic customer/product/sale/payment/
        /// expense database — instead of dead-ending the user.</summary>
        public static bool TryResolveBuild(string currentText,
            IEnumerable<string> recentUserTexts, bool persian,
            bool rescue, out DeterministicBuild build,
            out string rejection)
        {
            build = null; rejection = "not_database_build";
            if (!IsDatabaseBuildRequest(currentText, recentUserTexts))
                return false;
            var recent = recentUserTexts == null
                ? new List<string>()
                : recentUserTexts.Where(t => !string.IsNullOrWhiteSpace(t))
                    .ToList();
            string template, source, guard;
            bool guarded = TryResolveGuarded(currentText, recent,
                out template, out source, out guard);
            if (guarded)
            {
                var args = new JObject { ["template"] = template };
                if (persian) args["language"] = "fa";
                build = new DeterministicBuild
                {
                    Args = args, Kind = "template", Template = template,
                    Source = source,
                    DomainFa = Agent.Database.AfghanIntent
                        .Detect(currentText).DomainFa
                };
                rejection = "none";
                return true;
            }
            if (!rescue && (guard == "custom_detail" ||
                            guard == "too_long"))
            {
                rejection = guard;
                return false;
            }
            // Novel / known-no-template domain: compose from primitives
            // selected deterministically from the user's words (current
            // first, then the recent domain turn). No known-domain
            // gate: library/workshop-style domains are not in the
            // template intent table, and requiring IsKnownDomain
            // here dropped them into the generic shop compose —
            // templates must be hints, never a cage (Ali 2026-12-29).
            string domainText = currentText;
            var detected = Agent.Database.AfghanIntent.Detect(currentText);
            string domainSource = "current";
            if (!Agent.Database.CompositionPrimitives
                    .IsNovelDomain(domainText))
            {
                for (int i = recent.Count - 1, scanned = 0;
                     i >= 0 && scanned < 6; i--, scanned++)
                {
                    if (Agent.Database.CompositionPrimitives
                            .IsNovelDomain(recent[i]) ||
                        Agent.Database.AfghanIntent.Detect(recent[i])
                            .IsKnownDomain)
                    {
                        detected = Agent.Database.AfghanIntent
                            .Detect(recent[i]);
                        domainText = recent[i];
                        domainSource = "history";
                        break;
                    }
                }
            }
            if (Agent.Database.CompositionPrimitives.IsNovelDomain(domainText))
            {
                var ids = Agent.Database.CompositionPrimitives
                    .Select(domainText).Select(p => p.Id).ToArray();
                if (ids.Length >= 2)
                {
                    string title = persian
                        ? "دیتابیس " + (detected.DomainFa ?? "")
                        : "Database";
                    build = new DeterministicBuild
                    {
                        Args = new JObject
                        {
                            ["spec"] = Agent.Database.CompositionPrimitives
                                .ComposeSpecJson(title.Trim(),
                                    persian ? "fa" : "en", ids)
                        },
                        Kind = "compose", ComposeIds = ids,
                        Source = domainSource, DomainFa = detected.DomainFa
                    };
                    rejection = "none";
                    return true;
                }
            }
            // Specific but unknown domain (beekeeping, boat repair,
            // ...): composing the generic shop core would build the
            // WRONG database and call it done — hallucination, not
            // help. Yield to the model, whose validated spec drives
            // composition from primitives; in rescue the honest
            // failure surfaces instead of a predetermined template.
            // The generic compose below is only for a truly
            // unspecified request ("دیتابیس بساز") or a known domain
            // whose custom detail the model could not honour.
            if (!detected.IsKnownDomain &&
                HasSpecificDomainWords(domainText))
            {
                rejection = "unknown_domain_spec";
                return false;
            }
            // Generic database: the Afghan shop core (customers,
            // products, sales with قرض balance, payments, expenses)
            // composed from primitives — a real, verified database
            // the user can rename/extend, never an empty dead end.
            var genericIds = new[]
                { "customer", "product", "sale", "payment", "expense" };
            build = new DeterministicBuild
            {
                Args = new JObject
                {
                    ["spec"] = Agent.Database.CompositionPrimitives
                        .ComposeSpecJson(persian ? "دیتابیس" : "Database",
                            persian ? "fa" : "en", genericIds)
                },
                Kind = "generic", ComposeIds = genericIds,
                Source = "generic", DomainFa = detected.DomainFa
            };
            rejection = "none";
            return true;
        }

        /// <summary>Template from the current turn, else the most recent
        /// user turns. Ali often names the domain once («برای دکانم…»),
        /// is told to switch mode, then only says «حالا بساز» — resolving
        /// from the current turn alone found no template and the rescue
        /// never fired, so load_skill was followed by nothing.</summary>
        public static string ResolveTemplate(string currentText,
            IEnumerable<string> recentUserTexts, out string source)
        {
            source = "current";
            var detected = Agent.Database.AfghanIntent.Detect(currentText);
            string template = detected.Template ?? detected.FallbackTemplate;
            if (!string.IsNullOrWhiteSpace(template)) return template;
            if (recentUserTexts == null) { source = "none"; return null; }
            var recent = recentUserTexts
                .Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            // Most recent first, bounded: stale domains must not hijack
            // a new unrelated request.
            for (int i = recent.Count - 1, scanned = 0;
                 i >= 0 && scanned < 6; i--, scanned++)
            {
                detected = Agent.Database.AfghanIntent.Detect(recent[i]);
                template = detected.Template ?? detected.FallbackTemplate;
                if (!string.IsNullOrWhiteSpace(template))
                {
                    source = "history";
                    return template;
                }
            }
            source = "none";
            return null;
        }

        private static readonly string[] CustomDetailMarkers = {
            "ستون", "فیلد", "عنوانش",
            "تغییر بده", "اضافه کن به", "بدون نمونه", "نمونه نداشته",
            "فقط", "نامش", "column", "field",
            "custom", "modify", "change the",
            // Compose from primitives, not template bypass: an
            // extra section / inclusion the template does not
            // know must reach the model spec (rescue still builds
            // the template if the model fails).
            "بخش", "علاوه", "همراه با", "در کنار", "اضافه بر",
            "شامل", "نیز داشته", "هم داشته",
            "additional", "extra section", "also include",
            "including", "plus a", "with a section" };

        public static bool HasCustomDetail(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string lower = text.Replace('ي', 'ی').Replace('ك', 'ک')
                .ToLowerInvariant();
            if (CustomDetailMarkers.Any(c => lower.Contains(c)))
                return true;
            // A colon list, quoted names, or explicit numbers
            // (capacity/year/counts) are detail a fixed template
            // would silently drop.
            if (lower.IndexOf(':') >= 0 ||
                lower.IndexOf('：') >= 0 ||
                lower.IndexOf('«') >= 0)
                return true;
            foreach (char c in lower)
                if ((c >= '0' && c <= '9') ||
                    (c >= '۰' && c <= '۹'))
                    return true;
            return false;
        }

        private static readonly HashSet<string> GenericBuildWords =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "دیتابیس", "دیتا", "بیس", "بساز", "ساخته", "شود", "ایجاد",
                "کن", "درست", "آماده", "سیستم", "جدول", "لیست", "ثبت",
                "یک", "برایم", "برای", "من", "کامل", "خوب", "جدید",
                "لطفا", "لطفاً", "میخواهم", "می", "خواهم", "لازم", "دارم",
                "حالا", "ادامه", "بده", "هم", "را", "در", "با", "و",
                "database", "data", "base", "build", "create",
                "generate", "construct", "make", "me", "a", "an",
                "the", "for", "my", "please", "complete", "full",
                "new", "good", "system", "table", "register",
                "records", "i", "need", "want", "now", "it"
            };

        /// <summary>True when the request names something specific
        /// beyond generic build words ("build a database for
        /// beekeeping" vs "build a database"). Deterministic and
        /// conservative: one remaining content word is specific.</summary>
        public static bool HasSpecificDomainWords(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string norm = text.Replace('ي', 'ی').Replace('ك', 'ک')
                .Replace('\u200c', ' ').ToLowerInvariant();
            foreach (string raw in norm.Split(
                new[] { ' ', '\t', '\r', '\n', '،', ',', '؛', ';',
                        '.', '؟', '?', '!', ':', '«', '»', '"', '\'' },
                StringSplitOptions.RemoveEmptyEntries))
            {
                string word = raw.Trim();
                if (word.Length >= 3 &&
                    !GenericBuildWords.Contains(word))
                    return true;
            }
            return false;
        }

        /// <summary>Terminal deterministic outcome: success, explicit
        /// user cancel, or a build that may have applied something.
        /// A WriteNotStarted failure applied nothing, so the caller
        /// must fall through (model attempt / original provider error)
        /// instead of masking it with a terminal failure message.</summary>
        public static bool IsTerminal(ToolResult result)
        {
            return result != null && (result.Success ||
                result.WriteCancelledByUser || !result.WriteNotStarted);
        }

        /// <summary>Guarded template resolution shared by
        /// deterministic-first AND every rescue path: history-sourced
        /// templates need a continuation marker, and custom-detail /
        /// over-long detail in the current turn or in the
        /// detail-bearing history turns rejects the generic build
        /// (the model must handle it; rescue must never silently
        /// drop custom columns or hijack an unrelated request).</summary>
        public static bool TryResolveGuarded(string currentText,
            IEnumerable<string> recentUserTexts,
            out string template, out string source, out string rejection)
        {
            template = null; source = "none"; rejection = "no_template";
            var recent = recentUserTexts == null
                ? new List<string>()
                : recentUserTexts.Where(t => !string.IsNullOrWhiteSpace(t))
                    .ToList();
            var detected = Agent.Database.AfghanIntent.Detect(currentText);
            template = detected.Template ?? detected.FallbackTemplate;
            int historyIndex = -1;
            if (!string.IsNullOrWhiteSpace(template))
            {
                source = "current";
            }
            else
            {
                template = null;
                for (int i = recent.Count - 1, scanned = 0;
                     i >= 0 && scanned < 6; i--, scanned++)
                {
                    detected = Agent.Database.AfghanIntent.Detect(recent[i]);
                    string found = detected.Template ??
                        detected.FallbackTemplate;
                    if (!string.IsNullOrWhiteSpace(found))
                    {
                        template = found; source = "history";
                        historyIndex = i;
                        break;
                    }
                }
                if (template == null) return false;
                if (!IsContinuationBuild(currentText, recent) &&
                    !IsDatabaseBuildRequest(currentText, recent))
                {
                    rejection = "history_not_continuation";
                    return false;
                }
            }
            var detailTexts = new List<string> { currentText ?? "" };
            if (historyIndex >= 0)
                for (int i = historyIndex; i < recent.Count; i++)
                    detailTexts.Add(recent[i]);
            foreach (string detail in detailTexts)
            {
                if (detail != null && detail.Length > 500)
                {
                    rejection = "too_long"; return false;
                }
                if (HasCustomDetail(detail))
                {
                    rejection = "custom_detail"; return false;
                }
            }
            rejection = "none";
            return true;
        }

        /// <summary>Clear simple known-template request: build
        /// deterministically FIRST (inline confirmation), without
        /// waiting on a slow free model, load_skill loop or provider
        /// timeout. Detailed/custom requests still go to the model.</summary>
        public static bool ShouldBuildFirst(string currentText,
            IEnumerable<string> recentUserTexts)
        {
            // Template, novel compose or generic: a clear database
            // request builds first; custom-detail/too-long yields
            // to the model (rescue still builds on model failure).
            DeterministicBuild build; string rejection;
            bool persian = currentText != null &&
                currentText.Any(c => c >= '\u0600' && c <= '\u06FF');
            return TryResolveBuild(currentText, recentUserTexts,
                persian, false, out build, out rejection);
        }

        /// <summary>Continuation follow-ups («حالا بساز», «ادامه بده»,
        /// "build it") inherit mutation intent from a recent known-
        /// template user turn.</summary>
        public static bool IsContinuationBuild(string currentText,
            IEnumerable<string> recentUserTexts)
        {
            if (string.IsNullOrWhiteSpace(currentText)) return false;
            string text = " " + currentText.Replace('ي', 'ی')
                .Replace('ك', 'ک').ToLowerInvariant() + " ";
            string[] markers = {
                "حالا بساز", "بساز", "ادامه بده", "ادامه", "بزن بریم",
                "build it", "build now", "continue", "go ahead", "do it" };
            bool continuation = markers.Any(m =>
                text.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0);
            if (!continuation) return false;
            string source;
            return ResolveTemplate(null, recentUserTexts, out source) != null;
        }
    }

    /// <summary>One deterministic known-intent route: exact tool +
    /// arguments resolved from the user's own words, no model wait.
    /// Section is the native Ribbon section the action belongs to, so
    /// internal history / repair turns can name where OMNIX went.</summary>
    public sealed class RoutedIntent
    {
        public string Tool;
        public string ArgumentsJson;
        public string Section;
        public string LabelEn;
        public string LabelFa;
    }

    /// <summary>
    /// Model alignment, deterministic side: when the user's words fully
    /// specify a known action (write this value in B2, bold A1:B2, sum
    /// A1:A10 into A11, add a slide titled X), OMNIX routes straight to
    /// the exact section/tool and executes through the same governed
    /// write path (mode, confirmation, plan, postconditions) instead of
    /// waiting on a slow model that may list capabilities, answer with
    /// text, or truncate. Anything ambiguous, custom, long, a question,
    /// or negated returns null and the model path handles it. Pure
    /// logic, unit-tested; never invents a target or value.
    /// </summary>
    public static class IntentRouter
    {
        private const string Cell = @"\$?[A-Za-z]{1,3}\$?[0-9]{1,7}";
        private const string Range = Cell + @"(?::" + Cell + @")?";
        private const string Quoted = @"[«""“']([^»""”'\r\n]{1,300})[»""”']";

        private static string Norm(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (char c in text.Trim())
            {
                // Persian/Arabic digits in addresses (B۲) -> Latin.
                if (c >= '۰' && c <= '۹') sb.Append((char)('0' + c - '۰'));
                else if (c >= '٠' && c <= '٩') sb.Append((char)('0' + c - '٠'));
                else if (c == 'ي') sb.Append('ی');
                else if (c == 'ك') sb.Append('ک');
                else if (c == '‌') sb.Append(' ');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool Reject(string t)
        {
            if (t.Length == 0 || t.Length > 240) return true;
            string lower = t.ToLowerInvariant();
            string[] bad =
            {
                "?", "؟", "چطور", "چگونه", "چیست", "چرا", "توضیح",
                "how do", "how to", "how can", "what is", "explain",
                "do not", "don't", "dont ", "never ", "not add",
                "not insert", "not create", "not write", "not delete",
                "نساز", "ننویس", "اضافه نکن",
                "حذف نکن", "تغییر نده", "هیچ تغییری", "فقط بررسی",
                "فقط بخوان", "read only", "review only"
            };
            return bad.Any(b => lower.IndexOf(b,
                StringComparison.Ordinal) >= 0);
        }

        private static string CleanAddress(string address)
        {
            return (address ?? "").Replace("$", "").Replace(" ", "")
                .ToUpperInvariant();
        }

        private static RoutedIntent Route(string tool, JObject args,
            string section, string labelEn, string labelFa)
        {
            return new RoutedIntent
            {
                Tool = tool,
                ArgumentsJson = args.ToString(Formatting.None),
                Section = section,
                LabelEn = labelEn,
                LabelFa = labelFa
            };
        }

        public static RoutedIntent TryRoute(string host, string text,
            string activeSheet, string selectionAddress, int currentSlide)
        {
            string t = Norm(text);
            if (Reject(t)) return null;
            // Norm is length-preserving, so match indices map back to
            // the trimmed original: quoted captures slice the ORIGINAL
            // text, keeping ZWNJ (می‌شود) that Norm turned into a
            // space for matching.
            string original = (text ?? "").Trim();
            string h = (host ?? "").Trim();
            if (string.Equals(h, "Excel", StringComparison.OrdinalIgnoreCase))
                return ExcelRoute(t, original, activeSheet);
            if (string.Equals(h, "PowerPoint",
                    StringComparison.OrdinalIgnoreCase))
                return PowerPointRoute(t, original, currentSlide);
            return null;
        }

        private static string OriginalSlice(string original,
            System.Text.RegularExpressions.Group group)
        {
            if (original == null || group.Index + group.Length >
                    original.Length)
                return group.Value;
            return original.Substring(group.Index, group.Length);
        }

        private static RoutedIntent ExcelRoute(string t, string original, string sheet)
        {
            if (string.IsNullOrWhiteSpace(sheet)) return null;
            var rx = System.Text.RegularExpressions.RegexOptions.IgnoreCase;

            // Sum / average of an explicit range into an explicit cell:
            // "write the sum of A1:A10 in A11" / «مجموع A1:A10 را در A11 بنویس»
            var m = OMNIX.Core.Util.RegexGuard.Match(t,
                @"(?:sum|total|مجموع|جمع)\s+(?:of\s+)?(" + Range + @")\s+" +
                @"(?:را\s+)?(?:in|into|to|در|داخل)\s+(?:cell\s+|سلول\s+)?(" +
                Cell + @")", rx);
            string fn = "SUM";
            if (!m.Success)
            {
                m = OMNIX.Core.Util.RegexGuard.Match(t,
                    @"(?:average|mean|میانگین|اوسط)\s+(?:of\s+)?(" + Range +
                    @")\s+(?:را\s+)?(?:in|into|to|در|داخل)\s+" +
                    @"(?:cell\s+|سلول\s+)?(" + Cell + @")", rx);
                fn = "AVERAGE";
            }
            if (m.Success)
            {
                string formula = "=" + fn + "(" +
                    CleanAddress(m.Groups[1].Value) + ")";
                return Route(ToolNames.InsertFormula,
                    new JObject
                    {
                        ["sheet"] = sheet,
                        ["address"] = CleanAddress(m.Groups[2].Value),
                        ["formula"] = formula
                    },
                    "Formulas",
                    "Formula " + formula + " in " +
                        CleanAddress(m.Groups[2].Value),
                    "فرمول " + formula + " در " +
                        CleanAddress(m.Groups[2].Value));
            }

            // Write a quoted literal (or =formula) into an explicit cell.
            string value = null, address = null;
            bool numericLiteral = false;
            m = OMNIX.Core.Util.RegexGuard.Match(t,
                @"(?:write|put|enter|type)\s+" + Quoted +
                @"\s+(?:in|into|to)\s+(?:cell\s+)?(" + Cell + @")", rx);
            if (m.Success)
            { value = OriginalSlice(original, m.Groups[1]); address = m.Groups[2].Value; }
            if (value == null)
            {
                m = OMNIX.Core.Util.RegexGuard.Match(t,
                    @"در\s+(?:سلول\s+)?(" + Cell + @")\s+" + Quoted +
                    @"\s+بنویس", rx);
                if (m.Success)
                { address = m.Groups[1].Value; value = OriginalSlice(original, m.Groups[2]); }
            }
            if (value == null)
            {
                m = OMNIX.Core.Util.RegexGuard.Match(t,
                    @"در\s+(?:سلول\s+)?(" + Cell + @")\s+بنویس\s*:?\s*" +
                    Quoted, rx);
                if (m.Success)
                { address = m.Groups[1].Value; value = OriginalSlice(original, m.Groups[2]); }
            }
            if (value == null)
            {
                // Bare number: "write 42 in B2" / «در B2 بنویس 42»
                m = OMNIX.Core.Util.RegexGuard.Match(t,
                    @"(?:write|put|enter)\s+(-?[0-9]+(?:\.[0-9]+)?)\s+" +
                    @"(?:in|into|to)\s+(?:cell\s+)?(" + Cell + @")", rx);
                if (m.Success)
                {
                    value = m.Groups[1].Value;
                    address = m.Groups[2].Value;
                    numericLiteral = true;
                }
            }
            if (value != null && address != null)
            {
                string cell = CleanAddress(address);
                if (value.TrimStart().StartsWith("=",
                        StringComparison.Ordinal))
                    return Route(ToolNames.InsertFormula,
                        new JObject
                        {
                            ["sheet"] = sheet, ["address"] = cell,
                            ["formula"] = value.Trim()
                        },
                        "Formulas",
                        "Formula " + value.Trim() + " in " + cell,
                        "فرمول " + value.Trim() + " در " + cell);
                double number;
                // Quoted numbers stay literal text ("0042"); only an
                // unquoted numeric literal becomes a real number.
                JToken cellValue =
                    numericLiteral &&
                    double.TryParse(value,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out number) &&
                    OMNIX.Core.Util.RegexGuard.IsMatch(value,
                        @"^-?[0-9]+(\.[0-9]+)?$")
                        ? (JToken)new JValue(number)
                        : new JValue(value);
                return Route(ToolNames.WriteToCell,
                    new JObject
                    {
                        ["sheet"] = sheet, ["address"] = cell,
                        ["value"] = cellValue
                    },
                    "Home",
                    "Write " + cell + " on " + sheet,
                    "نوشتن در " + cell + " شیت " + sheet);
            }

            // Bold / italic / highlight / autofit an explicit range.
            string[][] formats =
            {
                new[] { "bold", "بولد", "پررنگ" },
                new[] { "italic", "ایتالیک", "کج" },
                new[] { "highlight", "هایلایت", "برجسته" },
                new[] { "autofit", "خودکار" }
            };
            for (int i = 0; i < formats.Length; i++)
            {
                string words = string.Join("|", formats[i]);
                m = OMNIX.Core.Util.RegexGuard.Match(t,
                    @"(?:" + words + @")\s+(?:range\s+)?(" + Range + @")",
                    rx);
                if (!m.Success)
                    m = OMNIX.Core.Util.RegexGuard.Match(t,
                        @"(" + Range + @")\s+(?:را\s+)?(?:" + words +
                        @")(?:\s+کن)?", rx);
                if (!m.Success) continue;
                string range = CleanAddress(m.Groups[1].Value);
                if (i == 2)
                    return Route(ToolNames.HighlightRange,
                        new JObject
                        {
                            ["sheet"] = sheet, ["address"] = range
                        },
                        "Home", "Highlight " + range,
                        "هایلایت " + range);
                var args = new JObject
                {
                    ["sheet"] = sheet, ["address"] = range
                };
                if (i == 0) args["bold"] = true;
                else if (i == 1) args["italic"] = true;
                else { args["autofitColumns"] = true; args["autofitRows"] = true; }
                return Route(ToolNames.FormatRange, args, "Home",
                    formats[i][0] + " " + range,
                    formats[i][1] + " " + range);
            }
            return null;
        }

        private static RoutedIntent PowerPointRoute(string t,
            string original, int currentSlide)
        {
            var rx = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            var m = OMNIX.Core.Util.RegexGuard.Match(t,
                @"(?:add|insert|create|make)\s+(?:a\s+)?(?:new\s+)?slide\s+" +
                @"(?:titled|with\s+(?:the\s+)?title)\s+" + Quoted, rx);
            if (!m.Success)
                m = OMNIX.Core.Util.RegexGuard.Match(t,
                    @"(?:یک\s+)?اسلاید\s+(?:جدید\s+)?(?:اضافه کن|بساز|ایجاد کن)" +
                    @"\s+با\s+عنوان\s+" + Quoted, rx);
            if (!m.Success)
                m = OMNIX.Core.Util.RegexGuard.Match(t,
                    @"(?:یک\s+)?اسلاید\s+با\s+عنوان\s+" + Quoted +
                    @"\s+(?:اضافه کن|بساز|ایجاد کن)", rx);
            if (m.Success)
            {
                string title = OriginalSlice(original, m.Groups[1]);
                var args = new JObject { ["title"] = title };
                // Exact insertion index: after the current slide when
                // known (plan coverage requires it), else append = 1
                // only when the deck position is truly unknown is wrong,
                // so omit and let the model path handle it.
                if (currentSlide < 1) return null;
                args["index"] = currentSlide + 1;
                return Route(ToolNames.InsertSlide, args, "Home",
                    "New slide \"" + title + "\"",
                    "اسلاید جدید «" + title + "»");
            }
            m = OMNIX.Core.Util.RegexGuard.Match(t,
                @"(?:add\s+)?speaker\s+notes?\s+(?:to|for)\s+slide\s+" +
                @"([0-9]{1,4})\s*:\s*" + Quoted, rx);
            if (!m.Success)
                m = OMNIX.Core.Util.RegexGuard.Match(t,
                    @"یادداشت\s+سخنران\s+اسلاید\s+([0-9]{1,4})\s*:\s*" +
                    Quoted, rx);
            if (m.Success)
            {
                int slide;
                if (!int.TryParse(m.Groups[1].Value, out slide) ||
                    slide < 1)
                    return null;
                return Route(ToolNames.AddSpeakerNotes,
                    new JObject
                    {
                        ["slide"] = slide,
                        ["notes"] = OriginalSlice(original, m.Groups[2])
                    },
                    "View", "Speaker notes on slide " + slide,
                    "یادداشت سخنران اسلاید " + slide);
            }
            return null;
        }

        /// <summary>Exact native section + discovery query for a known
        /// intent family, so a repair/directive turn names where to go
        /// and what to execute instead of generic "use a tool" prose
        /// (the model then lists capabilities for 20+ rounds).</summary>
        public static string SectionHint(string host, string text)
        {
            string t = Norm(text).ToLowerInvariant();
            if (t.Length == 0) return null;
            // keyword(s) -> tab | capability query | exact next step
            string[][] map =
            {
                new[] { "chart|نمودار|گراف", "Insert", "chart" },
                new[] { "pivot|پیوت|محوری", "Insert", "pivot" },
                new[] { "sort|مرتب", "Data", "sort" },
                new[] { "filter|فیلتر", "Data", "filter" },
                new[] { "validation|اعتبارسنجی|لیست کشویی", "Data", "validation" },
                new[] { "conditional|شرطی", "Home", "conditional" },
                new[] { "freeze|ثابت کن|پنجره ثابت", "View", "freeze" },
                new[] { "print|چاپ|پرینت", "Page Layout", "print" },
                new[] { "formula|فرمول|فورمول", "Formulas", "formula" },
                new[] { "table|جدول", "Insert", "table" },
                new[] { "picture|image|عکس|تصویر", "Insert", "picture" },
                new[] { "hyperlink|لینک", "Insert", "hyperlink" },
                new[] { "comment|note|یادداشت|کامنت", "Review", "comment" },
                new[] { "track changes|ردیابی تغییرات", "Review", "review.track_changes" },
                new[] { "transition|گذار اسلاید", "Transitions", "transition" },
                new[] { "animation|انیمیشن", "Animations", "animation" },
                new[] { "header|footer|سربرگ|پابرگ", "Insert", "header" },
                new[] { "database|دیتابیس", "OMNIX database", "build_database" },
                new[] { "slide|اسلاید", "Home", "slide" },
                new[] { "heading|عنوان بندی|فهرست مطالب", "References", "heading" }
            };
            foreach (string[] row in map)
                foreach (string keyword in row[0].Split('|'))
                    if (t.IndexOf(keyword, StringComparison.Ordinal) >= 0)
                        return "Section: " + row[1] +
                            " tab. Exact capability query: '" + row[2] +
                            "' (list_office_capabilities {query:'" +
                            row[2] + "'} once, then execute_office_capability" +
                            " with the exact id; or the documented tool for" +
                            " this section). Do not list other sections.";
            return null;
        }
    }

    /// <summary>
    /// Mutation intent from the user's own words. Dari imperatives
    /// Ali actually uses (چارت بزن، رنگش کن، بولد کن...) must count:
    /// missing them accepted a text-only answer as final with zero
    /// writes. Explicit read-only / explain-only wording and pure
    /// how/what questions stay non-mutation.
    /// </summary>
    public static class MutationIntentDetector
    {
        private static readonly string[] NegativeMarkers =
        {
            "do not make any changes", "don't make any changes", "do not modify anything",
            "don't modify anything", "read only", "review only", "inspect only",
            "هیچ تغییری نده", "هیچ چیزی را تغییر نده", "فقط بررسی کن", "فقط بخوان",
            "فقط تحلیل کن", "فقط توضیح بده", "فقط بگو", "دست نزن", "هیچ کاری نکن",
            "چارت نزن", "نمودار نزن", "رنگ نکن", "نساز", "چیزی نساز"
        };

        private static readonly string[] MutationMarkers =
        {
            " create ", " build ", " make ", " add ", " insert ", " write ", " edit ", " update ",
            " change ", " delete ", " remove ", " format ", " rename ", " sort ", " filter ",
            " merge ", " generate ", " construct ", " fill ", " populate ", " chart ",
            " color ", " colour ", " highlight ", " bold ", " paint ", " shade ",
            " resize ", " move ", " copy ", " paste ", " print ", " protect ",
            " freeze ", " pivot ", " underline ", " italic ",
            "بساز", "ساخته", "ایجاد کن", "ایجاد شود", "اضافه کن", "وارد کن", "بنویس",
            "ویرایش کن", "تغییر بده", "تغییر کن", "حذف کن", "فرمت کن", "مرتب کن",
            "نام گذاری", "پر کن", "فورمول", "فرمول", "شیت بساز", "جدول بساز",
            "دیتابیس بساز", "گزارش بساز", "دیتابیس", "database", "میخواهم", "می خواهم",
            "لازم دارم", "i need", "i want",
            // Dari imperatives from real requests (log replay).
            "چارت بزن", "چارت بساز", "چارت اضافه", "نمودار بزن", "نمودار بساز",
            "نمودار اضافه", "رنگش کن", "رنگ کن", "رنگ بزن", "رنگی کن",
            "بولد کن", "هایلایت کن", "پاک کن", "کپی کن", "منتقل کن",
            "جابه جا کن", "جابجا کن", "فیلتر کن", "چاپ کن", "قفل کن",
            "محافظت کن", "بزرگ کن", "کوچک کن", "پهن کن", "عنوان بزن",
            "سربرگ بزن", "اسلاید اضافه", "اسلاید بساز", "یادداشت اضافه",
            "فرمول بزن", "جمع بزن", "جمعش کن", "حسابش کن", "درستش کن",
            "اصلاح کن", "تکمیل کن", "آماده کن", "ترتیب کن", "جدا کن",
            "یکجا کن", "ادغام کن", "تبدیل کن", "ذخیره کن", "ارسال کن"
        };

        private static readonly string[] QuestionPrefixes =
        {
            "how ", "what ", "why ", "when ", "where ", "which ",
            "explain ", "describe ", "چطور", "چگونه", "چیست", "چرا",
            "توضیح بده که", "بگو که"
        };

        public static bool IsLikelyMutation(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            // Normalize Arabic-script variants and ZWNJ so markers
            // match however the keyboard/voice input spelled them.
            string normalized = " " + text
                .Replace('ي', 'ی').Replace('ك', 'ک').Replace('ى', 'ی')
                .Replace('\u200c', ' ')
                .ToLowerInvariant() + " ";

            foreach (string marker in NegativeMarkers)
                if (normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;

            // A pure how/what question mentioning an action is not
            // an order to perform it ("how do I make a chart?").
            // "Can you make...?" / «می توانی چارت بزنی؟» stays a
            // mutation request: it matches no question prefix here.
            string trimmed = normalized.Trim();
            if (trimmed.EndsWith("?", StringComparison.Ordinal) ||
                trimmed.EndsWith("؟", StringComparison.Ordinal))
                foreach (string prefix in QuestionPrefixes)
                    if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return false;

            foreach (string marker in MutationMarkers)
                if (normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

            return false;
        }
    }

    /// <summary>
    /// Derives the native postcondition for a plan step whose model
    /// checks were missing/invalid, from the step's OWN arguments
    /// (including nested execute_office_capability args). The old
    /// fallback invented Sheet1!A1, so a write to another sheet was
    /// verified against the wrong place and could pass or fail
    /// spuriously. Returns null when no exact target is derivable:
    /// the caller then rejects with an exact repair instruction
    /// instead of guessing a sheet.
    /// </summary>
    public static class PlanCheckSynthesis
    {
        private static readonly string[] SheetKeys =
            { "sheet", "sheetName", "targetSheet", "worksheet", "sheet_name" };
        private static readonly string[] AddressKeys =
            { "address", "range", "cell", "targetAddress", "startCell", "anchor" };

        private static string FindString(JToken token, string[] keys, int depth)
        {
            var obj = token as JObject;
            if (obj == null || depth > 4) return null;
            foreach (string key in keys)
            {
                var value = obj[key];
                if (value != null && value.Type == JTokenType.String &&
                    !string.IsNullOrWhiteSpace((string)value))
                    return ((string)value).Trim();
            }
            foreach (var prop in obj.Properties())
            {
                string found = FindString(prop.Value, keys, depth + 1);
                if (found != null) return found;
            }
            return null;
        }

        private static JToken FindToken(JObject args, string key)
        {
            if (args == null) return null;
            if (args[key] != null) return args[key];
            var nested = args["args"] as JObject;
            return nested == null ? null : nested[key];
        }

        public static JObject DeriveExcelCheck(string tool, JObject args)
        {
            if (args == null) return null;
            string sheet = FindString(args, SheetKeys, 0);
            string address = FindString(args, AddressKeys, 0);
            // "Data!B2" style address carries its own sheet.
            if (address != null && address.IndexOf('!') > 0)
            {
                string[] parts = address.Split(new[] { '!' }, 2);
                if (sheet == null)
                    sheet = parts[0].Trim().Trim('\'');
                address = parts[1].Trim();
            }
            if (string.IsNullOrWhiteSpace(sheet)) return null;
            if (string.IsNullOrWhiteSpace(address)) address = "A1";
            string name = ToolNames.Normalize(tool);
            if (name == ToolNames.WriteToCell)
            {
                var value = FindToken(args, "value");
                if (value != null && value.Type != JTokenType.Object &&
                    value.Type != JTokenType.Array)
                    return new JObject
                    {
                        ["kind"] = "cell_value",
                        ["sheet"] = sheet,
                        ["address"] = address,
                        ["value"] = value.DeepClone()
                    };
            }
            if (name == ToolNames.FormatRange ||
                name == ToolNames.HighlightRange)
            {
                var bold = FindToken(args, "bold");
                if (bold != null && bold.Type == JTokenType.Boolean)
                    return new JObject
                    {
                        ["kind"] = "format",
                        ["sheet"] = sheet,
                        ["address"] = address,
                        ["bold"] = (bool)bold
                    };
            }
            if (name == ToolNames.CreateDataTable)
            {
                var headers = FindToken(args, "headers") as JArray;
                var check = new JObject
                {
                    ["kind"] = headers != null && headers.Count > 0
                        ? "table" : "no_errors",
                    ["sheet"] = sheet,
                    ["address"] = address
                };
                if (headers != null && headers.Count > 0)
                    check["headers"] = headers.DeepClone();
                return check;
            }
            return new JObject
            {
                ["kind"] = "no_errors",
                ["sheet"] = sheet,
                ["address"] = address
            };
        }
    }

    public enum AlignmentDecision
    {
        Allow,
        AllowWithDirective,
        InterceptGuide,
        Exhausted
    }

    /// <summary>
    /// Bounds discovery/skill loops that burned whole requests in real
    /// Excel (capabilities listed 23x, load_skill then nothing, 165s
    /// zero writes): the duplicate-call breaker only sees identical
    /// arguments, so varying offset/query evaded it forever. For a
    /// mutation request, at most 2 discovery calls and 1 skill load
    /// execute freely (2nd discovery / repeat skill carries an exact
    /// execute-now directive); further attempts are intercepted before
    /// execution with a guided turn naming the section/next action
    /// (max 2), then the request ends honestly instead of looping.
    /// Verified write progress resets the budget, so legitimate
    /// multi-step work that keeps writing is never throttled.
    /// Non-mutation questions may list capabilities freely.
    /// </summary>
    public sealed class AlignmentLoopGuard
    {
        public const int MaxDiscoveryExecutions = 2;
        public const int MaxGuidedTurns = 2;
        // No-progress budget for every other read tool: varying
        // query/offset/section evaded the identical-fingerprint
        // duplicate breaker, so reads are counted per tool and in
        // total since the last verified write, whatever their args.
        public const int MaxSameReadToolCalls = 6;
        public const int MaxReadsWithoutWrite = 10;
        private int _discovery;
        private int _skillLoads;
        private int _guided;
        private int _readsWithoutWrite;
        private readonly Dictionary<string, int> _perTool =
            new Dictionary<string, int>(StringComparer.Ordinal);

        public int DiscoveryCount { get { return _discovery; } }
        public int SkillLoadCount { get { return _skillLoads; } }
        public int GuidedCount { get { return _guided; } }
        public int ReadsWithoutWrite { get { return _readsWithoutWrite; } }
        public int CountFor(string toolName)
        {
            int n;
            return _perTool.TryGetValue(
                ToolNames.Normalize(toolName), out n) ? n : 0;
        }

        public static bool IsDiscoveryTool(string name)
        {
            string tool = ToolNames.Normalize(name);
            return tool == ToolNames.ListOfficeCapabilities ||
                   tool == ToolNames.ListOmnixTools ||
                   tool == ToolNames.ShowOfficeTool ||
                   tool == ToolNames.SearchOfficeReference;
        }

        public AlignmentDecision Note(string toolName,
            bool mutationRequested)
        {
            if (!mutationRequested) return AlignmentDecision.Allow;
            string tool = ToolNames.Normalize(toolName);
            // Writes and plan submit/verify are progress, not loops:
            // an accepted plan is executed by OMNIX itself and its
            // verified writes refill the budget via NoteWriteProgress.
            if (ToolNames.IsWriteTool(tool) ||
                tool == ToolNames.SubmitExecutionPlan ||
                tool == ToolNames.VerifyExecutionPlan)
                return AlignmentDecision.Allow;
            _readsWithoutWrite++;
            int sameTool;
            _perTool.TryGetValue(tool, out sameTool);
            _perTool[tool] = sameTool + 1;
            bool over;
            if (IsDiscoveryTool(tool))
            {
                _discovery++;
                if (_discovery < MaxDiscoveryExecutions)
                    return AlignmentDecision.Allow;
                if (_discovery == MaxDiscoveryExecutions)
                    return AlignmentDecision.AllowWithDirective;
                over = true;
            }
            else if (tool == ToolNames.LoadSkill)
            {
                _skillLoads++;
                if (_skillLoads == 1) return AlignmentDecision.Allow;
                if (_skillLoads == 2)
                    return AlignmentDecision.AllowWithDirective;
                over = true;
            }
            else if (_perTool[tool] > MaxSameReadToolCalls ||
                     _readsWithoutWrite > MaxReadsWithoutWrite)
                over = true;
            else if (_perTool[tool] == MaxSameReadToolCalls ||
                     _readsWithoutWrite == MaxReadsWithoutWrite)
                return AlignmentDecision.AllowWithDirective;
            else return AlignmentDecision.Allow;
            if (!over) return AlignmentDecision.Allow;
            _guided++;
            return _guided <= MaxGuidedTurns
                ? AlignmentDecision.InterceptGuide
                : AlignmentDecision.Exhausted;
        }

        public void NoteWriteProgress()
        {
            _discovery = 0;
            _skillLoads = 0;
            _guided = 0;
            _readsWithoutWrite = 0;
            _perTool.Clear();
        }

        public string Directive(string sectionHint, string nextAction)
        {
            return "\nOMNIX ALIGNMENT: discovery/skill/no-progress " +
                "read budget for this request is used up (discovery=" +
                _discovery + ", readsWithoutWrite=" +
                _readsWithoutWrite + "). Do NOT call list_office_capabilities, " +
                "list_omnix_tools, show_office_tool, search_office_reference, " +
                "load_skill or another read tool again. Execute the change now with exactly " +
                "ONE write tool call (submit_execution_plan first only if " +
                "the contract below requires it; OMNIX then executes the " +
                "plan itself). " +
                (string.IsNullOrEmpty(sectionHint) ? "" : sectionHint + " ") +
                (string.IsNullOrEmpty(nextAction) ? "" : nextAction);
        }
    }

    public sealed class WritePreview
    {
        public string ToolName { get; set; }
        public string Title { get; set; }
        // Persian title where the adapter's English title is a phrase
        // ("insert slide"), not just host + exact tool id; display
        // picks one language only. Null = Title serves both.
        public string TitleFa { get; set; }
        public string Before { get; set; }
        public string After { get; set; }
        public string ArgumentsJson { get; set; }
        public WriteSafety Safety { get; set; }
        // Compact summary first, exact details behind an expander; both
        // languages so labels/summary follow the selected UI language
        // even when sheet names were authored in the other language.
        public string SummaryFa { get; set; }
        public string SummaryEn { get; set; }
        public string DetailsFa { get; set; }
        public string DetailsEn { get; set; }
        // Exact preview-diff model for database builds (already rendered into
        // After as text); UI may render entries structurally. Null otherwise.
        public Agent.Database.BuildPreviewDiff Diff { get; set; }
        // General preview-diff generalization: deterministic target chips for
        // every write (not only database builds), derived from validated
        // arguments / live COM reads at preview time.
        public List<Agent.Database.CellCitation> Citations { get; set; }
        public string TargetLabel { get; set; }
        // Before-state snapshot captured at preview time for the undo
        // journal; null when no faithful snapshot exists (Reject then
        // honestly unavailable for that change).
        public JournalSnapshot JournalSnapshot { get; set; }
    }

    /// <summary>Minimal JSON argument accessor with defaults.</summary>
    public sealed class ToolArguments
    {
        private readonly JObject _obj;

        private ToolArguments(JObject obj) { _obj = obj ?? new JObject(); }

        /// <summary>Batched write items (format_range ranges,
        /// insert_formula cells) arrive as nested objects inside
        /// the already-parsed arguments; wrap one without a JSON
        /// round-trip that could re-type its values.</summary>
        public static ToolArguments FromObject(JObject obj)
        {
            return new ToolArguments(obj);
        }

        public static ToolArguments Parse(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json)) return new ToolArguments(new JObject());
                // DateParseHandling.None: a text value or sheet name like
                // "2024-01-01" must stay literal text, not become a Date
                // token that write paths reject / lookups mangle.
                using (var reader = new Newtonsoft.Json.JsonTextReader(
                    new System.IO.StringReader(json))
                    {
                        DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
                        // Same depth cap as every model-JSON path;
                        // do not rely on the library default.
                        MaxDepth = OMNIX.Core.AiGateway.Http
                            .ProviderProtocol.MaxJsonDepth
                    })
                    return new ToolArguments(JObject.Load(reader));
            }
            catch
            {
                return new ToolArguments(new JObject());
            }
        }

        public int Integer(string key, int fallback, int minimum, int maximum)
        {
            int value;
            if (!Util.LocalizedNumber.TryParseInteger(
                    Get(key, fallback.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    out value)
                || value < minimum || value > maximum)
                throw new ArgumentException(key + " must be between " + minimum + " and " + maximum + ".");
            return value;
        }

        public string Get(string key, string fallback)
        {
            var token = Token(key);
            // Explicit JSON null means omitted (nullable-schema models
            // emit it); token.ToString() is "" and lost the fallback.
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            string s = token.ToString();
            return s ?? fallback;
        }

        public JToken Token(string key)
        {
            // Tool names are normalized case-insensitively; argument
            // keys must be too, or {"Value":"x"} reads as a missing
            // value and write_to_cell clears the cell. Exact-case
            // key wins on collision.
            var exact = _obj[key];
            if (exact != null) return exact;
            foreach (var prop in _obj.Properties())
                if (string.Equals(prop.Name, key,
                        StringComparison.OrdinalIgnoreCase))
                    return prop.Value;
            return null;
        }
    }

    /// <summary>
    /// Parses the model's ```omnix_tool {"tool":..., "args":{...}}``` block.
    /// Returns null when the reply contains no tool call.
    /// </summary>
    public static class ToolCallParser
    {
        private const string FencedMarker = "```omnix_tool";
        private const string XmlMarker = "<tool_call>";
        private const string NativeMarker = "<|tool_call_start|>";
        private const string NativeEndMarker = "<|tool_call_end|>";
        // Same cap the gateway enforces before execution: args
        // past it never execute, so the parser replaces them with
        // a bounded sentinel (tool name kept for the repair turn)
        // instead of copying a multi-megabyte blob through
        // normalize/validate/fingerprint/journal.
        internal const int MaxArgumentsChars = 64 * 1024;
        internal const string ArgsTooLargeSentinel =
            "__ARGS_TOO_LARGE__";

        public static ToolCall Parse(string reply)
        {
            return NormalizeCall(ParseCore(reply));
        }

        private static ToolCall CapArguments(ToolCall call)
        {
            if (call != null && call.ArgumentsJson != null &&
                call.ArgumentsJson.Length > MaxArgumentsChars)
                call.ArgumentsJson = ArgsTooLargeSentinel;
            return call;
        }

        /// <summary>Canonicalize a parsed/native call exactly once
        /// before validation/execution: alias names land on the
        /// whitelisted tool (read_range -> read_document_section)
        /// and an Excel address/range argument is converted to the
        /// section tool's row/column/rows/columns coordinates, so
        /// the call the model meant executes instead of looping in
        /// repair. Idempotent; unknown tools pass through for the
        /// gateway whitelist rejection.</summary>
        public static ToolCall NormalizeCall(ToolCall call)
        {
            // Far past the execution cap, canonicalization cannot
            // shrink args back under it (stringified unwrap is at
            // most ~2x); do not parse the blob at all.
            if (call != null && call.ArgumentsJson != null &&
                call.ArgumentsJson.Length > 4 * MaxArgumentsChars)
                call.ArgumentsJson = ArgsTooLargeSentinel;
            return CapArguments(NormalizeCallCore(call));
        }

        private static ToolCall NormalizeCallCore(ToolCall call)
        {
            if (call == null || string.IsNullOrEmpty(call.Name))
                return call;
            call.Name = ToolNames.Normalize(call.Name);
            // Native bare NaN/Infinity (and overflow numbers
            // like 1e999): keep args verbatim so schema
            // validation rejects them; canonicalizing would
            // quote them into literal strings.
            if (ContainsBareNonFinite(call.ArgumentsJson) ||
                ContainsOverflowNumber(call.ArgumentsJson))
                return call;
            if (!ToolNames.IsWhitelisted(call.Name)) return call;
            JObject args = TryParseObject(call.ArgumentsJson ?? "");
            if (args == null)
            {
                // Native args JSON-encoded one layer too deep
                // ("{\"sheet\":...}" / "[\"S\",\"A1\",5]" as a
                // string): unwrap bounded layers like the text
                // protocol, then judge the inner document.
                string unwrapped =
                    UnwrapArgsString(call.ArgumentsJson ?? "");
                if (unwrapped != (call.ArgumentsJson ?? ""))
                {
                    args = TryParseObject(unwrapped);
                    if (args != null)
                        call.ArgumentsJson = unwrapped;
                }
            }
            if (args == null)
            {
                // Native positional args array ([2,"notes"]):
                // map by required schema order when exact.
                try
                {
                    var token = OMNIX.Core.AiGateway.Http
                        .ProviderProtocol.ParseTokenBounded(
                            UnwrapArgsString(
                                call.ArgumentsJson ?? ""));
                    JObject mapped;
                    if (token is JArray &&
                        ToolSchemas.TryMapPositional(call.Name,
                            (JArray)token, out mapped))
                    {
                        call.ArgumentsJson =
                            mapped.ToString(Formatting.None);
                        args = mapped;
                    }
                }
                catch { /* malformed: repair path judges it */ }
            }
            if (args == null)
            {
                // Native args with trailing ";" / prose, a
                // one-object array wrapper, or a bare address
                // string for a section read: all exact-intent
                // shapes that previously reached schema
                // validation unparseable and burned repair (the
                // gateway local repair only ran after the
                // parallel-choice schema check had already
                // skipped the call). Only a COMPLETE balanced
                // object is extracted; truncated args stay
                // malformed for the bounded repair turn.
                string rawArgs = (call.ArgumentsJson ?? "").Trim()
                    .TrimStart('\uFEFF', '\u200B');
                int r, c, rs, cs;
                string addrSheet;
                if (call.Name == ToolNames.ReadDocumentSection &&
                    TryParseA1Range(rawArgs, out r, out c,
                        out rs, out cs, out addrSheet))
                {
                    args = new JObject { ["address"] = rawArgs };
                }
                else
                {
                    try
                    {
                        var token = OMNIX.Core.AiGateway.Http
                            .ProviderProtocol.ParseTokenBounded(
                                RepairJson(rawArgs));
                        if (token is JArray &&
                            ((JArray)token).Count == 1 &&
                            ((JArray)token)[0] is JObject)
                            args = (JObject)((JArray)token)[0];
                    }
                    catch { /* fall through to extraction */ }
                    if (args == null)
                    {
                        string balanced =
                            FirstBalancedObject(rawArgs);
                        if (balanced != null)
                            args = TryParseObject(balanced) ??
                                TryParseObject(
                                    RepairJson(balanced));
                    }
                }
                if (args == null) return call;
                call.ArgumentsJson =
                    args.ToString(Formatting.None);
            }
            // Double-wrapped envelope (args is itself a
            // complete {tool,args} call, same or different
            // tool): the outer shape fails schema on
            // missing_required while the inner exact call
            // burned both repair rounds. Unwrap bounded
            // layers only when the outer call does not
            // validate and the inner whitelisted call does.
            for (int layer = 0; layer < 8; layer++)
            {
                string outerError;
                if (ToolSchemas.ValidateArguments(call.Name,
                        args.ToString(Formatting.None),
                        out outerError))
                    break;
                if (IsEchoObject(args)) break;
                string innerName = FirstStringCI(args,
                    "tool", "name", "function", "tool_name",
                    "toolName", "function_name");
                JObject innerArgs = null;
                foreach (string argsKey in new[]
                         { "args", "arguments", "parameters",
                           "input", "params", "tool_input",
                           "action_input" })
                {
                    innerArgs = TokenCI(args, argsKey)
                        as JObject;
                    if (innerArgs != null) break;
                }
                if (innerName == null || innerArgs == null ||
                    !ToolNames.IsWhitelisted(
                        ToolNames.Normalize(innerName)))
                    break;
                // Peel one layer and re-judge: triple-nested
                // envelopes reach the real args in bounded
                // layers without recursing on model text.
                call.Name = ToolNames.Normalize(innerName);
                args = (JObject)innerArgs.DeepClone();
                call.ArgumentsJson =
                    args.ToString(Formatting.None);
            }
            // Envelope keys that leaked into args beside the
            // real fields ({"tool":"write_to_cell","sheet":..}
            // flat-nested, jsonrpc beside method/params) are
            // protocol, not arguments: the executor ignored
            // them, but fingerprint/journal/preview carried a
            // shape the model never meant as data. Drop only
            // a name key naming THIS call and jsonrpc.
            {
                var polluted = new List<string>();
                foreach (var prop in args.Properties())
                {
                    string folded = FoldKey(prop.Name);
                    if (folded.Equals("jsonrpc",
                            StringComparison
                                .OrdinalIgnoreCase) ||
                        ((folded.Equals("tool",
                              StringComparison
                                  .OrdinalIgnoreCase) ||
                          folded.Equals("tool_name",
                              StringComparison
                                  .OrdinalIgnoreCase) ||
                          folded.Equals("function",
                              StringComparison
                                  .OrdinalIgnoreCase)) &&
                         prop.Value.Type ==
                             JTokenType.String &&
                         ToolNames.Normalize(
                             (string)prop.Value) ==
                             call.Name))
                        polluted.Add(prop.Name);
                }
                foreach (string name in polluted)
                    args.Remove(name);
                if (polluted.Count > 0)
                    call.ArgumentsJson =
                        args.ToString(Formatting.None);
            }
            // Sole-wrapper args ({"args":{...}} / {"value":{...}}
            // nested one layer too deep): unwrap ONLY when the
            // outer shape fails schema validation and the inner
            // passes, so a legitimate sole "value" argument is
            // never reinterpreted.
            for (int layer = 0; layer < 2; layer++)
            {
                if (args.Count != 1) break;
                JProperty sole = null;
                foreach (var prop in args.Properties())
                    sole = prop;
                if (sole == null || !(sole.Value is JObject) ||
                    !new[]{"args","arguments","parameters",
                            "input","params","value","kwargs",
                            "payload","data","body","request",
                            "function_args","tool_arguments"}
                        .Contains(sole.Name,
                            StringComparer.OrdinalIgnoreCase))
                    break;
                string outerError, innerError;
                if (ToolSchemas.ValidateArguments(call.Name,
                        args.ToString(Formatting.None),
                        out outerError))
                    break;
                var inner = (JObject)sole.Value;
                if (!ToolSchemas.ValidateArguments(call.Name,
                        inner.ToString(Formatting.None),
                        out innerError))
                    break;
                args = inner;
                call.ArgumentsJson =
                    args.ToString(Formatting.None);
            }
            // Generic weak-model canonicalization for every tool:
            // whitespace-padded keys (" sheet ") are the same key
            // the executor/schema look up, and a stringified
            // object/array prop (steps:"[{...}]", changes:"{...}")
            // is the same value JSON-encoded one layer too deep.
            // Both burned bounded repair rounds on a call whose
            // intent was exact. Idempotent; literal string props
            // (value/text/query) are never touched.
            bool canonicalized =
                ToolSchemas.CanonicalizeArguments(call.Name, args);
            if (call.Name != ToolNames.ReadDocumentSection)
            {
                if (canonicalized)
                    call.ArgumentsJson =
                        args.ToString(Formatting.None);
                return call;
            }
            // Argument keys are case-insensitive at the executor
            // (ToolArguments.Token), so {"Sheet":..,"Address":..}
            // must canonicalize here too; exact-case lookup left
            // the address unconverted and the read silently fell
            // back to A1 defaults on the wrong range.
            string address = FirstStringCI(args, "address",
                "range", "cell");
            if (address == null)
            {
                if (canonicalized)
                    call.ArgumentsJson =
                        args.ToString(Formatting.None);
                return call;
            }
            // Conflicting address aliases (address A1 beside
            // range B2) are ambiguous: converting one and
            // dropping the other silently read the wrong
            // range. Keep both; schema rejects the conflict.
            foreach (string aliasKey in new[]
                     { "range", "cell", "target", "location" })
            {
                string aliasValue =
                    FirstStringCI(args, aliasKey);
                if (aliasValue != null &&
                    !string.Equals(aliasValue.Trim(),
                        address.Trim(),
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (canonicalized)
                        call.ArgumentsJson =
                            args.ToString(Formatting.None);
                    return call;
                }
            }
            int row, column, rows, columns;
            string sheetFromAddress;
            if (!TryParseA1Range(address, out row, out column,
                    out rows, out columns, out sheetFromAddress))
            {
                if (canonicalized)
                    call.ArgumentsJson =
                        args.ToString(Formatting.None);
                return call;
            }
            // Sheet prop and address prefix naming DIFFERENT
            // sheets is ambiguous: converting and dropping
            // the address silently read the prop sheet.
            // Keep both; schema validation rejects it into
            // bounded repair.
            string sheetProp = FirstStringCI(args, "sheet");
            if (sheetFromAddress != null &&
                !string.IsNullOrWhiteSpace(sheetProp) &&
                !string.Equals(sheetProp.Trim(),
                    sheetFromAddress,
                    StringComparison.OrdinalIgnoreCase))
            {
                if (canonicalized)
                    call.ArgumentsJson =
                        args.ToString(Formatting.None);
                return call;
            }
            // A null/blank sheet is "omitted" to the executor, so
            // it must not block the sheet named in the address.
            if (string.IsNullOrWhiteSpace(sheetProp) &&
                sheetFromAddress != null)
            {
                RemoveCI(args, "sheet");
                args["sheet"] = sheetFromAddress;
            }
            // Canonicalize capitalized known keys to the exact
            // lowercase shape every downstream reader expects.
            foreach (string key in new[]
                     { "sheet", "row", "column", "rows", "columns" })
            {
                if (args[key] != null) continue;
                var token = TokenCI(args, key);
                if (token == null ||
                    token.Type == JTokenType.Null) continue;
                var clone = token.DeepClone();
                RemoveCI(args, key);
                args[key] = clone;
            }
            // Explicit coordinates win over the address form, but
            // an explicit JSON null is omitted, not a coordinate.
            if (!HasNonNullCI(args, "row")) args["row"] = row;
            if (!HasNonNullCI(args, "column"))
                args["column"] = column;
            if (!HasNonNullCI(args, "rows")) args["rows"] = rows;
            if (!HasNonNullCI(args, "columns"))
                args["columns"] = columns;
            RemoveCI(args, "address", "range", "cell");
            call.ArgumentsJson = args.ToString(Formatting.None);
            return call;
        }

        // Zero-width/BOM inside a key ("\u200btool") is the
        // same key respelled; envelope/arg lookup must not
        // miss it while the executor sees a different shape.
        // Fullwidth / homoglyph / zero-width key respelling
        // (\uFF41\uFF52\uFF47\uFF53, \u0430rgs, ar\u200Bgs)
        // is the same key: envelope lookup missed it while
        // strip ate the envelope, so the call burned repair
        // on missing_required for args the model sent.
        internal static string FoldKey(string key)
        {
            string value = (key ?? "").Trim()
                .Replace("\u200b", "").Replace("\ufeff", "")
                .Replace("\u200c", "").Replace("\u200d", "");
            var sb = new StringBuilder(value.Length);
            foreach (char ch in value)
                sb.Append(ch >= '\uFF01' && ch <= '\uFF5E'
                    ? (char)(ch - 0xFEE0)
                    : ch == '\u3000' ? ' ' : ch);
            return ToolNames.FoldHomoglyphs(sb.ToString())
                .Trim();
        }

        private static string CleanKey(string key)
        {
            return FoldKey(key);
        }

        private static JToken TokenCI(JObject obj, string key)
        {
            var exact = obj[key];
            if (exact != null) return exact;
            foreach (var prop in obj.Properties())
                if (string.Equals(CleanKey(prop.Name), key,
                        StringComparison.OrdinalIgnoreCase))
                    return prop.Value;
            return null;
        }

        private static string FirstStringCI(JObject obj,
            params string[] keys)
        {
            foreach (string key in keys)
            {
                var token = TokenCI(obj, key);
                if (token != null &&
                    token.Type == JTokenType.String &&
                    !string.IsNullOrWhiteSpace((string)token))
                    return (string)token;
            }
            return null;
        }

        private static bool HasNonNullCI(JObject obj, string key)
        {
            var token = TokenCI(obj, key);
            return token != null &&
                token.Type != JTokenType.Null;
        }

        private static void RemoveCI(JObject obj,
            params string[] keys)
        {
            var doomed = new List<string>();
            foreach (var prop in obj.Properties())
                foreach (string key in keys)
                    if (string.Equals(CleanKey(prop.Name),
                            key,
                            StringComparison.OrdinalIgnoreCase))
                        doomed.Add(prop.Name);
            foreach (string name in doomed) obj.Remove(name);
        }

        /// <summary>A bare address object is ONLY sheet/address
        /// keys. {"address":"A1","bold":true} is a format intent
        /// (or plain answer JSON), never a guessed read; the old
        /// value/formula/text denylist let every other write
        /// shape through as a read and stripped it from chat.</summary>
        private static bool IsBareAddressObject(JObject obj)
        {
            if (obj == null || obj.Count == 0) return false;
            foreach (var prop in obj.Properties())
            {
                string name = prop.Name.ToLowerInvariant();
                if (name != "sheet" && name != "address" &&
                    name != "range" && name != "cell")
                    return false;
            }
            string address = FirstStringCI(obj, "address",
                "range", "cell");
            int r, c, rs, cs;
            string sheet;
            return address != null &&
                TryParseA1Range(address, out r, out c, out rs,
                    out cs, out sheet);
        }

        // A1 / $B$2 / B1:B16 / 'گزارش'!B1:B16 / گزارش!B1:B16.
        // Bounded to Excel limits; anything else is not an address
        // and must never be guessed into a read.
        internal static bool TryParseA1Range(string address,
            out int row, out int column, out int rows,
            out int columns, out string sheet)
        {
            row = column = rows = columns = 0;
            sheet = null;
            if (string.IsNullOrWhiteSpace(address)) return false;
            // Fullwidth punctuation a Dari-context model emits
            // (A1：B2, اجناس！A1) is the same address syntax.
            string text = address.Trim()
                .Replace("\u200b", "").Replace("\ufeff", "")
                .Replace("\u200c", "").Replace("\u200d", "")
                .Replace('\u00A0', ' ')
                .Replace('\uFF1A', ':').Replace('\uFF01', '!');
            // Split the range on the colon OUTSIDE any quoted
            // sheet name, and let EACH side carry its sheet
            // (اجناس!A4:اجناس!I4, the form Excel itself writes):
            // the old LastIndexOf('!') read that as sheet
            // "اجناس!A4:اجناس" at I4 1x1 -- a silent wrong-range
            // read reported as success. Two different sheets
            // are a 3-D reference, never guessed into one read.
            string left = text, right = null;
            bool inQuote = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\'') inQuote = !inQuote;
                else if (text[i] == ':' && !inQuote)
                {
                    if (right != null) return false;
                    left = text.Substring(0, i);
                    right = text.Substring(i + 1);
                }
                // A1..B2 range respelling: without this the
                // dot-notation branch below read it as sheet
                // "A1." cell B2 -- a silent wrong-range read.
                else if (text[i] == '.' && !inQuote &&
                         i + 1 < text.Length &&
                         text[i + 1] == '.')
                {
                    if (right != null) return false;
                    left = text.Substring(0, i);
                    right = text.Substring(i + 2);
                    i++;
                }
            }
            string leftSheet, rightSheet;
            left = SplitSheetPrefix(left, out leftSheet);
            if (right != null)
                right = SplitSheetPrefix(right, out rightSheet);
            else rightSheet = null;
            if (leftSheet != null && rightSheet != null &&
                !string.Equals(leftSheet, rightSheet,
                    StringComparison.OrdinalIgnoreCase))
                return false;
            // Dot notation (اجناس.A1:B2) some models emit for
            // Sheet!A1, and a workbook prefix ([Book1]اجناس!A1,
            // the form Excel writes for external refs) is not
            // part of the sheet name in THIS workbook: keeping
            // it silently read a sheet that does not exist.
            if (leftSheet == null && rightSheet == null)
            {
                int dot = left.LastIndexOf('.');
                if (dot > 0 && dot + 1 < left.Length)
                {
                    string tail = left.Substring(dot + 1)
                        .Replace(" ", "").Replace("\t", "");
                    int dc, dr;
                    if (TryParseA1Cell(tail, out dr, out dc) ||
                        TryParseA1Column(tail, out dc) ||
                        TryParseA1Row(tail, out dr))
                    {
                        string head = left.Substring(0, dot)
                            .Trim().Trim('\'', '"');
                        int hr, hc;
                        // A1.B2: a sheet can never be named
                        // like a cell reference, so a cell-like
                        // head is a range respelling, not a
                        // sheet -- reading sheet "A1" cell B2
                        // was a silent wrong-range read.
                        if (right == null &&
                            TryParseA1Cell(head.Replace(" ", ""),
                                out hr, out hc) &&
                            TryParseA1Cell(tail, out dr, out dc))
                        {
                            left = head.Replace(" ", "");
                            right = tail;
                        }
                        else
                        {
                            leftSheet = head;
                            left = tail;
                        }
                    }
                }
            }
            sheet = leftSheet ?? rightSheet;
            if (sheet != null && sheet.StartsWith("[",
                    StringComparison.Ordinal))
            {
                int closeBracket = sheet.IndexOf(']');
                if (closeBracket > 0 &&
                    closeBracket + 1 < sheet.Length)
                    sheet = sheet.Substring(closeBracket + 1);
            }
            // Spaces inside the cell part (A 1 : B 2) are the
            // same address respelled; sheet names keep theirs.
            left = left.Replace(" ", "").Replace("\t", "");
            if (right != null)
                right = right.Replace(" ", "")
                    .Replace("\t", "");
            // A1-B2 / A1–B2 dash range respelling, judged on
            // the cell part only (sheet names keep dashes):
            // both sides must be exact cells/columns/rows.
            if (right == null)
            {
                for (int i = 1; i < left.Length; i++)
                {
                    if (left[i] != '-' && left[i] != '\u2013' &&
                        left[i] != '\u2014') continue;
                    string head = left.Substring(0, i);
                    string tail = left.Substring(i + 1);
                    int hr, hc, tr, tc;
                    if ((TryParseA1Cell(head, out hr, out hc) &&
                         TryParseA1Cell(tail, out tr, out tc)) ||
                        (TryParseA1Column(head, out hc) &&
                         TryParseA1Column(tail, out tc)) ||
                        (TryParseA1Row(head, out hr) &&
                         TryParseA1Row(tail, out tr)))
                    {
                        left = head;
                        right = tail;
                    }
                    break;
                }
            }
            string[] parts = right == null
                ? new[] { left } : new[] { left, right };
            // R1C1 notation (R4C1:R4C9) weak models emit: exact
            // coordinates, converted like A1 instead of being
            // silently ignored by the section reader (which
            // fell back to A1 defaults on the wrong range).
            int r1, c1, r2, c2;
            if (TryParseR1C1(parts[0], out r1, out c1))
            {
                if (parts.Length == 1)
                {
                    row = r1; column = c1; rows = 1; columns = 1;
                    return true;
                }
                if (!TryParseR1C1(parts[1], out r2, out c2))
                    return false;
                row = Math.Min(r1, r2);
                column = Math.Min(c1, c2);
                rows = Math.Abs(r2 - r1) + 1;
                columns = Math.Abs(c2 - c1) + 1;
                return true;
            }
            int row2, column2;
            if (TryParseA1Cell(parts[0], out row, out column))
            {
                if (parts.Length == 1)
                { rows = 1; columns = 1; return true; }
                if (!TryParseA1Cell(parts[1], out row2, out column2))
                    return false;
                rows = Math.Abs(row2 - row) + 1;
                columns = Math.Abs(column2 - column) + 1;
                row = Math.Min(row, row2);
                column = Math.Min(column, column2);
                return true;
            }
            // Whole-column / whole-row reads weak models emit
            // (B:B, 2:5, and the lone B / 2 forms): bounded
            // exactly like an oversized A1 range already is
            // by the section reader (100 rows / 32 columns),
            // instead of burning a repair round.
            if (parts.Length == 1)
            {
                int loneCol, loneRow;
                if (TryParseA1Column(parts[0], out loneCol))
                {
                    row = 1; rows = 100;
                    column = loneCol; columns = 1;
                    return true;
                }
                if (TryParseA1Row(parts[0], out loneRow))
                {
                    column = 1; columns = 32;
                    row = loneRow; rows = 1;
                    return true;
                }
                return false;
            }
            int colA, colB;
            if (TryParseA1Column(parts[0], out colA) &&
                TryParseA1Column(parts[1], out colB))
            {
                row = 1; rows = 100;
                column = Math.Min(colA, colB);
                columns = Math.Abs(colB - colA) + 1;
                return true;
            }
            int rowA, rowB;
            if (TryParseA1Row(parts[0], out rowA) &&
                TryParseA1Row(parts[1], out rowB))
            {
                column = 1; columns = 32;
                row = Math.Min(rowA, rowB);
                rows = Math.Abs(rowB - rowA) + 1;
                return true;
            }
            return false;
        }

        // "Sheet!A1" / "'گزارش ماه'!B2" -> cell part + sheet
        // name (quotes unescaped); no '!' -> sheet null. The
        // '!' must sit outside the quoted name ('a!b'!A1).
        private static string SplitSheetPrefix(string part,
            out string sheet)
        {
            sheet = null;
            string text = (part ?? "").Trim();
            bool inQuote = false;
            int bang = -1;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\'') inQuote = !inQuote;
                else if (text[i] == '!' && !inQuote) bang = i;
            }
            if (bang < 0) return text;
            sheet = text.Substring(0, bang).Trim()
                .Trim('\'', '"').Replace("''", "'");
            if (sheet.Length == 0) sheet = null;
            return text.Substring(bang + 1).Trim();
        }

        // Persian/Arabic/fullwidth digits in an address row
        // (B۱۶, the shape a Dari-context model emits) are the
        // same digits IntentRouter already normalizes.
        private static string LatinDigits(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c >= '۰' && c <= '۹')
                    sb.Append((char)('0' + c - '۰'));
                else if (c >= '٠' && c <= '٩')
                    sb.Append((char)('0' + c - '٠'));
                else if (c >= '０' && c <= '９')
                    sb.Append((char)('0' + c - '０'));
                // Fullwidth letters (Ａ１：Ｂ２) likewise.
                else if (c >= 'Ａ' && c <= 'Ｚ')
                    sb.Append((char)('A' + c - 'Ａ'));
                else if (c >= 'ａ' && c <= 'ｚ')
                    sb.Append((char)('a' + c - 'ａ'));
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool TryParseR1C1(string part,
            out int row, out int column)
        {
            row = 0; column = 0;
            string text = LatinDigits((part ?? "").Trim());
            var match = OMNIX.Core.Util.RegexGuard.Match(
                text, @"^[Rr]([0-9]{1,7})[Cc]([0-9]{1,5})$");
            if (!match.Success) return false;
            return int.TryParse(match.Groups[1].Value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out row) &&
                int.TryParse(match.Groups[2].Value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out column) &&
                row >= 1 && row <= 1048576 &&
                column >= 1 && column <= 16384;
        }

        private static bool TryParseA1Column(string part,
            out int column)
        {
            column = 0;
            string text = (part ?? "").Trim();
            if (text.StartsWith("$", StringComparison.Ordinal))
                text = text.Substring(1);
            if (text.Length == 0 || text.Length > 3) return false;
            foreach (char c in text)
            {
                if (!char.IsLetter(c) || c >= 128) return false;
                column = column * 26 +
                    (char.ToUpperInvariant(c) - 'A' + 1);
                if (column > 16384) return false;
            }
            return column >= 1;
        }

        private static bool TryParseA1Row(string part, out int row)
        {
            row = 0;
            string text = LatinDigits((part ?? "").Trim());
            if (text.StartsWith("$", StringComparison.Ordinal))
                text = text.Substring(1);
            return int.TryParse(text,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out row) && row >= 1 && row <= 1048576;
        }

        private static bool TryParseA1Cell(string cell,
            out int row, out int column)
        {
            row = 0; column = 0;
            if (string.IsNullOrWhiteSpace(cell)) return false;
            // Strict $ placement ($B$2 only): stripping every $
            // anywhere accepted B1$ / $$B$$1 as an address.
            string text = LatinDigits(cell.Trim());
            int i = 0;
            if (i < text.Length && text[i] == '$') i++;
            int letters = 0;
            while (i < text.Length && char.IsLetter(text[i]) &&
                   text[i] < 128)
            {
                column = column * 26 +
                    (char.ToUpperInvariant(text[i]) - 'A' + 1);
                i++; letters++;
                if (column > 16384) return false;
            }
            if (letters == 0 || letters > 3) return false;
            if (i < text.Length && text[i] == '$') i++;
            if (i >= text.Length) return false;
            if (!int.TryParse(text.Substring(i),
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out row) || row < 1 || row > 1048576)
                return false;
            return column >= 1;
        }

        private static ToolCall ParseCore(string reply)
        {
            if (string.IsNullOrEmpty(reply)) return null;
            // Entity-escaped raw XML (&lt;invoke ...&gt;) is the same
            // tool call wearing HTML escaping: decode for parsing so
            // it executes as a tool instead of parsing to null while
            // the UI filter suppresses it into invisibility.
            if (reply.IndexOf("&lt;", StringComparison.OrdinalIgnoreCase) >= 0 &&
                ContainsRawToolXml(reply))
                reply = DecodeEntities(reply);

            // Models without native tool calling emit the call in many
            // text shapes (bare JSON, ```json fence, <function=...>,
            // <invoke ...>, function-style, prose + one call). Every
            // connected model must still work, so accept each shape —
            // but ONLY for a whitelisted tool, so ordinary prose or a
            // quoted example of an unknown tool can never execute.
            // A missing closing marker (stream cut, weak model) must
            // not kill an otherwise complete call: salvage the body
            // to end-of-reply and let JSON/function parsing judge it.
            // Several calls in one reply: execute the FIRST valid
            // whitelisted one; an unknown/malformed first block must
            // not shadow the valid call the model corrected itself
            // with in the same reply. With no whitelisted call, the
            // first named/invalid result stands so the gateway
            // whitelist/repair path teaches the exact error.
            ToolCall firstNamed = null;
            ToolCall firstInvalid = null;
            int searchFrom = 0;
            long scannedBodies = 0;
            // A weak model that corrects itself after several
            // bogus blocks must still reach its valid call;
            // the old 8-block cap returned the first bogus
            // name. Bounded by count AND cumulative body size
            // so a marker flood stays cheap.
            for (int block = 0; block < 32; block++)
            {
                int fenceIndex = reply.IndexOf(FencedMarker,
                    searchFrom, StringComparison.OrdinalIgnoreCase);
                int xmlIndex = reply.IndexOf(XmlMarker,
                    searchFrom, StringComparison.OrdinalIgnoreCase);
                int nativeIndex = reply.IndexOf(NativeMarker,
                    searchFrom, StringComparison.OrdinalIgnoreCase);
                int idx = FirstNonNegative(fenceIndex, xmlIndex,
                    nativeIndex);
                if (idx < 0)
                {
                    if (firstNamed == null && firstInvalid == null)
                        return ParseUnwrapped(reply);
                    // A whitelisted bare/unwrapped correction
                    // after the marked blocks still wins over
                    // the unknown/invalid marked call.
                    ToolCall unwrapped = ParseUnwrapped(reply);
                    if (unwrapped != null &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(unwrapped.Name)))
                        return unwrapped;
                    return firstNamed ?? firstInvalid;
                }
                string opening, closing;
                if (idx == nativeIndex)
                { opening = NativeMarker; closing = NativeEndMarker; }
                else if (idx == xmlIndex)
                { opening = XmlMarker; closing = "</tool_call>"; }
                else
                { opening = FencedMarker; closing = "```"; }
                int start = idx + opening.Length;
                // The closing sequence can occur INSIDE a string
                // value (write_to_cell value "```code```"): the
                // first closing then cuts the JSON mid-string and
                // the call died as invalid. Extend the body to
                // successive closings while it parses to no name;
                // once a name parses, that block is judged as-is.
                int bodyEnd = -1;
                int nextSearch = reply.Length;
                for (int attempt = 0; attempt < 16; attempt++)
                {
                    int end = reply.IndexOf(closing,
                        bodyEnd < 0 ? start : bodyEnd + closing.Length,
                        StringComparison.OrdinalIgnoreCase);
                    string body = (end < 0
                        ? reply.Substring(start)
                        : reply.Substring(start,
                            end - start)).Trim();
                    if (idx == xmlIndex && body.StartsWith(
                            "omnix_tool",
                            StringComparison.OrdinalIgnoreCase))
                        body = body.Substring(
                            "omnix_tool".Length).Trim();
                    scannedBodies += body.Length;
                    if (scannedBodies > 4 * MaxArgumentsChars)
                        return firstNamed ?? firstInvalid ??
                            Invalid("");
                    ToolCall parsed = ParseBlockBody(body);
                    // A sentinel truncated/malformed body may
                    // just be cut at a closing sequence inside
                    // a string value ("```code```"): extend to
                    // successive closings before judging it,
                    // exactly as a nameless body did. The
                    // sentinel stands only if no extension
                    // yields a real call.
                    if (parsed != null &&
                        IsSentinelMalformed(parsed) &&
                        end >= 0)
                    {
                        if (firstInvalid == null)
                            firstInvalid = parsed;
                        if (body.Length > MaxArgumentsChars)
                        { nextSearch = reply.Length; break; }
                        bodyEnd = end;
                        nextSearch = end + closing.Length;
                        continue;
                    }
                    if (parsed != null &&
                        !string.IsNullOrEmpty(parsed.Name))
                    {
                        string normalized =
                            ToolNames.Normalize(parsed.Name);
                        if (ToolNames.IsWhitelisted(normalized))
                        {
                            parsed.Name = normalized;
                            return parsed;
                        }
                        if (firstNamed == null)
                            firstNamed = parsed;
                        bodyEnd = end;
                        nextSearch = end < 0
                            ? reply.Length : end + closing.Length;
                        break;
                    }
                    if (firstInvalid == null)
                        firstInvalid = parsed ?? Invalid(body);
                    // Extending re-parses the whole body each
                    // attempt: cap total reparse work on huge
                    // bodies (args past the cap never execute).
                    if (end < 0 || body.Length > MaxArgumentsChars)
                    { nextSearch = reply.Length; break; }
                    bodyEnd = end;
                    nextSearch = end + closing.Length;
                }
                if (nextSearch >= reply.Length) break;
                searchFrom = nextSearch;
            }
            return firstNamed ?? firstInvalid ?? Invalid("");
        }

        private static ToolCall ParseBlockBody(string body)
        {
            if (body != null &&
                body.TrimStart().StartsWith("{",
                    StringComparison.Ordinal) &&
                IsEchoObject(TryParseObject(body.Trim())))
                return Invalid("Echoed tool result");
            ToolCall jsonCall = ParseJsonStyle(body);
            // Sentinel truncated/malformed JSON is the
            // fallback, not the verdict: another dialect or
            // an embedded valid correction in the same body
            // still wins (returned at the end if none does).
            if (jsonCall != null &&
                !string.IsNullOrEmpty(jsonCall.Name) &&
                !IsSentinelMalformed(jsonCall))
                return jsonCall;
            ToolCall nativeCall = ParseFunctionStyle(body);
            if (nativeCall != null &&
                !string.IsNullOrEmpty(nativeCall.Name))
                return nativeCall;
            // Name-line dialect (Hermes/Qwen respelling):
            // <tool_call>write_to_cell\n{args}</tool_call> --
            // the bare name line names the tool, the balanced
            // object after it is the args. Whitelisted only.
            {
                var nameLine = OMNIX.Core.Util.RegexGuard
                    .Match(body ?? "",
                        @"^\s*([A-Za-z_][A-Za-z0-9_.:/-]*)\s*\r?\n\s*(\{.*\})\s*$",
                        System.Text.RegularExpressions
                            .RegexOptions.Singleline);
                if (nameLine.Success &&
                    ToolNames.IsWhitelisted(ToolNames.Normalize(
                        nameLine.Groups[1].Value)))
                {
                    JObject lineArgs = TryParseObject(
                            nameLine.Groups[2].Value) ??
                        TryParseObject(RepairJson(
                            nameLine.Groups[2].Value));
                    if (lineArgs != null)
                        return new ToolCall
                        {
                            Name = ToolNames.Normalize(
                                nameLine.Groups[1].Value),
                            ArgumentsJson = lineArgs.ToString(
                                Formatting.None)
                        };
                }
            }
            // GLM dialect nested in the marker body:
            // write_to_cell<arg_key>sheet</arg_key>
            // <arg_value>S</arg_value>...
            ToolCall glmCall = ParseGlmStyle(body ?? "");
            if (glmCall != null &&
                !string.IsNullOrEmpty(glmCall.Name))
                return glmCall;
            // Child-element envelope nested in the marker
            // body: <name>write_to_cell</name><sheet>S</sheet>
            // ... -- the name element names the tool, the
            // remaining children are its args. Previously
            // Invalid with the raw body as args.
            {
                JObject children = ParseXmlChildArgs(body ?? "");
                string childName = children == null ? null
                    : FirstStringCI(children, "name", "tool");
                if (childName != null &&
                    ToolNames.IsWhitelisted(
                        ToolNames.Normalize(childName)))
                {
                    RemoveCI(children, "name", "tool");
                    return new ToolCall
                    {
                        Name = ToolNames.Normalize(childName),
                        ArgumentsJson = children.ToString(
                            Formatting.None)
                    };
                }
            }
            // Invoke XML nested inside the fence/marker body.
            ToolCall invokeCall = ParseInvokeStyle(body ?? "");
            if (invokeCall != null &&
                !string.IsNullOrEmpty(invokeCall.Name))
                return invokeCall;
            // Weak-model fence bodies carry an info-string suffix
            // ("```omnix_tool json"), a trailing ";" or prose, or
            // two call objects: the whole body is not one JSON
            // document, so strict parsing returned Invalid and
            // burned both repair rounds on an exact call. The
            // first whitelisted balanced call object in the body
            // is the call (same first-valid policy as parallel
            // native calls); unknown objects never execute.
            foreach (string embedded in ExtractCallObjects(body ?? ""))
            {
                ToolCall embeddedCall = ParseJsonStyle(embedded);
                // An echoed result object poisons the body:
                // its quoted inner call must never re-execute
                // via the next embedded candidate.
                if (embeddedCall != null &&
                    embeddedCall.ArgumentsJson ==
                        "Echoed tool result")
                    return embeddedCall;
                if (embeddedCall != null &&
                    !IsSentinelArgs(embeddedCall) &&
                    ToolNames.IsWhitelisted(
                        ToolNames.Normalize(embeddedCall.Name)))
                    return embeddedCall;
            }
            return jsonCall ?? nativeCall ?? Invalid(body);
        }

        internal static string DecodeEntities(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            return text
                .Replace("&lt;", "<").Replace("&LT;", "<")
                .Replace("&gt;", ">").Replace("&GT;", ">")
                .Replace("&quot;", "\"").Replace("&apos;", "'")
                .Replace("&#39;", "'").Replace("&#34;", "\"")
                .Replace("&amp;", "&").Replace("&AMP;", "&");
        }

        // Per-pass cap for strip regexes; a legitimate reply
        // strips in well under this, a marker flood falls back
        // to truncation instead of hanging the gateway thread.
        private static readonly TimeSpan StripRegexTimeout =
            TimeSpan.FromMilliseconds(250);

        private static string TruncateAtFirstMarker(string text)
        {
            int cut = text.Length;
            foreach (string marker in new[]
                     {
                         "```omnix_tool", "<invoke", "<parameter",
                         "<function_calls", "<tool_call", "<tool_use",
                         "<tool ", "<function", "[tool_call]",
                         "<|tool_call_start|>", "<antml:",
                         "<｜tool▁call", "<|tool_call_begin|>",
                         "<|tool_calls_section_begin|>",
                         "<arg_key>", "Action Input:",
                         "```tool_code", "<|tool_call|>",
                         "<|action_start|>",
                         "<|tool_calls_start|>",
                         "[TOOL_RESULTS]", "<function_call",
                         "<|im_start|>", "<tool_output",
                         "<toolcall", "<tool-call",
                         "<functioncall", "<think"
                     })
            {
                int at = text.IndexOf(marker,
                    StringComparison.OrdinalIgnoreCase);
                if (at >= 0 && at < cut) cut = at;
            }
            return text.Substring(0, cut).Trim();
        }

        private static readonly System.Text.RegularExpressions.Regex RawToolXmlPattern =
            new System.Text.RegularExpressions.Regex(
                @"(?:<|&lt;)\s{0,8}/?\s{0,8}(?:antml:)?(?:invoke|parameter|function_calls|function_call|functioncall|tool_call|toolcall|tool-call|tool_use|tool_output|tool_response|tool_result|function_results|function_result)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase,
                StripRegexTimeout);

        /// <summary>True when text carries raw tool-call XML (plain
        /// or entity-escaped) that must never reach the chat.</summary>
        public static bool ContainsRawToolXml(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            // <write_to_cell .../> named-tag form, plain or
            // entity-escaped, is raw tool XML too.
            foreach (string known in ToolNames.AllWhitelisted)
                if (text.IndexOf("<" + known,
                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                    text.IndexOf("&lt;" + known,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            try { return RawToolXmlPattern.IsMatch(text); }
            catch (System.Text.RegularExpressions
                       .RegexMatchTimeoutException)
            { return true; } // marker flood: treat as raw, never hang
        }

        /// <summary>
        /// Removes raw invoke/parameter/function_calls XML (plain or
        /// entity-escaped, truncated or complete) from user-visible
        /// text, keeping surrounding prose. Final text and assistant
        /// traces pass through here so raw XML can never leak into
        /// the chat even when it did not parse as a tool call.
        /// </summary>
        public static string StripRawToolXml(string text)
        {
            if (string.IsNullOrEmpty(text) ||
                !ContainsRawToolXml(text))
                return text ?? "";
            string cleaned = DecodeEntities(text);
            var opts = System.Text.RegularExpressions.RegexOptions
                .IgnoreCase |
                System.Text.RegularExpressions.RegexOptions.Singleline;
            // Unclosed-marker floods make .*? block patterns
            // quadratic (20k unclosed <invoke> hung the strip for
            // minutes in fuzz): every pass is time-boxed, and on
            // timeout everything from the first marker on is
            // protocol, never answer prose.
            try
            {
                cleaned = System.Text.RegularExpressions.Regex.Replace(
                    cleaned,
                    @"<(?:antml:)?function_calls\b[^>]{0,512}>.*?(?:</(?:antml:)?function_calls\s*>|$)",
                    "", opts, StripRegexTimeout);
                cleaned = System.Text.RegularExpressions.Regex.Replace(
                    cleaned,
                    @"<(?:antml:)?function_call\b[^>]{0,512}>.*?(?:</(?:antml:)?function_call\s*>|$)",
                    "", opts, StripRegexTimeout);
                cleaned = System.Text.RegularExpressions.Regex.Replace(
                    cleaned,
                    @"<(?:antml:)?invoke\b[^>]{0,512}>.*?(?:</(?:antml:)?invoke\s*>|$)",
                    "", opts, StripRegexTimeout);
                cleaned = System.Text.RegularExpressions.Regex.Replace(
                    cleaned,
                    @"<(?:antml:)?parameter\b[^>]{0,512}>.*?(?:</(?:antml:)?parameter\s*>|$)",
                    "", opts, StripRegexTimeout);
                cleaned = System.Text.RegularExpressions.Regex.Replace(
                    cleaned,
                    @"</?(?:antml:)?(?:invoke|parameter|function_calls|function_call|tool_call|tool_use|tool_output|function_results)\b[^>]{0,512}>?",
                    "", opts, StripRegexTimeout);
            }
            catch (System.Text.RegularExpressions
                       .RegexMatchTimeoutException)
            {
                return TruncateAtFirstMarker(cleaned);
            }
            cleaned = OMNIX.Core.Util.RegexGuard.Replace(
                cleaned, @"\n{3,}", "\n\n");
            return cleaned.Trim();
        }

        // Protocol markup that must never reach the user as answer
        // text: a malformed or non-whitelisted call Parse() rejected
        // (or never recognised) would otherwise be persisted/streamed
        // verbatim as raw XML. Closed blocks first, then unterminated
        // blocks to end-of-text, then stray tags. Ordinary prose and
        // unrelated markup (HTML, code) pass through unchanged.
        private static readonly string[] ProtocolBlockPatterns =
        {
            @"```(?:omnix_tool|tool_call|function_call|tool|function)\b.*?```",
            @"<(?:think|thinking|reasoning)\b[^>]{0,512}>.*?</(?:think|thinking|reasoning)\s*>",
            @"<(?:toolcall|tool-call|functioncall)\b[^>]{0,512}>.*?</(?:toolcall|tool-call|functioncall)\s*>",
            @"<call\s+name\s*=[^>]{0,512}>.*?</call\s*>",
            @"<result\b[^>]{0,512}>.*?</result\s*>",
            @"<antml:function_calls\b[^>]{0,512}>.*?</antml:function_calls\s*>",
            @"<function_calls\b[^>]{0,512}>.*?</function_calls\s*>",
            @"<antml:invoke\b[^>]{0,512}>.*?</antml:invoke\s*>",
            @"<invoke\b[^>]{0,512}>.*?</invoke\s*>",
            @"<function\s*=[^>]{0,512}>.*?</function\s*>",
            @"<tool_call\b[^>]{0,512}>.*?</tool_call\s*>",
            @"\[tool_call\].*?\[/tool_call\]",
            @"<\|tool_call_start\|>.*?<\|tool_call_end\|>",
            @"<｜tool▁calls▁begin｜>.*?<｜tool▁calls▁end｜>",
            @"<｜tool▁call▁begin｜>.*?<｜tool▁call▁end｜>",
            @"<\|tool_call_begin\|>.*?<\|tool_call_end\|>",
            @"<antml:parameter\b[^>]{0,512}>.*?</antml:parameter\s*>",
            @"<parameter\b[^>]{0,512}>.*?</parameter\s*>",
            @"<antml:[a-z_]+\b[^>]{0,512}>.*?</antml:[a-z_]+\s*>",
            @"<(?:tool|function)\s+name\s*=[^>]{0,512}>.*?</(?:tool|function)\s*>",
            @"<\|tool_calls_section_begin\|>.*?<\|tool_calls_section_end\|>",
            @"<\|tool_call_begin\|>.*?<\|tool_call_end\|>",
            @"(?:^|\n)[ \t]*Action:[ \t]*[A-Za-z_][A-Za-z0-9_.:/-]*[ \t]*\r?\n[ \t]*Action Input:.*",
            @"<arg_key>.*?</arg_key\s*>\s*<arg_value>.*?</arg_value\s*>",
            @"to=(?:functions\.)?[A-Za-z_][A-Za-z0-9_.-]*<\|channel\|>.*?(?:<\|call\|>|<\|end\|>)",
            @"(?:<\|start\|>)?assistant<\|channel\|>[^<]{0,64}to=(?:functions\.)?[A-Za-z_][A-Za-z0-9_.-]*\s*(?:<\|constrain\|>[^<]{0,32})?<\|message\|>.*?(?:<\|call\|>|<\|end\|>)",
            @"<function_call\b[^>]{0,512}>.*?</function_call\s*>",
            @"\[TOOL_RESULTS\].*?\[/TOOL_RESULTS\]",
            @"```tool_code\b.*?```",
            @"<\|action_start\|>.*?<\|action_end\|>",
            @"<\|tool_calls_start\|>.*?<\|tool_calls_end\|>",
            @"<\|tool_call\|>.*?(?:<\|/tool_call\|>|<\|end_of_turn\|>|$)",
            @"(?:^|\n)[ \t]*Action:[ \t]*```(?:json)?\b.*?```",
            @"<\|START_ACTION\|>.*?<\|END_ACTION\|>",
            @"<\|tool\|>.*?<\|/tool\|>",
            @"\[TOOL_CALLS\][A-Za-z_][A-Za-z0-9_.]*\[ARGS\]\s*(?:\{.*?\}|\[.*?\])",
            @"<(?:tool_response|tool_result|function_results|function_result)\b[^>]{0,512}>.*?</(?:tool_response|tool_result|function_results|function_result)\s*>",
            @"<minimax:tool_call\b[^>]{0,512}>.*?</minimax:tool_call\s*>",
            @"(?:^|\n)[ \t]*Action:[ \t]*[A-Za-z_][A-Za-z0-9_.:/-]*[ \t]*\([^\r\n]*"
        };

        private static readonly string[] ProtocolTailPatterns =
        {
            // Unterminated (stream cut / weak model): everything from
            // the opening marker on is protocol, never answer prose.
            @"```(?:omnix_tool|tool_call|function_call|tool|function)\b.*\z",
            @"<(?:think|thinking|reasoning)\b.*\z",
            @"<(?:toolcall|tool-call|functioncall)\b.*\z",
            @"<call\s+name\s*=.*\z",
            @"<result\b.*\z",
            @"<antml:function_calls\b.*\z",
            @"<function_calls\b.*\z",
            @"<antml:invoke\b.*\z",
            @"<invoke\b.*\z",
            @"<function\s*=.*\z",
            @"<tool_call\b.*\z",
            @"\[tool_call\].*\z",
            @"<\|tool_call_start\|>.*\z",
            @"<｜tool▁calls▁begin｜>.*\z",
            @"<｜tool▁call▁begin｜>.*\z",
            @"<\|tool_call_begin\|>.*\z",
            @"<antml:parameter\b.*\z",
            @"<parameter\b.*\z",
            @"<antml:[a-z_]+\b.*\z",
            @"<(?:tool|function)\s+name\s*=.*\z",
            @"<\|tool_calls_section_begin\|>.*\z",
            @"<\|tool_call_begin\|>.*\z",
            @"<arg_key>.*\z",
            @"```tool_code\b.*\z",
            @"<\|action_start\|>.*\z",
            @"<\|tool_calls_start\|>.*\z",
            @"<\|tool_call\|>.*\z",
            @"<\|START_ACTION\|>.*\z",
            @"<\|tool\|>.*\z",
            @"\[TOOL_CALLS\][A-Za-z_][A-Za-z0-9_.]*\[ARGS\].*\z",
            @"<function_call\b.*\z",
            @"\[TOOL_RESULTS\].*\z",
            @"<(?:tool_response|tool_result|function_results|function_result)\b.*\z",
            @"<minimax:tool_call\b.*\z",
            @"(?:^|\n)[ \t]*(?:Observation|Tool output|Tool result|Tool response|Function result|Function output):[ \t]*(?:\{.*)?\z"
        };

        private static readonly string ProtocolStrayPattern =
            @"</?(?:antml:[a-z_]+|function_calls|invoke|parameter|tool_call)\b[^>]{0,512}>" +
            @"|</function\s*>|<function\s*=[^>]{0,512}>" +
            @"|</?(?:arg_key|arg_value)\s*>" +
            @"|<\|tool_call_(?:start|end|begin)\|>|<\|tool_sep\|>" +
            @"|<\|tool_calls_section_(?:begin|end)\|>" +
            @"|<\|tool_call_argument_begin\|>" +
            @"|<\|(?:channel|message|call|end|start|return)\|>" +
            @"|<｜tool▁(?:calls▁begin|calls▁end|call▁begin|call▁end|sep)｜>" +
            @"|\[/?tool_call\]" +
            @"|<\|(?:tool_call|/tool_call|tool_calls_start|tool_calls_end|action_start|action_end|plugin)\|>" +
            @"|<\|(?:im_start|im_end|begin_of_text|end_of_text|eot_id|eom_id|end_of_turn|assistant|user|system|START_OF_TURN_TOKEN|CHATBOT_TOKEN|END_OF_TURN_TOKEN)\|>" +
            @"|</?(?:start_of_turn|end_of_turn)\s*>" +
            @"|</?function_call\b[^>]{0,512}>" +
            @"|</?(?:toolcall|tool-call|functioncall)\b[^>]{0,512}>" +
            @"|<\|(?:start_header_id|end_header_id|python_start|python_end|constrain)\|>" +
            @"|<\uFF5C(?:begin|end)\u2581of\u2581sentence\uFF5C>" +
            @"|</?(?:tool_output|tool_response|tool_result|function_results|function_result)\b[^>]{0,512}>" +
            @"|</?minimax:tool_call\s*>" +
            @"|\[/?(?:TOOL_RESULT|TOOL_RESPONSE|FUNCTION_RESULT|FUNCTION_RESULTS|TOOL_RESULTS)\]";

        // The literal marker a protocol pattern cannot match
        // without, derived from the pattern itself: the first
        // alphabetic run after the opening punctuation. A
        // pattern whose marker is absent from the text is
        // skipped instead of regex-scanning the whole reply.
        private static bool PatternMarkerPresent(string text,
            string pattern)
        {
            string marker = null;
            if (pattern.StartsWith("```",
                    StringComparison.Ordinal))
                return text.IndexOf("```",
                    StringComparison.Ordinal) >= 0;
            else if (pattern.IndexOf("think",
                    StringComparison.Ordinal) >= 0)
                return text.IndexOf("<think",
                           StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("<reasoning",
                           StringComparison.OrdinalIgnoreCase) >= 0;
            else if (pattern.IndexOf("toolcall",
                    StringComparison.Ordinal) >= 0)
                return text.IndexOf("toolcall",
                           StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("tool-call",
                           StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("functioncall",
                           StringComparison.OrdinalIgnoreCase) >= 0;
            else if (pattern.IndexOf("<call",
                    StringComparison.Ordinal) >= 0)
                marker = "<call";
            else if (pattern.IndexOf("<result",
                    StringComparison.Ordinal) >= 0)
                marker = "<result";
            else if (pattern.IndexOf("omnix_tool",
                    StringComparison.Ordinal) >= 0)
                marker = "omnix_tool";
            else if (pattern.IndexOf("function_calls",
                    StringComparison.Ordinal) >= 0)
                marker = "function_calls";
            else if (pattern.IndexOf("tool_calls_section",
                    StringComparison.Ordinal) >= 0)
                marker = "tool_calls_section";
            else if (pattern.IndexOf("tool_call_begin",
                    StringComparison.Ordinal) >= 0)
                marker = "tool_call_begin";
            else if (pattern.IndexOf("tool_call_start",
                    StringComparison.Ordinal) >= 0)
                marker = "tool_call_start";
            else if (pattern.IndexOf("tool\u2581call",
                    StringComparison.Ordinal) >= 0)
                marker = "tool\u2581call";
            else if (pattern.IndexOf("arg_key",
                    StringComparison.Ordinal) >= 0)
                marker = "arg_key";
            else if (pattern.IndexOf("TOOL_RESULTS",
                    StringComparison.Ordinal) >= 0)
                marker = "TOOL_RESULTS";
            else if (pattern.IndexOf("tool_code",
                    StringComparison.Ordinal) >= 0)
                marker = "tool_code";
            else if (pattern.IndexOf("action_start",
                    StringComparison.Ordinal) >= 0)
                marker = "action_start";
            else if (pattern.IndexOf("tool_calls_start",
                    StringComparison.Ordinal) >= 0)
                marker = "tool_calls_start";
            else if (pattern.IndexOf("tool_call\\|",
                    StringComparison.Ordinal) >= 0)
                marker = "<|tool_call|>";
            else if (pattern.IndexOf("functions\\.",
                    StringComparison.Ordinal) >= 0)
                marker = "<|channel|>";
            else if (pattern.IndexOf("Action Input",
                    StringComparison.Ordinal) >= 0)
                marker = "Action Input";
            else if (pattern.IndexOf("Action:",
                    StringComparison.Ordinal) >= 0)
                marker = "Action:";
            else if (pattern.IndexOf("Observation",
                    StringComparison.Ordinal) >= 0)
                return text.IndexOf("Observation:",
                           StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("Tool output:",
                           StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("Tool result:",
                           StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("Tool response:",
                           StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("Function result:",
                           StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("Function output:",
                           StringComparison.OrdinalIgnoreCase) >= 0;
            else if (pattern.IndexOf("antml:",
                    StringComparison.Ordinal) >= 0)
                marker = "antml:";
            else if (pattern.IndexOf("invoke",
                    StringComparison.Ordinal) >= 0)
                marker = "invoke";
            else if (pattern.IndexOf("parameter",
                    StringComparison.Ordinal) >= 0)
                marker = "parameter";
            else if (pattern.IndexOf("tool_call",
                    StringComparison.Ordinal) >= 0)
                marker = "tool_call";
            else if (pattern.IndexOf("function",
                    StringComparison.Ordinal) >= 0)
                return text.IndexOf("<function",
                           StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("<tool",
                           StringComparison.OrdinalIgnoreCase) >= 0;
            if (marker == null) return true;
            return text.IndexOf(marker,
                StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Removes tool-protocol markup (invoke / parameter /
        /// function_calls / antml:* / &lt;function=name&gt; / tool_call
        /// markers, closed, unterminated or stray) from model text
        /// before it becomes the final persisted answer or a streamed
        /// delta. Valid whitelisted calls are unaffected: Parse()
        /// runs first and executes them; this only cleans text that
        /// is about to be shown. A markup-only reply strips to empty,
        /// which the gateway reports honestly instead of showing XML.
        /// Text with no protocol markup is returned unchanged.</summary>
        public static string StripProtocolMarkup(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            // Chat-template/SSE wrapper around a call (or
            // prose): unwrap first so the whole-reply shape
            // checks below judge the call itself, and the
            // special tokens never reach the chat.
            text = UnwrapChatTemplate(text);
            // Bare JSON tool text ({"tool":...} / {"address":...})
            // as the WHOLE reply is protocol, never an answer:
            // it reached the chat verbatim in Ali's v0.3 log when
            // the call did not parse/execute. Valid calls are
            // executed by Parse first; this only cleans display.
            // BOM/ZWSP/bidi wrappers and a trailing ";" are the
            // same whole-reply protocol wearing invisible
            // punctuation; each previously leaked verbatim.
            string trimmed = text.Trim()
                .Trim('\uFEFF', '\u200B', '\u200E', '\u200F',
                    '\u202A', '\u202B', '\u202C', '\u2066',
                    '\u2067', '\u2068', '\u2069', ' ', '\t',
                    '\r', '\n')
                .TrimEnd(';', ' ', '\t', '\r', '\n');
            if (trimmed.StartsWith("[TOOL_CALLS]",
                    StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed.Substring(
                    "[TOOL_CALLS]".Length).Trim()
                    .TrimEnd(';', ' ', '\t', '\r', '\n');
            if ((trimmed.StartsWith("{", StringComparison.Ordinal) ||
                 trimmed.StartsWith("[", StringComparison.Ordinal) ||
                 trimmed.StartsWith("{“", StringComparison.Ordinal)) &&
                (trimmed.EndsWith("}", StringComparison.Ordinal) ||
                 trimmed.EndsWith("]", StringComparison.Ordinal) ||
                 trimmed.EndsWith("”}", StringComparison.Ordinal)))
            {
                // Array-of-calls wrapper: judge the first object.
                string candidate = trimmed;
                if (candidate.StartsWith("[",
                        StringComparison.Ordinal))
                {
                    string balanced = FirstBalancedObject(candidate);
                    if (balanced != null) candidate = balanced;
                }
                JObject bare = TryParseObject(candidate) ??
                    TryParseObject(RepairJson(candidate));
                if (bare != null)
                {
                    // Envelope keys are case-insensitive like
                    // argument keys: {"Tool":...,"Args":...} is
                    // the same protocol, never answer text. A
                    // non-string tool value ({"tool":123}) is
                    // still protocol shape, never an answer.
                    bool toolShape =
                        TokenCI(bare, "tool") != null ||
                        TokenCI(bare, "tool_name") != null ||
                        TokenCI(bare, "toolName") != null ||
                        TokenCI(bare, "function_call") != null ||
                        TokenCI(bare, "tool_call") != null ||
                        TokenCI(bare, "tool_calls") != null ||
                        TokenCI(bare, "functionCall") != null ||
                        TokenCI(bare, "toolUse") != null ||
                        TokenCI(bare, "choices") != null ||
                        (TokenCI(bare, "message") is JObject &&
                         TokenCI((JObject)TokenCI(bare, "message"),
                             "tool_calls") != null) ||
                        (FirstStringCI(bare, "fn", "call",
                             "invoke") != null &&
                         (TokenCI(bare, "argv") != null ||
                          TokenCI(bare, "with") != null ||
                          TokenCI(bare, "arguments") != null ||
                          TokenCI(bare, "args") != null)) ||
                        (TokenCI(bare, "action_input") != null &&
                         FirstStringCI(bare, "action") != null) ||
                        (TokenCI(bare, "function") is JObject) ||
                        (FirstStringCI(bare, "name", "function") !=
                             null &&
                         (TokenCI(bare, "args") != null ||
                          TokenCI(bare, "arguments") != null ||
                          TokenCI(bare, "parameters") != null ||
                          TokenCI(bare, "input") != null));
                    if (!toolShape)
                    {
                        // Any envelope Parse recognises as a
                        // whitelisted call (candidates/output/
                        // delta/function_name/args_json/data
                        // wrappers...) is protocol as a whole
                        // reply, even when the key list above
                        // does not name its respelling.
                        ToolCall parsedWhole = Parse(trimmed);
                        if (parsedWhole != null &&
                            ToolNames.IsWhitelisted(
                                ToolNames.Normalize(
                                    parsedWhole.Name)))
                            toolShape = true;
                    }
                    if (!toolShape && bare.Count == 1)
                    {
                        foreach (var prop in bare.Properties())
                            if (ToolNames.IsWhitelisted(
                                    ToolNames.Normalize(prop.Name)))
                                toolShape = true;
                    }
                    // Same allowlist as bare-read inference:
                    // {"address":"A1","value":5} is answer JSON
                    // Parse refused to guess into a write, so
                    // display must not silently eat it either.
                    if (toolShape || IsBareAddressObject(bare) ||
                        IsEchoObject(bare))
                        return "";
                }
            }
            // Whole reply wearing a blockquote marker or a
            // /* comment */ prefix, a key=value call, or an
            // envelope too deep to parse: still protocol,
            // never an answer. Each leaked verbatim while
            // Parse executed (or repair-judged) the call.
            {
                string unwrapped = trimmed;
                if (unwrapped.StartsWith(">",
                        StringComparison.Ordinal))
                    unwrapped = unwrapped.TrimStart(
                        '>', ' ', '\t');
                if (unwrapped.StartsWith("/*",
                        StringComparison.Ordinal))
                {
                    int commentEnd = unwrapped.IndexOf(
                        "*/", StringComparison.Ordinal);
                    if (commentEnd >= 0)
                        unwrapped = unwrapped.Substring(
                            commentEnd + 2).Trim();
                }
                if (unwrapped != trimmed)
                {
                    ToolCall prefixed = Parse(unwrapped);
                    if (prefixed != null &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(
                                prefixed.Name)))
                        return "";
                }
                if (trimmed.IndexOf('=') >= 0 &&
                    ParseKeyValueStyle(trimmed) != null)
                    return "";
                // Whole-envelope only: a complete envelope
                // plus trailing prose is judged by embedded
                // removal below, which keeps the prose; this
                // check ate "Done." after an executed call.
                if ((trimmed.EndsWith("}",
                         StringComparison.Ordinal) ||
                     trimmed.EndsWith("]",
                         StringComparison.Ordinal)) &&
                    NamedMalformedEnvelope(trimmed) != null &&
                    TryParseObject(trimmed) == null &&
                    TryParseObject(
                        RepairJson(trimmed)) == null)
                    return "";
            }
            // Whole reply is one function-style call, or a
            // run of bare tool JSON objects (two calls /
            // NDJSON): protocol, never an answer. Valid
            // calls execute via Parse first; this only
            // cleans display of a rejected/unknown one,
            // which previously leaked verbatim.
            {
                ToolCall wholeFn = ParseFunctionStyle(trimmed);
                if (wholeFn != null &&
                    ToolNames.IsWhitelisted(
                        ToolNames.Normalize(wholeFn.Name)))
                    return "";
                // Whole reply is a name-line call or a
                // truncated function call (stream cut before
                // the closing paren): protocol, never an
                // answer. Kwargs/quote inside the parens
                // distinguish it from prose naming a tool.
                var wholeName = OMNIX.Core.Util.RegexGuard
                    .Match(trimmed,
                        @"^([A-Za-z_][A-Za-z0-9_.:/-]*)\s*:?\s*\r?\n\s*(?:```(?:json)?[ \t]*\r?\n)?\s*\{");
                if (wholeName.Success &&
                    ToolNames.IsWhitelisted(ToolNames.Normalize(
                        wholeName.Groups[1].Value)))
                    return "";
                var truncatedFn = OMNIX.Core.Util.RegexGuard
                    .Match(trimmed,
                        @"^([A-Za-z_][A-Za-z0-9_.:/-]*)\s*\((.*)$",
                        System.Text.RegularExpressions
                            .RegexOptions.Singleline);
                if (truncatedFn.Success &&
                    ToolNames.IsWhitelisted(ToolNames.Normalize(
                        truncatedFn.Groups[1].Value)) &&
                    (truncatedFn.Groups[2].Value
                         .IndexOf('=') >= 0 ||
                     truncatedFn.Groups[2].Value
                         .IndexOf('"') >= 0) &&
                    truncatedFn.Groups[2].Value
                        .IndexOf(')') < 0)
                    return "";
                // Whole reply is a YAML call, a fenced call
                // in a non-tool fence language (```python),
                // or an unclosed fence around a call: Parse
                // executes it, display must not leak it raw.
                // Ordinary YAML/code answers parse to no
                // whitelisted call and stay untouched.
                if (trimmed.StartsWith("tool:",
                        StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("name:",
                        StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("- tool:",
                        StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("- name:",
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (ParseYamlStyle(trimmed) != null)
                        return "";
                }
                // Whole-reply TOML / URL-encoded envelope:
                // Parse executes it, display leaked it raw.
                // Ordinary TOML/URL prose parses to no
                // whitelisted call and stays untouched.
                if ((trimmed.IndexOf("[tool]",
                         StringComparison
                             .OrdinalIgnoreCase) >= 0 &&
                     ParseTomlStyle(trimmed) != null) ||
                    (trimmed.StartsWith("%7B",
                         StringComparison
                             .OrdinalIgnoreCase) &&
                     trimmed.IndexOf(' ') < 0 &&
                     Parse(trimmed) != null))
                    return "";
                // HTML wrapper around one call
                // (<details><summary>Tool</summary>{env}
                // </details>, <pre><code>{env}</code></pre>,
                // <div class="tool-call">{env}</div>): Parse
                // executed the inner call, display left the
                // empty tags. Only when peeling wrapper tags
                // leaves exactly a whitelisted call; ordinary
                // HTML answers stay untouched.
                if (trimmed.StartsWith("<",
                        StringComparison.Ordinal))
                {
                    string peeled = trimmed;
                    for (int peel = 0; peel < 8; peel++)
                    {
                        var open = OMNIX.Core.Util
                            .RegexGuard.Match(peeled,
                                @"^<(?:details|summary|pre|code|div|span|p)\b[^>]{0,256}>",
                                System.Text
                                    .RegularExpressions
                                    .RegexOptions.IgnoreCase);
                        var close = OMNIX.Core.Util
                            .RegexGuard.Match(peeled,
                                @"</(?:details|summary|pre|code|div|span|p)\s*>$",
                                System.Text
                                    .RegularExpressions
                                    .RegexOptions.IgnoreCase);
                        if (!open.Success &&
                            !close.Success)
                            break;
                        if (open.Success)
                            peeled = peeled.Substring(
                                open.Length).Trim();
                        if (close.Success)
                            peeled = peeled.Substring(0,
                                peeled.Length -
                                close.Length).Trim();
                    }
                    if (peeled != trimmed &&
                        peeled.Length > 0)
                    {
                        ToolCall wrapped = Parse(peeled);
                        if (wrapped != null &&
                            ToolNames.IsWhitelisted(
                                ToolNames.Normalize(
                                    wrapped.Name)))
                            return "";
                    }
                }
                // Whole-reply named-label call (### Tool: x,
                // **x**, Tool call: x, Dari label + args
                // object): Parse executes it, display leaked
                // the label and args raw. Label at the start
                // and args at the end only, so prose naming
                // a tool stays untouched.
                if ((trimmed.StartsWith("#",
                         StringComparison.Ordinal) ||
                     (trimmed.Length > 0 &&
                      (char.IsSurrogate(trimmed[0]) ||
                       (trimmed[0] >= '\u2600' &&
                        trimmed[0] <= '\u27BF'))) ||
                     trimmed.StartsWith("*",
                         StringComparison.Ordinal) ||
                     trimmed.StartsWith("Tool",
                         StringComparison
                             .OrdinalIgnoreCase) ||
                     trimmed.StartsWith("Function",
                         StringComparison
                             .OrdinalIgnoreCase) ||
                     trimmed.StartsWith(
                         "\u0627\u0628\u0632\u0627\u0631",
                         StringComparison.Ordinal) ||
                     trimmed.StartsWith(
                         "\u0641\u0631\u0627\u062E\u0648\u0627\u0646\u06CC",
                         StringComparison.Ordinal) ||
                     trimmed.StartsWith(
                         "\u0646\u0627\u0645 \u0627\u0628\u0632\u0627\u0631",
                         StringComparison.Ordinal) ||
                     trimmed.StartsWith(
                         "\u0627\u062C\u0631\u0627\u06CC",
                         StringComparison.Ordinal) ||
                     trimmed.StartsWith("tool=",
                         StringComparison
                             .OrdinalIgnoreCase)) &&
                    (trimmed.EndsWith("}",
                         StringComparison.Ordinal) ||
                     trimmed.EndsWith("```",
                         StringComparison.Ordinal)) &&
                    ParseNamedJsonStyle(trimmed) != null)
                    return "";
                // Whole-reply fullwidth / entity-escaped /
                // double-encoded envelope: Parse executes
                // it, display leaked it raw.
                if (trimmed.StartsWith("\uFF5B",
                        StringComparison.Ordinal) ||
                    trimmed.StartsWith("\uFF3B",
                        StringComparison.Ordinal) ||
                    trimmed.StartsWith("\"",
                        StringComparison.Ordinal) ||
                    trimmed.IndexOf("&quot;",
                        StringComparison
                            .OrdinalIgnoreCase) >= 0)
                {
                    ToolCall wholeEncoded = Parse(trimmed);
                    if (wholeEncoded != null &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(
                                wholeEncoded.Name)))
                        return "";
                }
                if (trimmed.StartsWith("```",
                        StringComparison.Ordinal))
                {
                    // Judge the fence body directly; a full
                    // Parse here doubled the fuzz sweep cost.
                    string fenceBody = trimmed;
                    int firstLineEnd =
                        fenceBody.IndexOf('\n');
                    if (firstLineEnd >= 0)
                        fenceBody = fenceBody.Substring(
                            firstLineEnd + 1).Trim();
                    string fenceRest = "";
                    int fenceClose = fenceBody.IndexOf(
                        "```", StringComparison.Ordinal);
                    if (fenceClose >= 0)
                    {
                        fenceRest = fenceBody.Substring(
                            fenceClose + 3).Trim();
                        fenceBody = fenceBody.Substring(0,
                            fenceClose).Trim();
                    }
                    ToolCall fenceCall =
                        ParseJsonStyle(fenceBody) ??
                        ParseFunctionStyle(fenceBody) ??
                        ParseYamlStyle(fenceBody) ??
                        ParseTomlStyle(fenceBody);
                    // Entity/double-encoded/fullwidth fence
                    // body is the same protocol one layer
                    // deeper; ordinary code fences untouched.
                    if (fenceCall == null &&
                        (fenceBody.StartsWith("\"",
                             StringComparison.Ordinal) ||
                         fenceBody.StartsWith("\uFF5B",
                             StringComparison.Ordinal) ||
                         fenceBody.IndexOf("&quot;",
                             StringComparison
                                 .OrdinalIgnoreCase) >= 0))
                        fenceCall = Parse(fenceBody);
                    if (fenceCall != null &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(
                                fenceCall.Name)))
                        return fenceRest;
                }
                // Truncated tool envelope (stream cut before
                // the closing brace): protocol, never an
                // answer. A truncated ordinary JSON object
                // naming no whitelisted tool stays.
                if (trimmed.StartsWith("{",
                        StringComparison.Ordinal) &&
                    FirstBalancedObject(trimmed) == null)
                {
                    var truncName = OMNIX.Core.Util.RegexGuard
                        .Match(trimmed,
                            @"\""(?:tool|name)\""\s*:\s*\""([A-Za-z_][A-Za-z0-9_.:/-]*)\""");
                    if (truncName.Success &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(
                                truncName.Groups[1].Value)))
                        return "";
                }
                if (trimmed.StartsWith("{",
                        StringComparison.Ordinal))
                {
                    string rest = trimmed;
                    bool allTool = true;
                    int objects = 0;
                    while (rest.Length > 0 && objects < 8)
                    {
                        string balanced =
                            FirstBalancedObject(rest);
                        if (balanced == null ||
                            !rest.StartsWith(balanced,
                                StringComparison.Ordinal))
                        { allTool = false; break; }
                        JObject obj = TryParseObject(balanced) ??
                            TryParseObject(
                                RepairJson(balanced));
                        if (obj == null ||
                            (TokenCI(obj, "tool") == null &&
                             TokenCI(obj, "tool_name") == null &&
                             TokenCI(obj, "function_call") == null &&
                             TokenCI(obj, "tool_calls") == null &&
                             !(FirstStringCI(obj, "name",
                                   "function") != null &&
                               (TokenCI(obj, "args") != null ||
                                TokenCI(obj, "arguments") != null ||
                                TokenCI(obj, "parameters") != null ||
                                TokenCI(obj, "input") != null)) &&
                             !IsBareAddressObject(obj)))
                        { allTool = false; break; }
                        objects++;
                        rest = rest.Substring(balanced.Length)
                            .Trim().TrimStart(';', ',').Trim();
                    }
                    if (allTool && objects > 0 &&
                        rest.Length == 0)
                        return "";
                }
            }
            // Echoed result / real call objects embedded in
            // prose/fences: remove the balanced object
            // itself; it is protocol, never answer text
            // ("I will write it. {\"tool\":...}" leaked the
            // envelope after Parse executed it). Ordinary
            // result/answer JSON is not a candidate: removal
            // needs an echo shape or an envelope naming a
            // whitelisted tool.
            if (text.IndexOf('{') >= 0 &&
                (text.IndexOf("tool_result",
                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("function_result",
                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("functionResponse",
                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("\"result\"",
                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("\"response\"",
                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("\"tool\"",
                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("\"tool_name\"",
                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("\"function_call\"",
                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                 text.IndexOf("\"tool_calls\"",
                     StringComparison.OrdinalIgnoreCase) >= 0 ||
                 (text.IndexOf("\"name\"",
                      StringComparison.OrdinalIgnoreCase) >= 0 &&
                  (text.IndexOf("\"args\"",
                       StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("\"arguments\"",
                       StringComparison.OrdinalIgnoreCase) >= 0))) &&
                // Whole-reply object already judged above;
                // embedded removal needs prose/fence around
                // it (also keeps the fuzz sweep fast).
                FirstBalancedObject(text.Trim()) !=
                    text.Trim())
            {
                foreach (string candidate in
                         ExtractCallObjects(text))
                {
                    JObject candidateObj =
                        TryParseObject(candidate) ??
                        TryParseObject(RepairJson(candidate));
                    bool remove = candidateObj != null &&
                        IsEchoObject(candidateObj);
                    if (!remove && candidateObj != null &&
                        (TokenCI(candidateObj, "tool") != null ||
                         TokenCI(candidateObj,
                             "tool_name") != null ||
                         TokenCI(candidateObj,
                             "function_call") != null ||
                         TokenCI(candidateObj,
                             "tool_calls") != null ||
                         (TokenCI(candidateObj, "name") != null &&
                          (TokenCI(candidateObj, "args") != null ||
                           TokenCI(candidateObj,
                               "arguments") != null ||
                           TokenCI(candidateObj,
                               "parameters") != null ||
                           TokenCI(candidateObj,
                               "input") != null))))
                    {
                        ToolCall embeddedCall =
                            ParseJsonStyle(candidate);
                        remove = embeddedCall != null &&
                            ToolNames.IsWhitelisted(
                                ToolNames.Normalize(
                                    embeddedCall.Name));
                    }
                    if (remove)
                    {
                        int at = text.IndexOf(candidate,
                            StringComparison.Ordinal);
                        if (at >= 0)
                            text = text.Remove(at,
                                candidate.Length);
                    }
                }
                // Empty fence scar the removal leaves.
                text = OMNIX.Core.Util.RegexGuard.Replace(
                    text,
                    @"```(?:json|tool|function|omnix_tool)?[ \t]*\s*```",
                    "");
                if (text.Trim().Length == 0) return "";
                text = text.Trim();
            }
            // Prefix scar the embedded removal leaves
            // ("Assistant:", Dari tool label, "1.", "-",
            // "- [ ]" alone): protocol punctuation, never
            // an answer. Only when nothing else remains.
            {
                string scar = text.Trim();
                if (scar.Length > 0 && scar.Length <= 32 &&
                    OMNIX.Core.Util.RegexGuard.Match(scar,
                        @"^(?:(?:Assistant|System|User|Example(?: tool call)?|Sample(?: call)?|Previous tool call|Do not run(?: this)?|e\.g\.)\s*[:\uFF1A]|(?:print|console\.log)\(\s*\)|(?:[\u2600-\u27BF]|[\uD800-\uDBFF][\uDC00-\uDFFF])\uFE0F?|(?:\u0641\u0631\u0627\u062E\u0648\u0627\u0646\u06CC \u0627\u0628\u0632\u0627\u0631|\u0646\u0627\u0645 \u0627\u0628\u0632\u0627\u0631|\u0627\u062C\u0631\u0627\u06CC \u0627\u0628\u0632\u0627\u0631|\u0627\u0628\u0632\u0627\u0631)\s*[:\uFF1A]|[0-9]{1,3}[.)]|-|-\s*\[[ xX]\])$",
                        System.Text.RegularExpressions
                            .RegexOptions.IgnoreCase)
                        .Success)
                    return "";
            }
            // Named-tag-as-tool blocks (<write_to_cell .../>):
            // whitelisted tag names only, so ordinary HTML in
            // an answer is never eaten.
            text = StripNamedTagToolCalls(text);
            if (text.Trim().Length == 0) return "";
            // Marker gate: ordinary prose/code containing '<'
            // (a<b, HTML) used to run all 25 protocol regexes
            // over the whole reply on every streamed completion.
            // No protocol marker, no regex pass at all.
            if (text.IndexOf("omnix_tool", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("tool_call", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("function_calls", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("invoke", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("parameter", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("antml:", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<function", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<tool", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("tool▁call", StringComparison.Ordinal) < 0 &&
                text.IndexOf("tool_call_begin", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<arg_key>", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("Action Input:", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<|channel|>", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<|message|>", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("tool_code", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("action_start", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<|tool_call|>", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("tool_calls_start", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("Action:", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("START_ACTION", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<|tool|>", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("[ARGS]", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("TOOL_RESULTS", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("im_start", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("start_of_turn", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<|assistant|>", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("begin_of_text", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("```tool", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("```function", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<think", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<reasoning", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<call", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("<result", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("start_header_id", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("python_start", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("tool_result", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("function_result", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("Observation:", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("Tool output:", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("Tool response:", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("Function output:", StringComparison.OrdinalIgnoreCase) < 0)
                return text;
            var options = System.Text.RegularExpressions.RegexOptions.Singleline |
                          System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            string stripped = text;
            // Block patterns are quadratic on unclosed-marker
            // floods (fuzz: 20k unclosed <invoke> hung minutes).
            // Time-box each pass; on timeout the first marker
            // onward is protocol, never answer prose.
            try
            {
                // Speed: 33 regex passes over every marker-
                // bearing reply dominated the fuzz sweep
                // (~1ms/input). Each pattern names a marker
                // it cannot match without; skip absent ones.
                foreach (string pattern in ProtocolBlockPatterns)
                {
                    if (!PatternMarkerPresent(stripped, pattern))
                        continue;
                    stripped = System.Text.RegularExpressions.Regex.Replace(
                        stripped, pattern, "", options,
                        StripRegexTimeout);
                }
                foreach (string pattern in ProtocolTailPatterns)
                {
                    if (!PatternMarkerPresent(stripped, pattern))
                        continue;
                    stripped = System.Text.RegularExpressions.Regex.Replace(
                        stripped, pattern, "", options,
                        StripRegexTimeout);
                }
                stripped = System.Text.RegularExpressions.Regex.Replace(
                    stripped, ProtocolStrayPattern, "", options,
                    StripRegexTimeout);
            }
            catch (System.Text.RegularExpressions
                       .RegexMatchTimeoutException)
            {
                return TruncateAtFirstMarker(text);
            }
            if (stripped == text) return text;
            // Collapse the blank-line scar a removed block leaves.
            stripped = OMNIX.Core.Util.RegexGuard.Replace(
                stripped, @"[ \t]+\r?\n", "\n");
            stripped = OMNIX.Core.Util.RegexGuard.Replace(
                stripped, @"(\r?\n){3,}", "\n\n");
            return stripped.Trim();
        }

        private static ToolCall ParseJsonStyle(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            string text = StripCodeFence(body.Trim());
            JObject obj = TryParseObject(text) ??
                TryParseObject(RepairJson(text));
            if (obj != null)
            {
                ToolCall parsed = ParseJsonObject(obj, false);
                // Bare NaN/Infinity re-serializes as the
                // string "NaN" and would pass schema as
                // literal text written into the cell. Keep
                // the named call but hand validation a
                // non-finite args document, so the bounded
                // repair turn teaches a finite JSON number
                // instead of an empty final answer.
                if (parsed != null &&
                    !string.IsNullOrEmpty(parsed.Name) &&
                    (ContainsBareNonFinite(text) ||
                     ContainsOverflowNumber(text)))
                    parsed.ArgumentsJson =
                        "{\"__nonfinite\":NaN}";
                // Duplicate keys anywhere in the envelope:
                // last-wins silently picked one of two
                // sheets/values/tools. Keep the name for
                // repair, hand validation a sentinel.
                else if (parsed != null &&
                    !string.IsNullOrEmpty(parsed.Name) &&
                    HasDuplicateKeys(text))
                    parsed.ArgumentsJson =
                        "{\"__duplicate_key\":true}";
                return parsed;
            }
            // Truncated output (finish_reason=length / stream cut):
            // salvage only a purely structural truncation (missing
            // closers, not mid-string). A READ executes salvaged
            // and saves a repair round; a write/plan is returned
            // flagged SalvagedTruncated so the gateway rejects it
            // into the bounded repair turn. Returning null here
            // made the truncated write a silent EMPTY final
            // answer (strip removes the envelope): no execution,
            // no repair, nothing on screen.
            string closed = CloseTruncatedJson(text);
            if (closed != null)
            {
                obj = TryParseObject(closed) ??
                    TryParseObject(RepairJson(closed));
                if (obj != null)
                {
                    ToolCall salvaged =
                        ParseJsonObject(obj, true);
                    if (salvaged != null &&
                        !string.IsNullOrEmpty(salvaged.Name) &&
                        salvaged.ArgumentsJson !=
                            "Echoed tool result")
                    {
                        salvaged.SalvagedTruncated = true;
                        // A salvaged write/plan must never
                        // execute half-specified even if a
                        // caller ignores the flag: sentinel
                        // args fail schema validation, the
                        // gateway repair turn re-asks whole.
                        if (ToolNames.IsWriteTool(
                                ToolNames.Normalize(
                                    salvaged.Name)) ||
                            salvaged.Name ==
                                ToolNames.SubmitExecutionPlan)
                            salvaged.ArgumentsJson =
                                "{\"__truncated\":true}";
                        return salvaged;
                    }
                    if (salvaged != null &&
                        salvaged.ArgumentsJson ==
                            "Echoed tool result")
                        return salvaged;
                }
            }
            // Mid-string truncation, or a complete envelope too
            // deep/malformed to parse (200-deep nested value):
            // the envelope still names its tool. Return that
            // name with a sentinel args document so schema
            // validation earns the bounded repair turn with the
            // exact error, instead of null + raw JSON leaking
            // into chat as the final answer. Whole-envelope
            // shape only (starts with { or [): prose quoting a
            // tool name never reaches here as a call.
            return NamedMalformedEnvelope(text);
        }

        private static bool IsSentinelMalformed(ToolCall call)
        {
            return call != null &&
                (call.ArgumentsJson ==
                     "{\"__truncated\":true}" ||
                 call.ArgumentsJson ==
                     "{\"__malformed\":true}");
        }

        // Any sentinel args document: embedded extraction
        // must never execute one as a valid correction
        // (duplicate-key / non-finite first call shadowed
        // the valid second call, or executed ambiguous).
        private static bool IsSentinelArgs(ToolCall call)
        {
            return IsSentinelMalformed(call) ||
                (call != null &&
                 (call.ArgumentsJson ==
                      "{\"__duplicate_key\":true}" ||
                  call.ArgumentsJson ==
                      "{\"__nonfinite\":NaN}"));
        }

        private static ToolCall NamedMalformedEnvelope(
            string text)
        {
            string trimmed = (text ?? "").Trim()
                .TrimStart('\uFEFF', '\u200B');
            if (!trimmed.StartsWith("{",
                    StringComparison.Ordinal) &&
                !trimmed.StartsWith("[",
                    StringComparison.Ordinal))
                return null;
            // "[INST]{call}" is a template wrapper and a
            // complete "[{...}]" array envelope is judged
            // by the array paths: neither is a malformed
            // envelope, and a sentinel here shadowed the
            // real call inside both.
            if (trimmed.StartsWith("[",
                    StringComparison.Ordinal) &&
                (trimmed.Length < 2 ||
                 (trimmed[1] != '{' &&
                  !char.IsWhiteSpace(trimmed[1])) ||
                 trimmed.EndsWith("]",
                     StringComparison.Ordinal)))
                return null;
            // The name key sits in the envelope head; a
            // "tool" string buried deep in a value is data.
            string head = trimmed.Length > 1024
                ? trimmed.Substring(0, 1024) : trimmed;
            var nameMatch = OMNIX.Core.Util.RegexGuard.Match(
                head,
                "[\"'\\u201C](?:tool|name|function|" +
                "tool_name|function_name)[\"'\\u201D]" +
                "\\s*[:=]\\s*[\"'\\u201C]" +
                "([A-Za-z_][A-Za-z0-9_.:/-]*)",
                System.Text.RegularExpressions
                    .RegexOptions.IgnoreCase);
            if (!nameMatch.Success) return null;
            string name = ToolNames.Normalize(
                nameMatch.Groups[1].Value);
            if (!ToolNames.IsWhitelisted(name)) return null;
            bool truncated =
                CloseTruncatedJson(trimmed) != null ||
                FirstBalancedObject(trimmed) == null;
            return new ToolCall
            {
                Name = name,
                ArgumentsJson = truncated
                    ? "{\"__truncated\":true}"
                    : "{\"__malformed\":true}",
                SalvagedTruncated = truncated
            };
        }

        // Append the missing closers for a JSON text cut off at the
        // output limit. Returns null when the cut is mid-string, when
        // brackets mismatch, or when a complete value is followed by
        // prose (not a truncation at all).
        internal static string CloseTruncatedJson(string text)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                text.Length > 4 * MaxArgumentsChars) return null;
            var stack = new List<char>();
            bool inString = false, escape = false, started = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (ch == '\\') escape = true;
                    else if (ch == '"') inString = false;
                    continue;
                }
                if (ch == '"') { inString = true; started = true; continue; }
                if (ch == '{' || ch == '[')
                { stack.Add(ch); started = true; continue; }
                if (ch == '}' || ch == ']')
                {
                    if (stack.Count == 0) return null;
                    char open = stack[stack.Count - 1];
                    if ((open == '{') != (ch == '}')) return null;
                    stack.RemoveAt(stack.Count - 1);
                    if (stack.Count == 0 &&
                        text.Substring(i + 1).Trim().Length > 0)
                        return null; // complete value + prose
                    continue;
                }
            }
            if (!started || inString || stack.Count == 0) return null;
            var sb = new StringBuilder(text.TrimEnd());
            // A dangling comma before the cut is repaired by RepairJson
            // once closers exist; a dangling colon/key stays invalid
            // and the parse below rejects it.
            for (int i = stack.Count - 1; i >= 0; i--)
                sb.Append(stack[i] == '{' ? '}' : ']');
            return sb.ToString();
        }

        // Echoed result envelope (tool_result / Gemini
        // functionResponse / role:tool): never a call,
        // whatever call JSON it quotes inside.
        private static bool IsEchoObject(JObject obj)
        {
            if (obj == null) return false;
            string echoType = FirstStringCI(obj, "type");
            if (echoType != null &&
                (echoType.Equals("tool_result",
                     StringComparison.OrdinalIgnoreCase) ||
                 echoType.Equals("function_response",
                     StringComparison.OrdinalIgnoreCase) ||
                 echoType.Equals("tool_response",
                     StringComparison.OrdinalIgnoreCase) ||
                 echoType.Equals("tool_output",
                     StringComparison.OrdinalIgnoreCase) ||
                 echoType.Equals("function_call_output",
                     StringComparison.OrdinalIgnoreCase) ||
                 echoType.Equals("tool_results",
                     StringComparison.OrdinalIgnoreCase) ||
                 echoType.Equals("function_result",
                     StringComparison.OrdinalIgnoreCase) ||
                 echoType.Equals("tool_call_output",
                     StringComparison.OrdinalIgnoreCase)))
                return true;
            if (TokenCI(obj, "functionResponse") != null ||
                TokenCI(obj, "toolResult") != null ||
                TokenCI(obj, "toolResults") != null ||
                TokenCI(obj, "tool_result") != null ||
                TokenCI(obj, "function_result") != null)
                return true;
            // {"result":{call}} / {"response":{call}} wrapper:
            // a result/response key whose value is itself a
            // whitelisted call envelope quotes a finished
            // call; embedded extraction re-executed it.
            // Ordinary answer JSON ({"result":5}) is untouched.
            foreach (string wrapKey in new[]
                     { "result", "response" })
            {
                var wrapped = TokenCI(obj, wrapKey) as JObject;
                if (wrapped == null) continue;
                string innerName = FirstStringCI(wrapped,
                    "tool", "name", "function", "tool_name",
                    "function_name");
                if (innerName != null &&
                    ToolNames.IsWhitelisted(
                        ToolNames.Normalize(innerName)))
                    return true;
            }
            // {"name":"write_to_cell","response":{...}} is the
            // Gemini result part respelled: a name beside a
            // response (and no args/input) is a result, never
            // a fresh call. No whitelisted tool takes a
            // "response" argument.
            if (TokenCI(obj, "response") != null &&
                FirstStringCI(obj, "name", "tool",
                    "function") != null &&
                TokenCI(obj, "args") == null &&
                TokenCI(obj, "arguments") == null &&
                TokenCI(obj, "input") == null &&
                TokenCI(obj, "parameters") == null)
                return true;
            string echoRole = FirstStringCI(obj, "role");
            return echoRole != null &&
                (echoRole.Equals("tool",
                     StringComparison.OrdinalIgnoreCase) ||
                 echoRole.Equals("function",
                     StringComparison.OrdinalIgnoreCase)) &&
                TokenCI(obj, "tool_calls") == null;
        }

        private static ToolCall ParseJsonObject(JObject obj, bool salvaged)
        {
            if (obj == null) return null;
            // Every dialect strong/weak models use for the same call:
            // {"tool","args"} (OMNIX), {"name","arguments"} (OpenAI),
            // {"function","parameters"}, {"tool_name","input"}.
            // Envelope keys are case-insensitive like argument
            // keys: {"Tool":...,"Args":...} parsed to Invalid
            // (and leaked to chat) while {"Sheet":...} worked.
            // Nested provider envelopes weak models copy from
            // API examples: {"function_call":{...}},
            // {"tool_call":{...}}, {"tool_calls":[{...}]},
            // {"id":..,"type":"function","function":{...}}.
            // Embedded-object extraction usually found the
            // inner call, but only within its scan budget and
            // never as the whole-reply shape; unwrap exactly.
            if (IsEchoObject(obj))
                return Invalid("Echoed tool result");
            // MCP envelope weak models copy from tool-server
            // examples: {"method":"tools/call","params":
            // {"name":...,"arguments":{...}}}. The method
            // word alone previously named a bogus tool and
            // the exact call leaked as raw JSON.
            string methodWord = FirstStringCI(obj, "method");
            if (methodWord != null &&
                methodWord.Equals("tools/call",
                    StringComparison.OrdinalIgnoreCase))
            {
                var mcpParams = TokenCI(obj, "params")
                    as JObject;
                if (mcpParams != null)
                {
                    ToolCall mcpCall =
                        ParseJsonObject(mcpParams, salvaged);
                    if (mcpCall != null &&
                        (mcpCall.ArgumentsJson ==
                             "Echoed tool result" ||
                         !string.IsNullOrEmpty(mcpCall.Name)))
                        return mcpCall;
                }
            }
            // HuggingFace generated_text string wrapper
            // around the call JSON.
            string generated = FirstStringCI(obj,
                "generated_text");
            if (generated != null)
            {
                ToolCall generatedCall =
                    ParseJsonStyle(generated.Trim());
                if (generatedCall != null &&
                    ToolNames.IsWhitelisted(
                        ToolNames.Normalize(
                            generatedCall.Name)))
                    return generatedCall;
            }
            foreach (string nestKey in new[]
                     { "function_call", "tool_call",
                       "functionCall", "toolUse", "message",
                       "delta", "output", "content" })
            {
                var nested = TokenCI(obj, nestKey) as JObject;
                if (nested != null)
                {
                    ToolCall innerCall =
                        ParseJsonObject(nested, salvaged);
                    if (innerCall != null &&
                        (innerCall.ArgumentsJson ==
                             "Echoed tool result" ||
                         !string.IsNullOrEmpty(innerCall.Name)))
                        return innerCall;
                }
            }
            // Array envelopes: tool_calls (OpenAI/Cohere),
            // candidates->content->parts (Gemini), content
            // parts (Anthropic/Bedrock). An echo part anywhere
            // in the array poisons the whole envelope: a
            // functionResponse part must never let a sibling
            // or inner name object re-execute as a fresh call.
            foreach (string arrayKey in new[]
                     { "tool_calls", "candidates", "parts",
                       "content", "output" })
            {
                var callsArray = TokenCI(obj, arrayKey)
                    as JArray;
                if (callsArray == null) continue;
                // Two passes: an echo sibling AFTER a valid
                // call part poisons the envelope too; the
                // old first-valid return never scanned it.
                ToolCall firstCall = null;
                int scannedItems = 0;
                foreach (var item in callsArray)
                {
                    if (++scannedItems > 8) break;
                    var nestedItem = item as JObject;
                    if (nestedItem == null) continue;
                    if (IsEchoObject(nestedItem))
                        return Invalid("Echoed tool result");
                    ToolCall innerCall =
                        ParseJsonObject(nestedItem, salvaged);
                    if (innerCall != null &&
                        innerCall.ArgumentsJson ==
                            "Echoed tool result")
                        return innerCall;
                    if (firstCall == null &&
                        innerCall != null &&
                        !string.IsNullOrEmpty(innerCall.Name) &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(innerCall.Name)))
                        firstCall = innerCall;
                }
                if (firstCall != null) return firstCall;
            }
            // Full provider response echoed as text:
            // {"choices":[{"message":{"tool_calls":[...]}}]}.
            var choices = TokenCI(obj, "choices") as JArray;
            if (choices != null)
            {
                ToolCall firstChoice = null;
                foreach (var choice in choices)
                {
                    var choiceObj = choice as JObject;
                    if (choiceObj == null) continue;
                    ToolCall innerCall =
                        ParseJsonObject(choiceObj, salvaged);
                    if (innerCall != null &&
                        innerCall.ArgumentsJson ==
                            "Echoed tool result")
                        return innerCall;
                    if (firstChoice == null &&
                        innerCall != null &&
                        !string.IsNullOrEmpty(innerCall.Name) &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(innerCall.Name)))
                        firstChoice = innerCall;
                }
                if (firstChoice != null) return firstChoice;
            }
            var functionObject = TokenCI(obj, "function")
                as JObject;
            if (functionObject != null)
            {
                ToolCall innerCall =
                    ParseJsonObject(functionObject, salvaged);
                if (innerCall != null &&
                    (innerCall.ArgumentsJson ==
                         "Echoed tool result" ||
                     !string.IsNullOrEmpty(innerCall.Name)))
                    return innerCall;
            }
            string tool = FirstStringCI(obj, "tool", "name",
                "function", "tool_name", "toolName", "functionName",
                "function_name");
            // ReAct object shape {"action":"write_to_cell",
            // "action_input":{...}}: "action" alone is an
            // ordinary answer word, so it names a tool only
            // beside its action_input.
            if (string.IsNullOrWhiteSpace(tool) &&
                TokenCI(obj, "action_input") != null)
                tool = FirstStringCI(obj, "action");
            if (string.IsNullOrWhiteSpace(tool) &&
                TokenCI(obj, "params") != null)
                tool = FirstStringCI(obj, "command", "operation",
                    "method");
            // {"method":"write_to_cell","args":{...}} /
            // {"call":"write_to_cell","params":{...}}: the
            // name word is ordinary answer JSON, so these
            // respellings name a tool ONLY when the value
            // lands on the whitelist ({"method":"GET",...}
            // stays prose, never a repair-burning bogus tool).
            if (string.IsNullOrWhiteSpace(tool) &&
                (TokenCI(obj, "args") != null ||
                 TokenCI(obj, "arguments") != null ||
                 TokenCI(obj, "input") != null))
            {
                string weak = FirstStringCI(obj, "method",
                    "command", "operation");
                if (weak != null && ToolNames.IsWhitelisted(
                        ToolNames.Normalize(weak)))
                    tool = weak;
            }
            // fn/argv, call/with, invoke/arguments envelopes:
            // the name word alone is ordinary answer JSON, so
            // each names a tool only beside its args word.
            if (string.IsNullOrWhiteSpace(tool) &&
                (TokenCI(obj, "argv") != null ||
                 TokenCI(obj, "args") != null))
                tool = FirstStringCI(obj, "fn");
            if (string.IsNullOrWhiteSpace(tool) &&
                (TokenCI(obj, "with") != null ||
                 TokenCI(obj, "arguments") != null ||
                 TokenCI(obj, "args") != null))
                tool = FirstStringCI(obj, "call", "invoke");
            if (string.IsNullOrWhiteSpace(tool) &&
                TokenCI(obj, "params") != null)
            {
                string weak = FirstStringCI(obj, "call",
                    "invoke");
                if (weak != null && ToolNames.IsWhitelisted(
                        ToolNames.Normalize(weak)))
                    tool = weak;
            }
            // Flattened weak envelope
            // ({"call":"write_to_cell","sheet":"S",...}):
            // whitelist value beside other fields names the
            // tool, the rest are the flat args below.
            if (string.IsNullOrWhiteSpace(tool) &&
                obj.Count > 1)
            {
                string weak = FirstStringCI(obj, "call",
                    "invoke", "method", "command",
                    "operation");
                if (weak != null && ToolNames.IsWhitelisted(
                        ToolNames.Normalize(weak)))
                    tool = weak;
            }
            if (string.IsNullOrWhiteSpace(tool))
            {
                // Bare address object (Ali v0.3 log): the model
                // answered with only {"address":"B1:B16"} (or with
                // sheet/range/cell) and no tool name at all. That
                // is unambiguously a bounded Excel read; infer
                // read_document_section and let NormalizeCall
                // convert the address. Read-only inference only:
                // any key beyond sheet/address/range/cell (value,
                // bold, notes…) is never guessed into a read.
                if (IsBareAddressObject(obj))
                    return new ToolCall
                    {
                        Name = ToolNames.ReadDocumentSection,
                        SalvagedTruncated = salvaged,
                        ArgumentsJson = obj.ToString(
                            Formatting.None)
                    };
                // {"write_to_cell": {...args...}} single-key shape,
                // including positional-array and stringified-args
                // values (both previously parsed to null and the
                // raw JSON leaked into chat).
                if (obj.Count == 1)
                {
                    foreach (var prop in obj.Properties())
                    {
                        string candidate = ToolNames.Normalize(prop.Name);
                        if (!ToolNames.IsWhitelisted(candidate))
                            continue;
                        if (prop.Value is JObject)
                            return new ToolCall
                            {
                                Name = candidate,
                                SalvagedTruncated = salvaged,
                                ArgumentsJson = prop.Value.ToString(
                                    Formatting.None)
                            };
                        if (prop.Value is JArray)
                        {
                            JObject mapped;
                            if (ToolSchemas.TryMapPositional(candidate,
                                    (JArray)prop.Value, out mapped))
                                return new ToolCall
                                {
                                    Name = candidate,
                                    SalvagedTruncated = salvaged,
                                    ArgumentsJson = mapped.ToString(
                                        Formatting.None)
                                };
                            continue;
                        }
                        if (prop.Value.Type == JTokenType.String)
                        {
                            string unwrapped = UnwrapArgsString(
                                (string)prop.Value);
                            JObject inner = TryParseObject(unwrapped);
                            if (inner != null)
                                return new ToolCall
                                {
                                    Name = candidate,
                                    SalvagedTruncated = salvaged,
                                    ArgumentsJson = inner.ToString(
                                        Formatting.None)
                                };
                        }
                    }
                }
                return Invalid("Missing tool name");
            }
            JToken argument = TokenCI(obj, "args") ??
                TokenCI(obj, "arguments") ??
                TokenCI(obj, "parameters") ??
                TokenCI(obj, "input") ?? TokenCI(obj, "params") ??
                TokenCI(obj, "kwargs") ??
                TokenCI(obj, "payload") ??
                TokenCI(obj, "action_input") ??
                TokenCI(obj, "tool_input") ??
                TokenCI(obj, "tool_args") ??
                TokenCI(obj, "argv") ??
                TokenCI(obj, "with") ??
                TokenCI(obj, "toolArgs") ??
                TokenCI(obj, "functionArgs") ??
                TokenCI(obj, "function_args") ??
                TokenCI(obj, "tool_arguments") ??
                TokenCI(obj, "args_json") ??
                TokenCI(obj, "arguments_json") ??
                TokenCI(obj, "input_json") ??
                TokenCI(obj, "parameters_json") ??
                TokenCI(obj, "parameter") ??
                TokenCI(obj, "argument");
            // data/body/request object wrappers (REST-shaped
            // envelopes weak models copy): only an OBJECT
            // value, so a flattened string "body" argument
            // (insert_slide) keeps its own meaning; schema
            // validation still judges the unwrapped args.
            if (argument == null)
                foreach (string wrapKey in new[]
                         { "data", "body", "request" })
                {
                    var wrapped = TokenCI(obj, wrapKey)
                        as JObject;
                    if (wrapped != null && wrapped.Count > 0)
                    { argument = wrapped; break; }
                }
            bool argumentEmpty = argument == null ||
                argument.Type == JTokenType.Null ||
                (argument is JObject &&
                    ((JObject)argument).Count == 0) ||
                (argument.Type == JTokenType.String &&
                    string.IsNullOrWhiteSpace((string)argument));
            if (argumentEmpty)
            {
                // Flattened weak-model shape:
                // {"tool":"write_to_cell","sheet":"S","address":"A1"}
                // — the remaining top-level fields ARE the args;
                // discarding them looped on preview errors.
                var flat = new JObject();
                foreach (var prop in obj.Properties())
                    if (!new[]{"tool","name","function","tool_name","toolName","functionName","command","operation","method",
                            "args","arguments","parameters","input","params",
                            "kwargs","payload","action","action_input",
                            "tool_input","tool_args","argv","with","fn","call","invoke","toolArgs","functionArgs","parameter","argument",
                            "function_name","function_args","tool_arguments","args_json","arguments_json","input_json","parameters_json","data","request",
                            "toolUseId","tool_use_id","functionCall","toolUse","choices","message","jsonrpc",
                            "type","id","index","role"}
                            .Contains(FoldKey(prop.Name),
                                StringComparer.OrdinalIgnoreCase))
                        flat[prop.Name] = prop.Value.DeepClone();
                // args:null/{}/"" beside flattened fields must not
                // discard them; with no flat fields the empty
                // argument stands as {} below.
                if (flat.Count > 0) argument = flat;
            }
            else if (argument is JObject)
            {
                // Split shape: some args inside "args", the rest
                // flattened beside it ({"tool":"write_to_cell",
                // "args":{"sheet":"S","address":"A1"},"value":5}).
                // Dropping the flat fields burned repair on
                // missing_required for a value the model sent.
                // Args win on conflict; flat fields only fill gaps.
                var merged = (JObject)argument.DeepClone();
                bool filled = false;
                foreach (var prop in obj.Properties())
                {
                    if (new[]{"tool","name","function","tool_name","toolName","functionName","command","operation","method",
                            "args","arguments","parameters","input","params",
                            "kwargs","payload","action","action_input",
                            "tool_input","tool_args","argv","with","fn","call","invoke","toolArgs","functionArgs","parameter","argument",
                            "function_name","function_args","tool_arguments","args_json","arguments_json","input_json","parameters_json","data","request",
                            "toolUseId","tool_use_id","functionCall","toolUse","choices","message","jsonrpc",
                            "type","id","index","role"}
                            .Contains(FoldKey(prop.Name),
                                StringComparer.OrdinalIgnoreCase))
                        continue;
                    if (prop.Value is JObject &&
                        (CleanKey(prop.Name).Equals("body",
                             StringComparison.OrdinalIgnoreCase) ||
                         CleanKey(prop.Name).Equals("data",
                             StringComparison.OrdinalIgnoreCase) ||
                         CleanKey(prop.Name).Equals("request",
                             StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (TokenCI(merged, prop.Name) != null) continue;
                    merged[prop.Name] = prop.Value.DeepClone();
                    filled = true;
                }
                if (filled) argument = merged;
            }
            // Match native wrapper decoding: some providers JSON-encode
            // args as a string. Decode one layer only; the Gateway
            // still requires a bounded JSON object. args:null / []
            // means no arguments for a READ tool, but for a write or
            // submit_execution_plan it is malformed protocol: silently
            // normalizing it to {} skipped the gateway protocol-repair
            // turn that teaches "args is a JSON OBJECT" and let a
            // half-specified write reach the plan gate instead
            // (PlanRecoveryGatewayRegression). Keep [] / null verbatim
            // there so validation rejects it and repair runs, exactly
            // like native transport. A MISSING args key (argument ==
            // null, no flattened fields either -- e.g. the fenced
            // {"tool":"read_selection"} weak models emit) is the same
            // shape as args:null: {} for a read, malformed "null"
            // for a write/submit. Dereferencing argument.Type here
            // threw NullReferenceException on that shape (CI
            // workspace-startup Prelude, Tools.cs:3213).
            string normalizedTool = ToolNames.Normalize(tool);
            // {"tool":"read_range","args":"اجناس!A4:I4"}: a bare
            // address string is the whole argument of a bounded
            // read; NormalizeCall converts it to coordinates.
            if (normalizedTool == ToolNames.ReadDocumentSection &&
                argument != null &&
                argument.Type == JTokenType.String)
            {
                string addressText = ((string)argument).Trim();
                int r, c, rs, cs;
                string addrSheet;
                if (TryParseA1Range(addressText, out r, out c,
                        out rs, out cs, out addrSheet))
                    argument = new JObject
                    { ["address"] = addressText };
            }
            // Positional args array (args:["S","A1",5]) maps by
            // required schema order when the count is exact and
            // the result schema-validates; otherwise it stays an
            // array for the bounded repair turn.
            if (argument is JArray &&
                ((JArray)argument).Count > 0)
            {
                JObject mapped;
                if (ToolSchemas.TryMapPositional(normalizedTool,
                        (JArray)argument, out mapped))
                    argument = mapped;
                else
                {
                    // List-of-pairs args
                    // ([["sheet","S"],["value",5]]): every
                    // item a [string-key, value] pair is an
                    // object respelled; anything else stays
                    // an array for the repair turn.
                    var pairs = (JArray)argument;
                    var pairObj = new JObject();
                    bool allPairs = pairs.Count <= 64;
                    foreach (var item in pairs)
                    {
                        var pair = item as JArray;
                        if (pair == null || pair.Count != 2 ||
                            pair[0].Type != JTokenType.String ||
                            string.IsNullOrWhiteSpace(
                                (string)pair[0]))
                        { allPairs = false; break; }
                        pairObj[(string)pair[0]] =
                            pair[1].DeepClone();
                    }
                    if (allPairs && pairObj.Count > 0)
                        argument = pairObj;
                }
            }
            // Query-string args ("sheet=S&address=A1&value=5"):
            // exact k=v pairs whose result schema-validates
            // for this tool; a literal string argument that
            // merely contains '=' never validates as the
            // required props and stays verbatim for repair.
            if (argument != null &&
                argument.Type == JTokenType.String &&
                ToolNames.IsWhitelisted(normalizedTool))
            {
                string qs = ((string)argument).Trim();
                if ((qs.IndexOf('=') > 0 ||
                     (qs.IndexOf(':') > 0 &&
                      qs.IndexOf(',') > 0)) &&
                    qs.IndexOf('{') < 0)
                {
                    var qsObj = new JObject();
                    bool qsOk = true;
                    // sheet=S;address=A1 / sheet: S, address: A1
                    // are the same pairs respelled; the schema
                    // gate below still judges the result, so a
                    // literal value containing separators never
                    // validates into a guessed write.
                    foreach (string part in
                             qs.Split('&', ';', ','))
                    {
                        int eq = part.IndexOf('=');
                        int colon = part.IndexOf(':');
                        if (eq <= 0 ||
                            (colon > 0 && colon < eq))
                            eq = colon;
                        if (eq <= 0) { qsOk = false; break; }
                        string key = part.Substring(0, eq)
                            .Trim();
                        if (!OMNIX.Core.Util.RegexGuard.IsMatch(key,
                                    @"^[A-Za-z_][A-Za-z0-9_]*$"))
                        { qsOk = false; break; }
                        qsObj[key] = XmlValueToken(
                            System.Uri.UnescapeDataString(
                                part.Substring(eq + 1).Trim()));
                    }
                    string qsError;
                    if (qsOk && qsObj.Count > 0 &&
                        ToolSchemas.ValidateArguments(
                            normalizedTool,
                            qsObj.ToString(Formatting.None),
                            out qsError))
                        argument = qsObj;
                }
            }
            bool emptyArgs = argument == null ||
                argument.Type == JTokenType.Null ||
                (argument is JArray && ((JArray)argument).Count == 0);
            bool argsRequired = ToolNames.IsWriteTool(normalizedTool) ||
                normalizedTool == ToolNames.SubmitExecutionPlan;
            string args = emptyArgs && !argsRequired
                ? "{}"
                : emptyArgs
                    ? (argument == null
                        ? "null"
                        : argument.ToString(Formatting.None))
                : argument.Type == JTokenType.String
                    ? UnwrapArgsString((string)argument)
                    : argument.ToString(Formatting.None);
            if (string.IsNullOrWhiteSpace(args)) args = "{}";
            return new ToolCall
            {
                Name = normalizedTool,
                SalvagedTruncated = salvaged,
                ArgumentsJson = args
            };
        }

        // Args JSON-encoded one layer too deep (args:"\"{...}\"",
        // the text-protocol twin of the native double-encoding
        // ProviderProtocol already unwraps): decode bounded
        // string layers only while the inner text is itself an
        // object/array document; a quoted scalar stays verbatim
        // for the malformed-args repair path.
        private static string UnwrapArgsString(string text)
        {
            string current = RepairJson(text ?? "");
            for (int pass = 0; pass < 3; pass++)
            {
                string trimmed = current.Trim();
                if (!trimmed.StartsWith("\"",
                        StringComparison.Ordinal))
                    break;
                string inner = null;
                try
                {
                    var token = OMNIX.Core.AiGateway.Http
                        .ProviderProtocol
                        .ParseTokenBounded(trimmed);
                    if (token.Type == JTokenType.String)
                        inner = (string)token;
                }
                catch { break; }
                if (inner == null) break;
                string innerTrimmed = inner.Trim();
                if (!innerTrimmed.StartsWith("{",
                        StringComparison.Ordinal) &&
                    !innerTrimmed.StartsWith("[",
                        StringComparison.Ordinal) &&
                    !innerTrimmed.StartsWith("\"",
                        StringComparison.Ordinal))
                    break;
                current = RepairJson(inner);
            }
            return current;
        }

        private static JObject TryParseObject(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { return OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(text); }
            catch { return null; }
        }

        private static string StripCodeFence(string text)
        {
            if (text == null) return "";
            string t = text.Trim();
            if (!t.StartsWith("```", StringComparison.Ordinal)) return t;
            int newline = t.IndexOf('\n');
            if (newline < 0) return t;
            t = t.Substring(newline + 1).Trim();
            if (t.EndsWith("```", StringComparison.Ordinal))
                t = t.Substring(0, t.Length - 3).Trim();
            return t;
        }

        /// <summary>Conservative local JSON repair, applied only after
        /// strict parsing failed: smart quotes, trailing commas and
        /// Python True/False/None outside strings. Never invents keys
        /// or values; the gateway whitelist/bounds still judge it.</summary>
        internal static string RepairJson(string text)
        {
            // Repair is capped: args past the execution cap never
            // run, so copying/repairing a multi-megabyte blob
            // only burns the gateway thread. Strict parse already
            // failed; the bounded repair turn judges it.
            if (string.IsNullOrEmpty(text) ||
                text.Length > 4 * MaxArgumentsChars)
                return text ?? "";
            var sb = new StringBuilder(text.Length);
            bool inString = false, escape = false;
            char quoteKind = '"'; // '"' normal, '“' smart, '\'' single
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (inString)
                {
                    if (escape) { sb.Append(ch); escape = false; continue; }
                    if (ch == '\\' && quoteKind == '"')
                    { sb.Append(ch); escape = true; continue; }
                    bool closes = quoteKind == '"'
                        ? ch == '"' || ch == '\uFF02'
                        : quoteKind == '“' ? ch == '”'
                        : ch == '\'' || ch == '’';
                    if (closes) { sb.Append('"'); inString = false; continue; }
                    // A raw double quote inside a single/smart-quoted
                    // string must be escaped for JSON.
                    if (ch == '"' && quoteKind != '"') sb.Append('\\');
                    sb.Append(ch);
                    continue;
                }
                // Fullwidth structural punctuation a
                // Dari/CJK-context model emits (｛"tool"：...｝)
                // is the same JSON syntax; inside strings it
                // stays literal (handled above).
                // Bare Dari/Arabic-Indic digits ("value":۵۰۰۰)
                // are the same number; JSON rejects them and
                // the exact call parsed to null and leaked.
                // Outside strings only: quoted "۵" stays text.
                if (ch >= '\u06F0' && ch <= '\u06F9')
                { sb.Append((char)('0' + ch - '\u06F0')); continue; }
                if (ch >= '\u0660' && ch <= '\u0669')
                { sb.Append((char)('0' + ch - '\u0660')); continue; }
                // Fullwidth digits/letters outside strings
                // ("value":５, unquoted ｓｈｅｅｔ:) are the
                // same JSON tokens respelled.
                if (ch >= '\uFF10' && ch <= '\uFF19')
                { sb.Append((char)('0' + ch - '\uFF10')); continue; }
                if ((ch >= '\uFF21' && ch <= '\uFF3A') ||
                    (ch >= '\uFF41' && ch <= '\uFF5A') ||
                    ch == '\uFF3F')
                { sb.Append((char)(ch - 0xFEE0)); continue; }
                // Python-style # comment (line-start, or
                // whitespace before and after): // and
                // /* */ already parse, # died as malformed
                // and burned repair. A bare #FF0000 color
                // token (no space after #) is not a comment.
                if (ch == '#' &&
                    (i == 0 || text[i - 1] == '\n' ||
                     text[i - 1] == '\r' ||
                     (char.IsWhiteSpace(text[i - 1]) &&
                      i + 1 < text.Length &&
                      char.IsWhiteSpace(text[i + 1]))))
                {
                    while (i < text.Length &&
                           text[i] != '\n')
                        i++;
                    if (i < text.Length)
                        sb.Append('\n');
                    continue;
                }
                if (ch == '\uFF5B') { sb.Append('{'); continue; }
                if (ch == '\uFF5D') { sb.Append('}'); continue; }
                if (ch == '\uFF3B') { sb.Append('['); continue; }
                if (ch == '\uFF3D') { sb.Append(']'); continue; }
                if (ch == '\uFF1A') { sb.Append(':'); continue; }
                if (ch == '\uFF0C') { sb.Append(','); continue; }
                if (ch == '\uFF02')
                { inString = true; quoteKind = '"'; sb.Append('"'); continue; }
                // Digit-group underscores (1_000) and
                // semicolon separators ({"a":1;"b":2}) are
                // the same JSON respelled.
                if (ch == '_' && i > 0 && i + 1 < text.Length &&
                    char.IsDigit(text[i - 1]) &&
                    char.IsDigit(text[i + 1]))
                    continue;
                if (ch == ';' || ch == '\uFF1B')
                {
                    int j = i + 1;
                    while (j < text.Length &&
                           char.IsWhiteSpace(text[j])) j++;
                    if (j < text.Length &&
                        (text[j] == '"' || text[j] == '{' ||
                         char.IsLetter(text[j]) ||
                         text[j] == '\''))
                        sb.Append(',');
                    continue;
                }
                if (ch == '"') { inString = true; quoteKind = '"'; sb.Append(ch); continue; }
                if (ch == '“')
                { inString = true; quoteKind = '“'; sb.Append('"'); continue; }
                if (ch == '\'' || ch == '‘')
                {
                    // An apostrophe inside a word (value:don't) is
                    // not a string opener: treating it as one
                    // repaired malformed args into a write of a
                    // mangled value. Leave it; parse stays invalid
                    // and the bounded repair turn judges it.
                    if (i > 0 && i + 1 < text.Length &&
                        char.IsLetter(text[i - 1]) &&
                        char.IsLetter(text[i + 1]))
                    { sb.Append(ch); continue; }
                    inString = true; quoteKind = '\''; sb.Append('"'); continue;
                }
                if (ch == ',')
                {
                    int j = i + 1;
                    while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                    if (j < text.Length && (text[j] == '}' || text[j] == ']'))
                        continue; // trailing comma
                    sb.Append(ch);
                    continue;
                }
                // Unary plus before a number (value:+5) is the
                // same number; JSON rejects it and the whole
                // call previously parsed to null and leaked.
                if (ch == '+' && i + 1 < text.Length &&
                    (char.IsDigit(text[i + 1]) ||
                     (text[i + 1] == '.' && i + 2 < text.Length &&
                      char.IsDigit(text[i + 2]))))
                {
                    int j = sb.Length - 1;
                    while (j >= 0 && char.IsWhiteSpace(sb[j])) j--;
                    if (j < 0 || sb[j] == ':' || sb[j] == '[' ||
                        sb[j] == ',' || sb[j] == '{')
                        continue;
                }
                // nan/inf/Infinity spellings (any case/sign)
                // canonicalize to NaN so the envelope parses
                // and the non-finite sentinel judges it;
                // lowercase nan previously parsed to null
                // and the raw JSON leaked into chat. A unary
                // sign already emitted is dropped (+NaN is
                // not parseable even leniently).
                if (MatchWordCI(text, i, "infinity") ||
                    MatchWordCI(text, i, "nan") ||
                    MatchWordCI(text, i, "inf"))
                {
                    int wordLength = MatchWordCI(text, i,
                            "infinity") ? 8
                        : MatchWordCI(text, i, "nan") ? 3 : 3;
                    int j = sb.Length - 1;
                    while (j >= 0 && char.IsWhiteSpace(sb[j]))
                        j--;
                    if (j >= 0 && (sb[j] == '+' || sb[j] == '-'))
                    {
                        int k = j - 1;
                        while (k >= 0 &&
                               char.IsWhiteSpace(sb[k])) k--;
                        if (k < 0 || sb[k] == ':' ||
                            sb[k] == '[' || sb[k] == ',' ||
                            sb[k] == '{' || sb[k] == '=' ||
                            sb[k] == '(')
                            sb.Remove(j, 1);
                    }
                    sb.Append("NaN");
                    i += wordLength - 1;
                    continue;
                }
                if (MatchWord(text, i, "True")) { sb.Append("true"); i += 3; continue; }
                if (MatchWord(text, i, "False")) { sb.Append("false"); i += 4; continue; }
                if (MatchWord(text, i, "None")) { sb.Append("null"); i += 3; continue; }
                sb.Append(ch);
            }
            return sb.ToString();
        }

        private static bool MatchWord(string text, int index, string word)
        {
            if (index + word.Length > text.Length) return false;
            if (string.Compare(text, index, word, 0, word.Length,
                    StringComparison.Ordinal) != 0) return false;
            // Left boundary too: abcTrue / xNone are identifiers,
            // not Python literals wearing a prefix.
            if (index > 0 && (char.IsLetterOrDigit(text[index - 1]) ||
                    text[index - 1] == '_')) return false;
            int after = index + word.Length;
            return after >= text.Length ||
                !(char.IsLetterOrDigit(text[after]) || text[after] == '_');
        }

        // Unwrapped replies: bare/embedded JSON, ```json fence,
        // <function=name>json</function>, Anthropic-style
        // <invoke name="..."><parameter name="k">v</parameter></invoke>,
        // or a line-anchored function-style call after short prose.
        // Whitelisted tools only.

        // YAML-ish weak-model call:
        //   tool: write_to_cell
        //   args:
        //     sheet: S
        //     value: 5
        // Bounded scalar subset only, whitelisted name and
        // schema-valid args or it is not a call at all.
        private static ToolCall ParseYamlStyle(string text)
        {
            if (text.Length > MaxArgumentsChars) return null;
            string toolName = null;
            var args = new JObject();
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line)) continue;
                // YAML list form ("- tool: x" then indented
                // args; a second "- tool:" item is the next
                // call and first-call policy stops here).
                string trimmedLine = line.TrimStart();
                if (trimmedLine.StartsWith("- ",
                        StringComparison.Ordinal))
                {
                    if (toolName != null) break;
                    line = trimmedLine.Substring(2);
                }
                var m = System.Text.RegularExpressions.Regex
                    .Match(line,
                        @"^(\s*)([A-Za-z_][A-Za-z0-9_]*)\s*:\s*(.*)$");
                if (!m.Success) return null;
                string key = m.Groups[2].Value;
                string value = m.Groups[3].Value.Trim();
                if (toolName == null)
                {
                    if (!key.Equals("tool",
                            StringComparison.OrdinalIgnoreCase) &&
                        !key.Equals("name",
                            StringComparison.OrdinalIgnoreCase))
                        return null;
                    toolName = ToolNames.Normalize(
                        value.Trim('"', '\''));
                    if (!ToolNames.IsWhitelisted(toolName))
                        return null;
                    continue;
                }
                if ((key.Equals("args",
                         StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("arguments",
                         StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("parameters",
                         StringComparison.OrdinalIgnoreCase)))
                {
                    if (value.Length == 0) continue;
                    // Flow-mapping args on one line:
                    // args: {sheet: S, address: A1, value: 5}
                    if (value.StartsWith("{",
                            StringComparison.Ordinal))
                    {
                        JObject flow = TryParseObject(value) ??
                            TryParseObject(
                                RepairJson(value));
                        if (flow == null)
                        {
                            // Unquoted YAML scalars inside
                            // the flow map ({sheet: S, ...})
                            // are not JSON at all; parse the
                            // bounded key: scalar pairs.
                            flow = new JObject();
                            var pairs = OMNIX.Core.Util
                                .RegexGuard.MatchList(value,
                                    @"([A-Za-z_][A-Za-z0-9_]*)\s*:\s*(""[^""]*""|'[^']*'|[^,}]+)");
                            if (pairs.Count == 0 ||
                                pairs.Count > 64)
                                return null;
                            foreach (System.Text.RegularExpressions
                                         .Match pair in pairs)
                            {
                                string flowScalar = pair
                                    .Groups[2].Value.Trim();
                                if (flowScalar.Length >= 2 &&
                                    ((flowScalar[0] == '"' &&
                                      flowScalar[flowScalar.Length - 1] ==
                                          '"') ||
                                     (flowScalar[0] == '\'' &&
                                      flowScalar[flowScalar.Length - 1] ==
                                          '\'')))
                                    flow[pair.Groups[1].Value] =
                                        flowScalar.Substring(1,
                                            flowScalar.Length - 2);
                                else
                                    flow[pair.Groups[1]
                                        .Value] =
                                        XmlValueToken(flowScalar);
                            }
                        }
                        foreach (var field in
                                 flow.Properties())
                            args[field.Name] =
                                field.Value.DeepClone();
                        continue;
                    }
                }
                if (args.Count >= 64) return null;
                string scalar = value;
                if (scalar.Length >= 2 &&
                    ((scalar[0] == '"' &&
                      scalar[scalar.Length - 1] == '"') ||
                     (scalar[0] == '\'' &&
                      scalar[scalar.Length - 1] == '\'')))
                    args[key] = scalar.Substring(1,
                        scalar.Length - 2);
                else
                    args[key] = XmlValueToken(scalar);
            }
            if (toolName == null) return null;
            string yamlError;
            if (!ToolSchemas.ValidateArguments(toolName,
                    args.ToString(Formatting.None),
                    out yamlError))
                return null;
            return new ToolCall
            {
                Name = toolName,
                ArgumentsJson = args.ToString(Formatting.None)
            };
        }

        // TOML envelope weak models copy from config
        // examples: [tool] name = "write_to_cell" then
        // [args] sheet = "S" ... Scalar values only,
        // whitelisted name + schema-valid args, so an
        // ordinary TOML answer never executes.
        private static ToolCall ParseTomlStyle(string text)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                text.Length > MaxArgumentsChars)
                return null;
            string body = StripCodeFence(text.Trim());
            string section = null;
            string toolName = null;
            var args = new JObject();
            foreach (string rawLine in body.Split('\n'))
            {
                string line = rawLine.Trim().TrimEnd('\r');
                if (line.Length == 0 ||
                    line.StartsWith("#",
                        StringComparison.Ordinal))
                    continue;
                var sectionMatch = OMNIX.Core.Util
                    .RegexGuard.Match(line,
                        @"^\[([A-Za-z_][A-Za-z0-9_-]*)\]$");
                if (sectionMatch.Success)
                {
                    section = sectionMatch.Groups[1].Value
                        .ToLowerInvariant();
                    continue;
                }
                var pair = OMNIX.Core.Util.RegexGuard.Match(
                    line,
                    @"^([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+)$");
                if (!pair.Success) return null;
                string key = pair.Groups[1].Value;
                string raw = pair.Groups[2].Value.Trim();
                string scalar = raw.Length >= 2 &&
                    ((raw[0] == '"' &&
                      raw[raw.Length - 1] == '"') ||
                     (raw[0] == '\'' &&
                      raw[raw.Length - 1] == '\''))
                    ? raw.Substring(1, raw.Length - 2)
                    : null;
                if (section == "tool" &&
                    (key.Equals("name",
                         StringComparison
                             .OrdinalIgnoreCase) ||
                     key.Equals("tool",
                         StringComparison
                             .OrdinalIgnoreCase)))
                {
                    if (scalar == null) return null;
                    toolName = ToolNames.Normalize(scalar);
                    continue;
                }
                if (section != "args" &&
                    section != "arguments" &&
                    section != "parameters")
                    return null;
                if (args.Count >= 64) return null;
                args[key] = scalar != null
                    ? (JToken)scalar
                    : XmlValueToken(raw);
            }
            if (toolName == null ||
                !ToolNames.IsWhitelisted(toolName))
                return null;
            string tomlError;
            if (!ToolSchemas.ValidateArguments(toolName,
                    args.ToString(Formatting.None),
                    out tomlError))
                return null;
            return new ToolCall
            {
                Name = toolName,
                ArgumentsJson = args.ToString(
                    Formatting.None)
            };
        }

        // Named-JSON weak shapes: **write_to_cell** {args},
        // ## Tool: write_to_cell then a fenced/bare args
        // object, tool=write_to_cell args={args}. The args
        // must schema-validate for the named whitelisted
        // tool, so prose mentioning a tool never executes.
        private static ToolCall ParseNamedJsonStyle(string text)
        {
            var m = OMNIX.Core.Util.RegexGuard.Match(
                text,
                @"(?:\*\*(?:Tool call|Function call|Tool|Function)\s*:\s*\*\*\s*|#{1,6}\s*(?:(?:Tool call|Function call|Tool|Function)\s*:\s*)?|(?:Tool call|Function call|Tool|Function)\s*:\s*|(?:[\u2600-\u27BF]|[\uD800-\uDBFF][\uDC00-\uDFFF])\uFE0F?\s+|(?:\u0641\u0631\u0627\u062E\u0648\u0627\u0646\u06CC \u0627\u0628\u0632\u0627\u0631|\u0646\u0627\u0645 \u0627\u0628\u0632\u0627\u0631|\u0627\u062C\u0631\u0627\u06CC \u0627\u0628\u0632\u0627\u0631|\u0627\u0628\u0632\u0627\u0631)\s*[:\uFF1A]\s*|tool\s*=\s*|\*\*)([A-Za-z_][A-Za-z0-9_.:/-]*)(?:\*\*)?\s*(?:args\s*=\s*)?(?:```(?:json)?\s*)?",
                System.Text.RegularExpressions.RegexOptions
                    .IgnoreCase);
            if (!m.Success) return null;
            string name = ToolNames.Normalize(m.Groups[1].Value);
            if (!ToolNames.IsWhitelisted(name)) return null;
            string tail = text.Substring(m.Index + m.Length);
            string balanced = FirstBalancedObject(tail);
            if (balanced == null) return null;
            JObject args = TryParseObject(balanced) ??
                TryParseObject(RepairJson(balanced));
            if (args == null) return null;
            string namedError;
            if (!ToolSchemas.ValidateArguments(name,
                    args.ToString(Formatting.None),
                    out namedError))
                return null;
            return new ToolCall
            {
                Name = name,
                ArgumentsJson = args.ToString(Formatting.None)
            };
        }

        private static string StripNamedTagToolCalls(string text)
        {
            if (string.IsNullOrEmpty(text) ||
                (text.IndexOf('<') < 0 &&
                 text.IndexOf("&lt;",
                     StringComparison.OrdinalIgnoreCase) < 0))
                return text ?? "";
            string stripped = text;
            foreach (string known in ToolNames.AllWhitelisted)
                if (stripped.IndexOf("&lt;" + known,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                { stripped = DecodeEntities(stripped); break; }
            foreach (string known in ToolNames.AllWhitelisted)
            {
                if (stripped.IndexOf("<" + known,
                        StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                try
                {
                    stripped =
                        System.Text.RegularExpressions.Regex
                            .Replace(stripped,
                                "<" + known +
                                @"\b[^>]{0,512}?/>" +
                                "|<" + known +
                                @"\b[^>]{0,512}?>.*?</" +
                                known + @"\s*>" +
                                // Truncated attr-bearing tag
                                // (stream cut before '>').
                                "|<" + known +
                                @"\b[^>]{0,512}?=[^>]{0,512}\z",
                                "",
                                System.Text.RegularExpressions
                                    .RegexOptions.Singleline |
                                System.Text.RegularExpressions
                                    .RegexOptions.IgnoreCase,
                                StripRegexTimeout);
                }
                catch (System.Text.RegularExpressions
                           .RegexMatchTimeoutException)
                {
                    return TruncateAtFirstMarker(text);
                }
            }
            return stripped == text ? text : stripped.Trim();
        }

        // Named-tag-as-tool dialect: the tag IS the tool name
        // (<write_to_cell sheet="S" address="A1" value="5"/>,
        // or child elements / a JSON body). Whitelisted tag
        // and schema-valid args only, so HTML/prose mentioning
        // a tag shape never executes.
        private static ToolCall ParseNamedTagTool(string text)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                text.Length > 4 * MaxArgumentsChars)
                return null;
            foreach (string known in ToolNames.AllWhitelisted)
            {
                int at = text.IndexOf("<" + known,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                var m = OMNIX.Core.Util.RegexGuard.Match(
                    text.Substring(at),
                    @"^<" + known +
                    @"\b([^>]{0,512}?)(/?)>(.*)$",
                    System.Text.RegularExpressions.RegexOptions
                        .Singleline |
                    System.Text.RegularExpressions.RegexOptions
                        .IgnoreCase);
                if (!m.Success) continue;
                string attrs = m.Groups[1].Value;
                string inner = m.Groups[3].Value;
                int close = inner.IndexOf("</" + known,
                    StringComparison.OrdinalIgnoreCase);
                if (close >= 0)
                    inner = inner.Substring(0, close);
                inner = StripCodeFence(inner.Trim());
                JObject args = ParseXmlAttributes(attrs) ??
                    TryParseObject(inner) ??
                    TryParseObject(RepairJson(inner)) ??
                    ParseXmlChildArgs(inner);
                if (args == null) continue;
                string error;
                if (!ToolSchemas.ValidateArguments(known,
                        args.ToString(Formatting.None),
                        out error))
                    continue;
                return new ToolCall
                {
                    Name = known,
                    ArgumentsJson = args.ToString(
                        Formatting.None)
                };
            }
            return null;
        }

        // Chat-template / SSE wrappers weak models leak around
        // an otherwise exact call: <|im_start|>assistant ...,
        // <start_of_turn>model, <|begin_of_text|>, Cohere turn
        // tokens, DeepSeek <｜Assistant｜>, "data: {...}" SSE
        // lines. Only leading/trailing tokens are removed, so
        // a token inside a string value is never touched.
        internal static string UnwrapChatTemplate(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            string t = text.Trim();
            // XML declaration before a tool tag is wrapper
            // noise; the tag itself is judged by the parsers.
            if (t.StartsWith("<?xml",
                    StringComparison.OrdinalIgnoreCase))
            {
                int declEnd = t.IndexOf("?>",
                    StringComparison.Ordinal);
                if (declEnd >= 0 && declEnd < 256)
                    t = t.Substring(declEnd + 2).Trim();
            }
            // Harmony (gpt-oss) channel transcript: the
            // recipient-before-channel order
            // (<|start|>assistant to=functions.x
            // <|channel|>commentary <|message|>{args}
            // <|call|>) parsed via embedded extraction but
            // stripped to "assistant to=functions.x
            // commentary {args}" in chat, and a final-channel
            // answer stripped to "assistantfinal<answer>".
            // Judge segments exactly: a functions.* recipient
            // segment is the call (name line + args), a
            // final segment is the answer, analysis/
            // commentary without a recipient is scaffolding.
            if (t.IndexOf("<|channel|>",
                    StringComparison.OrdinalIgnoreCase) >= 0 &&
                t.IndexOf("<|message|>",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var segments = OMNIX.Core.Util.RegexGuard
                    .MatchList(t,
                        @"(?:<\|start\|>\s*)?(?:assistant|user|system)?\s*(?:to=([^\s<]+)\s*)?<\|channel\|>\s*([A-Za-z]+)\s*(?:to=([^\s<]+)\s*)?(?:<\|constrain\|>[^<]{0,32})?<\|message\|>(.*?)(?=<\|call\|>|<\|end\|>|<\|return\|>|<\|start\|>|\z)",
                        System.Text.RegularExpressions
                            .RegexOptions.Singleline |
                        System.Text.RegularExpressions
                            .RegexOptions.IgnoreCase);
                string harmonyCall = null;
                string harmonyFinal = null;
                foreach (System.Text.RegularExpressions
                             .Match segment in segments)
                {
                    string recipient =
                        segment.Groups[1].Value.Length > 0
                            ? segment.Groups[1].Value
                            : segment.Groups[3].Value;
                    string channel =
                        segment.Groups[2].Value;
                    string payload =
                        segment.Groups[4].Value.Trim();
                    if (recipient.Length > 0 &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(recipient)) &&
                        harmonyCall == null)
                        harmonyCall = recipient + "\n" +
                            payload;
                    else if (channel.Equals("final",
                                 StringComparison
                                     .OrdinalIgnoreCase) &&
                             harmonyFinal == null)
                        harmonyFinal = payload;
                }
                if (harmonyCall != null) return harmonyCall;
                if (harmonyFinal != null)
                    return harmonyFinal;
            }
            // SSE stream lines copied verbatim, event:/id:
            // field lines included (Anthropic/OpenAI stream
            // transcripts weak models paste back).
            if (t.StartsWith("data:",
                    StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("event:",
                    StringComparison.OrdinalIgnoreCase))
            {
                var lines = new List<string>();
                bool allData = true;
                foreach (string line in t.Split('\n'))
                {
                    string trimmedLine = line.Trim();
                    if (trimmedLine.Length == 0) continue;
                    if (trimmedLine.StartsWith("event:",
                            StringComparison.OrdinalIgnoreCase) ||
                        trimmedLine.StartsWith("id:",
                            StringComparison.OrdinalIgnoreCase) ||
                        trimmedLine.StartsWith("retry:",
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!trimmedLine.StartsWith("data:",
                            StringComparison.OrdinalIgnoreCase))
                    { allData = false; break; }
                    string payload = trimmedLine
                        .Substring(5).Trim();
                    if (payload.Equals("[DONE]",
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    lines.Add(payload);
                }
                if (allData && lines.Count == 0)
                    t = ""; // lone [DONE] is pure protocol
                else if (allData && lines.Count > 0)
                {
                    string joined = string.Join("\n", lines);
                    string head = joined.TrimStart();
                    if (head.StartsWith("{",
                            StringComparison.Ordinal) ||
                        head.StartsWith("[",
                            StringComparison.Ordinal) ||
                        head.StartsWith("<",
                            StringComparison.Ordinal))
                        t = joined.Trim();
                }
            }
            string[] tokens =
            {
                "<|im_start|>", "<|im_end|>",
                "<|begin_of_text|>", "<|end_of_text|>",
                "<start_of_turn>", "<end_of_turn>",
                "<|assistant|>", "<|user|>", "<|system|>",
                "<\uFF5CAssistant\uFF5C>",
                "<\uFF5CUser\uFF5C>",
                "<|START_OF_TURN_TOKEN|>",
                "<|CHATBOT_TOKEN|>", "<|END_OF_TURN_TOKEN|>",
                "<|end_of_turn|>", "<|eot_id|>", "<|eom_id|>",
                "<|end|>",
                // Llama-3 header, Llama-4 python, DeepSeek
                // sentence tokens.
                "<|start_header_id|>", "<|end_header_id|>",
                "<|python_start|>", "<|python_end|>",
                "<\uFF5Cbegin\u2581of\u2581sentence\uFF5C>",
                "<\uFF5Cend\u2581of\u2581sentence\uFF5C>",
                // Llama python_tag and DeepSeek tool tokens
                // parsed as calls but leaked verbatim in
                // display: they are wrappers, not answer text.
                "<|python_tag|>",
                "<\uFF5Ctool\u2581call\uFF5C>",
                "<\uFF5C/tool\u2581call\uFF5C>"
            };
            for (int pass = 0; pass < 8; pass++)
            {
                bool changed = false;
                foreach (string token in tokens)
                {
                    if (t.StartsWith(token,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        t = t.Substring(token.Length).Trim();
                        changed = true;
                        // Role word after a turn opener.
                        foreach (string role in new[]
                                 { "assistant", "model",
                                   "chatbot", "user", "system" })
                        {
                            if (t.StartsWith(role,
                                    StringComparison
                                        .OrdinalIgnoreCase) &&
                                t.Length > role.Length &&
                                (char.IsWhiteSpace(t[role.Length]) ||
                                 t[role.Length] == ':' ||
                                 t[role.Length] == '<'))
                            {
                                t = t.Substring(role.Length)
                                    .TrimStart(' ', '\t', '\r',
                                        '\n', ':').Trim();
                                break;
                            }
                        }
                    }
                    if (t.EndsWith(token,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        t = t.Substring(0,
                            t.Length - token.Length).Trim();
                        changed = true;
                    }
                }
                if (!changed) break;
            }
            return t;
        }

        // Quoted-example call ("Example: {call}",
        // "e.g. {call}", "Do not run this: {call}",
        // "Previous tool call: {call}"): the model is
        // SHOWING a call, not making one -- executing it
        // wrote a cell the answer only illustrated, and an
        // example before the real call shadowed it (the
        // example value executed). Remove marker + the
        // quoted envelope/fence only when that envelope
        // parses to a whitelisted call; prose examples
        // without an envelope stay untouched.
        private static string RemoveQuotedExampleCalls(
            string text)
        {
            for (int pass = 0; pass < 4; pass++)
            {
                var marker = OMNIX.Core.Util.RegexGuard.Match(
                    text,
                    @"(?i)(?:^|[\r\n])[^\r\n{]{0,40}?\b(?:for example|example|sample(?: call)?|e\.g\.|previous tool call|do not run(?: this)?|don'?t run(?: this)?|never run(?: this)?)(?:\b|(?<=\.))[^{]{0,40}?(?=\{|```)");
                if (!marker.Success) break;
                int envAt = marker.Index + marker.Length;
                int envEnd;
                if (text.Substring(envAt).StartsWith("```",
                        StringComparison.Ordinal))
                {
                    int close = text.IndexOf("```",
                        envAt + 3, StringComparison.Ordinal);
                    if (close < 0) break;
                    string fenceBody = text.Substring(
                        envAt, close + 3 - envAt);
                    ToolCall fenced = ParseJsonStyle(
                        StripCodeFence(fenceBody));
                    if (fenced == null ||
                        !ToolNames.IsWhitelisted(
                            ToolNames.Normalize(
                                fenced.Name)))
                        break;
                    envEnd = close + 3;
                }
                else
                {
                    string balanced = FirstBalancedObject(
                        text.Substring(envAt));
                    if (balanced == null) break;
                    ToolCall quoted =
                        ParseJsonStyle(balanced);
                    if (quoted == null ||
                        !ToolNames.IsWhitelisted(
                            ToolNames.Normalize(
                                quoted.Name)))
                        break;
                    envEnd = envAt + balanced.Length;
                }
                text = (text.Substring(0, marker.Index) +
                    "\n" + text.Substring(envEnd)).Trim();
                if (text.Length == 0) break;
            }
            return text;
        }

        private static ToolCall ParseUnwrapped(string reply)
        {
            string text = RemoveQuotedExampleCalls(
                UnwrapChatTemplate(reply.Trim()));
            if (text.Length == 0) return null;
            // Echoed tool results must never re-execute: a weak
            // model quoting its own result would rerun the write.
            string lowerEcho = text.ToLowerInvariant();
            // Echo markers anywhere, not only at the start:
            // "Here is the tool output: {call}", a ReAct
            // "Thought:/Observation:" transcript quoting the
            // call, Mistral [TOOL_RESULTS], <tool_output> and
            // the Dari result label all quote a result; the
            // quoted write must never re-execute. Blocking a
            // fresh call after a quoted result is the safe
            // side (bounded repair), re-running a write is not.
            int firstEchoAt = -1;
            foreach (string echoMarker in new[]
                     {
                         "<tool_response", "<tool_result",
                         "<tool_output", "<function_results",
                         "<function_result",
                         "<function_response", "[tool_results]",
                         "[tool_result]", "[tool_response]",
                         "[function_result]", "[function_results]",
                         "<result>", "observation:",
                         "tool response:", "tool_response:",
                         "tool result ",
                         "tool result:", "tool result\n",
                         "tool output:", "tool_output:",
                         "```tool_output", "```tool_result",
                         "```tool_response", "```output",
                         "```result", "```function_result",
                         "function result ",
                         "function result:",
                         "function response:",
                         "\nresult:",
                         "\u0646\u062A\u06CC\u062C\u0647 \u0627\u0628\u0632\u0627\u0631:",
                         "\u062E\u0631\u0648\u062C\u06CC \u0627\u0628\u0632\u0627\u0631:"
                     })
            {
                int at = lowerEcho.IndexOf(echoMarker,
                    StringComparison.Ordinal);
                if (at >= 0 &&
                    (firstEchoAt < 0 || at < firstEchoAt))
                    firstEchoAt = at;
            }
            if (lowerEcho.StartsWith("result:",
                    StringComparison.Ordinal))
                firstEchoAt = 0;
            if (firstEchoAt >= 0)
            {
                // A fresh whitelisted call BEFORE the first
                // echo marker is the model's own call, not
                // the quoted result after it: it executes.
                // (Valid call + trailing "[TOOL_RESULT] {same
                // call}" previously parsed to null and the
                // write silently never happened.) Anything
                // at/after the marker stays quoted: null.
                if (firstEchoAt > 0)
                {
                    ToolCall before = ParseUnwrapped(
                        text.Substring(0, firstEchoAt));
                    if (before != null &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(before.Name)))
                        return before;
                }
                return null;
            }

            if (text.StartsWith("{", StringComparison.Ordinal))
            {
                JObject echoObj = TryParseObject(
                    StripCodeFence(text));
                if (IsEchoObject(echoObj)) return null;
            }

            // DeepSeek/Qwen special-token dialect:
            // <｜tool▁call▁begin｜>function<｜tool▁sep｜>name
            // ```json {args}```<｜tool▁call▁end｜> (ascii
            // <|tool_call_begin|> variant too). Previously
            // unparsed AND unstripped: raw special tokens
            // leaked into chat with no repair.
            // Marker gates (speed): the dialect regexes below
            // ran on EVERY unwrapped reply -- plain prose and
            // bare JSON paid three regex scans before the
            // cheap shapes were tried.
            var special = text.IndexOf("tool\u2581sep",
                        StringComparison.Ordinal) < 0 &&
                    text.IndexOf("tool_sep",
                        StringComparison.OrdinalIgnoreCase) < 0
                ? System.Text.RegularExpressions.Match.Empty
                : OMNIX.Core.Util.RegexGuard.Match(text,
                    @"(?:<｜tool▁sep｜>|<\|tool_sep\|>)\s*([A-Za-z_][A-Za-z0-9_.:/-]*)\s*(?:```(?:json)?)?\s*(\{.*?\})\s*(?:```)?\s*(?:<｜tool▁call▁end｜>|<\|tool_call_end\|>|$)",
                    System.Text.RegularExpressions.RegexOptions
                        .Singleline |
                    System.Text.RegularExpressions.RegexOptions
                        .IgnoreCase);
            if (special.Success)
            {
                JObject specialArgs =
                    TryParseObject(special.Groups[2].Value) ??
                    TryParseObject(RepairJson(
                        special.Groups[2].Value));
                if (specialArgs != null)
                    return WhitelistedOnly(new ToolCall
                    {
                        Name = ToolNames.Normalize(
                            special.Groups[1].Value),
                        ArgumentsJson = specialArgs.ToString(
                            Formatting.None)
                    });
            }

            // Kimi dialect: <|tool_call_begin|>
            // functions.write_to_cell:0
            // <|tool_call_argument_begin|> {json}
            // <|tool_call_end|> -- previously unparsed AND
            // unstripped, raw special tokens in chat.
            if (text.IndexOf("tool_call_argument_begin",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var kimi = System.Text.RegularExpressions.Regex
                    .Match(text,
                        @"tool_call_begin\|>\s*(?:functions\.)?([A-Za-z_][A-Za-z0-9_.:/-]*?)(?::[0-9]+)?\s*<\|tool_call_argument_begin\|>\s*(\{.*?\})\s*(?:<\|tool_call_end\|>|$)",
                        System.Text.RegularExpressions.RegexOptions
                            .Singleline |
                        System.Text.RegularExpressions.RegexOptions
                            .IgnoreCase);
                if (kimi.Success)
                {
                    JObject kimiArgs =
                        TryParseObject(kimi.Groups[2].Value) ??
                        TryParseObject(RepairJson(
                            kimi.Groups[2].Value));
                    if (kimiArgs != null)
                        return WhitelistedOnly(new ToolCall
                        {
                            Name = ToolNames.Normalize(
                                kimi.Groups[1].Value),
                            ArgumentsJson = kimiArgs.ToString(
                                Formatting.None)
                        });
                }
            }

            // Harmony dialect (gpt-oss style), both orders:
            // to=functions.write_to_cell<|channel|>commentary
            // <|message|>{json}<|call|> and the real wire
            // order <|channel|>commentary
            // to=functions.write_to_cell <|constrain|>json
            // <|message|>{json}<|call|>. Args are the first
            // BALANCED object after <|message|>: the old
            // non-greedy \{.*?\} cut nested args early.
            if (text.IndexOf("<|message|>",
                    StringComparison.OrdinalIgnoreCase) >= 0 &&
                text.IndexOf("to=",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var harmony = OMNIX.Core.Util.RegexGuard.Match(text,
                        @"to=(?:functions\.)?([A-Za-z_][A-Za-z0-9_.-]*)\s*(?:<\|channel\|>[^<]{0,64})?(?:<\|constrain\|>[^<]{0,32})?<\|message\|>",
                        System.Text.RegularExpressions.RegexOptions
                            .Singleline |
                        System.Text.RegularExpressions.RegexOptions
                            .IgnoreCase);
                if (harmony.Success)
                {
                    string harmonyTail = text.Substring(
                        harmony.Index + harmony.Length);
                    string harmonyJson =
                        FirstBalancedObject(harmonyTail);
                    JObject harmonyArgs = harmonyJson == null
                        ? null
                        : TryParseObject(harmonyJson) ??
                          TryParseObject(RepairJson(
                              harmonyJson));
                    if (harmonyArgs != null)
                        return WhitelistedOnly(new ToolCall
                        {
                            Name = ToolNames.Normalize(
                                harmony.Groups[1].Value),
                            ArgumentsJson = harmonyArgs.ToString(
                                Formatting.None)
                        });
                }
            }

            // ReAct text dialect weak models copy from agent
            // tutorials: Action: write_to_cell / Action
            // Input: {json} (fenced JSON too). Whitelisted
            // names only, like every unwrapped shape.
            if (text.IndexOf("Action Input:",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // Args are the first BALANCED object after
                // Action Input: the old non-greedy \{.*?\}
                // cut nested args ({"value":{"a":1}}) at the
                // inner brace and the exact call died. The
                // same-line form (Action: x Action Input: {})
                // is the same dialect respelled.
                var react = System.Text.RegularExpressions.Regex
                    .Match(text,
                        @"(?m)^[ \t]*Action:[ \t]*([A-Za-z_][A-Za-z0-9_.:/-]*)[ \t]*(?:\r?\n[ \t]*)?Action Input:[ \t]*(?:```(?:json)?[ \t]*\r?\n)?",
                        System.Text.RegularExpressions.RegexOptions
                            .IgnoreCase);
                if (react.Success)
                {
                    string reactTail = text.Substring(
                        react.Index + react.Length);
                    string reactJson =
                        FirstBalancedObject(reactTail);
                    JObject reactArgs = reactJson == null
                        ? null
                        : TryParseObject(reactJson) ??
                          TryParseObject(RepairJson(reactJson));
                    if (reactArgs != null)
                        return WhitelistedOnly(new ToolCall
                        {
                            Name = ToolNames.Normalize(
                                react.Groups[1].Value),
                            ArgumentsJson = reactArgs.ToString(
                                Formatting.None)
                        });
                }
            }

            ToolCall glm = text.IndexOf("<arg_key>",
                    StringComparison.OrdinalIgnoreCase) >= 0
                ? ParseGlmStyle(text) : null;
            if (glm != null) return WhitelistedOnly(glm);

            ToolCall invoke = text.IndexOf("<invoke",
                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                    text.IndexOf("antml:invoke",
                        StringComparison.OrdinalIgnoreCase) >= 0
                ? ParseInvokeStyle(text) : null;
            if (invoke != null) return WhitelistedOnly(invoke);

            // Raw XML dialects strong models emit without native tools:
            // <tool_use name="x">{json}</tool_use>, <tool name='x'>,
            // <function name="x">, <function=x> — closing tag optional
            // (truncated stream), body is the JSON args object.
            var namedTag = text.IndexOf("<tool",
                        StringComparison.OrdinalIgnoreCase) < 0 &&
                    text.IndexOf("<function",
                        StringComparison.OrdinalIgnoreCase) < 0 &&
                    text.IndexOf("<call",
                        StringComparison.OrdinalIgnoreCase) < 0
                ? System.Text.RegularExpressions.Match.Empty
                : OMNIX.Core.Util.RegexGuard.Match(
                text,
                @"<(tool_use|tool_call|toolcall|tool-call|function_call|tool|function|call)\s+name\s*=\s*(?:""([^""]+)""|'([^']+)')([^>]{0,512}?)/?>(.*)",
                System.Text.RegularExpressions.RegexOptions.Singleline |
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!namedTag.Success &&
                text.IndexOf("<function",
                    StringComparison.OrdinalIgnoreCase) >= 0)
                namedTag = OMNIX.Core.Util.RegexGuard.Match(
                    text,
                    @"<(function)\s*=\s*([A-Za-z_][A-Za-z0-9_.:/-]*)\s*>(.*)",
                    System.Text.RegularExpressions.RegexOptions.Singleline |
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (namedTag.Success)
            {
                bool named = namedTag.Groups.Count > 4;
                string tagName = namedTag.Groups[1].Value;
                string toolName = named &&
                        namedTag.Groups[2].Value.Length == 0
                    ? namedTag.Groups[3].Value
                    : namedTag.Groups[2].Value;
                string inner = namedTag.Groups[named ? 5 : 3].Value;
                string tagAttrs = named
                    ? namedTag.Groups[4].Value : "";
                // Cut at THIS tag's close, not the first "</":
                // child-element args (<sheet>S</sheet>...) were
                // truncated to "<sheet>S" and died in repair.
                int close = inner.IndexOf("</" + tagName,
                    StringComparison.OrdinalIgnoreCase);
                if (close >= 0) inner = inner.Substring(0, close);
                inner = StripCodeFence(inner.Trim());
                JObject argsObj = TryParseObject(inner) ??
                    TryParseObject(RepairJson(inner)) ??
                    ParseXmlParameterArgs(inner) ??
                    ParseXmlChildArgs(inner) ??
                    ParseXmlAttributes(tagAttrs);
                if (argsObj == null && inner.Length > 0)
                {
                    // Truncated args: salvage read calls only, exactly
                    // like ParseJsonStyle.
                    string closed = CloseTruncatedJson(inner);
                    if (closed != null)
                        argsObj = TryParseObject(closed) ??
                            TryParseObject(RepairJson(closed));
                    string normalized = ToolNames.Normalize(toolName);
                    if (argsObj != null &&
                        !ToolNames.IsWhitelisted(normalized))
                        return null;
                    // Truncated WRITE salvages flagged, exactly
                    // like invoke style: the gateway rejects it
                    // into the bounded repair turn. Returning
                    // null leaked the raw named-tag markup as
                    // final chat text with no repair at all.
                    if (argsObj != null)
                        return WhitelistedOnly(new ToolCall
                        {
                            Name = normalized,
                            SalvagedTruncated = true,
                            ArgumentsJson = argsObj.ToString(
                                Formatting.None)
                        });
                }
                return WhitelistedOnly(new ToolCall
                {
                    Name = ToolNames.Normalize(toolName),
                    ArgumentsJson = argsObj != null
                        ? argsObj.ToString(Formatting.None)
                        : (inner.Length == 0 ? "{}" : inner)
                });
            }

            ToolCall namedTagTool = text.IndexOf('<') >= 0
                ? ParseNamedTagTool(text) : null;
            if (namedTagTool != null) return namedTagTool;

            // Mistral-style [TOOL_CALLS] [{...}, {...}]: first call.
            int toolCallsAt = text.IndexOf("[TOOL_CALLS]",
                StringComparison.OrdinalIgnoreCase);
            if (toolCallsAt >= 0)
            {
                string rest = text.Substring(toolCallsAt +
                    "[TOOL_CALLS]".Length).Trim();
                // Mistral native form:
                // [TOOL_CALLS]write_to_cell[ARGS]{args}
                var mistral = OMNIX.Core.Util.RegexGuard.Match(
                    rest,
                    @"^([A-Za-z_][A-Za-z0-9_.:/-]*)\[ARGS\]\s*(\{.*\}|\[.*\])\s*$",
                    System.Text.RegularExpressions.RegexOptions
                        .Singleline |
                    System.Text.RegularExpressions.RegexOptions
                        .IgnoreCase);
                if (mistral.Success)
                {
                    string mName = ToolNames.Normalize(
                        mistral.Groups[1].Value);
                    string mBody = mistral.Groups[2].Value;
                    JObject mArgs = TryParseObject(mBody) ??
                        TryParseObject(RepairJson(mBody));
                    if (mArgs == null &&
                        mBody.StartsWith("[",
                            StringComparison.Ordinal))
                    {
                        try
                        {
                            var pos = OMNIX.Core.AiGateway.Http
                                .ProviderProtocol
                                .ParseTokenBounded(mBody)
                                as JArray;
                            JObject mapped;
                            if (pos != null &&
                                ToolSchemas.TryMapPositional(
                                    mName, pos, out mapped))
                                mArgs = mapped;
                        }
                        catch { /* repair path judges it */ }
                    }
                    if (mArgs != null)
                        return WhitelistedOnly(new ToolCall
                        {
                            Name = mName,
                            ArgumentsJson = mArgs.ToString(
                                Formatting.None)
                        });
                }
                try
                {
                    // Bounded parse like every model-JSON path:
                    // plain JArray.Parse recursed unbounded on
                    // nested brackets and date-parsed literal
                    // strings. Only the first few calls matter.
                    var array = OMNIX.Core.AiGateway.Http
                        .ProviderProtocol.ParseTokenBounded(rest)
                        as JArray;
                    if (array == null) throw new FormatException();
                    int scanned = 0;
                    foreach (var item in array)
                    {
                        if (++scanned > 8) break;
                        var obj = item as JObject;
                        if (obj == null) continue;
                        ToolCall fromArray = ParseJsonObject(obj, false);
                        if (fromArray != null &&
                            !string.IsNullOrEmpty(fromArray.Name))
                            return WhitelistedOnly(fromArray);
                    }
                }
                catch { /* fall through to generic shapes */ }
            }

            // Llama-style <|python_tag|>call or JSON.
            int pythonAt = text.IndexOf("<|python_tag|>",
                StringComparison.OrdinalIgnoreCase);
            if (pythonAt >= 0)
            {
                string rest = text.Substring(pythonAt +
                    "<|python_tag|>".Length).Trim();
                int eom = rest.IndexOf("<|eom_id|>",
                    StringComparison.OrdinalIgnoreCase);
                if (eom >= 0) rest = rest.Substring(0, eom).Trim();
                ToolCall tagged = ParseJsonStyle(rest) ??
                    ParseFunctionStyle(rest);
                if (tagged != null && !string.IsNullOrEmpty(tagged.Name))
                    return WhitelistedOnly(tagged);
            }

            // Bare wrapper tags respelled without underscore
            // (<toolcall>{env}</toolcall>, <tool-call>...):
            // the body is judged exactly like a tool_call
            // block body, echo bodies included.
            if (text.IndexOf("<toolcall",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("<tool-call",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("<functioncall",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var wrapper = OMNIX.Core.Util.RegexGuard.Match(
                    text,
                    @"<(toolcall|tool-call|functioncall)\b[^>]{0,512}>(.*)</\1\s*>",
                    System.Text.RegularExpressions.RegexOptions
                        .Singleline |
                    System.Text.RegularExpressions.RegexOptions
                        .IgnoreCase);
                if (wrapper.Success)
                {
                    ToolCall wrapped = ParseBlockBody(
                        wrapper.Groups[2].Value.Trim());
                    if (wrapped != null &&
                        wrapped.ArgumentsJson ==
                            "Echoed tool result")
                        return null;
                    if (wrapped != null &&
                        !string.IsNullOrEmpty(wrapped.Name))
                        return WhitelistedOnly(wrapped);
                }
            }

            // Functionary / bare name-line dialect: the tool
            // name alone on a line, then the args object
            // (fenced or bare). Whitelisted name and
            // schema-valid args only, so prose naming a tool
            // never executes.
            {
                var nameLine = OMNIX.Core.Util.RegexGuard.Match(
                    text,
                    @"^\s*([A-Za-z_][A-Za-z0-9_.:/-]*)\s*:?\s*\r?\n\s*(?:```(?:json)?[ \t]*\r?\n)?",
                    System.Text.RegularExpressions.RegexOptions
                        .IgnoreCase);
                if (nameLine.Success)
                {
                    string lineName = ToolNames.Normalize(
                        nameLine.Groups[1].Value);
                    if (ToolNames.IsWhitelisted(lineName))
                    {
                        string tail = text.Substring(
                            nameLine.Index + nameLine.Length);
                        string balanced =
                            FirstBalancedObject(tail);
                        JObject lineArgs = balanced == null
                            ? null
                            : TryParseObject(balanced) ??
                              TryParseObject(
                                  RepairJson(balanced));
                        string lineError;
                        if (lineArgs != null &&
                            ToolSchemas.ValidateArguments(
                                lineName,
                                lineArgs.ToString(
                                    Formatting.None),
                                out lineError))
                            return new ToolCall
                            {
                                Name = lineName,
                                ArgumentsJson = lineArgs
                                    .ToString(Formatting.None)
                            };
                    }
                }
            }

            // TOML [tool]/[args] envelope (bare or fenced).
            if (text.IndexOf("[tool]",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ToolCall toml = ParseTomlStyle(text);
                if (toml != null) return toml;
            }
            // Whole-reply URL-encoded envelope
            // (%7B%22tool%22...%7D): one encoding layer
            // deeper, same call; a URL in prose (spaces,
            // scheme) never matches the whole-reply shape.
            {
                string encoded = text.Trim();
                if (encoded.StartsWith("%7B",
                        StringComparison.OrdinalIgnoreCase) &&
                    encoded.IndexOf(' ') < 0 &&
                    encoded.IndexOf('\n') < 0)
                {
                    try
                    {
                        string decoded = System.Uri
                            .UnescapeDataString(encoded);
                        ToolCall urlCall =
                            ParseJsonStyle(decoded);
                        if (urlCall != null &&
                            ToolNames.IsWhitelisted(
                                ToolNames.Normalize(
                                    urlCall.Name)))
                            return WhitelistedOnly(urlCall);
                    }
                    catch { /* not an envelope */ }
                }
            }

            // YAML / named-JSON / equals-envelope shapes.
            if (text.IndexOf("tool:",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("name:",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("tool =",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("tool=",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ToolCall yaml = ParseYamlStyle(text);
                if (yaml != null) return yaml;
            }
            if (text.IndexOf("**", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("##", StringComparison.Ordinal) >= 0 ||
                (text.Length > 0 &&
                 (char.IsSurrogate(text[0]) ||
                  (text[0] >= '\u2600' &&
                   text[0] <= '\u27BF'))) ||
                text.IndexOf("tool=",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("tool:",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("tool call:",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("function:",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("function call:",
                    StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("\u0627\u0628\u0632\u0627\u0631",
                    StringComparison.Ordinal) >= 0)
            {
                ToolCall namedJson = ParseNamedJsonStyle(text);
                if (namedJson != null) return namedJson;
            }

            // Whole reply or fenced block is one JSON call object.
            ToolCall json = ParseJsonStyle(StripCodeFence(text));
            // Whole-reply echo envelope (Gemini functionResponse
            // parts etc.): never fall through to embedded
            // extraction, which would find the quoted inner
            // name object and re-execute the write.
            if (json != null &&
                json.ArgumentsJson == "Echoed tool result")
                return null;
            if (json != null && !string.IsNullOrEmpty(json.Name) &&
                !IsSentinelMalformed(json))
                return WhitelistedOnly(json);
            // A malformed/truncated sentinel is the fallback,
            // not the verdict: a complete envelope followed
            // by trailing prose ("{call}\nDone."), a second
            // call (NDJSON), or a fenced call with prose
            // after the fence is an exact first call that
            // previously died as malformed_arguments and
            // burned both repair rounds. Embedded extraction
            // below finds it; the sentinel stands only when
            // no valid embedded call exists.
            ToolCall sentinelFallback =
                json != null &&
                !string.IsNullOrEmpty(json.Name)
                    ? json : null;

            // Prose, then embedded JSON call objects: the first
            // WHITELISTED one wins — an unknown first object must
            // not shadow the valid correction after it.
            foreach (string embedded in ExtractCallObjects(text))
            {
                json = ParseJsonStyle(embedded);
                // Prose + echoed result object: the echo
                // candidate comes before its quoted inner
                // call in scan order and poisons the reply;
                // continuing would re-execute the write.
                if (json != null &&
                    json.ArgumentsJson == "Echoed tool result")
                    return null;
                if (json != null &&
                    !IsSentinelArgs(json) &&
                    !string.IsNullOrEmpty(json.Name) &&
                    ToolNames.IsWhitelisted(
                        ToolNames.Normalize(json.Name)))
                    return WhitelistedOnly(json);
            }

            // Entity-escaped envelope ({&quot;tool&quot;:...})
            // and double-encoded envelope (a JSON string
            // whose content is the call) are the same call
            // wearing one more encoding layer; each parsed
            // to null and leaked raw into chat. Decode one
            // layer and judge exactly; ordinary quoted or
            // entity prose parses to no whitelisted call.
            if (text.IndexOf("&quot;",
                    StringComparison.OrdinalIgnoreCase) >= 0)
            {
                string decoded = DecodeEntities(text);
                if (decoded != text)
                {
                    ToolCall entityCall =
                        ParseUnwrapped(decoded);
                    if (entityCall != null)
                        return entityCall;
                }
            }
            {
                string unfenced = StripCodeFence(text).Trim();
                if (unfenced.Length >= 2 &&
                    unfenced[0] == '"' &&
                    unfenced[unfenced.Length - 1] == '"')
                {
                    try
                    {
                        var token = OMNIX.Core.AiGateway.Http
                            .ProviderProtocol
                            .ParseTokenBounded(unfenced);
                        if (token.Type ==
                                JTokenType.String)
                        {
                            string inner =
                                ((string)token).Trim();
                            if (inner.StartsWith("{",
                                    StringComparison
                                        .Ordinal))
                            {
                                ToolCall innerCall =
                                    ParseJsonStyle(inner);
                                if (innerCall != null &&
                                    !IsSentinelArgs(
                                        innerCall) &&
                                    !string.IsNullOrEmpty(
                                        innerCall.Name))
                                    return WhitelistedOnly(
                                        innerCall);
                            }
                        }
                    }
                    catch { /* quoted prose: not a call */ }
                }
            }

            // Prose, then a truncated JSON call to end-of-reply
            // (read-call salvage inside ParseJsonStyle judges it).
            int brace = text.IndexOf('{');
            if (brace > 0)
            {
                string tail = text.Substring(brace);
                if (tail.IndexOf("\"tool\"",
                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                    tail.IndexOf("\"name\"",
                        StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    json = ParseJsonStyle(tail);
                    if (json != null && !string.IsNullOrEmpty(json.Name))
                        return WhitelistedOnly(json);
                }
            }

            // Key=value / colon dialect weak models emit
            // instead of parens: "tool=write_to_cell
            // sheet=S address=A1 value=5" and
            // "write_to_cell: sheet=S, address=A1, value=5".
            // Previously null + raw leak in chat.
            ToolCall keyValue = ParseKeyValueStyle(text);
            if (keyValue != null)
                return WhitelistedOnly(keyValue);

            // Whole reply function-style, else a line-anchored
            // whitelisted function-style call after short prose.
            ToolCall direct = ParseFunctionStyle(text);
            if (direct != null && !string.IsNullOrEmpty(direct.Name))
                return WhitelistedOnly(direct);
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim().Trim('`');
                if (line.Length == 0) continue;
                ToolCall lineCall = ParseFunctionStyle(line);
                if (lineCall != null &&
                    ToolNames.IsWhitelisted(
                        ToolNames.Normalize(lineCall.Name)))
                    return WhitelistedOnly(lineCall);
                // Short prose/emoji prefix ending in a colon,
                // then the call on the same line (Dari prose,
                // "call: write_to_cell(...)", emoji prefix):
                // the remainder must be exactly a whitelisted
                // function-style call.
                foreach (string known in
                         ToolNames.AllWhitelisted)
                {
                    int at = line.IndexOf(known + "(",
                        StringComparison.Ordinal);
                    if (at <= 0 || at > 80) continue;
                    string prefix = line.Substring(0, at)
                        .Trim();
                    if (!prefix.EndsWith(":",
                            StringComparison.Ordinal) &&
                        !prefix.EndsWith("\uFF1A",
                            StringComparison.Ordinal) &&
                        prefix.Length > 4)
                        continue;
                    ToolCall prefixed = ParseFunctionStyle(
                        line.Substring(at));
                    if (prefixed != null &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(
                                prefixed.Name)))
                        return WhitelistedOnly(prefixed);
                }
            }
            // No valid correction anywhere: the malformed/
            // truncated sentinel stands for bounded repair.
            if (sentinelFallback != null)
                return WhitelistedOnly(sentinelFallback);
            return null;
        }

        private static ToolCall WhitelistedOnly(ToolCall call)
        {
            if (call == null) return null;
            call.Name = ToolNames.Normalize(call.Name);
            return ToolNames.IsWhitelisted(call.Name) ? call : null;
        }

        // XML child/parameter value: JSON token when it
        // parses, literal string otherwise; a bare
        // NaN/Infinity stays bare so schema validation
        // rejects it instead of writing literal text.
        // Bare non-finite word in any spelling/sign
        // (nan, -inf, +Infinity): numeric intent that must
        // reach schema validation as non-finite, never as
        // literal cell text.
        internal static bool IsNonFiniteWord(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return false;
            string word = raw.Trim();
            if (word.StartsWith("+", StringComparison.Ordinal) ||
                word.StartsWith("-", StringComparison.Ordinal))
                word = word.Substring(1);
            return word.Equals("nan",
                       StringComparison.OrdinalIgnoreCase) ||
                   word.Equals("inf",
                       StringComparison.OrdinalIgnoreCase) ||
                   word.Equals("infinity",
                       StringComparison.OrdinalIgnoreCase);
        }

        private static JToken XmlValueToken(string raw)
        {
            if (IsNonFiniteWord(raw))
                return new JValue(double.NaN);
            try
            {
                return OMNIX.Core.AiGateway.Http
                    .ProviderProtocol.ParseTokenBounded(
                        RepairJson(raw));
            }
            catch { return new JValue(raw); }
        }

        // <parameter name="sheet">S</parameter>... args inside
        // a named tool tag (<tool_call name="x">...): the
        // invoke parameter form respelled under another tag.
        // ParseXmlChildArgs skips parameter elements, so this
        // exact call previously died with empty args.
        private static JObject ParseXmlParameterArgs(string body)
        {
            if (string.IsNullOrWhiteSpace(body) ||
                body.Length > 4 * MaxArgumentsChars ||
                (body.IndexOf("<parameter",
                    StringComparison.OrdinalIgnoreCase) < 0 &&
                 body.IndexOf("<param",
                    StringComparison.OrdinalIgnoreCase) < 0 &&
                 body.IndexOf("<argument",
                    StringComparison.OrdinalIgnoreCase) < 0 &&
                 body.IndexOf("<arg",
                    StringComparison.OrdinalIgnoreCase) < 0))
                return null;
            // Tag respellings (param/argument/arg), extra
            // attributes (<parameter name="sheet"
            // type="string">) and the self-closing value
            // form (<arg name="sheet" value="S"/>) are the
            // same parameter dialect; each previously died
            // with empty args in repair.
            var args = new JObject();
            var paired = OMNIX.Core.Util.RegexGuard
                .MatchList(body,
                    @"<(?:antml:)?(parameter|param|argument|arg)\s+name\s*=\s*(?:""([^""]+)""|'([^']+)'|([A-Za-z_][A-Za-z0-9_]*))[^>]{0,512}?(?<!/)>(.*?)</(?:antml:)?\1\s*>",
                    System.Text.RegularExpressions
                        .RegexOptions.Singleline |
                    System.Text.RegularExpressions
                        .RegexOptions.IgnoreCase);
            if (paired.Count > 512) return null;
            foreach (System.Text.RegularExpressions.Match m
                     in paired)
            {
                string key = "";
                for (int g = 2; g <= 4; g++)
                    if (m.Groups[g].Value.Length > 0)
                    { key = m.Groups[g].Value.Trim(); break; }
                if (key.Length == 0) continue;
                string raw = DecodeEntities(
                    m.Groups[5].Value.Trim());
                if (raw.StartsWith("<![CDATA[",
                        StringComparison.Ordinal) &&
                    raw.EndsWith("]]>",
                        StringComparison.Ordinal))
                    raw = raw.Substring(9,
                        raw.Length - 12).Trim();
                args[key] = XmlValueToken(raw);
            }
            var selfClosed = OMNIX.Core.Util.RegexGuard
                .MatchList(body,
                    @"<(?:antml:)?(?:parameter|param|argument|arg)\s+name\s*=\s*(?:""([^""]+)""|'([^']+)'|([A-Za-z_][A-Za-z0-9_]*))([^>]{0,512}?)/>",
                    System.Text.RegularExpressions
                        .RegexOptions.Singleline |
                    System.Text.RegularExpressions
                        .RegexOptions.IgnoreCase);
            if (selfClosed.Count > 512) return null;
            foreach (System.Text.RegularExpressions.Match m
                     in selfClosed)
            {
                string key = "";
                for (int g = 1; g <= 3; g++)
                    if (m.Groups[g].Value.Length > 0)
                    { key = m.Groups[g].Value.Trim(); break; }
                if (key.Length == 0 ||
                    args[key] != null) continue;
                JObject attrs = ParseXmlAttributes(
                    m.Groups[4].Value);
                JToken value = attrs == null
                    ? null : TokenCI(attrs, "value");
                if (value != null) args[key] = value;
            }
            return args.Count > 0 ? args : null;
        }

        // <sheet>S</sheet><address>A1</address><value>5</value>
        // child-element args (no parameter tags). Bounded count;
        // values JSON-token-or-string exactly like invoke
        // parameters. Null when no complete child element exists.
        private static JObject ParseXmlChildArgs(string body)
        {
            if (string.IsNullOrWhiteSpace(body) ||
                body.Length > 4 * MaxArgumentsChars) return null;
            // Qwen-Coder child form <parameter=sheet>S
            // </parameter>: the key rides in the tag itself.
            // It reached here as raw args text and burned
            // both repair rounds on an exact call.
            var paramEq = OMNIX.Core.Util.RegexGuard.MatchList(body,
                    @"<parameter=([A-Za-z_][A-Za-z0-9_]*)>(.*?)</parameter\s*>",
                    System.Text.RegularExpressions.RegexOptions
                        .Singleline |
                    System.Text.RegularExpressions.RegexOptions
                        .IgnoreCase);
            if (paramEq.Count > 0 && paramEq.Count <= 64)
            {
                var eqArgs = new JObject();
                foreach (System.Text.RegularExpressions.Match m
                         in paramEq)
                {
                    string rawEq = DecodeEntities(
                        m.Groups[2].Value.Trim());
                    if (rawEq.StartsWith("<![CDATA[",
                            StringComparison.Ordinal) &&
                        rawEq.EndsWith("]]>",
                            StringComparison.Ordinal))
                        rawEq = rawEq.Substring(9,
                            rawEq.Length - 12).Trim();
                    eqArgs[m.Groups[1].Value] =
                        XmlValueToken(rawEq);
                }
                if (eqArgs.Count > 0) return eqArgs;
            }
            var matches = OMNIX.Core.Util.RegexGuard.MatchList(body,
                    @"<([A-Za-z_][A-Za-z0-9_]*)(?:\s[^>]{0,512}?)?(?<!/)>(.*?)</\1\s*>",
                    System.Text.RegularExpressions.RegexOptions
                        .Singleline |
                    System.Text.RegularExpressions.RegexOptions
                        .IgnoreCase);
            if (matches.Count == 0 || matches.Count > 64)
                return null;
            var args = new JObject();
            foreach (System.Text.RegularExpressions.Match match
                     in matches)
            {
                string key = match.Groups[1].Value;
                if (key.Equals("parameter",
                        StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("param",
                        StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("argument",
                        StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("arg",
                        StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("invoke",
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                string raw = DecodeEntities(
                    match.Groups[2].Value.Trim());
                if (raw.StartsWith("<![CDATA[",
                        StringComparison.Ordinal) &&
                    raw.EndsWith("]]>", StringComparison.Ordinal))
                    raw = raw.Substring(9, raw.Length - 12).Trim();
                args[key] = XmlValueToken(raw);
            }
            return args.Count > 0 ? args : null;
        }

        // Attribute-form args (<tool_call name="x" sheet="S"
        // value="5"/>): every attribute besides name is an
        // argument, JSON-token-or-string like parameters.
        private static JObject ParseXmlAttributes(string attrs)
        {
            if (string.IsNullOrWhiteSpace(attrs)) return null;
            var matches = OMNIX.Core.Util.RegexGuard.MatchList(attrs,
                    @"([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(?:""([^""]*)""|'([^']*)')",
                    System.Text.RegularExpressions.RegexOptions
                        .IgnoreCase);
            if (matches.Count == 0 || matches.Count > 64)
                return null;
            var args = new JObject();
            foreach (System.Text.RegularExpressions.Match m
                     in matches)
            {
                string key = m.Groups[1].Value;
                if (key.Equals("name",
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                string raw = DecodeEntities(
                    (m.Groups[2].Success
                        ? m.Groups[2].Value
                        : m.Groups[3].Value).Trim());
                args[key] = XmlValueToken(raw);
            }
            return args.Count > 0 ? args : null;
        }

        // GLM dialect: the tool name as bare text, then
        // <arg_key>k</arg_key><arg_value>v</arg_value> pairs
        // (inside <tool_call>...</tool_call> or bare). Values
        // are JSON-token-or-string like invoke parameters.
        // Null when no complete pair exists; bounded count.
        private static ToolCall ParseGlmStyle(string text)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                text.Length > 4 * MaxArgumentsChars) return null;
            var pairs = OMNIX.Core.Util.RegexGuard.MatchList(text,
                    @"<arg_key>\s*([A-Za-z_][A-Za-z0-9_]*)\s*</arg_key>\s*<arg_value>(.*?)</arg_value\s*>",
                    System.Text.RegularExpressions.RegexOptions
                        .Singleline |
                    System.Text.RegularExpressions.RegexOptions
                        .IgnoreCase);
            if (pairs.Count == 0 || pairs.Count > 64)
                return null;
            string head = text.Substring(0, pairs[0].Index);
            var nameMatch = OMNIX.Core.Util.RegexGuard.Match(head,
                    @"([A-Za-z_][A-Za-z0-9_.:/-]*)\s*$");
            if (!nameMatch.Success) return null;
            var args = new JObject();
            foreach (System.Text.RegularExpressions.Match pair
                     in pairs)
            {
                string raw = DecodeEntities(
                    pair.Groups[2].Value.Trim());
                if (raw.StartsWith("<![CDATA[",
                        StringComparison.Ordinal) &&
                    raw.EndsWith("]]>", StringComparison.Ordinal))
                    raw = raw.Substring(9,
                        raw.Length - 12).Trim();
                args[pair.Groups[1].Value] =
                    XmlValueToken(raw);
            }
            return new ToolCall
            {
                Name = ToolNames.Normalize(
                    nameMatch.Groups[1].Value),
                ArgumentsJson = args.ToString(Formatting.None)
            };
        }

        // Bare NaN / Infinity / -Infinity outside strings:
        // Newtonsoft reads them as the STRINGS "NaN" /
        // "Infinity", so a numeric intent silently wrote
        // literal text into the cell and schema validation
        // passed. Quoted "NaN" stays a legitimate string.
        // Case-insensitive word match with identifier
        // boundaries (nan/inf/infinity spellings).
        private static bool MatchWordCI(string text, int index,
            string word)
        {
            if (index + word.Length > text.Length) return false;
            if (string.Compare(text, index, word, 0,
                    word.Length,
                    StringComparison.OrdinalIgnoreCase) != 0)
                return false;
            if (index > 0 &&
                (char.IsLetterOrDigit(text[index - 1]) ||
                 text[index - 1] == '_')) return false;
            int after = index + word.Length;
            return after >= text.Length ||
                !(char.IsLetterOrDigit(text[after]) ||
                  text[after] == '_');
        }

        internal static bool ContainsBareNonFinite(string text)
        {
            if (string.IsNullOrEmpty(text) ||
                (text.IndexOf("nan",
                     StringComparison.OrdinalIgnoreCase) < 0 &&
                 text.IndexOf("inf",
                     StringComparison.OrdinalIgnoreCase) < 0))
                return false;
            bool inString = false, escape = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (ch == '\\') escape = true;
                    else if (ch == '"') inString = false;
                    continue;
                }
                if (ch == '"') { inString = true; continue; }
                // nan / inf / Infinity in any case, signed
                // or not (+Infinity previously slipped past
                // the prev-char list and leaked raw).
                if ((MatchWordCI(text, i, "nan") ||
                     MatchWordCI(text, i, "infinity") ||
                     MatchWordCI(text, i, "inf")) &&
                    (i == 0 || text[i - 1] == ':' ||
                     text[i - 1] == '[' || text[i - 1] == ',' ||
                     text[i - 1] == '-' || text[i - 1] == '+' ||
                     text[i - 1] == '=' || text[i - 1] == '(' ||
                     char.IsWhiteSpace(text[i - 1])))
                    return true;
            }
            return false;
        }

        // Number token outside strings that no finite double
        // can hold (1e999, a 400-digit integer, 1e-999
        // underflowing to zero): Newtonsoft re-serializes
        // 1e999 as the STRING "Infinity", so a numeric
        // intent silently wrote literal text / zero.
        internal static bool ContainsOverflowNumber(string text)
        {
            if (string.IsNullOrEmpty(text) ||
                text.Length > 4 * MaxArgumentsChars)
                return false;
            bool inString = false, escape = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (ch == '\\') escape = true;
                    else if (ch == '"') inString = false;
                    continue;
                }
                if (ch == '"') { inString = true; continue; }
                bool digitStart = char.IsDigit(ch) ||
                    (ch == '-' && i + 1 < text.Length &&
                     char.IsDigit(text[i + 1]));
                if (!digitStart) continue;
                // A digit glued to an identifier (A1, v2) is
                // not a number token.
                if (i > 0 &&
                    (char.IsLetterOrDigit(text[i - 1]) ||
                     text[i - 1] == '_' ||
                     text[i - 1] == '.')) continue;
                int start = i;
                if (text[i] == '-') i++;
                bool mantissaNonZero = false;
                while (i < text.Length &&
                       char.IsDigit(text[i]))
                {
                    if (text[i] != '0') mantissaNonZero = true;
                    i++;
                }
                if (i < text.Length && text[i] == '.' &&
                    i + 1 < text.Length &&
                    char.IsDigit(text[i + 1]))
                {
                    i++;
                    while (i < text.Length &&
                           char.IsDigit(text[i]))
                    {
                        if (text[i] != '0')
                            mantissaNonZero = true;
                        i++;
                    }
                }
                if (i < text.Length &&
                    (text[i] == 'e' || text[i] == 'E'))
                {
                    int j = i + 1;
                    if (j < text.Length &&
                        (text[j] == '+' || text[j] == '-')) j++;
                    if (j < text.Length &&
                        char.IsDigit(text[j]))
                    {
                        while (j < text.Length &&
                               char.IsDigit(text[j])) j++;
                        i = j;
                    }
                }
                string token = text.Substring(start,
                    i - start);
                i--; // outer loop advances past the token
                double parsed;
                if (double.TryParse(token,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo
                            .InvariantCulture, out parsed) &&
                    (double.IsInfinity(parsed) ||
                     double.IsNaN(parsed) ||
                     (parsed == 0 && mantissaNonZero)))
                    return true;
            }
            return false;
        }

        // Duplicate object keys (exact or case-variant) at
        // any depth: Newtonsoft keeps the last silently, so
        // {"sheet":"S","sheet":"Other"} wrote to a sheet
        // the model may not have meant. Ambiguous protocol
        // belongs in bounded repair, never execution.
        internal static bool HasDuplicateKeys(string text)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                text.Length > 4 * MaxArgumentsChars)
                return false;
            try
            {
                using (var reader =
                    new Newtonsoft.Json.JsonTextReader(
                        new System.IO.StringReader(text))
                    {
                        DateParseHandling = Newtonsoft.Json
                            .DateParseHandling.None,
                        MaxDepth = OMNIX.Core.AiGateway.Http
                            .ProviderProtocol.MaxJsonDepth
                    })
                {
                    var stack =
                        new List<HashSet<string>>();
                    while (reader.Read())
                    {
                        switch (reader.TokenType)
                        {
                            case Newtonsoft.Json.JsonToken
                                .StartObject:
                                stack.Add(new HashSet<string>(
                                    StringComparer
                                        .OrdinalIgnoreCase));
                                break;
                            case Newtonsoft.Json.JsonToken
                                .EndObject:
                                if (stack.Count > 0)
                                    stack.RemoveAt(
                                        stack.Count - 1);
                                break;
                            case Newtonsoft.Json.JsonToken
                                .PropertyName:
                                if (stack.Count > 0 &&
                                    !stack[stack.Count - 1]
                                        .Add(Convert.ToString(
                                            reader.Value)))
                                    return true;
                                break;
                        }
                    }
                }
            }
            catch { return false; }
            return false;
        }

        // Anthropic-style raw invoke XML, every dialect seen from
        // models without native tool calling: optional antml:
        // namespace, single or double quotes, <function_calls>
        // wrapper, self-closing invoke, and truncated streams missing
        // </parameter> / </invoke> (complete parameters still count;
        // a parameter cut mid-value is dropped, never half-used).
        private static ToolCall ParseInvokeStyle(string text)
        {
            var invoke = OMNIX.Core.Util.RegexGuard.Match(
                text,
                @"<(?:antml:)?invoke\s+name\s*=\s*(?:""([^""]+)""|'([^']+)'|“([^”]+)”|‘([^’]+)’|([A-Za-z_][A-Za-z0-9_.:/-]*))([^>]{0,512}?)(/?)>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!invoke.Success)
            {
                // Opening tag itself cut by the output limit
                // (<invoke name="read_selection" with no '>'): a
                // whitelisted READ is safe to salvage; a truncated
                // write is never half-executed — it returns null and
                // the gateway raw-XML repair turn handles it with
                // monitor evidence instead of leaking/suppressing it.
                var cut = OMNIX.Core.Util.RegexGuard.Match(
                    text,
                    @"<(?:antml:)?invoke\s+name\s*=\s*(?:""([^""]+)""|'([^']+)')\s*$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!cut.Success) return null;
                string cutName = ToolNames.Normalize(
                    cut.Groups[1].Value.Length > 0
                        ? cut.Groups[1].Value : cut.Groups[2].Value);
                if (!ToolNames.IsWhitelisted(cutName) ||
                    ToolNames.IsWriteTool(cutName) ||
                    cutName == ToolNames.SubmitExecutionPlan)
                    return null;
                return new ToolCall
                {
                    Name = cutName,
                    SalvagedTruncated = true,
                    ArgumentsJson = "{}"
                };
            }
            string toolName = "";
            for (int g = 1; g <= 5; g++)
                if (invoke.Groups[g].Value.Length > 0)
                { toolName = invoke.Groups[g].Value; break; }
            var args = new JObject();
            bool truncated = false;
            if (invoke.Groups[7].Value != "/")
            {
                string rest = text.Substring(invoke.Index + invoke.Length);
                var close = OMNIX.Core.Util.RegexGuard.Match(
                    rest, @"</(?:antml:)?invoke\s*>",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                string body = close.Success
                    ? rest.Substring(0, close.Index) : rest;
                truncated = !close.Success;
                var parameters = OMNIX.Core.Util.RegexGuard.MatchList(body,
                        @"<(?:antml:)?parameter\s+name\s*=\s*(?:""([^""]+)""|'([^']+)'|“([^”]+)”|‘([^’]+)’|([A-Za-z_][A-Za-z0-9_]*))([^>]{0,512}?)(/?)>",
                        System.Text.RegularExpressions.RegexOptions
                            .IgnoreCase);
                // Parameter flood: no real tool takes hundreds
                // of args; past the cap the call is malformed
                // protocol for the raw-XML repair path, not a
                // giant args object to copy around.
                if (parameters.Count > 512) return Invalid("");
                if (parameters.Count == 0)
                {
                    // No <parameter> tags: weak models put a JSON
                    // args object or <key>value</key> children
                    // directly in the invoke body. Discarding
                    // them executed/repaired an empty-args call.
                    string trimmedBody = StripCodeFence(body.Trim());
                    JObject jsonBody = TryParseObject(trimmedBody) ??
                        TryParseObject(RepairJson(trimmedBody));
                    if (jsonBody != null) args = jsonBody;
                    else
                    {
                        // param/argument/arg tag respellings
                        // inside invoke, then child elements.
                        JObject children =
                            ParseXmlParameterArgs(body) ??
                            ParseXmlChildArgs(body);
                        if (children != null) args = children;
                    }
                }
                for (int i = 0; i < parameters.Count; i++)
                {
                    var parameter = parameters[i];
                    string key = "";
                    for (int g = 1; g <= 5; g++)
                        if (parameter.Groups[g].Value.Length > 0)
                        { key = parameter.Groups[g].Value.Trim(); break; }
                    int valueStart = parameter.Index + parameter.Length;
                    int valueEnd = i + 1 < parameters.Count
                        ? parameters[i + 1].Index : body.Length;
                    string raw = body.Substring(valueStart,
                        valueEnd - valueStart);
                    // Self-closing parameter carries its value
                    // in the value attribute, not a body.
                    if (parameter.Groups[7].Value == "/")
                    {
                        JObject paramAttrs =
                            ParseXmlAttributes(
                                parameter.Groups[6].Value);
                        JToken attrValue = paramAttrs == null
                            ? null
                            : TokenCI(paramAttrs, "value");
                        if (key.Length > 0 &&
                            attrValue != null)
                            args[key] = attrValue;
                        continue;
                    }
                    var paramClose = OMNIX.Core.Util.RegexGuard.Match(raw, @"</(?:antml:)?parameter\s*>",
                            System.Text.RegularExpressions.RegexOptions
                                .IgnoreCase);
                    if (paramClose.Success)
                        raw = raw.Substring(0, paramClose.Index);
                    else if (i == parameters.Count - 1 && truncated)
                    {
                        // Last parameter cut by the output limit: its
                        // value may be half-written. Drop it; the
                        // executor/repair path judges missing args.
                        truncated = true;
                        continue;
                    }
                    raw = DecodeEntities(raw.Trim());
                    if (raw.StartsWith("<![CDATA[",
                            StringComparison.Ordinal) &&
                        raw.EndsWith("]]>", StringComparison.Ordinal))
                        raw = raw.Substring(9, raw.Length - 12).Trim();
                    if (key.Length == 0) continue;
                    JToken value;
                    if (IsNonFiniteWord(raw))
                        // Serializes bare; schema validation
                        // rejects non-finite numbers.
                        value = new JValue(double.NaN);
                    else
                    {
                        try { value = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseTokenBounded(RepairJson(raw)); }
                        catch { value = new JValue(raw); }
                    }
                    args[key] = value;
                }
            }
            if (args.Count == 0)
            {
                JObject attrArgs = ParseXmlAttributes(
                    invoke.Groups[6].Value);
                if (attrArgs != null) args = attrArgs;
            }
            return new ToolCall
            {
                Name = ToolNames.Normalize(toolName),
                SalvagedTruncated = truncated,
                ArgumentsJson = args.ToString(Formatting.None)
            };
        }

        // First complete balanced {...} object in text, or null.
        // String-aware and scan-bounded like ExtractCallObjects;
        // an unterminated object returns null (never salvaged).
        private static string FirstBalancedObject(string text)
        {
            if (string.IsNullOrEmpty(text) ||
                text.Length > 4 * MaxArgumentsChars) return null;
            int start = text.IndexOf('{');
            if (start < 0) return null;
            int depth = 0;
            bool inString = false, escape = false;
            char quote = '"';
            for (int i = start; i < text.Length; i++)
            {
                char ch = text[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (ch == '\\' && quote == '"')
                        escape = true;
                    else if (ch == quote) inString = false;
                    continue;
                }
                if (ch == '"' || ch == '\'')
                { inString = true; quote = ch; continue; }
                if (ch == '{') depth++;
                else if (ch == '}' && --depth == 0)
                    return text.Substring(start, i - start + 1);
            }
            return null;
        }

        // Balanced {...} objects that name a tool; string-aware so
        // braces inside Dari/English values never end one early.
        private static List<string> ExtractCallObjects(string text)
        {
            var candidates = new List<string>();
            // Bounded scan: restarting at every '{' is O(n^2) on
            // a brace-heavy reply (50k unmatched '{' froze the
            // gateway thread for seconds). A real embedded call
            // is within the first few objects; past the budget
            // the reply is prose/repair, never a hang.
            int startsTried = 0;
            long scanned = 0;
            for (int start = text.IndexOf('{'); start >= 0;
                 start = text.IndexOf('{', start + 1))
            {
                if (++startsTried > 32 || scanned > 262144 ||
                    candidates.Count >= 8)
                    return candidates;
                int depth = 0;
                bool inString = false, escape = false;
                int end = start;
                for (int i = start; i < text.Length; i++)
                {
                    end = i;
                    char ch = text[i];
                    if (inString)
                    {
                        if (escape) escape = false;
                        else if (ch == '\\') escape = true;
                        else if (ch == '"') inString = false;
                        continue;
                    }
                    if (ch == '"') inString = true;
                    else if (ch == '{') depth++;
                    else if (ch == '}' && --depth == 0)
                    {
                        string candidate =
                            text.Substring(start, i - start + 1);
                        if (candidate.IndexOf("\"tool\"",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("\"tool_name\"",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("\"toolName\"",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("'tool'",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("\"name\"",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("\"function\"",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("\"address\"",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("\"action_input\"",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("\"function_call\"",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("\"tool_calls\"",
                                StringComparison.OrdinalIgnoreCase) >= 0)
                            candidates.Add(candidate);
                        break;
                    }
                }
                scanned += end - start + 1;
            }
            return candidates;
        }

        /// <summary>
        /// Parses provider-native text such as:
        /// [write_to_cell(sheet='Sheet1', address='B2', value='کد محصول')]
        /// The parser is deliberately data-only: no reflection, dynamic invocation or eval.
        /// It also accepts nested Python-style lists/dictionaries so table plans from compatible
        /// providers can still flow through the normal OMNIX whitelist and confirmation boundary.
        /// </summary>
        // "tool=<name> k=v k=v" / "<name>: k=v, k=v" whole
        // reply. Whitelisted name and schema-valid args
        // only, so prose mentioning a tool with an equals
        // sign never executes. Values reuse the native
        // value parser (quoted strings, numbers, booleans).
        private static ToolCall ParseKeyValueStyle(string text)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                text.Length > 4 * MaxArgumentsChars)
                return null;
            string body = text.Trim()
                .TrimEnd(';', ' ', '\t', '\r', '\n');
            string name = null;
            string rest = null;
            var toolEq = OMNIX.Core.Util.RegexGuard.Match(
                body,
                @"^tool\s*=\s*([A-Za-z_][A-Za-z0-9_.:/-]*)\s+(.+)$",
                System.Text.RegularExpressions
                    .RegexOptions.Singleline |
                System.Text.RegularExpressions
                    .RegexOptions.IgnoreCase);
            if (toolEq.Success)
            {
                name = toolEq.Groups[1].Value;
                rest = toolEq.Groups[2].Value;
            }
            else
            {
                var colon = OMNIX.Core.Util.RegexGuard.Match(
                    body,
                    @"^([A-Za-z_][A-Za-z0-9_.:/-]*)\s*:\s+(.+)$",
                    System.Text.RegularExpressions
                        .RegexOptions.Singleline);
                if (!colon.Success) return null;
                name = colon.Groups[1].Value;
                rest = colon.Groups[2].Value;
            }
            name = ToolNames.Normalize(name);
            if (!ToolNames.IsWhitelisted(name)) return null;
            // Pair boundaries: a bare key= at start or after
            // whitespace/comma/semicolon. A value may hold
            // spaces only when quoted (native parser judges
            // the token); unquoted multi-word values stay
            // malformed for repair, never guessed.
            var pairStarts = OMNIX.Core.Util.RegexGuard
                .MatchList(rest,
                    @"(?:^|[\s,;])([A-Za-z_][A-Za-z0-9_]*)\s*=");
            if (pairStarts.Count == 0 ||
                pairStarts.Count > 64)
                return null;
            var args = new JObject();
            try
            {
                for (int i = 0; i < pairStarts.Count; i++)
                {
                    var m = pairStarts[i];
                    int valueStart = m.Index + m.Length;
                    int valueEnd = i + 1 < pairStarts.Count
                        ? pairStarts[i + 1].Index
                        : rest.Length;
                    string raw = rest.Substring(valueStart,
                        valueEnd - valueStart).Trim()
                        .TrimEnd(',', ';', ' ', '\t', '\r',
                            '\n');
                    if (raw.Length == 0) return null;
                    string key = m.Groups[1].Value;
                    if (args[key] != null) return null;
                    args[key] = ParseNativeValue(raw);
                }
            }
            catch { return null; }
            string error;
            // Judge the canonicalized call (aliases land in
            // NormalizeCall) so sheetName= etc. still count.
            var call = new ToolCall
            {
                Name = name,
                ArgumentsJson = args.ToString(
                    Formatting.None)
            };
            ToolCall normalized = NormalizeCall(
                new ToolCall
                {
                    Name = call.Name,
                    ArgumentsJson = call.ArgumentsJson
                });
            if (!ToolSchemas.ValidateArguments(name,
                    normalized.ArgumentsJson, out error))
                return null;
            return call;
        }

        private static ToolCall ParseFunctionStyle(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            body = body.Trim().TrimEnd(';', ' ', '\t', '\r', '\n');
            // await/return/print(...) around one call is the
            // same call wearing Python/JS invocation syntax;
            // it previously parsed to null and leaked raw.
            // Only a whitelisted inner call unwraps.
            foreach (string prefix in new[]
                     { "await ", "return " })
                if (body.StartsWith(prefix,
                        StringComparison.OrdinalIgnoreCase))
                {
                    ToolCall innerCall = ParseFunctionStyle(
                        body.Substring(prefix.Length));
                    if (innerCall != null &&
                        ToolNames.IsWhitelisted(
                            ToolNames.Normalize(innerCall.Name)))
                        return innerCall;
                }
            if (body.StartsWith("print(",
                    StringComparison.OrdinalIgnoreCase) &&
                body.EndsWith(")", StringComparison.Ordinal))
            {
                ToolCall printed = ParseFunctionStyle(
                    body.Substring(6, body.Length - 7));
                if (printed != null &&
                    ToolNames.IsWhitelisted(
                        ToolNames.Normalize(printed.Name)))
                    return printed;
            }
            // console.log(write_to_cell(...)) is the same
            // JS invocation respelling; it parsed to null
            // and leaked raw while print(...) executed.
            if (body.StartsWith("console.log(",
                    StringComparison.OrdinalIgnoreCase) &&
                body.EndsWith(")", StringComparison.Ordinal))
            {
                ToolCall logged = ParseFunctionStyle(
                    body.Substring(12, body.Length - 13));
                if (logged != null &&
                    ToolNames.IsWhitelisted(
                        ToolNames.Normalize(logged.Name)))
                    return logged;
            }
            while (body.StartsWith("[", StringComparison.Ordinal) && body.EndsWith("]", StringComparison.Ordinal) && body.Length > 2)
                body = body.Substring(1, body.Length - 2).Trim();

            var match = OMNIX.Core.Util.RegexGuard.Match(
                body,
                @"^([A-Za-z_][A-Za-z0-9_.:/-]*)\s*\((.*)\)\s*(?:(?:#|//)[^\n]*)?\s*$",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            if (!match.Success) return null;

            string name = match.Groups[1].Value;
            try
            {
                string inner = match.Groups[2].Value.Trim();
                if (inner.Length > 4 * MaxArgumentsChars)
                    return Invalid("Malformed native arguments");
                // write_to_cell({"sheet":...}) JSON-object argument.
                JObject args = inner.StartsWith("{", StringComparison.Ordinal)
                    ? TryParseObject(inner) ??
                      TryParseObject(RepairJson(inner)) ??
                      ParseNativeArguments(inner)
                    : ParseNativeArguments(inner, name);
                return new ToolCall { Name = ToolNames.Normalize(name), ArgumentsJson = args.ToString(Formatting.None) };
            }
            catch
            {
                return Invalid("Malformed native arguments");
            }
        }

        private static JObject ParseNativeArguments(string text,
            string toolName = null)
        {
            var obj = new JObject();
            if (string.IsNullOrWhiteSpace(text)) return obj;
            var positional = new JArray();
            bool anyNamed = false, anyPositional = false;
            foreach (string part in SplitTopLevel(text, ',', ';'))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                // Python **{...} kwargs unpack.
                string trimmedPart = part.Trim();
                if (trimmedPart.StartsWith("**",
                        StringComparison.Ordinal))
                {
                    JObject unpacked = TryParseObject(
                        trimmedPart.Substring(2).Trim()) ??
                        TryParseObject(RepairJson(
                            trimmedPart.Substring(2).Trim()));
                    if (unpacked == null)
                        throw new FormatException(
                            "Bad ** unpack.");
                    foreach (var prop in unpacked.Properties())
                        obj[prop.Name] = prop.Value.DeepClone();
                    anyNamed = true;
                    continue;
                }
                // Python *["S","A1",5] / *("S","A1",5) /
                // ("S","A1",5) positional unpack: each item
                // is a positional argument, mapped by schema
                // order below exactly like bare positional.
                string unpack = trimmedPart.StartsWith("*",
                        StringComparison.Ordinal)
                    ? trimmedPart.Substring(1).Trim()
                    : trimmedPart;
                if (unpack.Length >= 2 &&
                    ((unpack[0] == '[' &&
                      unpack[unpack.Length - 1] == ']') ||
                     (unpack[0] == '(' &&
                      unpack[unpack.Length - 1] == ')')) &&
                    (trimmedPart.StartsWith("*",
                         StringComparison.Ordinal) ||
                     unpack[0] == '('))
                {
                    string innerUnpack = unpack.Substring(1,
                        unpack.Length - 2);
                    foreach (string item in
                             SplitTopLevel(innerUnpack,
                                 ',', ';'))
                        if (!string.IsNullOrWhiteSpace(item))
                        {
                            anyPositional = true;
                            positional.Add(
                                ParseNativeValue(item));
                        }
                    continue;
                }
                int eq = IndexOfTopLevel(part, '=');
                // JS-object kwargs (sheet: 'S') are the same
                // named argument; only when the left side is a
                // bare identifier, so a positional "a:b" string
                // or formula stays positional.
                if (eq <= 0)
                {
                    int colon = IndexOfTopLevel(part, ':');
                    if (colon > 0 &&
                        OMNIX.Core.Util.RegexGuard.IsMatch(part.Substring(0, colon).Trim(),
                                @"^[A-Za-z_][A-Za-z0-9_]*$"))
                        eq = colon;
                }
                string key = eq > 0
                    ? part.Substring(0, eq).Trim() : null;
                bool named = key != null &&
                    OMNIX.Core.Util.RegexGuard.IsMatch(
                        key, @"^[A-Za-z_][A-Za-z0-9_]*$");
                if (!named)
                {
                    // Positional function style
                    // write_to_cell('S','A1',5): collected and
                    // mapped by required schema order below,
                    // exactly like positional args arrays. A
                    // value containing '=' (value='a=b' quoted,
                    // or a bare formula =SUM(A1)) is positional
                    // only when the left side is not a name.
                    anyPositional = true;
                    positional.Add(ParseNativeValue(part));
                    continue;
                }
                anyNamed = true;
                obj[key] = ParseNativeValue(part.Substring(eq + 1));
            }
            if (anyPositional)
            {
                // Mixed positional/named stays malformed
                // (fuzz-pinned: never guessed into a write).
                if (anyNamed || toolName == null)
                    throw new FormatException(
                        "Mixed positional/named arguments.");
                JObject mapped;
                if (!ToolSchemas.TryMapPositional(
                        ToolNames.Normalize(toolName),
                        positional, out mapped))
                    throw new FormatException(
                        "Positional arguments do not map.");
                return mapped;
            }
            return obj;
        }

        private static JToken ParseNativeValue(string raw, int depth = 0)
        {
            // Recursive descent on model text: unbounded nesting
            // ([[[...]]]) stack-overflows the Office process
            // uncatchably and rescans quadratically. Same cap
            // spirit as bounded JSON (64), tighter here.
            if (depth > 32)
                throw new FormatException("Native value too deep.");
            string value = (raw ?? "").Trim();
            if (value.Length == 0) return JValue.CreateString("");

            // Python triple-quoted string: Unquote alone
            // stripped one quote and silently wrote the
            // doubled quotes into the cell.
            if (value.Length >= 6 &&
                ((value.StartsWith("'''",
                      StringComparison.Ordinal) &&
                  value.EndsWith("'''",
                      StringComparison.Ordinal)) ||
                 (value.StartsWith("\"\"\"",
                      StringComparison.Ordinal) &&
                  value.EndsWith("\"\"\"",
                      StringComparison.Ordinal))))
                return new JValue(value.Substring(3,
                    value.Length - 6));
            // f-string with no interpolation is a literal;
            // with braces it is an expression, never guessed.
            if (value.Length >= 3 &&
                (value[0] == 'f' || value[0] == 'F') &&
                (value[1] == '\'' || value[1] == '"') &&
                value.IndexOf('{') < 0 &&
                value.IndexOf('}') < 0)
                value = value.Substring(1);
            if ((value[0] == '\'' && value[value.Length - 1] == '\'') ||
                (value[0] == '"' && value[value.Length - 1] == '"'))
                return new JValue(Unquote(value));
            // Smart-quoted string (sheet=\u201CS\u201D): the
            // same literal wearing Dari-context quotes.
            if (value.Length >= 2 &&
                ((value[0] == '\u201C' &&
                  value[value.Length - 1] == '\u201D') ||
                 (value[0] == '\u2018' &&
                  value[value.Length - 1] == '\u2019')))
                return new JValue(value.Substring(1,
                    value.Length - 2));

            if (value[0] == '[' && value[value.Length - 1] == ']')
            {
                var array = new JArray();
                string inner = value.Substring(1, value.Length - 2);
                foreach (string item in SplitTopLevel(inner, ',', ';'))
                    if (!string.IsNullOrWhiteSpace(item)) array.Add(ParseNativeValue(item, depth + 1));
                return array;
            }

            if (value[0] == '{' && value[value.Length - 1] == '}')
            {
                var result = new JObject();
                string inner = value.Substring(1, value.Length - 2);
                foreach (string item in SplitTopLevel(inner, ',', ';'))
                {
                    if (string.IsNullOrWhiteSpace(item)) continue;
                    int colon = IndexOfTopLevel(item, ':');
                    if (colon <= 0) throw new FormatException("Invalid object entry.");
                    string keyRaw = item.Substring(0, colon).Trim();
                    string key = (keyRaw.StartsWith("'") || keyRaw.StartsWith("\""))
                        ? Unquote(keyRaw) : keyRaw;
                    if (string.IsNullOrWhiteSpace(key)) throw new FormatException("Invalid object key.");
                    result[key] = ParseNativeValue(item.Substring(colon + 1), depth + 1);
                }
                return result;
            }

            if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return new JValue(true);
            if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return new JValue(false);
            if (string.Equals(value, "null", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "none", StringComparison.OrdinalIgnoreCase))
                return JValue.CreateNull();

            // Bare Dari/Arabic-Indic digits (value=\u06DB\u06DB)
            // are the same number, like RepairJson outside
            // strings; a quoted digit string stays literal.
            string numeric = LatinDigits(value);
            // Digit-group underscores (value=1_000) are the
            // same number RepairJson already accepts in
            // JSON; only between digits, never a guess.
            if (numeric.IndexOf('_') >= 0 &&
                OMNIX.Core.Util.RegexGuard.IsMatch(numeric,
                    @"^[+-]?[0-9](?:_?[0-9])*(?:\.[0-9](?:_?[0-9])*)?(?:[eE][+-]?[0-9]+)?$"))
                numeric = numeric.Replace("_", "");
            long integer;
            if (long.TryParse(numeric, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out integer))
                return new JValue(integer);

            double number;
            if (double.TryParse(numeric, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out number) &&
                !double.IsNaN(number) && !double.IsInfinity(number))
                return new JValue(number);

            // Bare identifier value (sheet=Sheet1,
            // address=A1): the unquoted literal weak models
            // emit. Letters/digits/_/- only, first char a
            // letter or _; expressions (A1+B2), non-finite
            // words and undefined stay malformed for repair.
            if (!IsNonFiniteWord(value) &&
                !string.Equals(value, "undefined",
                    StringComparison.OrdinalIgnoreCase) &&
                value.Length > 0 &&
                (char.IsLetter(value[0]) || value[0] == '_'))
            {
                bool identifier = true;
                foreach (char c in value)
                    if (!char.IsLetterOrDigit(c) &&
                        c != '_' && c != '-')
                    { identifier = false; break; }
                if (identifier) return new JValue(value);
            }

            throw new FormatException("Unsupported native literal.");
        }

        private static string Unquote(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length < 2) return value ?? "";
            char quote = value[0];
            if (value[value.Length - 1] != quote) throw new FormatException("Unterminated string.");
            string inner = value.Substring(1, value.Length - 2);
            var sb = new System.Text.StringBuilder();
            bool escape = false;
            for (int i = 0; i < inner.Length; i++)
            {
                char ch = inner[i];
                if (!escape)
                {
                    if (ch == '\\') { escape = true; continue; }
                    sb.Append(ch);
                    continue;
                }
                switch (ch)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '\\': sb.Append('\\'); break;
                    case '\'': sb.Append('\''); break;
                    case '"': sb.Append('"'); break;
                    case 'u':
                        // Providers escaping non-ASCII (e.g. Dari) as
                        // \uXXXX must not land in the document literally.
                        int code;
                        if (i + 4 < inner.Length && int.TryParse(
                                inner.Substring(i + 1, 4),
                                System.Globalization.NumberStyles.HexNumber,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                        else sb.Append(ch);
                        break;
                    default: sb.Append(ch); break;
                }
                escape = false;
            }
            if (escape) sb.Append('\\');
            return sb.ToString();
        }

        private static List<string> SplitTopLevel(string text,
            params char[] separators)
        {
            var result = new List<string>();
            if (text == null) return result;
            int depth = 0, start = 0;
            char quote = '\0', quoteClose = '\0';
            bool escape = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (quote != '\0')
                {
                    if (escape) { escape = false; continue; }
                    if (ch == '\\' &&
                        (quote == '"' || quote == '\''))
                    { escape = true; continue; }
                    if (ch == quoteClose) quote = '\0';
                    continue;
                }
                if (ch == '\'' || ch == '"' ||
                    ch == '\u2018' || ch == '\u201C')
                {
                    quote = ch;
                    quoteClose = ch == '\u2018' ? '\u2019'
                        : ch == '\u201C' ? '\u201D' : ch;
                    continue;
                }
                if (ch == '[' || ch == '{' || ch == '(') depth++;
                else if (ch == ']' || ch == '}' || ch == ')') depth--;
                else if (depth == 0 &&
                         Array.IndexOf(separators, ch) >= 0)
                {
                    result.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
                if (depth < 0) throw new FormatException("Unbalanced delimiters.");
            }
            if (quote != '\0' || depth != 0) throw new FormatException("Unbalanced native syntax.");
            result.Add(text.Substring(start));
            return result;
        }

        private static int IndexOfTopLevel(string text, char target)
        {
            if (text == null) return -1;
            int depth = 0;
            char quote = '\0', quoteClose = '\0';
            bool escape = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (quote != '\0')
                {
                    if (escape) { escape = false; continue; }
                    if (ch == '\\' &&
                        (quote == '"' || quote == '\''))
                    { escape = true; continue; }
                    if (ch == quoteClose) quote = '\0';
                    continue;
                }
                if (ch == '\'' || ch == '"' ||
                    ch == '\u2018' || ch == '\u201C')
                {
                    quote = ch;
                    quoteClose = ch == '\u2018' ? '\u2019'
                        : ch == '\u201C' ? '\u201D' : ch;
                    continue;
                }
                if (ch == '[' || ch == '{' || ch == '(') depth++;
                else if (ch == ']' || ch == '}' || ch == ')') depth--;
                else if (ch == target && depth == 0) return i;
            }
            return -1;
        }

        private static int FirstNonNegative(params int[] values)
        {
            int best = -1;
            foreach (int value in values)
                if (value >= 0 && (best < 0 || value < best)) best = value;
            return best;
        }

        private static ToolCall Invalid(string detail)
        {
            return new ToolCall { Name = "", ArgumentsJson = detail ?? "" };
        }
    }
}
