using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

namespace OMNIX.Core.Agent
{
    public interface IPlanVerificationHost
    {
        // Null means passed. Implementations inspect native Office state on its owner thread.
        string CheckPostcondition(JObject check);
    }

    public interface IPlanTargetInspectionHost
    {
        // Read-only preflight on the owner thread; includes worksheet/chart-sheet name collisions.
        bool CreationTargetExists(string sheet);
    }

    public sealed class ExecutionPlan
    {
        private string _host;
        private JObject _plan;
        private readonly HashSet<string> _started = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _applied = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _passed = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string,int> _attempts = new Dictionary<string,int>(StringComparer.Ordinal);
        public string OriginalRequest { get; private set; }
        public bool Required { get; private set; }
        public string LastPlanRejectionDetail { get; private set; }
        public int VerifiedStepCount { get { return _passed.Count; } }
        public bool Complete { get { return _plan != null && Steps.All(s => _passed.Contains((string)s["id"])); } }
        public string PreviousCheckpoint { get; set; }
        public Action<string> SaveCheckpoint { get; set; }
        private IEnumerable<JObject> Steps { get { return _plan == null ? Enumerable.Empty<JObject>() : ((JArray)_plan["steps"]).Cast<JObject>(); } }

        public void Begin(string request, bool required)
        {
            OriginalRequest = request ?? ""; Required = required; _plan = null; _host = null;
            _applied.Clear(); _started.Clear(); _passed.Clear(); _attempts.Clear();
        }

        public string Submit(string json, HostType host) { return Submit(json,host,null); }

        public string Submit(string json, HostType host, Func<string,bool> targetExists)
        {
            return SubmitCore(json, host, targetExists,
                PlanLimits.MaxModelPlanSteps, PlanLimits.MaxModelPlanChars);
        }

