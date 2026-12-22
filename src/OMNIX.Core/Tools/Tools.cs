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
            CaptureChartAsImage, CaptureSlideAsImage, CaptureCurrentViewAsImage, ListOfficeCapabilities, ListOmnixTools, ReadOmnixSettings,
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

            foreach (char separator in new[] { '.', '/', ':' })
            {
                int ix = value.LastIndexOf(separator);
                if (ix >= 0 && ix + 1 < value.Length)
                {
                    string tail = value.Substring(ix + 1).Trim();
                    canonical = Canonical(tail) ?? Canonical(tail.Replace('-', '_'));
                    if (canonical != null) return canonical;
                }
            }

            canonical = Canonical(value.Replace('-', '_'));
            return canonical ?? value;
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
    /// Ask / Plan / Edit permission mode (competitor pattern P6, Copilot
    /// Chat/Plan/Edit). Plan is 0 so existing settings files (no mode field)
    /// deserialize to the safe default: preview + user approval before any
    /// write is applied. Ask is read-only; Edit applies without the
    /// confirmation dialog (opt-in, for trusted repeat work). The mode
    /// supersedes the legacy ConfirmEveryWrite setting.
    /// </summary>
    public enum AgentMode
    {
        Plan = 0,
        Ask = 1,
        Edit = 2
    }

    /// <summary>Pure mode policy, unit-tested without Office. Enforcement:
    /// ToolExecutor blocks writes in Ask, WorkspaceController's confirmation
    /// handler asks in Plan and auto-applies in Edit, AiGateway drops
    /// mutation enforcement in Ask and states the mode in the prompt.</summary>
    public static class AgentModePolicy
    {
        public static AgentMode Parse(string value)
        {
            // Exact names only: Enum.TryParse also accepts "2", which would
            // silently turn a corrupt/legacy numeric tag into Edit
            // (writes without confirmation).
            string name = (value ?? "").Trim();
            if (string.Equals(name, "Ask", StringComparison.OrdinalIgnoreCase))
                return AgentMode.Ask;
            if (string.Equals(name, "Edit", StringComparison.OrdinalIgnoreCase))
                return AgentMode.Edit;
            return AgentMode.Plan;
        }

        /// <summary>Ask mode: every write tool is blocked; reads (including
        /// load_skill) still run.</summary>
        public static bool IsWriteBlocked(AgentMode mode, string toolName)
        {
            return mode == AgentMode.Ask && ToolNames.IsWriteTool(toolName);
        }

        /// <summary>Plan: confirm every write. Edit: confirm only
        /// high-risk writes (see IsHighRisk). Ask: writes never reach
        /// confirmation (blocked earlier).</summary>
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
                "content_control.delete", "table.delete_row", "table.delete_column",
                "review.accept_all", "review.reject_all", "review.accept_selection",
                "review.reject_selection", "review.accept_one", "review.reject_one",
                "review.track_changes", "text.find_replace",
                "header.set", "footer.set", "header.first_page",
                "footer.first_page", "picture.insert", "hyperlink.remove_selection",
                "animation.clear", "notes.clear", "goal_seek",
                "fields.update", "toc.update", "pivot.refresh",
                "workbook.calculate_full", "worksheet.calculate", "print_area.clear", "selection.clear_formatting",
                "range.merge", "range.unmerge", "table.merge_cells",
                "table.resize", "range.hide_rows", "range.hide_columns",
                "slide.layout", "presentation.size", "page.header_footer",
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
                "print_titles.clear"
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
                var root = JObject.Parse(argumentsJson ?? "{}");
                var token = root["capability"];
                if (token != null && token.Type == JTokenType.String)
                    capability = ((string)token).Trim().ToLowerInvariant();
                // Any non-empty password property at any depth confirms.
                hasPassword = root.Descendants().OfType<JProperty>().Any(p =>
                    string.Equals(p.Name, "password",
                        StringComparison.OrdinalIgnoreCase) &&
                    p.Value != null && p.Value.Type == JTokenType.String &&
                    ((string)p.Value).Length > 0);
            }
            catch
            {
                // Unparseable arguments cannot be proven routine; Edit
                // must not auto-apply what it cannot classify.
                return capabilityTool || ToolNames.IsWriteTool(toolName);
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
            if (!ToolNames.IsWriteTool(toolName)) return false;
            if (mode == AgentMode.Plan) return true;
            if (mode == AgentMode.Edit)
                return IsHighRisk(toolName, argumentsJson);
            return false;
        }

        public static string BlockedText(string toolName)
        {
            return "ASK MODE — nothing was changed. The user selected Ask " +
                   "(read-only) mode, so " + toolName + " is blocked. Answer " +
                   "with read tools and citations only, describe the change " +
                   "you would make, and tell the user to switch to Plan or " +
                   "Edit mode to apply it. Do not retry the write. " +
                   "/ حالت پرسش فعال است؛ چیزی تغییر نکرد. برای اعمال تغییر، حالت را به «برنامه» یا «ویرایش» تغییر دهید.";
        }

        /// <summary>System-prompt rule naming the active mode.</summary>
        public static string PromptRule(AgentMode mode)
        {
            switch (mode)
            {
                case AgentMode.Ask:
                    return "MODE RULE (Ask, read-only): the user selected Ask mode. " +
                           "Do NOT call any write tool; OMNIX blocks them. Inspect with " +
                           "read tools, answer with exact citations, and describe the " +
                           "change you would make in Plan/Edit mode.";
                case AgentMode.Edit:
                    return "MODE RULE (Edit): the user selected Edit mode, so writes " +
                           "apply without a confirmation dialog. Still inspect first, " +
                           "make the smallest correct change, and verify by reading back.";
                default:
                    return "MODE RULE (Plan): the user selected Plan mode. Every write " +
                           "shows a preview and needs the user's approval before it is " +
                           "applied; if the user cancels, do not retry without asking why.";
            }
        }
    }

    /// <summary>
    /// Execution-plan step bounds, shared by ExecutionPlan (COM-side)
    /// and the pure tests. A model-authored plan is capped at 36 steps
    /// (12 initial + appends) so a weak model cannot queue an unbounded
    /// job; a deterministically compiled plan (database engine) may run
    /// to 160 stages because code authored every step. A Stop
    /// checkpoint must therefore resume up to the compiled bound: the
    /// old resume path re-imposed the 36-step model bound (and the
    /// 60,000-char model-plan size cap), so every interrupted database
    /// build over 36 stages silently failed to resume at all.
    /// </summary>
    public static class PlanLimits
    {
        public const int MaxInitialModelSteps = 12;
        public const int MaxModelPlanSteps = 36;
        public const int MaxCompiledPlanSteps = 160;
        public const int MaxCheckpointSteps = MaxCompiledPlanSteps;
        public const int MaxModelPlanChars = 60000;
        public const int MaxCheckpointChars = 250000;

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
                        spec = JObject.Parse(specText);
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
            int instructionBudget = Math.Max(0, maxChars - reserved);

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
        public static bool UseInlineComposer(WritePreview preview)
        {
            if (preview == null) return false;
            if (preview.Safety == WriteSafety.DestructiveExisting) return false;
            // High-risk capability writes stay explicit-modal even if a
            // preview forgot to classify itself.
            if (AgentModePolicy.IsHighRisk(preview.ToolName, preview.ArgumentsJson))
                return false;
            return true;
        }
    }

    /// <summary>Deterministic template rescue eligibility: only a clear
    /// known-template Excel request, never Ask mode, never after a write
    /// was attempted (no duplicates), never ambiguous.</summary>
    public static class DeterministicFallback
    {
        public static bool Eligible(AgentMode mode, string host,
            bool mutationRequested, bool writeAttempted, string template)
        {
            return mode != AgentMode.Ask && mutationRequested &&
                   !writeAttempted && !string.IsNullOrWhiteSpace(template) &&
                   string.Equals(host, "Excel", StringComparison.OrdinalIgnoreCase);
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
                if (!IsContinuationBuild(currentText, recent))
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
            string template, source, rejection;
            return TryResolveGuarded(currentText, recentUserTexts,
                out template, out source, out rejection);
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

    public sealed class WritePreview
    {
        public string ToolName { get; set; }
        public string Title { get; set; }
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
                return new ToolArguments(JObject.Parse(json));
            }
            catch
            {
                return new ToolArguments(new JObject());
            }
        }

        public int Integer(string key, int fallback, int minimum, int maximum)
        {
            int value;
            if (!int.TryParse(Get(key, fallback.ToString(System.Globalization.CultureInfo.InvariantCulture)), out value)
                || value < minimum || value > maximum)
                throw new ArgumentException(key + " must be between " + minimum + " and " + maximum + ".");
            return value;
        }

        public string Get(string key, string fallback)
        {
            var token = _obj[key];
            if (token == null) return fallback;
            string s = token.ToString();
            return s ?? fallback;
        }

        public JToken Token(string key)
        {
            return _obj[key];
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

            int fenceIndex = reply.IndexOf(FencedMarker, StringComparison.OrdinalIgnoreCase);
            int xmlIndex = reply.IndexOf(XmlMarker, StringComparison.OrdinalIgnoreCase);
            int nativeIndex = reply.IndexOf(NativeMarker, StringComparison.OrdinalIgnoreCase);
            int idx = FirstNonNegative(fenceIndex, xmlIndex, nativeIndex);

            // Some OpenAI-compatible providers return their native textual function-call syntax
            // without wrapping it in OMNIX's fenced protocol. Accept it only when the ENTIRE reply
            // is one whitelisted call; ordinary prose can never become a tool request accidentally.
            if (idx < 0)
            {
                ToolCall direct = ParseFunctionStyle(reply.Trim());
                if (direct == null) return null;
                direct.Name = ToolNames.Normalize(direct.Name);
                return ToolNames.IsWhitelisted(direct.Name) ? direct : null;
            }

            string body;
            int closeEnd;
            if (idx == nativeIndex)
            {
                int start = idx + NativeMarker.Length;
                int end = reply.IndexOf(NativeEndMarker, start, StringComparison.OrdinalIgnoreCase);
                if (end < 0) return Invalid("Incomplete native tool call");
                body = reply.Substring(start, end - start).Trim();
                closeEnd = end + NativeEndMarker.Length;
            }
            else if (idx == xmlIndex)
            {
                int start = idx + XmlMarker.Length;
                const string closing = "</tool_call>";
                int end = reply.IndexOf(closing, start, StringComparison.OrdinalIgnoreCase);
                if (end < 0) return Invalid("Incomplete tool call");
                body = reply.Substring(start, end - start).Trim();
                if (body.StartsWith("omnix_tool", StringComparison.OrdinalIgnoreCase))
                    body = body.Substring("omnix_tool".Length).Trim();
                closeEnd = end + closing.Length;
            }
            else
            {
                int start = idx + FencedMarker.Length;
                const string closing = "```";
                int end = reply.IndexOf(closing, start, StringComparison.OrdinalIgnoreCase);
                if (end < 0) return Invalid("Incomplete tool call");
                body = reply.Substring(start, end - start).Trim();
                closeEnd = end + closing.Length;
            }

            string remainder = reply.Substring(closeEnd);
            if (ContainsToolMarker(remainder))
                return Invalid("Only one tool call per response is supported");

            ToolCall jsonCall = ParseJsonStyle(body);
            if (jsonCall != null) return jsonCall;

            ToolCall nativeCall = ParseFunctionStyle(body);
            return nativeCall ?? Invalid(body);
        }

        private static ToolCall ParseJsonStyle(string body)
        {
            try
            {
                var obj = JObject.Parse(body);
                string tool = (string)obj["tool"];
                if (string.IsNullOrWhiteSpace(tool)) return Invalid("Missing tool name");
                JToken argument = obj["args"];
                // Match native wrapper decoding: some compatible providers JSON-encode args.
                // Decode one layer only; the Gateway still requires a bounded JSON object.
                string args = argument == null ? "{}" : argument.Type == JTokenType.String ?
                    (string)argument : argument.ToString(Formatting.None);
                return new ToolCall { Name = ToolNames.Normalize(tool), ArgumentsJson = args };
            }
            catch
            {
                return null;
            }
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
                JObject args = ParseNativeArguments(match.Groups[2].Value);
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

        private static bool ContainsToolMarker(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf(FencedMarker, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf(XmlMarker, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf(NativeMarker, StringComparison.OrdinalIgnoreCase) >= 0;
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
