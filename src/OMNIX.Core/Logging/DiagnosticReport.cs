using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Errors;
using OMNIX.Core.Tools;

namespace OMNIX.Core.Logging
{
    // Export only known structural metadata. Never copy raw logs or arbitrary detail strings.
    public static class DiagnosticReport
    {
        // Single source for the export retention cap; the runtime
        // acceptance harness references this so a cap raise can
        // never silently desync the eviction proof again.
        public const int MaxRetainedEvents = 20000;
        private static readonly HashSet<string> Events = new HashSet<string>(new[] { "access_claim_repair","agent_mode","change_journal","execution_plan_reject","executor_dispatch","executor_reject","executor_result","host_context","mutation_repair","office_reveal","postcondition_error","postcondition_failed","preflight_complete","preflight_error","preflight_start","privacy_check","provider_call_end","provider_call_start","provider_guard","provider_response","provider_round","provider_selected","request_abort","request_complete","request_start","runtime_failure","skill_gate","skill_load","task_resume","task_segment","tool_execute_end","tool_execute_start","tool_parsed","tool_protocol_reject","ui_dispatcher_gap","verification_repair","visual_capture","visual_structural","write_apply_end","write_apply_start","write_confirmation","write_policy","write_preview_end","write_preview_start","write_verification","duplicate_breaker","provider_finish",
            // Particles Ali's bug files need in the export too:
            // live-activity emission + rendered proof, database
            // stages, clicks, phases and provider timeouts were
            // silently dropped by this whitelist.
            "activity","activity_display","database_apply","database_stage",
            "ui_click","request_phase","provider_timeout",
            "deterministic_fallback","citation_navigate","request_scope",
            "detect_models","test_models","model_probe","probe_local",
            "settings_change","settings_save","settings_model_changed",
            "settings_model_keep","settings_model_selected",
            "settings_provider_changed","settings_language_changed",
            "settings_theme_changed","pane_visibility","pane_show_requested",
            "pane_show_failed","pane_show_failed_final","pane_visible_still_false",
            "pane_create_start","pane_create_ok","pane_create_null","pane_create_fallback",
            // Export outcome particles + formula work:
            "export_diagnostics","export_recipes","export_report",
            "formula_apply","formula_verify","page_setup","execution_plan","monitor_intelligence",
            "plan_transition","skill_transition","imperfection","postcondition_passed",
            // Emitted particles the whitelist had drifted from:
            "intent_route","tool_protocol_repair","alignment_guard",
            "capability_evidence","pane_visible_verified","ribbon_click",
            "chat_text","user_visible_outcome","journal_sink_failure",
            "activity_header","activity_chronology","stop_latency","activity_header_guard",
            "knowledge_update","learning_delete","learning_pause",
            "recipes_import","ribbon_open_workspace",
            "ribbon_open_settings","settings_api_key_changed",
            "settings_api_key_focused","settings_connection_test",
            "settings_external_applied","settings_pending_save",
            "settings_provider_preset_applied" }, StringComparer.Ordinal);
        private static readonly HashSet<string> Statuses = new HashSet<string>(new[] {
            "plan_required","plan_mismatch","start","end","success","error","exception","omnix_error","failed","cancelled","selected",
            "verified","incomplete","blocked","allowed","shown","accepted","declined","write","read",
            "safe_stop","null","revalidated","resolved","no_verified_progress","request_failure",
            "final_text","native_tool_call","multiple_native_calls","malformed_arguments","not_whitelisted",
            "text_without_write","final_before_readback","unverified_access_claim","vision_not_supported",
            "circuit_open","handler_unavailable","cancelled_provider","provider_error","provider_exception",
            "empty_response","completed","text_only","budget_exhausted","bounded_limit","cancelled_preflight","cancelled_tool","checkpoint_verified","model_tools_not_verified","partial","privacy_blocked","runtime_failure",
            "approved","ask_blocked_write","ask_mode_blocked","auto_loaded","auto_loaded_after_gate","auto_loaded_composition","auto_loaded_pinned","content_filter","continue_verified_progress","edit_mode_auto_apply","empty","finish_length","journal_failed","journalled","loaded","loaded_composition","oversized_dropped","pass","reject","rejected_reverted","revert_failed","skipped_no_vision","switch_and_retry","switch_only","tripped","unresolved","warn_blocked",
            "not_shown","verification_failed","apply_failed","final_verify_failed",
            "incomplete_visible","plan_submit_failed_visible","rejected","stopped",
            "timeout","heartbeat","apply","verify","repair",
            "confirmed_starting_stages","completed_verified","sheet_collision_auto_suffix",
            "provider_request_sent","provider_resolved","first_token","tool_call_received",
            "context_read","skill_loaded_waiting_build","stage_execution","stage_verify",
            "confirmation_wait","plan_compile","deterministic_rescue","not_eligible",
            // request_phase statuses (phase carried as status):
            "skill_load","streaming","text_protocol","tool_repair",
            "no_valid_answer","retry","failover","alignment_guard",
            "execution_plan","intent_route",
            "first_token_90s","stream_stall_75s","switch_and_retry","kept","unkept","working","saved",
            // Ambiguous outcomes and export outcomes (never success):
            "ambiguous","ambiguous_unverified","uncertain","unverified",
            "unknown_outcome","no_verified_progress","final_before_readback",
            "model_tools_not_verified","cancelled","invalid_path","built",
            "export_diagnostics","export_recipes","warning_continued","auto_continue","auto_plan_failed","success","failed","stale",
            // PageSetup particles + ledger transitions + imperfections:
            "snapshot","attempted","applied","readback_verified","readback_mismatch",
            "snapshot_failed","rollback_attempted","rollback_verified","rollback_failed",
            "submitted","before_write_accepted","before_write_rejected","applying",
            "applied_verified","applied_needs_repair","verified_step","needs_repair",
            "check_passed","check_failed","check_error","observed","gate_pass",
            "deterministic_build","recorded","timed","ok","warning","failure",
            "monitor_divergence","restored","superseded","truncated",
            "gate_reject","gate_auto_loaded","gate_auto_continue","loaded","resumed",
            "created","stale_ask_repair","starting","duplicate_suppressed",
            "terminal","loaded_waiting_build","disagreement",
            "sink_dropped","superseded_by_new_request",
            "header_empty_while_waiting","header_stale_while_idle",
            "header_suffix_after_waiting","header_forbidden_waiting_text",
            "header_not_waiting_only","header_ok","out_of_order","ok",
            // Gateway-exception abort + chat roles + deterministic
            // build outcome were stripped, losing who spoke and
            // the crash class the abandon path exists to surface.
            "gateway_exception","user","assistant",
            "deterministic_build","refusal","ambiguous_refusal",
            "deterministic_fallback_failed",
            "deterministic_fallback_cancelled","intent_route_failed",
            "intent_route_cancelled","no_model_selected","complete",
            "remote_changed","toggled","paused","deleted","imported",
            "updated","uptodate","offline"
        }, StringComparer.Ordinal);
        public static JObject Analyze(IEnumerable<JObject> input)
        {
            var retained=new Queue<JObject>(); int ignored=0, evicted=0, strippedStatus=0;
            foreach(var raw in input ?? Enumerable.Empty<JObject>())
            {
                var clean=Clean(raw, ref strippedStatus); if(clean==null) {ignored++; continue;}
                retained.Enqueue(clean); if(retained.Count>MaxRetainedEvents) {retained.Dequeue(); evicted++;}
            }
            var requests=new JArray();
            // Group by trace+session+host+process (trace-only
            // grouping merged hosts and one host's end closed the
            // other's dangling start), but no-trace events are NOT
            // one request: each is its own group, or unrelated
            // lifecycle particles merged into a fake mega-trace.
            // Keep the 1000 groups with the LATEST activity:
            // first-appearance order dropped the long-lived group
            // (with the newest failure) whole.
            int noTraceIndex=0;
            var groups=retained.Select((e,i)=>new{Event=e,Index=i})
                .GroupBy(x => (string)x.Event["traceId"]=="no-trace"
                    ? "no-trace#"+(noTraceIndex++)
                    : (string)x.Event["traceId"] + "|" +
                      ((string)x.Event["sessionId"] ?? "") + "|" +
                      ((string)x.Event["host"] ?? "") + "|" +
                      (x.Event["processId"] == null ? "" : x.Event["processId"].ToString()))
                .OrderBy(g=>g.Max(x=>x.Index))
                .Select(g=>new{Key=g.Key,Events=g.Select(x=>x.Event).ToList()})
                .ToList();
            int omitted=Math.Max(0,groups.Count-1000);
            int omittedEvents=groups.Take(omitted).Sum(g=>g.Events.Count);
            int omittedTraceEvents=omittedEvents;
            // Non-_end counterparts that close a _start stage.
            var closers=new Dictionary<string,string>{
                {"preflight_complete","preflight_start"},
                {"preflight_error","preflight_start"},
                {"pane_create_ok","pane_create_start"},
                {"pane_create_null","pane_create_start"},
                {"pane_create_fallback","pane_create_start"}};
            foreach(var group in groups.Skip(omitted))
            {
                // Segment by request: a reused traceId (incl. the
                // shared no-trace group) mixed requests, and one
                // earlier terminal masked a later unfinished request.
                var segments=new List<List<JObject>>();
                var current=new List<JObject>();
                bool currentStarted=false, currentTerminal=false;
                foreach(var e in group.Events)
                {
                    string n=(string)e["event"];
                    if(n=="request_start" && current.Count>0 &&
                        (currentStarted || currentTerminal))
                    { segments.Add(current); current=new List<JObject>(); currentStarted=false; currentTerminal=false; }
                    current.Add(e);
                    if(n=="request_start") currentStarted=true;
                    if(n=="request_complete" || n=="request_abort") currentTerminal=true;
                }
                if(current.Count>0) segments.Add(current);
                int segmentIndex=0;
                foreach(var segment in segments)
                {
                var timeline=new JArray(segment.Select(e=>e.DeepClone()));
                var findings=new JArray(); int findingsTruncated=0; var findingsTruncatedByCode=new Dictionary<string,int>(); bool longStageReported=false;
                var pending=new Dictionary<string,Queue<JObject>>();
                bool started=false, terminal=false;
                Action<string,JObject,string> addFinding=(code,ev,evidence)=>{
                    if(findings.Count<256) findings.Add(Finding(code,ev,evidence)); else { findingsTruncated++; int tc; findingsTruncatedByCode.TryGetValue(code,out tc); findingsTruncatedByCode[code]=tc+1; } };
                foreach(var e in segment)
                {
                    string name=(string)e["event"], tool=(string)e["tool"]??"", status=(string)e["status"];
                    if(name=="request_start") { if(terminal) { started=true; terminal=false; } else started=true; }
                    if(name=="request_complete" || name=="request_abort") terminal=true;
                    // Parallel stages of the same tool queue FIFO:
                    // a single-slot map overwrote the first start
                    // and its missing end was never reported.
                    // One closing event dequeues exactly one start
                    // (preflight_complete matched both _complete
                    // and the closers map, eating a parallel start).
                    if(name!="request_start" && name.EndsWith("_start",StringComparison.Ordinal))
                    {
                        string k=name+"|"+tool; Queue<JObject> q;
                        if(!pending.TryGetValue(k,out q)) {q=new Queue<JObject>();pending[k]=q;}
                        q.Enqueue(e);
                    }
                    string closeKey=null;
                    if(name.EndsWith("_end",StringComparison.Ordinal) || name.EndsWith("_complete",StringComparison.Ordinal))
                    {
                        string baseName=name.EndsWith("_complete",StringComparison.Ordinal) ? name.Substring(0,name.Length-9) : name.Substring(0,name.Length-4);
                        closeKey=baseName+"_start|"+tool;
                    }
                    else { string closesStart; if(closers.TryGetValue(name,out closesStart)) closeKey=closesStart+"|"+tool; }
                    if(closeKey!=null)
                    {
                        Queue<JObject> q;
                        if(pending.TryGetValue(closeKey,out q) && q.Count>0) q.Dequeue();
                    }
                    if(name=="executor_dispatch")
                    {
                        string k="executor|"+tool; Queue<JObject> q;
                        if(!pending.TryGetValue(k,out q)) {q=new Queue<JObject>();pending[k]=q;}
                        q.Enqueue(e);
                    }
                    if(name=="executor_result")
                    {
                        Queue<JObject> q;
                        if(pending.TryGetValue("executor|"+tool,out q) && q.Count>0) q.Dequeue();
                    }
                    string code=null;
                    // Specific codes before generic ones: incomplete
                    // write_verification and page_setup apply_failed
                    // were swallowed by ambiguous/recorded_failure and
                    // their dedicated codes were unreachable.
                    if(name=="write_verification" && status=="incomplete") code="result_not_verified";
                    else if(name=="page_setup" && new[]{"warning_continued","apply_failed","readback_mismatch","rollback_failed","snapshot_failed"}.Contains(status)) code="page_setup_warning_continued";
                    else if(name=="execution_plan_reject") code="execution_plan_rejected";
                    else if(name=="tool_protocol_reject") code="tool_protocol_rejected";
                    else if((string)e["outcome"]=="ambiguous" || new[]{"ambiguous","ambiguous_unverified","uncertain","unverified","unknown_outcome","no_verified_progress","final_before_readback","model_tools_not_verified","partial","incomplete"}.Contains(status)) code="ambiguous_outcome";
                    // outcome=failure and every whitelisted failure
                    // status (timeout/provider_error/cancelled/
                    // header violations/out_of_order...) produced
                    // NO finding unless an errorCode rode along.
                    else if((string)e["outcome"]=="failure" || e["errorCode"]!=null || new[]{"error","exception","omnix_error","failed","blocked","not_shown","verification_failed","apply_failed","final_verify_failed","incomplete_visible","plan_submit_failed_visible","timeout","provider_error","provider_exception","cancelled","cancelled_provider","cancelled_preflight","cancelled_tool","empty_response","budget_exhausted","bounded_limit","circuit_open","handler_unavailable","content_filter","request_failure","runtime_failure","rejected","reject","rejected_reverted","revert_failed","stale_ask_repair","pane_show_failed","pane_show_failed_final","pane_visible_still_false","header_empty_while_waiting","header_stale_while_idle","header_suffix_after_waiting","header_forbidden_waiting_text","header_not_waiting_only","out_of_order","journal_failed","gateway_exception","privacy_blocked","ask_blocked_write","ask_mode_blocked","warn_blocked","plan_submit_failed_visible","snapshot_failed","rollback_failed","check_failed","check_error","gate_reject","before_write_rejected","needs_repair","readback_mismatch"}.Contains(status)) code="recorded_failure";
                    else if(name=="ui_dispatcher_gap") code="ui_delay_observed";
                    else if((long?)e["elapsedMs"]>=15000 && name!="request_complete" && name!="request_abort" && !longStageReported) { code="long_stage_observed"; longStageReported=true; }
                // The 256-finding cap was silent: summary counts
                // under-reported with no omission marker.
                    if(code!=null) addFinding(code,e,"observed");
                }
                if(started && !terminal)
                    addFinding("request_without_terminal_event",segment[segment.Count-1],"incomplete_evidence");
                // A terminal event does not prove every stage ended:
                // a *_start with no *_end is incomplete evidence even
                // when request_complete was recorded. Queue FIFO
                // keeps parallel same-tool stages distinct.
                foreach(var e in pending.Values.SelectMany(q=>q))
                        addFinding("stage_without_end_event",e,"incomplete_evidence");
                var request=new JObject();
                request["traceId"]=group.Key.StartsWith("no-trace#",StringComparison.Ordinal)
                    ? "no-trace" : group.Key.Split('|')[0];
                request["sessionId"]=segment[0]["sessionId"];
                request["host"]=segment[0]["host"];
                request["segment"]=segmentIndex++;
                request["findingsTruncated"]=findingsTruncated;
                var ftbc=new JObject(); foreach(var kv in findingsTruncatedByCode) ftbc[kv.Key]=kv.Value; request["findingsTruncatedByCode"]=ftbc;
                request["state"]=!started?"partial_trace":terminal?"terminal_event_recorded":"no_terminal_event";
                request["findings"]=findings;
                request["omittedFindings"]=findingsTruncated;
                request["timeline"]=timeline; requests.Add(request);
                }
            }
            var report=new JObject(); report["schema"]=1; report["generatedUtc"]=DateTime.UtcNow.ToString("o");
            report["coreVersion"]=typeof(DiagnosticReport).Assembly.GetName().Version.ToString(2);
            report["retainedEvents"]=retained.Count; report["ignoredEvents"]=ignored; report["evictedEvents"]=evicted; report["omittedTraces"]=omitted;
            report["droppedEvents"]=ignored+evicted+omittedEvents; report["strippedStatusFields"]=strippedStatus;
            report["omittedTraceEvents"]=omittedTraceEvents;
            report["omittedEvents"]=omittedEvents;
            report["timelineEvents"]=retained.Count-omittedEvents;
            report["limitations"]="A missing end event may mean an active request, log rotation, interruption or crash; it does not prove a root cause. Timing thresholds are diagnostic heuristics. No document, prompt, endpoint, model ID, raw exception or credential content is exported.";
            var allFindings=requests.OfType<JObject>().SelectMany(r=>((JArray)r["findings"]).OfType<JObject>()).ToList();
            var summary=new JObject();summary["traces"]=requests.OfType<JObject>().Select(r=>(string)r["traceId"]).Distinct().Count();summary["segments"]=requests.Count;
            summary["findingsTruncated"]=requests.OfType<JObject>().Sum(r=>r["findingsTruncated"]==null?0:(int)r["findingsTruncated"]);
            summary["omittedTraces"]=omitted;
            // traces (distinct ids) and omittedTraces (groups)
            // are different units and never reconciled.
            summary["totalGroups"]=groups.Count;
            summary["keptGroups"]=groups.Count-omitted;
            summary["omittedGroups"]=omitted;
            summary["distinctTraces"]=summary["traces"];
            var truncByCode=new JObject();
            foreach(var r in requests.OfType<JObject>())
            {
                var m=r["findingsTruncatedByCode"] as JObject;
                if(m==null) continue;
                foreach(var prop in m.Properties())
                    // Parenthesized: ?? binds looser than +, so
                    // the unparenthesized form kept only the
                    // FIRST segment's truncated count per code.
                    truncByCode[prop.Name]=
                        ((int?)truncByCode[prop.Name]??0)+
                        (int)prop.Value;
            }
            summary["findingsTruncatedByCode"]=truncByCode;
            summary["totalFindings"]=allFindings.Count+
                (int)summary["findingsTruncated"];
            foreach(string code in new[]{"recorded_failure","ambiguous_outcome","ui_delay_observed","result_not_verified","execution_plan_rejected","request_without_terminal_event","stage_without_end_event","long_stage_observed","tool_protocol_rejected","page_setup_warning_continued"})
            {
                summary[code]=allFindings.Count(f=>(string)f["code"]==code);
                // Retained-only per-code counts never reconciled
                // with totalFindings (which includes truncated):
                // publish the true per-code total beside it.
                summary[code+"Total"]=(int)summary[code]+
                    ((int?)truncByCode[code]??0);
            }
            report["summary"]=summary;
            var guide=new JObject();guide["ambiguous_outcome"]="نتیجه مبهم است و موفقیت محسوب نمی‌شود؛ با خواندن دوباره بررسی شود.";
            guide["recorded_failure"]="خطا در این مرحله ثبت شده؛ کد خطا و نخستین شکست را بررسی کنید.";
            guide["ui_delay_observed"]="تأخیر رابط مشاهده شده؛ به‌تنهایی علت هنگ را ثابت نمی‌کند.";
            guide["result_not_verified"]="درستی نتیجه تأیید نشده؛ بررسی بومی و مرحلهٔ ساخت را مقایسه کنید.";
            guide["request_without_terminal_event"]="پایان درخواست ثبت نشده؛ درخواست فعال، قطع یا چرخش لاگ هم ممکن است.";
            guide["stage_without_end_event"]="شروع مرحله ثبت شده اما پایان آن در دادهٔ موجود نیست.";
            guide["long_stage_observed"]="مدت مرحله بیش از آستانهٔ تشخیصی بوده؛ الزاماً باگ نیست.";
            guide["tool_protocol_rejected"]="فراخوانی ابزار رد شده؛ مسیر پروتکل و طرح اجرا بررسی شود.";
            guide["execution_plan_rejected"]="طرح اجرا رد شده؛ دلیل رد و نخستین مرحلهٔ نامعتبر بررسی شود.";
            guide["page_setup_warning_continued"]="تنظیم صفحه هشدار داده و ادامه یافته؛ ذره‌های page_setup بررسی شود.";
            report["readingGuide"]=guide;report["requests"]=requests; return report;
        }
        private static JObject Finding(string code,JObject e,string evidence)
        {
            var o=new JObject();o["code"]=code;o["evidence"]=evidence;o["event"]=e["event"];
            // "model" is deliberately absent: model IDs are never
            // exported (see Clean/limitations), even in findings.
            foreach(string key in new[]{"tool","capability","skill","mode","outcome","category","host","tsUtc","elapsedMs","errorCode","processId","hresult","critical","stage","sheet","range","property","provider","rootCause","phase","step","target","successfulWrites","failedWrites","verified","hresultHex","exceptionType","valueKind","expected","observed","before","explicit","continued","activityId","transition","fromState","toState","stepId","stepIndex","stepCount","attempt","checkKind","checkKinds","checkCount","provenance","aspect","surface","click","suppressedRepeats","properties","generation","lines","stepMs","totalMs","rejections","truncated","originalChars","recordedChars","previousPhase","previousElapsedMs","phaseElapsedMs","waitingFor"}) if(e[key]!=null) o[key]=e[key].DeepClone();
            return o;
        }
        internal static int LastCleanDroppedFields;
        private static JObject Clean(JObject raw, ref int strippedStatus)
        {
            // Case variants (host:"excel", status:"Failed",
            // uppercase-hex ids) were stripped silently --
            // host loss merged Excel/Word groups, the exact
            // merge grouping exists to prevent. Canonicalize.
            if(raw==null || raw["event"]==null || raw["event"].Type!=JTokenType.String) return null;
            string eventName=((string)raw["event"]).Trim().ToLowerInvariant();
            if(!Events.Contains(eventName)) return null;
            string trace=raw["traceId"]!=null && raw["traceId"].Type==JTokenType.String?((string)raw["traceId"]).Trim().ToLowerInvariant():null;
            if(trace!="no-trace" && (trace==null || !Regex.IsMatch(trace,"\\A[0-9a-f]{16}\\z"))) return null;
            var e=new JObject();e["traceId"]=trace;e["event"]=eventName;
            if(raw["sessionId"]!=null && raw["sessionId"].Type==JTokenType.String && Regex.IsMatch(((string)raw["sessionId"]).Trim().ToLowerInvariant(),"\\A[0-9a-f]{16}\\z")) e["sessionId"]=((string)raw["sessionId"]).Trim().ToLowerInvariant();
            long seqValue;
            if(raw["seq"]!=null && long.TryParse(raw["seq"].ToString(),out seqValue) && seqValue>=0) e["seq"]=seqValue;
            if(raw["provider"]!=null && raw["provider"].Type==JTokenType.String &&
                new[]{"custom","agentrouter","kilo","zai","cohere","qwen","sambanova","nvidia","siliconflow","cloudflare","gemini","groq","openrouter","mistral","huggingface","cerebras","ollama","lmstudio"}.Contains(((string)raw["provider"]).Trim().ToLowerInvariant())) e["provider"]=((string)raw["provider"]).Trim().ToLowerInvariant();
            DateTime stamp;
            // JObject.Parse (the Collect path) converts ISO tsUtc to
            // a Date token; requiring String silently dropped every
            // timestamp. Unspecified kind is UTC, not local.
            if(raw["tsUtc"]!=null && raw["tsUtc"].Type==JTokenType.Date)
                e["tsUtc"]=((DateTime)raw["tsUtc"]).ToUniversalTime().ToString("o");
            else if(raw["tsUtc"]!=null && raw["tsUtc"].Type==JTokenType.String && DateTime.TryParse((string)raw["tsUtc"],CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out stamp)) e["tsUtc"]=(stamp.Kind==DateTimeKind.Unspecified?DateTime.SpecifyKind(stamp,DateTimeKind.Utc):stamp.ToUniversalTime()).ToString("o");
            if(raw["truncated"]!=null && raw["truncated"].Type==JTokenType.Boolean) e["truncated"]=raw["truncated"].DeepClone();
            foreach(string key in new[]{"elapsedMs","thread","processId"})
            {
                long n;
                // Float JSON numbers (20000.0) were dropped
                // silently, losing duration/long-stage evidence.
                if(raw[key]!=null && raw[key].Type==JTokenType.Float)
                { double dv=(double)raw[key]; if(!double.IsNaN(dv) && !double.IsInfinity(dv) && dv>=0 && dv<=9.0e15) e[key]=(long)Math.Round(dv); }
                else if(raw[key]!=null && (raw[key].Type==JTokenType.Integer || raw[key].Type==JTokenType.String) && long.TryParse(raw[key].ToString().Trim(),out n) && n>=0) e[key]=n;
            }
            if(raw["host"]!=null && raw["host"].Type==JTokenType.String)
            {
                // "Power Point" / "Microsoft Excel" lost the
                // host, merging groups grouping exists to split.
                string h=((string)raw["host"]).Trim().Replace(" ","").Replace(".","");
                if(h.StartsWith("microsoft",StringComparison.OrdinalIgnoreCase)) h=h.Substring(9);
                if(string.Equals(h,"excel",StringComparison.OrdinalIgnoreCase)) e["host"]="Excel";
                else if(string.Equals(h,"word",StringComparison.OrdinalIgnoreCase)) e["host"]="Word";
                else if(string.Equals(h,"powerpoint",StringComparison.OrdinalIgnoreCase)) e["host"]="PowerPoint";
            }
            if(raw["tool"]!=null && raw["tool"].Type==JTokenType.String && (ToolNames.IsWhitelisted((string)raw["tool"]) || new[]{"cell_value","formula","heading","table","no_errors","format","text","paragraph_style","table_count","table_content","paragraph_format","slide_count","shape_bounds","text_alignment","page_setup"}.Contains((string)raw["tool"]))) e["tool"]=raw["tool"].DeepClone();
            if(raw["status"]!=null && raw["status"].Type==JTokenType.String && (Statuses.Contains(((string)raw["status"]).Trim().ToLowerInvariant()) || ((eventName=="ui_click" || eventName=="chat_text") && Regex.IsMatch(((string)raw["status"]).Trim().ToLowerInvariant(),"\\A[a-z0-9_]{1,60}\\z")))) e["status"]=((string)raw["status"]).Trim().ToLowerInvariant();
            else if(raw["status"]!=null) strippedStatus++; // unknown status stripped by whitelist: counted, never silent
            // Structured particles: ids/enums only, pattern-validated.
            if(raw["capability"]!=null && raw["capability"].Type==JTokenType.String && Regex.IsMatch((string)raw["capability"],@"\A[a-z0-9_]{1,50}\.[a-z0-9_]{1,49}\z")) e["capability"]=raw["capability"].DeepClone();
            if(raw["skill"]!=null && raw["skill"].Type==JTokenType.String && Regex.IsMatch((string)raw["skill"],@"\A[a-z0-9][a-z0-9+\-]{0,79}\z")) e["skill"]=raw["skill"].DeepClone();
            if(raw["mode"]!=null && raw["mode"].Type==JTokenType.String && new[]{"plan","ask","edit","agent","full"}.Contains(((string)raw["mode"]).Trim().ToLowerInvariant())) e["mode"]=((string)raw["mode"]).Trim().ToLowerInvariant();
            if(raw["outcome"]!=null && raw["outcome"].Type==JTokenType.String && new[]{"success","failure","ambiguous","other"}.Contains(((string)raw["outcome"]).Trim().ToLowerInvariant())) e["outcome"]=((string)raw["outcome"]).Trim().ToLowerInvariant();
            if(raw["category"]!=null && raw["category"].Type==JTokenType.String &&
                ((string)raw["category"]).Trim().ToLowerInvariant().StartsWith("audit_",StringComparison.Ordinal) &&
                Regex.IsMatch(((string)raw["category"]).Trim().ToLowerInvariant(),@"\Aaudit_[a-z0-9_]+\z")) e["category"]=((string)raw["category"]).Trim().ToLowerInvariant();
            else if(raw["category"]!=null && raw["category"].Type==JTokenType.String && new[]{"install","uninstall","startup","ribbon","pane","ui","activity","settings","provider","model","skill","plan","confirmation","stage","reveal","verify","undo","performance","tool","formula","export","chat","error","request","general","imperfection","update","database","self_check","vsto_load","com","network","localization","unhandled","monitor","monitor_intelligence","audit"}.Contains(((string)raw["category"]).Trim().ToLowerInvariant())) e["category"]=((string)raw["category"]).Trim().ToLowerInvariant();
            int hr;
            if(raw["hresult"]!=null && raw["hresult"].Type==JTokenType.Integer && int.TryParse(raw["hresult"].ToString(),out hr)) e["hresult"]=hr;
            foreach(string key in new[]{"stage","sheet","range","property","rootCause","phase","step","target","hresultHex","exceptionType","valueKind","expected","observed","before","transition","fromState","toState","stepId","checkKind","checkKinds","provenance","aspect","surface","previousPhase","waitingFor"})
            {
                if(raw[key]==null || raw[key].Type!=JTokenType.String) continue;
                string particle=(string)raw[key];
                // Charset alone admitted endpoints/paths verbatim
                // (stage=https://host/v1, target=C:/Users/...):
                // slash is only a stage fraction (1/3), a drive
                // colon or scheme is never a particle.
                bool pathLike=particle.IndexOf("://",StringComparison.Ordinal)>=0
                    || Regex.IsMatch(particle,@"\A[A-Za-z]:")
                    || (particle.IndexOf('/')>=0 && !Regex.IsMatch(particle,@"\A[0-9]+/[0-9]+\z"))
                    // Bare hostname (api.example.com,
                    // internal.corp.local) has no scheme/slash
                    // yet is exactly the endpoint host the
                    // export promises never to carry. Dotted
                    // particles that are not host-shaped
                    // (System.Net.Http..., fit.to.pages) keep
                    // flowing: host labels + a known TLD tail.
                    || Regex.IsMatch(particle,@"\A[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+\.(com|net|org|io|dev|ai|app|cloud|local|internal|corp|lan|home|af|co|me|info|biz|xyz|online|site|tech|gov|edu)\z",RegexOptions.IgnoreCase);
                // Charset admitted phone/IBAN/host:port/name
                // particles verbatim; export-redact the value.
                // Collect Cleans then Analyze re-Cleans: a
                // particle already redacted on pass 1
                // (<redacted-phone>) must survive pass 2, not
                // vanish on the <> charset with no counter.
                if(!pathLike && particle.Length<=100 && Regex.IsMatch(particle,@"\A(?:[A-Za-z0-9_\-\.\+/:$!,]|<redacted(?:-[a-z-]+)?>)+\z")) e[key]=LogRedactor.RedactForExport(particle);
            }
            // Model ID is never exported (see limitations): a
            // token-shaped secret placed in "model" must not leak
            // through the sanitized report. It stays in the
            // internal BugMonitor/journal structured fields only.
            foreach(string key in new[]{"successfulWrites","failedWrites","activityId","stepIndex","stepCount","attempt","checkCount","click","suppressedRepeats","properties","generation","lines","stepMs","totalMs","rejections","originalChars","recordedChars","previousElapsedMs","phaseElapsedMs"})
            {
                long n;
                if(raw[key]!=null && long.TryParse(raw[key].ToString(),out n) && n>=0 && n<=100000000) e[key]=n;
            }
            if(raw["critical"]!=null && raw["critical"].Type==JTokenType.Boolean) e["critical"]=raw["critical"].DeepClone();
            foreach(string key in new[]{"verified","explicit","continued"})
            {
                bool b;
                if(raw[key]!=null && bool.TryParse(raw[key].ToString(),out b)) e[key]=b;
            }
            ErrorCode error;
            // ErrorCode.None is not an error: exporting it made
            // every such event a recorded_failure finding.
            if(raw["errorCode"]!=null && raw["errorCode"].Type==JTokenType.String && Enum.TryParse((string)raw["errorCode"],out error) && Enum.IsDefined(typeof(ErrorCode),error) && error!=ErrorCode.None) e["errorCode"]=error.ToString();
            // Dropped-field accounting: whitelist drops were silent.
            int droppedFields=0;
            foreach(var prop in raw.Properties())
                if(e[prop.Name]==null && prop.Name!="event" &&
                   prop.Name!="operation" && prop.Name!="summary" &&
                   prop.Name!="detail" && prop.Name!="message" &&
                   prop.Name!="chatText" &&
                   prop.Name!="userVisibleText" &&
                   prop.Name!="breadcrumbs" && prop.Name!="stack")
                    droppedFields++;
            if(droppedFields>0) e["droppedFields"]=droppedFields;
            LastCleanDroppedFields=droppedFields;
            return e;
        }
        public static JObject Collect()
        {
            int malformed=0, skippedFiles=0, dropped=0, strippedStatusTotal=0, truncatedMarkers=0, tailTruncatedFiles=0; long discardedHeadBytes=0; var rows=new List<JObject>();
            foreach(string name in new[]{"runtime-events.jsonl.3","runtime-events.jsonl.2","runtime-events.jsonl.1","runtime-events.jsonl"})
            {
                string path=Path.Combine(Logger.LogsDir,name); if(!File.Exists(path)) continue;
                try
                {
                    using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                    {
                        // Tail, never head: reading only the first
                        // 100k lines / skipping >32MB files omitted
                        // the NEWEST terminal evidence and produced
                        // false request_without_terminal findings.
                        bool tail=false;
                        // Head discard is accounted separately:
                        // conflating it with unreadable files left
                        // retained+dropped+malformed far below the
                        // real line count with no field explaining
                        // the gap.
                        if(file.Length>32L*1024*1024) { discardedHeadBytes+=file.Length-32L*1024*1024; file.Seek(-32L*1024*1024,SeekOrigin.End); tail=true; tailTruncatedFiles++; }
                        using(var reader=new StreamReader(file))
                        {
                            if(tail) reader.ReadLine(); // partial first line
                            var fileRows=new List<JObject>();
                            int lines=0; string line;
                            while((line=reader.ReadLine())!=null)
                            {
                                lines++;
                                if(line.Length>65536) {malformed++;continue;}
                                try { var parsed=JObject.Parse(line); if(parsed["truncated"]!=null && parsed["truncated"].Type==JTokenType.Boolean && (bool)parsed["truncated"] && (parsed["event"]==null || (parsed["originalChars"]!=null && parsed["summary"]==null && parsed["recordedChars"]==null && parsed["text"]==null && parsed["chatText"]==null && parsed["detail"]==null && parsed["message"]==null && parsed["userVisibleText"]==null && parsed["breadcrumbs"]==null))) { truncatedMarkers++; continue; } int stripped=0; var row=Clean(parsed, ref stripped); strippedStatusTotal+=stripped; if(row!=null) fileRows.Add(row);else malformed++; }
                                catch {malformed++;}
                                if(fileRows.Count>40000) {fileRows.RemoveRange(0,10000);dropped+=10000;}
                            }
                            // >100k lines fully read is not
                            // unreadable/truncated; row caps
                            // already count discarded rows.
                            rows.AddRange(fileRows);
                            if(rows.Count>30000) {int excess=rows.Count-30000; rows.RemoveRange(0,excess); dropped+=excess;}
                        }
                    }
                }
                catch(IOException) {skippedFiles++;}
                catch(UnauthorizedAccessException) {skippedFiles++;}
            }
            var report=Analyze(rows); report["unreadableOrTruncatedFiles"]=skippedFiles;report["tailTruncatedFiles"]=tailTruncatedFiles;report["discardedHeadBytes"]=discardedHeadBytes;report["malformedOrUnknownLines"]=malformed;report["truncatedEventMarkers"]=truncatedMarkers; report["strippedStatusFields"]=(long)(report["strippedStatusFields"]??0)+strippedStatusTotal;report["discardedOlderEvents"]=dropped; report["droppedEvents"]=(long)report["droppedEvents"]+dropped;
            try {
                using(var binary=File.OpenRead(typeof(DiagnosticReport).Assembly.Location))
                using(var sha=SHA256.Create()) report["currentCoreSha256"]=LogRedactor.RemoveChars(BitConverter.ToString(sha.ComputeHash(binary)),'-').ToLowerInvariant();
            } catch { report["currentCoreFingerprintUnavailable"]=true; }
            return report;
        }
    }
}
