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
            string value = name.Trim();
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
            return canonical ?? value;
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
                "page.scale", "page.fit", "page.columns",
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
        // Parser salvaged a structurally truncated (missing closers
        // only) READ call. Never set for writes: a half-specified
        // write is repaired by a bounded model turn, never executed.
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
            "custom", "modify", "change the" };

        public static bool HasCustomDetail(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string lower = text.Replace('ي', 'ی').Replace('ك', 'ک')
                .ToLowerInvariant();
            return CustomDetailMarkers.Any(c => lower.Contains(c));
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
            var m = System.Text.RegularExpressions.Regex.Match(t,
                @"(?:sum|total|مجموع|جمع)\s+(?:of\s+)?(" + Range + @")\s+" +
                @"(?:را\s+)?(?:in|into|to|در|داخل)\s+(?:cell\s+|سلول\s+)?(" +
                Cell + @")", rx);
            string fn = "SUM";
            if (!m.Success)
            {
                m = System.Text.RegularExpressions.Regex.Match(t,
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
            m = System.Text.RegularExpressions.Regex.Match(t,
                @"(?:write|put|enter|type)\s+" + Quoted +
                @"\s+(?:in|into|to)\s+(?:cell\s+)?(" + Cell + @")", rx);
            if (m.Success)
            { value = OriginalSlice(original, m.Groups[1]); address = m.Groups[2].Value; }
            if (value == null)
            {
                m = System.Text.RegularExpressions.Regex.Match(t,
                    @"در\s+(?:سلول\s+)?(" + Cell + @")\s+" + Quoted +
                    @"\s+بنویس", rx);
                if (m.Success)
                { address = m.Groups[1].Value; value = OriginalSlice(original, m.Groups[2]); }
            }
            if (value == null)
            {
                m = System.Text.RegularExpressions.Regex.Match(t,
                    @"در\s+(?:سلول\s+)?(" + Cell + @")\s+بنویس\s*:?\s*" +
                    Quoted, rx);
                if (m.Success)
                { address = m.Groups[1].Value; value = OriginalSlice(original, m.Groups[2]); }
            }
            if (value == null)
            {
                // Bare number: "write 42 in B2" / «در B2 بنویس 42»
                m = System.Text.RegularExpressions.Regex.Match(t,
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
                    System.Text.RegularExpressions.Regex.IsMatch(value,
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
                m = System.Text.RegularExpressions.Regex.Match(t,
                    @"(?:" + words + @")\s+(?:range\s+)?(" + Range + @")",
                    rx);
                if (!m.Success)
                    m = System.Text.RegularExpressions.Regex.Match(t,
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
            var m = System.Text.RegularExpressions.Regex.Match(t,
                @"(?:add|insert|create|make)\s+(?:a\s+)?(?:new\s+)?slide\s+" +
                @"(?:titled|with\s+(?:the\s+)?title)\s+" + Quoted, rx);
            if (!m.Success)
                m = System.Text.RegularExpressions.Regex.Match(t,
                    @"(?:یک\s+)?اسلاید\s+(?:جدید\s+)?(?:اضافه کن|بساز|ایجاد کن)" +
                    @"\s+با\s+عنوان\s+" + Quoted, rx);
            if (!m.Success)
                m = System.Text.RegularExpressions.Regex.Match(t,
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
            m = System.Text.RegularExpressions.Regex.Match(t,
                @"(?:add\s+)?speaker\s+notes?\s+(?:to|for)\s+slide\s+" +
                @"([0-9]{1,4})\s*:\s*" + Quoted, rx);
            if (!m.Success)
                m = System.Text.RegularExpressions.Regex.Match(t,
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
                    { DateParseHandling = Newtonsoft.Json.DateParseHandling.None })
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

        public static ToolCall Parse(string reply)
        {
            if (string.IsNullOrEmpty(reply)) return null;
            // Entity-escaped raw XML (&lt;invoke ...&gt;) is the same
            // tool call wearing HTML escaping: decode for parsing so
            // it executes as a tool instead of parsing to null while
            // the UI filter suppresses it into invisibility.
            if (reply.IndexOf("&lt;", StringComparison.OrdinalIgnoreCase) >= 0 &&
                ContainsRawToolXml(reply))
                reply = DecodeEntities(reply);

            int fenceIndex = reply.IndexOf(FencedMarker, StringComparison.OrdinalIgnoreCase);
            int xmlIndex = reply.IndexOf(XmlMarker, StringComparison.OrdinalIgnoreCase);
            int nativeIndex = reply.IndexOf(NativeMarker, StringComparison.OrdinalIgnoreCase);
            int idx = FirstNonNegative(fenceIndex, xmlIndex, nativeIndex);

            // Models without native tool calling emit the call in many
            // text shapes (bare JSON, ```json fence, <function=...>,
            // <invoke ...>, function-style, prose + one call). Every
            // connected model must still work, so accept each shape —
            // but ONLY for a whitelisted tool, so ordinary prose or a
            // quoted example of an unknown tool can never execute.
            if (idx < 0) return ParseUnwrapped(reply);

            // A missing closing marker (stream cut, weak model) must
            // not kill an otherwise complete call: salvage the body
            // to end-of-reply and let JSON/function parsing judge it.
            // Several calls in one reply: execute the FIRST valid one;
            // the gateway tells the model the rest were not executed.
            // Rejecting the whole turn ("runtime stopped") is exactly
            // what made valid calls fail for parallel-calling models.
            string body;
            if (idx == nativeIndex)
            {
                int start = idx + NativeMarker.Length;
                int end = reply.IndexOf(NativeEndMarker, start, StringComparison.OrdinalIgnoreCase);
                body = (end < 0 ? reply.Substring(start)
                    : reply.Substring(start, end - start)).Trim();
            }
            else if (idx == xmlIndex)
            {
                int start = idx + XmlMarker.Length;
                const string closing = "</tool_call>";
                int end = reply.IndexOf(closing, start, StringComparison.OrdinalIgnoreCase);
                body = (end < 0 ? reply.Substring(start)
                    : reply.Substring(start, end - start)).Trim();
                if (body.StartsWith("omnix_tool", StringComparison.OrdinalIgnoreCase))
                    body = body.Substring("omnix_tool".Length).Trim();
            }
            else
            {
                int start = idx + FencedMarker.Length;
                const string closing = "```";
                int end = reply.IndexOf(closing, start, StringComparison.OrdinalIgnoreCase);
                body = (end < 0 ? reply.Substring(start)
                    : reply.Substring(start, end - start)).Trim();
            }

            ToolCall jsonCall = ParseJsonStyle(body);
            if (jsonCall != null && !string.IsNullOrEmpty(jsonCall.Name))
                return jsonCall;

            ToolCall nativeCall = ParseFunctionStyle(body);
            if (nativeCall != null && !string.IsNullOrEmpty(nativeCall.Name))
                return nativeCall;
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

        private static readonly System.Text.RegularExpressions.Regex RawToolXmlPattern =
            new System.Text.RegularExpressions.Regex(
                @"(?:<|&lt;)\s*/?\s*(?:antml:)?(?:invoke|parameter|function_calls|tool_call|tool_use)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>True when text carries raw tool-call XML (plain
        /// or entity-escaped) that must never reach the chat.</summary>
        public static bool ContainsRawToolXml(string text)
        {
            return !string.IsNullOrEmpty(text) &&
                RawToolXmlPattern.IsMatch(text);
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
            cleaned = System.Text.RegularExpressions.Regex.Replace(
                cleaned,
                @"<(?:antml:)?function_calls\b[^>]*>.*?(?:</(?:antml:)?function_calls\s*>|$)",
                "", opts);
            cleaned = System.Text.RegularExpressions.Regex.Replace(
                cleaned,
                @"<(?:antml:)?invoke\b[^>]*>.*?(?:</(?:antml:)?invoke\s*>|$)",
                "", opts);
            cleaned = System.Text.RegularExpressions.Regex.Replace(
                cleaned,
                @"<(?:antml:)?parameter\b[^>]*>.*?(?:</(?:antml:)?parameter\s*>|$)",
                "", opts);
            cleaned = System.Text.RegularExpressions.Regex.Replace(
                cleaned,
                @"</?(?:antml:)?(?:invoke|parameter|function_calls|tool_call|tool_use)\b[^>]*>?",
                "", opts);
            cleaned = System.Text.RegularExpressions.Regex.Replace(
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
            @"```omnix_tool\b.*?```",
            @"<antml:function_calls\b[^>]*>.*?</antml:function_calls\s*>",
            @"<function_calls\b[^>]*>.*?</function_calls\s*>",
            @"<antml:invoke\b[^>]*>.*?</antml:invoke\s*>",
            @"<invoke\b[^>]*>.*?</invoke\s*>",
            @"<function\s*=[^>]*>.*?</function\s*>",
            @"<tool_call\b[^>]*>.*?</tool_call\s*>",
            @"\[tool_call\].*?\[/tool_call\]",
            @"<\|tool_call_start\|>.*?<\|tool_call_end\|>",
            @"<antml:parameter\b[^>]*>.*?</antml:parameter\s*>",
            @"<parameter\b[^>]*>.*?</parameter\s*>",
            @"<antml:[a-z_]+\b[^>]*>.*?</antml:[a-z_]+\s*>"
        };

        private static readonly string[] ProtocolTailPatterns =
        {
            // Unterminated (stream cut / weak model): everything from
            // the opening marker on is protocol, never answer prose.
            @"```omnix_tool\b.*\z",
            @"<antml:function_calls\b.*\z",
            @"<function_calls\b.*\z",
            @"<antml:invoke\b.*\z",
            @"<invoke\b.*\z",
            @"<function\s*=.*\z",
            @"<tool_call\b.*\z",
            @"\[tool_call\].*\z",
            @"<\|tool_call_start\|>.*\z",
            @"<antml:parameter\b.*\z",
            @"<parameter\b.*\z",
            @"<antml:[a-z_]+\b.*\z"
        };

        private static readonly string ProtocolStrayPattern =
            @"</?(?:antml:[a-z_]+|function_calls|invoke|parameter|tool_call)\b[^>]*>" +
            @"|</function\s*>|<function\s*=[^>]*>" +
            @"|<\|tool_call_(?:start|end)\|>" +
            @"|\[/?tool_call\]";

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
            if (text.IndexOf('<') < 0 &&
                text.IndexOf("[tool_call]", StringComparison.OrdinalIgnoreCase) < 0 &&
                text.IndexOf("```omnix_tool", StringComparison.OrdinalIgnoreCase) < 0)
                return text;
            var options = System.Text.RegularExpressions.RegexOptions.Singleline |
                          System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            string stripped = text;
            foreach (string pattern in ProtocolBlockPatterns)
                stripped = System.Text.RegularExpressions.Regex.Replace(
                    stripped, pattern, "", options);
            foreach (string pattern in ProtocolTailPatterns)
                stripped = System.Text.RegularExpressions.Regex.Replace(
                    stripped, pattern, "", options);
            stripped = System.Text.RegularExpressions.Regex.Replace(
                stripped, ProtocolStrayPattern, "", options);
            if (stripped == text) return text;
            // Collapse the blank-line scar a removed block leaves.
            stripped = System.Text.RegularExpressions.Regex.Replace(
                stripped, @"[ \t]+\r?\n", "\n");
            stripped = System.Text.RegularExpressions.Regex.Replace(
                stripped, @"(\r?\n){3,}", "\n\n");
            return stripped.Trim();
        }

        private static ToolCall ParseJsonStyle(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            string text = StripCodeFence(body.Trim());
            JObject obj = TryParseObject(text) ??
                TryParseObject(RepairJson(text));
            if (obj != null) return ParseJsonObject(obj, false);
            // Truncated output (finish_reason=length / stream cut):
            // salvage only a purely structural truncation (missing
            // closers, not mid-string) and only for a READ call —
            // executing a salvaged load_skill/list/read is safe and
            // saves a full repair round; a half-specified write is
            // never salvaged, it gets the bounded repair turn.
            string closed = CloseTruncatedJson(text);
            if (closed == null) return null;
            obj = TryParseObject(closed) ??
                TryParseObject(RepairJson(closed));
            if (obj == null) return null;
            ToolCall salvaged = ParseJsonObject(obj, true);
            if (salvaged == null ||
                !ToolNames.IsWhitelisted(salvaged.Name) ||
                ToolNames.IsWriteTool(salvaged.Name) ||
                salvaged.Name == ToolNames.SubmitExecutionPlan)
                return null;
            return salvaged;
        }

        // Append the missing closers for a JSON text cut off at the
        // output limit. Returns null when the cut is mid-string, when
        // brackets mismatch, or when a complete value is followed by
        // prose (not a truncation at all).
        internal static string CloseTruncatedJson(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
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

        private static ToolCall ParseJsonObject(JObject obj, bool salvaged)
        {
            if (obj == null) return null;
            // Every dialect strong/weak models use for the same call:
            // {"tool","args"} (OMNIX), {"name","arguments"} (OpenAI),
            // {"function","parameters"}, {"tool_name","input"}.
            string tool = FirstString(obj, "tool", "name", "function",
                "tool_name", "toolName");
            if (string.IsNullOrWhiteSpace(tool))
            {
                // {"write_to_cell": {...args...}} single-key shape.
                if (obj.Count == 1)
                {
                    foreach (var prop in obj.Properties())
                    {
                        string candidate = ToolNames.Normalize(prop.Name);
                        if (ToolNames.IsWhitelisted(candidate) &&
                            prop.Value is JObject)
                            return new ToolCall
                            {
                                Name = candidate,
                                SalvagedTruncated = salvaged,
                                ArgumentsJson = prop.Value.ToString(
                                    Formatting.None)
                            };
                    }
                }
                return Invalid("Missing tool name");
            }
            JToken argument = obj["args"] ?? obj["arguments"] ??
                obj["parameters"] ?? obj["input"] ?? obj["params"];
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
                    if (!new[]{"tool","name","function","tool_name","toolName",
                            "args","arguments","parameters","input","params"}
                            .Contains(prop.Name))
                        flat[prop.Name] = prop.Value.DeepClone();
                // args:null/{}/"" beside flattened fields must not
                // discard them; with no flat fields the empty
                // argument stands as {} below.
                if (flat.Count > 0) argument = flat;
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
                    ? RepairJson((string)argument)
                    : argument.ToString(Formatting.None);
            if (string.IsNullOrWhiteSpace(args)) args = "{}";
            return new ToolCall
            {
                Name = normalizedTool,
                SalvagedTruncated = salvaged,
                ArgumentsJson = args
            };
        }

        private static string FirstString(JObject obj, params string[] keys)
        {
            foreach (string key in keys)
            {
                var token = obj[key];
                if (token != null && token.Type == JTokenType.String &&
                    !string.IsNullOrWhiteSpace((string)token))
                    return (string)token;
            }
            return null;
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
            if (string.IsNullOrEmpty(text)) return text ?? "";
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
                    bool closes = quoteKind == '"' ? ch == '"'
                        : quoteKind == '“' ? ch == '”'
                        : ch == '\'' || ch == '’';
                    if (closes) { sb.Append('"'); inString = false; continue; }
                    // A raw double quote inside a single/smart-quoted
                    // string must be escaped for JSON.
                    if (ch == '"' && quoteKind != '"') sb.Append('\\');
                    sb.Append(ch);
                    continue;
                }
                if (ch == '"') { inString = true; quoteKind = '"'; sb.Append(ch); continue; }
                if (ch == '“')
                { inString = true; quoteKind = '“'; sb.Append('"'); continue; }
                if (ch == '\'' || ch == '‘')
                { inString = true; quoteKind = '\''; sb.Append('"'); continue; }
                if (ch == ',')
                {
                    int j = i + 1;
                    while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                    if (j < text.Length && (text[j] == '}' || text[j] == ']'))
                        continue; // trailing comma
                    sb.Append(ch);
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
            int after = index + word.Length;
            return after >= text.Length ||
                !(char.IsLetterOrDigit(text[after]) || text[after] == '_');
        }

        // Unwrapped replies: bare/embedded JSON, ```json fence,
        // <function=name>json</function>, Anthropic-style
        // <invoke name="..."><parameter name="k">v</parameter></invoke>,
        // or a line-anchored function-style call after short prose.
        // Whitelisted tools only.
        private static ToolCall ParseUnwrapped(string reply)
        {
            string text = reply.Trim();

            ToolCall invoke = ParseInvokeStyle(text);
            if (invoke != null) return WhitelistedOnly(invoke);

            // Raw XML dialects strong models emit without native tools:
            // <tool_use name="x">{json}</tool_use>, <tool name='x'>,
            // <function name="x">, <function=x> — closing tag optional
            // (truncated stream), body is the JSON args object.
            var namedTag = System.Text.RegularExpressions.Regex.Match(
                text,
                @"<(?:tool_use|tool|function)\s+name\s*=\s*(?:""([^""]+)""|'([^']+)')\s*>(.*)",
                System.Text.RegularExpressions.RegexOptions.Singleline |
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!namedTag.Success)
                namedTag = System.Text.RegularExpressions.Regex.Match(
                    text,
                    @"<function\s*=\s*([A-Za-z_][A-Za-z0-9_.:/-]*)\s*>(.*)",
                    System.Text.RegularExpressions.RegexOptions.Singleline |
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (namedTag.Success)
            {
                bool named = namedTag.Groups.Count > 3;
                string toolName = named &&
                        namedTag.Groups[1].Value.Length == 0
                    ? namedTag.Groups[2].Value
                    : namedTag.Groups[1].Value;
                string inner = namedTag.Groups[named ? 3 : 2].Value;
                int close = inner.IndexOf("</", StringComparison.Ordinal);
                if (close >= 0) inner = inner.Substring(0, close);
                inner = StripCodeFence(inner.Trim());
                JObject argsObj = TryParseObject(inner) ??
                    TryParseObject(RepairJson(inner));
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
                        (!ToolNames.IsWhitelisted(normalized) ||
                         ToolNames.IsWriteTool(normalized)))
                        return null;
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

            // Mistral-style [TOOL_CALLS] [{...}, {...}]: first call.
            int toolCallsAt = text.IndexOf("[TOOL_CALLS]",
                StringComparison.OrdinalIgnoreCase);
            if (toolCallsAt >= 0)
            {
                string rest = text.Substring(toolCallsAt +
                    "[TOOL_CALLS]".Length).Trim();
                try
                {
                    var array = JArray.Parse(rest);
                    foreach (var item in array)
                    {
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

            // Whole reply or fenced block is one JSON call object.
            ToolCall json = ParseJsonStyle(StripCodeFence(text));
            if (json != null && !string.IsNullOrEmpty(json.Name))
                return WhitelistedOnly(json);

            // Prose, then one embedded JSON call object.
            string embedded = ExtractCallObject(text);
            if (embedded != null)
            {
                json = ParseJsonStyle(embedded);
                if (json != null && !string.IsNullOrEmpty(json.Name))
                    return WhitelistedOnly(json);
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
            }
            return null;
        }

        private static ToolCall WhitelistedOnly(ToolCall call)
        {
            if (call == null) return null;
            call.Name = ToolNames.Normalize(call.Name);
            return ToolNames.IsWhitelisted(call.Name) ? call : null;
        }

        // Anthropic-style raw invoke XML, every dialect seen from
        // models without native tool calling: optional antml:
        // namespace, single or double quotes, <function_calls>
        // wrapper, self-closing invoke, and truncated streams missing
        // </parameter> / </invoke> (complete parameters still count;
        // a parameter cut mid-value is dropped, never half-used).
        private static ToolCall ParseInvokeStyle(string text)
        {
            var invoke = System.Text.RegularExpressions.Regex.Match(
                text,
                @"<(?:antml:)?invoke\s+name\s*=\s*(?:""([^""]+)""|'([^']+)'|“([^”]+)”|‘([^’]+)’|([A-Za-z_][A-Za-z0-9_.:/-]*))\s*(/?)>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!invoke.Success)
            {
                // Opening tag itself cut by the output limit
                // (<invoke name="read_selection" with no '>'): a
                // whitelisted READ is safe to salvage; a truncated
                // write is never half-executed — it returns null and
                // the gateway raw-XML repair turn handles it with
                // monitor evidence instead of leaking/suppressing it.
                var cut = System.Text.RegularExpressions.Regex.Match(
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
            if (invoke.Groups[6].Value != "/")
            {
                string rest = text.Substring(invoke.Index + invoke.Length);
                var close = System.Text.RegularExpressions.Regex.Match(
                    rest, @"</(?:antml:)?invoke\s*>",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                string body = close.Success
                    ? rest.Substring(0, close.Index) : rest;
                truncated = !close.Success;
                var parameters = System.Text.RegularExpressions.Regex
                    .Matches(body,
                        @"<(?:antml:)?parameter\s+name\s*=\s*(?:""([^""]+)""|'([^']+)'|“([^”]+)”|‘([^’]+)’|([A-Za-z_][A-Za-z0-9_]*))\s*>",
                        System.Text.RegularExpressions.RegexOptions
                            .IgnoreCase);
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
                    var paramClose = System.Text.RegularExpressions
                        .Regex.Match(raw, @"</(?:antml:)?parameter\s*>",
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
                    try { value = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseTokenBounded(RepairJson(raw)); }
                    catch { value = new JValue(raw); }
                    args[key] = value;
                }
            }
            return new ToolCall
            {
                Name = ToolNames.Normalize(toolName),
                SalvagedTruncated = truncated,
                ArgumentsJson = args.ToString(Formatting.None)
            };
        }

        // First balanced {...} that names a tool; string-aware so
        // braces inside Dari/English values never end it early.
        private static string ExtractCallObject(string text)
        {
            for (int start = text.IndexOf('{'); start >= 0;
                 start = text.IndexOf('{', start + 1))
            {
                int depth = 0;
                bool inString = false, escape = false;
                for (int i = start; i < text.Length; i++)
                {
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
                            candidate.IndexOf("\"name\"",
                                StringComparison.OrdinalIgnoreCase) >= 0 ||
                            candidate.IndexOf("\"function\"",
                                StringComparison.OrdinalIgnoreCase) >= 0)
                            return candidate;
                        break;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Parses provider-native text such as:
        /// [write_to_cell(sheet='Sheet1', address='B2', value='کد محصول')]
        /// The parser is deliberately data-only: no reflection, dynamic invocation or eval.
        /// It also accepts nested Python-style lists/dictionaries so table plans from compatible
        /// providers can still flow through the normal OMNIX whitelist and confirmation boundary.
        /// </summary>
        private static ToolCall ParseFunctionStyle(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            body = body.Trim();
            if (body.StartsWith("[", StringComparison.Ordinal) && body.EndsWith("]", StringComparison.Ordinal))
                body = body.Substring(1, body.Length - 2).Trim();

            var match = System.Text.RegularExpressions.Regex.Match(
                body,
                @"^([A-Za-z_][A-Za-z0-9_.:/-]*)\s*\((.*)\)\s*$",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            if (!match.Success) return null;

            string name = match.Groups[1].Value;
            try
            {
                string inner = match.Groups[2].Value.Trim();
                // write_to_cell({"sheet":...}) JSON-object argument.
                JObject args = inner.StartsWith("{", StringComparison.Ordinal)
                    ? TryParseObject(inner) ??
                      TryParseObject(RepairJson(inner)) ??
                      ParseNativeArguments(inner)
                    : ParseNativeArguments(inner);
                return new ToolCall { Name = ToolNames.Normalize(name), ArgumentsJson = args.ToString(Formatting.None) };
            }
            catch
            {
                return Invalid("Malformed native arguments");
            }
        }

        private static JObject ParseNativeArguments(string text)
        {
            var obj = new JObject();
            if (string.IsNullOrWhiteSpace(text)) return obj;
            foreach (string part in SplitTopLevel(text, ','))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                int eq = IndexOfTopLevel(part, '=');
                if (eq <= 0) throw new FormatException("Expected named argument.");
                string key = part.Substring(0, eq).Trim();
                if (!System.Text.RegularExpressions.Regex.IsMatch(key, @"^[A-Za-z_][A-Za-z0-9_]*$"))
                    throw new FormatException("Invalid argument name.");
                obj[key] = ParseNativeValue(part.Substring(eq + 1));
            }
            return obj;
        }

        private static JToken ParseNativeValue(string raw)
        {
            string value = (raw ?? "").Trim();
            if (value.Length == 0) return JValue.CreateString("");

            if ((value[0] == '\'' && value[value.Length - 1] == '\'') ||
                (value[0] == '"' && value[value.Length - 1] == '"'))
                return new JValue(Unquote(value));

            if (value[0] == '[' && value[value.Length - 1] == ']')
            {
                var array = new JArray();
                string inner = value.Substring(1, value.Length - 2);
                foreach (string item in SplitTopLevel(inner, ','))
                    if (!string.IsNullOrWhiteSpace(item)) array.Add(ParseNativeValue(item));
                return array;
            }

            if (value[0] == '{' && value[value.Length - 1] == '}')
            {
                var result = new JObject();
                string inner = value.Substring(1, value.Length - 2);
                foreach (string item in SplitTopLevel(inner, ','))
                {
                    if (string.IsNullOrWhiteSpace(item)) continue;
                    int colon = IndexOfTopLevel(item, ':');
                    if (colon <= 0) throw new FormatException("Invalid object entry.");
                    string keyRaw = item.Substring(0, colon).Trim();
                    string key = (keyRaw.StartsWith("'") || keyRaw.StartsWith("\""))
                        ? Unquote(keyRaw) : keyRaw;
                    if (string.IsNullOrWhiteSpace(key)) throw new FormatException("Invalid object key.");
                    result[key] = ParseNativeValue(item.Substring(colon + 1));
                }
                return result;
            }

            if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return new JValue(true);
            if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return new JValue(false);
            if (string.Equals(value, "null", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "none", StringComparison.OrdinalIgnoreCase))
                return JValue.CreateNull();

            long integer;
            if (long.TryParse(value, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out integer))
                return new JValue(integer);

            double number;
            if (double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out number) &&
                !double.IsNaN(number) && !double.IsInfinity(number))
                return new JValue(number);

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

        private static List<string> SplitTopLevel(string text, char separator)
        {
            var result = new List<string>();
            if (text == null) return result;
            int depth = 0, start = 0;
            char quote = '\0';
            bool escape = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (quote != '\0')
                {
                    if (escape) { escape = false; continue; }
                    if (ch == '\\') { escape = true; continue; }
                    if (ch == quote) quote = '\0';
                    continue;
                }
                if (ch == '\'' || ch == '"') { quote = ch; continue; }
                if (ch == '[' || ch == '{' || ch == '(') depth++;
                else if (ch == ']' || ch == '}' || ch == ')') depth--;
                else if (ch == separator && depth == 0)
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
            char quote = '\0';
            bool escape = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (quote != '\0')
                {
                    if (escape) { escape = false; continue; }
                    if (ch == '\\') { escape = true; continue; }
                    if (ch == quote) quote = '\0';
                    continue;
                }
                if (ch == '\'' || ch == '"') { quote = ch; continue; }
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
