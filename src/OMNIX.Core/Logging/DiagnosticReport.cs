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
            "plan_transition","skill_transition","imperfection","postcondition_passed" }, StringComparer.Ordinal);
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
            "gate_reject","gate_auto_loaded","gate_auto_continue","loaded","resumed"
        }, StringComparer.Ordinal);
        public static JObject Analyze(IEnumerable<JObject> input)
        {
            var retained=new Queue<JObject>(); int ignored=0, evicted=0;
            foreach(var raw in input ?? Enumerable.Empty<JObject>())
            {
                var clean=Clean(raw); if(clean==null) {ignored++; continue;}
                retained.Enqueue(clean); if(retained.Count>MaxRetainedEvents) {retained.Dequeue(); evicted++;}
            }
            var requests=new JArray();
            var groups=retained.GroupBy(e => (string)e["traceId"]).ToList();
            int omitted=Math.Max(0,groups.Count-1000);
            foreach(var group in groups.Skip(omitted))
            {
                var timeline=new JArray(group.Select(e=>e.DeepClone()));
                var findings=new JArray(); int omittedFindings=0;
                var pending=new Dictionary<string,JObject>();
                bool started=false, terminal=false;
                foreach(var e in group)
                {
                    string name=(string)e["event"], tool=(string)e["tool"]??"", status=(string)e["status"];
                    if(name=="request_start") started=true;
                    if(name=="request_complete" || name=="request_abort") terminal=true;
                    if(name!="request_start" && name.EndsWith("_start",StringComparison.Ordinal)) pending[name+"|"+tool]=e;
                    if(name.EndsWith("_end",StringComparison.Ordinal)) pending.Remove(name.Substring(0,name.Length-4)+"_start|"+tool);
                    if(name=="executor_dispatch") pending["executor|"+tool]=e;
                    if(name=="executor_result") pending.Remove("executor|"+tool);
                    string code=null;
                    // Specific codes before generic ones: incomplete
                    // write_verification and page_setup apply_failed
                    // were swallowed by ambiguous/recorded_failure and
                    // their dedicated codes were unreachable.
                    if(name=="write_verification" && status=="incomplete") code="result_not_verified";
                    else if(name=="page_setup" && new[]{"warning_continued","apply_failed","readback_mismatch","rollback_failed","snapshot_failed"}.Contains(status)) code="page_setup_warning_continued";
                    else if((string)e["outcome"]=="ambiguous" || new[]{"ambiguous","ambiguous_unverified","uncertain","unverified","unknown_outcome","no_verified_progress","final_before_readback","model_tools_not_verified","partial","incomplete"}.Contains(status)) code="ambiguous_outcome";
                    else if(e["errorCode"]!=null || new[]{"error","exception","omnix_error","failed","blocked","not_shown","verification_failed","apply_failed","final_verify_failed","incomplete_visible","plan_submit_failed_visible"}.Contains(status)) code="recorded_failure";
                    else if(name=="ui_dispatcher_gap") code="ui_delay_observed";
                    else if(name=="execution_plan_reject") code="execution_plan_rejected";
                    else if(name=="tool_protocol_reject") code="tool_protocol_rejected";
                    else if((long?)e["elapsedMs"]>=15000 && name!="request_complete" && name!="request_abort") code="long_stage_observed";
                    // The 256-finding cap was silent: summary counts
                    // under-reported with no omission marker.
                    if(code!=null)
                    {
                        if(findings.Count<256) findings.Add(Finding(code,e,"observed"));
                        else omittedFindings++;
                    }
                }
                if(started && !terminal)
                {
                    if(findings.Count<256) findings.Add(Finding("request_without_terminal_event",group.Last(),"incomplete_evidence"));
                    else omittedFindings++;
                }
                // A terminal event does not prove every stage ended:
                // a *_start with no *_end is incomplete evidence even
                // when request_complete was recorded.
                if(started)
                    foreach(var e in pending.Values)
                    {
                        if(findings.Count<256) findings.Add(Finding("stage_without_end_event",e,"incomplete_evidence"));
                        else omittedFindings++;
                    }
                var request=new JObject(); request["traceId"]=group.Key;
                request["state"]=!started?"partial_trace":terminal?"terminal_event_recorded":"no_terminal_event";
                request["findings"]=findings;
                request["omittedFindings"]=omittedFindings;
                request["timeline"]=timeline; requests.Add(request);
            }
            var report=new JObject(); report["schema"]=1; report["generatedUtc"]=DateTime.UtcNow.ToString("o");
            report["coreVersion"]=typeof(DiagnosticReport).Assembly.GetName().Version.ToString(2);
            report["retainedEvents"]=retained.Count; report["ignoredEvents"]=ignored; report["evictedEvents"]=evicted; report["omittedTraces"]=omitted;
            report["droppedEvents"]=ignored+evicted;
            report["limitations"]="A missing end event may mean an active request, log rotation, interruption or crash; it does not prove a root cause. Timing thresholds are diagnostic heuristics. No document, prompt, endpoint, model ID, raw exception or credential content is exported.";
            var allFindings=requests.OfType<JObject>().SelectMany(r=>((JArray)r["findings"]).OfType<JObject>()).ToList();
            var summary=new JObject();summary["traces"]=requests.Count;
            foreach(string code in new[]{"recorded_failure","ambiguous_outcome","ui_delay_observed","result_not_verified","execution_plan_rejected","request_without_terminal_event","stage_without_end_event","long_stage_observed","tool_protocol_rejected","page_setup_warning_continued"})
                summary[code]=allFindings.Count(f=>(string)f["code"]==code);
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
            report["readingGuide"]=guide;report["requests"]=requests; return report;
        }
        private static JObject Finding(string code,JObject e,string evidence)
        {
            var o=new JObject();o["code"]=code;o["evidence"]=evidence;o["event"]=e["event"];
            // "model" is deliberately absent: model IDs are never
            // exported (see Clean/limitations), even in findings.
            foreach(string key in new[]{"tool","capability","skill","mode","outcome","category","host","tsUtc","elapsedMs","errorCode","processId","hresult","critical","stage","sheet","range","property","provider","rootCause","phase","step","target","successfulWrites","failedWrites","verified","hresultHex","exceptionType","valueKind","expected","observed","before","explicit","activityId","transition","fromState","toState","stepId","stepIndex","stepCount","attempt","checkKind","checkKinds","checkCount","provenance","aspect","surface"}) if(e[key]!=null) o[key]=e[key].DeepClone();
            return o;
        }
        private static JObject Clean(JObject raw)
        {
            if(raw==null || raw["event"]==null || raw["event"].Type!=JTokenType.String || !Events.Contains((string)raw["event"])) return null;
            string trace=raw["traceId"]!=null && raw["traceId"].Type==JTokenType.String?(string)raw["traceId"]:null;
            if(trace!="no-trace" && (trace==null || !Regex.IsMatch(trace,"\\A[0-9a-f]{16}\\z"))) return null;
            var e=new JObject();e["traceId"]=trace;e["event"]=raw["event"].DeepClone();
            if(raw["provider"]!=null && raw["provider"].Type==JTokenType.String &&
                new[]{"custom","agentrouter","kilo","zai","cohere","qwen","sambanova","nvidia","siliconflow","cloudflare","gemini","groq","openrouter","mistral","huggingface","cerebras","ollama","lmstudio"}.Contains((string)raw["provider"])) e["provider"]=raw["provider"].DeepClone();
            DateTime stamp;
            // JObject.Parse (the Collect path) converts ISO tsUtc to
            // a Date token; requiring String silently dropped every
            // timestamp from the exported timeline.
            if(raw["tsUtc"]!=null && raw["tsUtc"].Type==JTokenType.Date)
                e["tsUtc"]=((DateTime)raw["tsUtc"]).ToUniversalTime().ToString("o");
            else if(raw["tsUtc"]!=null && raw["tsUtc"].Type==JTokenType.String && DateTime.TryParse((string)raw["tsUtc"],CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out stamp)) e["tsUtc"]=stamp.ToUniversalTime().ToString("o");
            foreach(string key in new[]{"elapsedMs","thread","processId"})
            {
                long n;
                if(raw[key]!=null && raw[key].Type==JTokenType.Integer && long.TryParse(raw[key].ToString(),out n) && n>=0) e[key]=n;
            }
            if(raw["host"]!=null && raw["host"].Type==JTokenType.String && new[]{"Excel","Word","PowerPoint"}.Contains((string)raw["host"])) e["host"]=raw["host"].DeepClone();
            if(raw["tool"]!=null && raw["tool"].Type==JTokenType.String && (ToolNames.IsWhitelisted((string)raw["tool"]) || new[]{"cell_value","formula","heading","table","no_errors","format","text","paragraph_style","table_count","table_content","paragraph_format","slide_count","shape_bounds","text_alignment","page_setup"}.Contains((string)raw["tool"]))) e["tool"]=raw["tool"].DeepClone();
            if(raw["status"]!=null && raw["status"].Type==JTokenType.String && Statuses.Contains((string)raw["status"])) e["status"]=raw["status"].DeepClone();
            // Structured particles: ids/enums only, pattern-validated.
            if(raw["capability"]!=null && raw["capability"].Type==JTokenType.String && Regex.IsMatch((string)raw["capability"],@"\A[a-z0-9_]+\.[a-z0-9_]+\z")) e["capability"]=raw["capability"].DeepClone();
            if(raw["skill"]!=null && raw["skill"].Type==JTokenType.String && Regex.IsMatch((string)raw["skill"],@"\A[a-z0-9][a-z0-9+\-]*\z")) e["skill"]=raw["skill"].DeepClone();
            if(raw["mode"]!=null && raw["mode"].Type==JTokenType.String && new[]{"plan","ask","edit","agent"}.Contains((string)raw["mode"])) e["mode"]=raw["mode"].DeepClone();
            if(raw["outcome"]!=null && raw["outcome"].Type==JTokenType.String && new[]{"success","failure","ambiguous","other"}.Contains((string)raw["outcome"])) e["outcome"]=raw["outcome"].DeepClone();
            if(raw["category"]!=null && raw["category"].Type==JTokenType.String && new[]{"install","uninstall","startup","ribbon","pane","ui","activity","settings","provider","model","skill","plan","confirmation","stage","reveal","verify","undo","performance","tool","formula","export","chat","error","request","general","imperfection","update"}.Contains((string)raw["category"])) e["category"]=raw["category"].DeepClone();
            int hr;
            if(raw["hresult"]!=null && raw["hresult"].Type==JTokenType.Integer && int.TryParse(raw["hresult"].ToString(),out hr)) e["hresult"]=hr;
            foreach(string key in new[]{"stage","sheet","range","property","rootCause","phase","step","target","hresultHex","exceptionType","valueKind","expected","observed","before","transition","fromState","toState","stepId","checkKind","checkKinds","provenance","aspect","surface"})
                if(raw[key]!=null && raw[key].Type==JTokenType.String && Regex.IsMatch((string)raw[key],@"\A[A-Za-z0-9_\-\.\+/:$!]{1,100}\z")) e[key]=raw[key].DeepClone();
            // Model ID is never exported (see limitations): a
            // token-shaped secret placed in "model" must not leak
            // through the sanitized report. It stays in the
            // internal BugMonitor/journal structured fields only.
            foreach(string key in new[]{"successfulWrites","failedWrites","activityId","stepIndex","stepCount","attempt","checkCount"})
            {
                long n;
                if(raw[key]!=null && long.TryParse(raw[key].ToString(),out n) && n>=0 && n<=100000000) e[key]=n;
            }
            if(raw["critical"]!=null && raw["critical"].Type==JTokenType.Boolean) e["critical"]=raw["critical"].DeepClone();
            foreach(string key in new[]{"verified","explicit"})
            {
                bool b;
                if(raw[key]!=null && bool.TryParse(raw[key].ToString(),out b)) e[key]=b;
            }
            ErrorCode error;
            if(raw["errorCode"]!=null && raw["errorCode"].Type==JTokenType.String && Enum.TryParse((string)raw["errorCode"],out error) && Enum.IsDefined(typeof(ErrorCode),error)) e["errorCode"]=error.ToString();
            return e;
        }
        public static JObject Collect()
        {
            int malformed=0, skippedFiles=0, dropped=0; var rows=new List<JObject>();
            foreach(string name in new[]{"runtime-events.jsonl.1","runtime-events.jsonl"})
            {
                string path=Path.Combine(Logger.LogsDir,name); if(!File.Exists(path)) continue;
                try
                {
                    using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                    {
                        if(file.Length>32L*1024*1024) {skippedFiles++;continue;}
                        using(var reader=new StreamReader(file))
                        {
                            int lines=0; string line;
                            while((line=reader.ReadLine())!=null && lines++<100000)
                            {
                                if(line.Length>65536) {malformed++;continue;}
                                try { var row=Clean(JObject.Parse(line));if(row!=null) rows.Add(row);else malformed++; }
                                catch {malformed++;}
                                if(rows.Count>20000) {rows.RemoveRange(0,1000);dropped+=1000;}
                            }
                            if(lines>100000) skippedFiles++;
                        }
                    }
                }
                catch(IOException) {skippedFiles++;}
                catch(UnauthorizedAccessException) {skippedFiles++;}
            }
            var report=Analyze(rows); report["unreadableOrTruncatedFiles"]=skippedFiles;report["malformedOrUnknownLines"]=malformed;report["discardedOlderEvents"]=dropped;
            try {
                using(var binary=File.OpenRead(typeof(DiagnosticReport).Assembly.Location))
                using(var sha=SHA256.Create()) report["currentCoreSha256"]=LogRedactor.RemoveChars(BitConverter.ToString(sha.ComputeHash(binary)),'-').ToLowerInvariant();
            } catch { report["currentCoreFingerprintUnavailable"]=true; }
            return report;
        }
    }
}