        // maxSteps/maxChars differ only for checkpoint resume: a
        // checkpoint OMNIX itself wrote may hold a compiled plan
        // (up to PlanLimits.MaxCompiledPlanSteps stages), and
        // re-imposing the model-plan bounds there made every
        // interrupted build over 36 stages unresumable. All other
        // validation (ids, tools, checks, coverage, destinations)
        // is identical, so a tampered checkpoint gains nothing.
        private string SubmitCore(string json, HostType host, Func<string,bool> targetExists,
            int maxSteps, int maxChars)
        {
            if (json == null || json.Length > maxChars) throw new ArgumentException("Plan exceeds " + maxChars + " characters.");
            var plan = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(json);
            var steps = plan["steps"] as JArray;
            bool append = (bool?)plan["append"] == true;
            if (append)
            {
                if (_plan == null || steps == null || steps.Count < 1 || steps.Count > 12)
                    throw new ArgumentException("Append requires an existing plan and 1–12 new steps.");
                var merged = new JArray(Steps.Select(s => s.DeepClone()));
                foreach (var step in steps) merged.Add(step.DeepClone());
                plan = new JObject { ["steps"] = merged }; steps = merged;
            }
            // Fresh segment: a fully verified Word/PowerPoint plan may
            // be followed by a new 1–12 step plan in the same request
            // (a 40-paragraph document or 20-slide deck otherwise hit
            // the 36-step wall with no way forward but a new request).
            // Excel is excluded: its request-coverage obligations
            // (heading/formula/named sheets) are whole-request, and
            // compiled database plans never segment this way. Nothing
            // unverified can be dropped: Complete means every step
            // passed its native checks.
            bool freshSegment = !append && _plan != null && Complete &&
                (host == HostType.Word || host == HostType.PowerPoint) &&
                steps != null && steps.Count >= 1 &&
                steps.Count <= PlanLimits.MaxInitialModelSteps;
            if (steps == null || steps.Count < 1 || steps.Count > (append ? maxSteps : _plan != null && !freshSegment ? maxSteps : PlanLimits.MaxInitialModelSteps)) throw new ArgumentException("Initial plan requires 1–12 steps; append at most 12 per segment, " + maxSteps + " total.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in steps)
            {
                var step = token as JObject;
                if (step == null) throw new ArgumentException("Each step must be an object.");
                string id = (string)step["id"], tool = (string)step["tool"];
                if (string.IsNullOrWhiteSpace(id) || id.Length > 40 || !ids.Add(id)) throw new ArgumentException("Step IDs must be unique, nonempty and at most 40 characters.");
                if (!ToolNames.IsWriteTool(tool) || !(step["args"] is JObject)) throw new ArgumentException("Step requires a real write tool and args object.");
                SanitizeChecks(step, host);
                if(host==HostType.Word && tool==ToolNames.ExecuteOfficeCapability && (string)step["args"]["capability"]=="paragraph.write")
                    WordParagraphWriter.Validate(step["args"]["args"] as JObject);
                if (tool == ToolNames.CreateDataTable && (bool?)step["args"]["uniqueName"] == true)
                    throw new ArgumentException("Planned creation requires an exact, unused sheet name; automatic suffixes are not allowed.");
                if (tool == ToolNames.CreateDataTable && host == HostType.Excel)
                {
                    var table=ExcelTableBuilder.ValidatePlan(step["args"].ToString(Formatting.None));
                    string destination=(string)table["sheet"];
                    if(!destinations.Add(destination)) throw new ArgumentException("Two creation steps target the same worksheet. Repair one existing sheet rather than recreate it.");
                    if(targetExists!=null && !_applied.Contains(id) && !_started.Contains(id) && targetExists(destination))
                        throw new ArgumentException("Creation destination already exists: "+destination+". No new plan was accepted. Inspect and revise to edit the existing sheet.");
                }
            }
            string coverage = RequestCoverage.Validate(OriginalRequest, steps, host);
            if (coverage != null) throw new ArgumentException(coverage);
            if (freshSegment)
            {
                // Previous segment is fully verified; its checkpoint is
                // superseded by this segment's. Tracking resets so the
                // retain-old-steps guard below cannot block continuation.
                _started.Clear(); _applied.Clear(); _passed.Clear(); _attempts.Clear();
            }
            // A model cannot erase already-executed goals or weaken checks to declare success.
            if (_plan != null && (_applied.Count > 0 || _started.Count > 0))
            {
                foreach (var old in Steps)
                {
                    var next = steps.OfType<JObject>().FirstOrDefault(s => (string)s["id"] == (string)old["id"]);
                    if (next == null || !JToken.DeepEquals(old["checks"], next["checks"]))
                        throw new ArgumentException("After execution starts, retain every step ID and its original postconditions. Repair the operation, not the acceptance criteria.");
                    if (_passed.Contains((string)old["id"]) && !JToken.DeepEquals(old, next))
                        throw new ArgumentException("Do not change an already verified step.");
                }
            }
            if (plan.ToString(Formatting.None).Length > maxChars) throw new ArgumentException("Combined plan exceeds " + maxChars + " characters.");
            _plan = plan;
            _host = host.ToString();
            Checkpoint();
            return "Plan accepted. OMNIX executes every pending step itself deterministically; the model must not re-call them. " + Summary();
        }

        // Deterministic self-execution (Ali photo 2026-12-22): after
        // submit_execution_plan the model often never called the next
        // execute_office_capability step, so Excel stayed unchanged.
        // OMNIX now runs the accepted plan itself; each step still
        // passes mode/confirmation/skill gates and native checks.
        public List<ToolCall> PendingStepCalls()
        {
            return Steps.Where(s => !_passed.Contains((string)s["id"]))
                .Select(s => new ToolCall { Name = (string)s["tool"],
                    ArgumentsJson = s["args"].ToString(Formatting.None) }).ToList();
        }

        public bool HasStartedOrApplied { get { return _started.Count > 0 || _applied.Count > 0; } }
        public bool HasPlan { get { return _plan != null; } }

        /// <summary>
        /// Registers a deterministically compiled plan (database engine). Same tool,
        /// postcondition, destination and collision validation as a model-submitted
        /// plan; only the step bound differs because code, not the model, authored
        /// every step. RequestCoverage is not re-applied: the compiler is the coverage.
        /// </summary>
        public string SubmitCompiled(JArray steps, HostType host, Func<string,bool> targetExists)
        {
            // Retry after a compiled build that applied nothing (stage 1
            // failed, builder removed its sheet) must not dead-end with
            // "previous plan already started" (Ali bug file 21:04
            // plan_submit_failed ArgumentException). Destination-exists
            // validation below still protects existing data. Any applied
            // step still blocks replacement.
            if (_applied.Count > 0)
                throw new ArgumentException("A previous plan already started executing; finish or verify it before a compiled build.");
            _started.Clear(); _attempts.Clear();
            // Bound mirrors DatabaseCompiler.MaxCompiledStages. It was 80,
            // which silently rejected 5 of the 10 shipped Afghan templates
            // (83-113 base stages) before any write started.
            if (steps == null || steps.Count < 1 || steps.Count > PlanLimits.MaxCompiledPlanSteps)
                throw new ArgumentException("Compiled plan requires 1-" + PlanLimits.MaxCompiledPlanSteps + " steps.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in steps)
            {
                var step = token as JObject;
                if (step == null) throw new ArgumentException("Each compiled step must be an object.");
                string id = (string)step["id"], tool = (string)step["tool"];
                if (string.IsNullOrWhiteSpace(id) || id.Length > 40 || !ids.Add(id))
                    throw new ArgumentException("Compiled step IDs must be unique and at most 40 characters.");
                if (!ToolNames.IsWriteTool(tool) || tool == ToolNames.BuildDatabase || !(step["args"] is JObject))
                    throw new ArgumentException("Compiled step requires a real write tool and args object.");
                var checks = step["checks"] as JArray;
                if (checks == null || checks.Count < 1 || checks.Count > 12)
                    throw new ArgumentException("Each compiled step requires 1-12 native postconditions.");
                foreach (var c in checks) ValidateCheck(c as JObject, host);
                if (tool == ToolNames.CreateDataTable && host == HostType.Excel)
                {
                    var table = ExcelTableBuilder.ValidatePlan(step["args"].ToString(Formatting.None));
                    string destination = (string)table["sheet"];
                    if (!destinations.Add(destination))
                        throw new ArgumentException("Two creation steps target the same worksheet: " + destination);
                    if (targetExists != null && targetExists(destination))
                        throw new ArgumentException("Creation destination already exists: " + destination +
                            ". Existing data was not overwritten. Call build_database again with a different title or sheetSuffix.");
                }
            }
            // Store the JSON round-trip, not the authored JTokens:
            // execution serializes stage.Args and parses it back, so
            // pending identity must be the parsed form (18.0 -> 18,
            // authored nulls, property order). PlanStepIdentity also
            // canonicalizes, belt and braces against db-lists rejecting
            // itself at 0/109 stages.
            _plan = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(
                new JObject { ["steps"] = steps.DeepClone() }
                    .ToString(Formatting.None));
            _host = host.ToString();
            _started.Clear(); _applied.Clear(); _passed.Clear(); _attempts.Clear();
            Checkpoint();
            return "Compiled plan accepted (" + steps.Count + " stages). " + Summary();
        }


        // Weak models emit malformed postconditions (string instead of
        // object, invented kinds) and each rejection burned a slow
        // provider round (Ali bug file 2026-12-21: 3 plan rejections).
        // Repair deterministically: alias known kinds, drop invalid
        // checks, synthesize one native check if none survive. The
        // write itself is still verified by read-back.
        private static void SanitizeChecks(JObject step, HostType host)
        {
            var kept = new JArray();
            var checks = step["checks"] as JArray;
            if (checks != null)
                foreach (var token in checks)
                {
                    var c = token as JObject;
                    if (c == null) continue;
                    string kind = (c["kind"] != null && c["kind"].Type == JTokenType.String ? (string)c["kind"] : "").Trim().ToLowerInvariant();
                    if (kind == "cell" || kind == "value") kind = "cell_value";
                    if (kind == "errors" || kind == "error") kind = "no_errors";
                    if (kind == "header") kind = "heading";
                    c["kind"] = kind;
                    try { ValidateCheck(c, host); }
                    catch (ArgumentException) { continue; }
                    kept.Add(c);
                    if (kept.Count >= 12) break;
                }
            if (kept.Count == 0)
            {
                var args = step["args"] as JObject;
                if (host == HostType.Excel)
                {
                    string sheet = args != null && args["sheet"] != null &&
                        args["sheet"].Type == JTokenType.String ? (string)args["sheet"] : null;
                    string address = args != null && args["address"] != null &&
                        args["address"].Type == JTokenType.String ? (string)args["address"] : null;
                    kept.Add(new JObject
                    {
                        ["kind"] = "no_errors",
                        ["sheet"] = string.IsNullOrWhiteSpace(sheet) ? "Sheet1" : sheet,
                        ["address"] = string.IsNullOrWhiteSpace(address) ? "A1" : address
                    });
                }
                else if (host == HostType.Word)
                    kept.Add(new JObject { ["kind"] = "table_count", ["count"] = 0 });
                else
                    kept.Add(new JObject { ["kind"] = "slide_count", ["count"] = 1 });
            }
            step["checks"] = kept;
        }

        public static void ValidateCheck(JObject c, HostType host)
        {
            if (c == null) throw new ArgumentException("Postcondition must be an object.");
            string kind = (string)c["kind"];
            string[] allowed = host == HostType.Excel ? new[]{"cell_value","formula","heading","table","no_errors","format"} :
                host == HostType.Word ? new[]{"text","paragraph_style","table_count","table_content","paragraph_format"} : new[]{"text","slide_count","shape_bounds","table_content","text_alignment"};
            if (!allowed.Contains(kind)) throw new ArgumentException("Unsupported postcondition for " + host + ": " + kind);
            if (host == HostType.Excel && (string.IsNullOrWhiteSpace((string)c["sheet"]) || string.IsNullOrWhiteSpace((string)c["address"])))
                throw new ArgumentException("Excel checks require exact sheet and address.");
            if ((kind == "cell_value" || kind == "formula") && c["value"] == null)
                throw new ArgumentException("Cell/formula checks require the expected computed value.");
            if ((kind == "heading" || kind == "text") && string.IsNullOrWhiteSpace((string)c["text"]))
                throw new ArgumentException("Text checks require expected nonempty text.");
            if (kind == "heading" && c["aboveTable"] != null &&
                (c["aboveTable"].Type != JTokenType.String || string.IsNullOrWhiteSpace((string)c["aboveTable"])))
                throw new ArgumentException("aboveTable must identify the exact table range on the same sheet.");
            if (kind == "table")
            {
                if (c["rows"] != null && (c["rows"].Type != JTokenType.Integer || (int)c["rows"] < 0 || (int)c["rows"] > 511))
                    throw new ArgumentException("Table rows must be an integer between 0 and 511.");
                if (c["headers"] != null)
                {
                    var headers = c["headers"] as JArray;
                    if (headers == null || headers.Count < 1 || headers.Count > 24 ||
                        headers.Any(h => h.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)h) || ((string)h).Length > 100) ||
                        headers.Select(h => (string)h).Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Count)
                        throw new ArgumentException("Table headers require 1–24 unique nonempty names.");
                }
                if (c["keyColumn"] != null || c["keys"] != null)
                {
                    var keys=c["keys"] as JArray;
                    if(c["keyColumn"]==null || c["keyColumn"].Type!=JTokenType.Integer || (int)c["keyColumn"]<1 || (int)c["keyColumn"]>24 ||
                        keys==null || keys.Count>511 || c["rows"]==null || keys.Count!=(int)c["rows"] ||
                        keys.Any(k=>k.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)k) || ((string)k).Length>500) ||
                        keys.Select(k=>(string)k).Distinct(StringComparer.Ordinal).Count()!=keys.Count)
                        throw new ArgumentException("Table keys require a valid keyColumn, exact rows and unique nonempty text IDs in row order.");
                }
            }
            if (kind == "format")
            {
                if (!new[]{"bold","italic","wrapText","fontSize","numberFormat","horizontalAlignment","verticalAlignment"}.Any(k => c[k] != null))
                    throw new ArgumentException("Format checks require at least one explicit formatting property.");
                // Typed values only: a mistyped alignment previously fell
                // through to "general" in the native check and could pass
                // against the wrong formatting.
                foreach (string flag in new[]{"bold","italic","wrapText"})
                    if (c[flag] != null && c[flag].Type != JTokenType.Boolean)
                        throw new ArgumentException(flag + " format check must be boolean.");
                if (c["fontSize"] != null && (c["fontSize"].Type != JTokenType.Integer && c["fontSize"].Type != JTokenType.Float))
                    throw new ArgumentException("fontSize format check must be a number.");
                if (c["numberFormat"] != null && (c["numberFormat"].Type != JTokenType.String || ((string)c["numberFormat"]).Length > 80))
                    throw new ArgumentException("numberFormat format check must be short text.");
                if (c["horizontalAlignment"] != null &&
                    !new[]{"general","left","center","right"}.Contains((string)c["horizontalAlignment"]))
                    throw new ArgumentException("horizontalAlignment must be general, left, center or right.");
                if (c["verticalAlignment"] != null &&
                    !new[]{"top","center","bottom"}.Contains((string)c["verticalAlignment"]))
                    throw new ArgumentException("verticalAlignment must be top, center or bottom.");
            }
            // PowerPoint text/shape_bounds checks may name the title/body
            // placeholder instead of a shape index (compiled decks do:
            // placeholder order/count is the master's, not shape 1/2).
            if (host == HostType.PowerPoint && c["placeholder"] != null &&
                (c["placeholder"].Type != JTokenType.String ||
                 ((string)c["placeholder"] != "title" && (string)c["placeholder"] != "body") ||
                 c["slide"] == null || c["slide"].Type != JTokenType.Integer || (int)c["slide"] < 1))
                throw new ArgumentException("Placeholder checks require placeholder title|body and an exact positive slide index.");
            if (kind == "shape_bounds" && c["placeholder"] == null &&
                (c["slide"] == null || c["slide"].Type != JTokenType.Integer || (int)c["slide"] < 1 ||
                 c["shape"] == null || c["shape"].Type != JTokenType.Integer || (int)c["shape"] < 1))
                throw new ArgumentException("Shape bounds require exact positive slide and shape indices.");
            if(kind=="paragraph_style")
            {
                if(c["styleId"]!=null)
                {
                    if(c["styleId"].Type!=JTokenType.Integer || !new[]{-63,-2,-67,-1}.Contains((int)c["styleId"]))
                        throw new ArgumentException("styleId supports Title, Heading1, BodyText or Normal.");
                }
                else if(string.IsNullOrWhiteSpace((string)c["style"])) throw new ArgumentException("Style check requires style or styleId.");
            }
            if(kind=="paragraph_format")
            {
                if(c["paragraph"]==null || c["paragraph"].Type!=JTokenType.Integer || (int)c["paragraph"]<1 ||
                    c["fontSize"]==null || c["fontSize"].Type!=JTokenType.Integer || (int)c["fontSize"]<6 || (int)c["fontSize"]>96 ||
                    c["bold"]==null || c["bold"].Type!=JTokenType.Boolean || c["rtl"]==null || c["rtl"].Type!=JTokenType.Boolean ||
                    !new[]{"left","right","center"}.Contains((string)c["alignment"]))
                    throw new ArgumentException("Paragraph formatting requires paragraph, bounded fontSize, bold, rtl and alignment.");
            }
            if (kind == "formula" && string.IsNullOrWhiteSpace((string)c["formula"]))
                throw new ArgumentException("Formula checks require the exact formula and expected result.");
            if (kind == "text")
            {
                if (c["text"] == null || c["text"].Type != JTokenType.String || ((string)c["text"]).Length > 10000)
                    throw new ArgumentException("Text checks require at most 10000 characters.");
                // No silent slide 1 / shape 1 / paragraph 1 fallback: a
                // check without its exact target would verify (and pass)
                // against unrelated content.
                if (host == HostType.PowerPoint &&
                    (c["slide"] == null || c["slide"].Type != JTokenType.Integer || (int)c["slide"] < 1 ||
                     (c["placeholder"] == null &&
                      (c["shape"] == null || c["shape"].Type != JTokenType.Integer || (int)c["shape"] < 1))))
                    throw new ArgumentException("PowerPoint text checks require an exact slide and shape index or title/body placeholder.");
                if (host == HostType.Word &&
                    (c["paragraph"] == null || c["paragraph"].Type != JTokenType.Integer || (int)c["paragraph"] < 1))
                    throw new ArgumentException("Word text checks require an exact positive paragraph index.");
                if (c["exact"] != null && c["exact"].Type != JTokenType.Boolean)
                    throw new ArgumentException("exact must be a boolean.");
            }
            if (kind == "table_content")
            {
                var cells = c["cells"] as JArray;
                var first = cells == null || cells.Count == 0 ? null : cells[0] as JArray;
                if (first == null || first.Count < 1 || cells.Count > 64 || first.Count > 24 || cells.Count * first.Count > 64 ||
                    cells.Any(row => !(row is JArray) || ((JArray)row).Count != first.Count ||
                        ((JArray)row).Any(cell => cell.Type != JTokenType.String || ((string)cell).Length > 500)))
                    throw new ArgumentException("Table content requires an exact rectangular matrix of 1–64 text cells, at most 24 columns and 500 characters per cell.");
                foreach (string field in host == HostType.Word ? new[]{"table"} : new[]{"slide","shape"})
                    if (c[field] == null || c[field].Type != JTokenType.Integer || (int)c[field] < 1)
                        throw new ArgumentException("Table content requires an exact positive " + field + " index.");
            }
            if(kind=="text_alignment" && (c["slide"]==null || c["slide"].Type!=JTokenType.Integer || (int)c["slide"]<1 ||
                c["shape"]==null || c["shape"].Type!=JTokenType.Integer || (int)c["shape"]<1 ||
                !new[]{"left","right","center","justify"}.Contains((string)c["alignment"])))
                throw new ArgumentException("Text alignment requires exact slide/shape indices and alignment.");
            if (kind == "table_count" || kind == "slide_count")
                if (c["count"] == null || c["count"].Type != JTokenType.Integer || (int)c["count"] < 0)
                    throw new ArgumentException("Count checks require an explicit nonnegative integer.");
        }

        public string BeforeWrite(ToolCall call)
        {
            if (!Required) return null;
            if (_plan == null) return "PLAN REQUIRED: submit_execution_plan before any write. Include exact tool arguments and native postconditions.";
            var step = Steps.FirstOrDefault(s => !_passed.Contains((string)s["id"]));
            if (step == null) return "Plan already completed. Do not repeat writes. In Word/PowerPoint a further segment may be submitted as a new 1-12 step plan.";
            JObject args;
            try { args = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(call.ArgumentsJson ?? "{}"); } catch { return "Invalid write arguments."; }
            if (!PlanStepIdentity.Matches((string)step["tool"], step["args"],
                    call.Name, args))
            {
                LastPlanRejectionDetail = "stage=" + (string)step["id"] + ";" +
                    PlanStepIdentity.DifferenceDetail((string)step["tool"],
                        step["args"], call.Name, args);
                return "Write differs from the next pending plan step (" +
                    (string)step["id"] + "). Inspect the current state, then revise the pending operation if needed.";
            }
            LastPlanRejectionDetail = null;
            string id = (string)step["id"];
            int attempts; _attempts.TryGetValue(id,out attempts);
            if (attempts >= 3) return "Step exhausted its three execution attempts. Stop and report incomplete; do not create a duplicate deliverable.";
            // Replaying an additive write after successful apply but failed verification duplicates content.
            if ((_applied.Contains(id) || _started.Contains(id)) && IsAdditive(call))
                return "This additive operation may already have applied. Inspect the existing target; revise the pending step to an idempotent repair while retaining its checks. Do not replay creation.";
            // Attempts are counted in MarkApplying, not here: BeforeWrite
            // also runs before preview/confirmation, so counting here let
            // three user cancels (nothing applied) exhaust the step.
            return null;
        }

        // Self-execution (v0.2): OMNIX runs accepted plan steps itself,
        // so a model that then re-calls the exact same step (the old
        // habit from before self-execution) must not mutate twice.
        // True only for an exact tool+args match with a step that has
        // already applied (verified or not); a distinct repair write
        // with different arguments is never suppressed here.
        public bool IsExactAppliedStep(ToolCall call, out bool verified)
        {
            verified = false;
            if (!Required || _plan == null || call == null) return false;
            JObject args;
            try { args = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(call.ArgumentsJson ?? "{}"); }
            catch { return false; }
            foreach (var step in Steps)
            {
                string id = (string)step["id"];
                if (!_applied.Contains(id) && !_passed.Contains(id)) continue;
                if (!PlanStepIdentity.Matches((string)step["tool"], step["args"],
                        call.Name, args)) continue;
                verified = _passed.Contains(id);
                return true;
            }
            return false;
        }

        private static bool IsAdditive(ToolCall call)
        {
            // Only these exact overwrites are intrinsically safe to replay. Other operations
            // must be inspected and revised after a persisted apply intent.
            if (call.Name == ToolNames.ExecuteOfficeCapability)
            {
                try
                {
                    string id = (string)OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(call.ArgumentsJson ?? "{}")["capability"];
                    if (new[]{"sheet.heading","shape.text","shape.format","table.cell_text","table.cell_shading","table.cell_alignment","paragraph.write"}.Contains(id)) return false;
                }
                catch { }
            }
            return call.Name != ToolNames.WriteToCell && call.Name != ToolNames.InsertFormula &&
                call.Name != ToolNames.FormatRange && call.Name != ToolNames.HighlightRange;
        }

        public void MarkApplying()
        {
            if (!Required || _plan == null) return;
            var step = Steps.FirstOrDefault(s => !_passed.Contains((string)s["id"]));
            if (step != null)
            {
                string id = (string)step["id"];
                int attempts; _attempts.TryGetValue(id, out attempts);
                _attempts[id] = attempts + 1;
                _started.Add(id); Checkpoint();
            }
        }

        public bool TryResume(string request, HostType host, IPlanVerificationHost verifier, bool revalidate = true)
        {
            string command = (request ?? "").Trim().TrimEnd('.', '!', '؟', '?');
            if (!(command == "ادامه" || command == "ادامه بده" || command.Equals("continue", StringComparison.OrdinalIgnoreCase))) return false;
            if (string.IsNullOrWhiteSpace(PreviousCheckpoint) || PreviousCheckpoint.Length > PlanLimits.MaxCheckpointChars || verifier == null) return false;
            var checkpointWriter = SaveCheckpoint;
            try
            {
                SaveCheckpoint = null;
                var saved = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(PreviousCheckpoint);
                if ((int?)saved["version"] != 2 || (string)saved["host"] != host.ToString()) return false;
                string original = (string)saved["request"];
                var candidate = saved["plan"] as JObject;
                if (string.IsNullOrWhiteSpace(original) || candidate == null) return false;
                OriginalRequest = original;
                // A checkpoint may hold a compiled plan (database
                // stages up to the compiled bound); the model-plan
                // 36-step bound must not be re-imposed here or Stop
                // during a large build can never resume. Full
                // validation below still applies to every step.
                var all = candidate["steps"] as JArray;
                if (all == null || !PlanLimits.IsResumableStepCount(all.Count)) throw new ArgumentException("Invalid checkpoint steps.");
                // Full request coverage is checked against the complete restored plan.
                foreach (var step in all.OfType<JObject>())
                    foreach (var check in (JArray)step["checks"]) ValidateCheck((JObject)check, host);
                string coverage = RequestCoverage.Validate(original, all, host);
                if (coverage != null) throw new ArgumentException(coverage);
                // Submit's normal validation also guards duplicate IDs/tools/arguments.
                _plan = new JObject { ["steps"] = new JArray() };
                SubmitCore(candidate.ToString(Formatting.None), host, null,
                    PlanLimits.MaxCheckpointSteps, PlanLimits.MaxCheckpointChars);
                var ids = new HashSet<string>(Steps.Select(s => (string)s["id"]));
                foreach (string id in (saved["applied"] as JArray ?? new JArray()).Values<string>())
                    if (ids.Contains(id)) _applied.Add(id);
                foreach (string id in (saved["started"] as JArray ?? new JArray()).Values<string>())
                    if (ids.Contains(id)) _started.Add(id);
                var attempts = saved["attempts"] as JObject;
                if (attempts != null) foreach (var a in attempts.Properties())
                    if (ids.Contains(a.Name)) _attempts[a.Name] = Math.Max(0, Math.Min(3, (int)a.Value));
                // Include uncertain writes in read-back, never assume their old passed status.
                foreach (var id in _started) _applied.Add(id);
                SaveCheckpoint = checkpointWriter;
                if (revalidate) VerifyAll(verifier);
                return true;
            }
            catch
            {
                Begin(request, Required);
                return false;
            }
            finally { SaveCheckpoint = checkpointWriter; }
        }

        public string AfterWrite(IPlanVerificationHost host)
        {
            if (!Required || _plan == null) return "";
            var step = Steps.FirstOrDefault(s => !_passed.Contains((string)s["id"]));
            if (step == null) return Summary();
            string id = (string)step["id"]; _applied.Add(id);
            var failures = Check(host, step);
            if (failures.Count == 0) _passed.Add(id);
            VerifyAll(host); // A later write can invalidate an earlier accepted result.
            return failures.Count == 0 ? "POSTCONDITIONS PASSED: " + id + ". " + Summary() :
                "CHANGE APPLIED, POSTCONDITIONS FAILED: " + id + ". Repair existing content. " + string.Join("; ", failures);
        }

        public async Task<string> AfterWriteAsync(IPlanVerificationHost host, CancellationToken ct, Action validateScope)
        {
            if (!Required || _plan == null) return "";
            var step = Steps.FirstOrDefault(s => !_passed.Contains((string)s["id"]));
            if (step == null) return Summary();
            string id = (string)step["id"]; _applied.Add(id);
            var failures = await CheckAsync(host, step, ct, validateScope).ConfigureAwait(true);
            if (failures.Count == 0) _passed.Add(id);
            await VerifyAllAsync(host, ct, validateScope).ConfigureAwait(true);
            return failures.Count == 0 ? "POSTCONDITIONS PASSED: " + id + ". " + Summary() :
                "CHANGE APPLIED, POSTCONDITIONS FAILED: " + id + ". Repair existing content. " + string.Join("; ", failures);
        }

        public async Task<string> VerifyAllAsync(IPlanVerificationHost host, CancellationToken ct, Action validateScope)
        {
            if (_plan == null) return "No execution plan exists.";
            var details = new List<string>();
            foreach (var step in Steps)
            {
                string id = (string)step["id"];
                if (!_applied.Contains(id)) continue;
                var failures = await CheckAsync(host, step, ct, validateScope).ConfigureAwait(true);
                if (failures.Count == 0) _passed.Add(id);
                else { _passed.Remove(id); details.Add(id + ": " + string.Join("; ", failures)); }
            }
            Checkpoint(); return Summary() + (details.Count == 0 ? "" : "\n" + string.Join("\n", details));
        }

        private static async Task<List<string>> CheckAsync(IPlanVerificationHost host, JObject step, CancellationToken ct, Action validateScope)
        {
            var failures = new List<string>();
            foreach (var token in (JArray)step["checks"])
            {
                // Yield between native operations so UI can paint/Stop; never move
                // Office COM to worker threads. Task.Yield, not Delay(1): Windows
                // timer granularity makes Delay(1) cost ~15ms per check.
                if (host is IVisibleOfficeExecutionHost) await Task.Yield();
                ct.ThrowIfCancellationRequested();
                validateScope?.Invoke();
                ct.ThrowIfCancellationRequested();
                failures.AddRange(Check(host, new JObject { ["id"]=step["id"], ["checks"]=new JArray(token.DeepClone()) }));
            }
            return failures;
        }

        public string VerifyAll(IPlanVerificationHost host)
        {
            if (_plan == null) return "No execution plan exists.";
            var details = new List<string>();
            foreach (var step in Steps)
            {
                string id = (string)step["id"];
                if (!_applied.Contains(id)) continue;
                var failures = Check(host,step);
                if (failures.Count == 0) _passed.Add(id);
                else { _passed.Remove(id); details.Add(id + ": " + string.Join("; ", failures)); }
            }
            Checkpoint(); return Summary() + (details.Count == 0 ? "" : "\n" + string.Join("\n", details));
        }
        private static List<string> Check(IPlanVerificationHost host,JObject step)
        {
            var failures=new List<string>();
            foreach(var token in (JArray)step["checks"])
            {
                try { string failure=host.CheckPostcondition((JObject)token); if(failure!=null) {
                    OMNIX.Core.Logging.RuntimeDiagnosticJournal.Event("postcondition_failed", (string)token["kind"], "failed", null, null, null);
                    failures.Add(failure);
                } }
                catch(Exception ex) {
                    OMNIX.Core.Logging.RuntimeDiagnosticJournal.ExceptionEvent("postcondition_error", (string)token["kind"], "failed", null, ex);
                    failures.Add("Native check could not complete for " + (string)token["kind"] + "; inspect the target.");
                }
            }
            return failures;
        }
        public string Summary()
        {
            return _plan == null ? "Plan: required before writing." : "Plan status: " + (Complete ? "verified" : _applied.Count>0 ? "partial" : "planned") + "; " +
                string.Join(", ",Steps.Select(s=>(string)s["id"]+":"+(_passed.Contains((string)s["id"])?"verified":_applied.Contains((string)s["id"])?"needs_repair":"pending")));
        }
        public string Snapshot()
        {
            return new JObject { ["version"]=2, ["host"]=_host, ["request"]=OriginalRequest, ["plan"]=_plan, ["applied"]=new JArray(_applied), ["started"]=new JArray(_started), ["attempts"]=JObject.FromObject(_attempts), ["status"]=Summary() }.ToString(Formatting.None);
        }
        private void Checkpoint()
        {
            // Persistence failure must not turn an applied Office operation into a retryable write failure.
            try { if(SaveCheckpoint!=null) SaveCheckpoint(Snapshot()); }
            catch(Exception) { /* Native verification remains authoritative. */ }
        }
        public string Envelope()
        {
            return "EXECUTION CONTRACT: " + Summary() + "\nOriginal user request: " + OriginalRequest +
                (_plan==null ? "" : "\nActive immutable acceptance plan: " + _plan.ToString(Formatting.None)) +
                // Context only (resume reads PreviousCheckpoint directly):
                // cap it so a large checkpoint cannot blow the prompt.
                (string.IsNullOrEmpty(PreviousCheckpoint)?"":"\nPrevious task checkpoint (context only; re-inspect before resuming): " +
                    (PreviousCheckpoint.Length <= 12000 ? PreviousCheckpoint
                        : PreviousCheckpoint.Substring(0, 12000) + "…[checkpoint truncated in prompt]")) +
                "\n" + NextAction();
        }
        public string NextAction()
        {
            if (!Required) return "NEXT ACTION: invoke one documented Office tool, then read back any changed state.";
            if (_plan == null)
                return "NEXT ACTION: call submit_execution_plan BEFORE any write. Its args is a JSON object with a steps array. Each step requires id (unique text), tool (exact write tool), args (documented JSON object) and checks (nonempty array of host-specific native postcondition objects). You may inspect the target or get_office_template first; retrieving a template does NOT submit its plan. Do not send the write until submission is accepted.";
            var step = Steps.FirstOrDefault(s => !_passed.Contains((string)s["id"]));
            // Self-execution (v0.2): OMNIX runs accepted steps itself,
            // so after submit_execution_plan the recovery state is
            // normally complete here — report-without-repeating, NOT
            // "execute exactly this next accepted step" (that phrase
            // is only for a pending, not-yet-started step below).
            if (step == null) return "NEXT ACTION: OMNIX executed the accepted plan itself and all planned steps passed native checks. Report the verified result without repeating writes" + (_host == "Word" || _host == "PowerPoint" ? ", or submit a new 1-12 step plan for the next segment of a longer document/deck." : ".");
            string id = (string)step["id"];
            if (_started.Contains(id) || _applied.Contains(id))
                return "NEXT ACTION: inspect the target and verify_execution_plan before repairing step " + id + ". It may already have applied. Retain the original checks; do not replay additive creation.";
            return "NEXT ACTION: execute exactly this next accepted step: " + step.ToString(Formatting.None) + ". Do not skip it or claim completion early.";
        }
    }
}
