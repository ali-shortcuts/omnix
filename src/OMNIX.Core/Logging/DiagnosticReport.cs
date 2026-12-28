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
            "activity","activity_display","activity_header","database_apply","database_stage",
            "ui_click","request_phase","provider_timeout",
            "deterministic_fallback","citation_navigate","request_scope",
            "detect_models","test_models","model_probe","probe_local",
            "settings_change","settings_save","settings_model_changed",
            "settings_model_keep","settings_model_selected",
            "settings_provider_changed","settings_language_changed",
            "settings_theme_changed","pane_visibility","pane_show_requested",
            "pane_show_failed","pane_show_failed_final","pane_visible_still_false","pane_visible_verified", // mon2207d26: success twin was whitelist-dropped
            "pane_create_start","pane_create_ok","pane_create_null","pane_create_fallback",
            // Export outcome particles + formula work:
            "export_diagnostics","export_recipes","export_report",
            "formula_apply","formula_verify","page_setup","execution_plan","monitor_intelligence",
            "plan_transition","skill_transition","imperfection","postcondition_passed",
            // mon0007: emitted guard/repair/route/learning
            // particles were rejected wholesale by the export.
            "alignment_guard","capability_evidence","tool_protocol_repair","proactive_audit","dual_monitor_disagreement",
            "intent_route","knowledge_update","learning_pause",
            "learning_delete","recipes_import",
            // mon0307: ribbon/chat particles were dropped
            // wholesale (only their category names were known).
            // chat_text exports metadata only; Clean never copies
            // the text field.
            "chat_text","user_visible_outcome","ribbon_click",
            "ribbon_open_workspace","ribbon_open_settings",
            "ribbon_load",
            // mon1237: emitted settings particles were
            // dropped wholesale (connection-test failures
            // invisible in the export).
            "settings_connection_test","settings_pending_save",
            "settings_api_key_changed","settings_api_key_rejected","settings_external_applied",
            "settings_provider_preset_applied",
            "settings_api_key_focused",
            // Integration whitelist union (v0.2 merge):
            "activity_chronology","activity_header_guard","journal_sink_failure","stop_latency"
        }, StringComparer.Ordinal);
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
            "mode_save_failed_reverted","failed_write_text",
            "failed_not_started_fallthrough","scope_error_visible",
            "gate_reject","gate_auto_loaded","gate_auto_continue","loaded","resumed",
            // mon0007: terminal statuses stripped from export.
            "no_model_selected","output_truncated","intent_route",
            "intent_route_cancelled","intent_route_failed",
            "deterministic_fallback","deterministic_fallback_cancelled",
            "deterministic_fallback_failed",
            // mon0307: chat roles + ribbon outcomes.
            "user","assistant","system","workspace","toggled",
            "pane_unavailable",
            // mon1237: live statuses stripped from retained
            // events (chat role, refusal, probe complete,
            // provider none, api-key changed).
            "model","refusal","deterministic_build","complete",
            "none","changed","cleared","save_failed","disagreement",
            "header_suffix_after_waiting",
            "header_forbidden_waiting_text",
            "header_not_waiting_only",
            // Integration whitelist union (v0.2 merge):
            "alignment_guard","ambiguous_refusal","created","deleted","duplicate_suppressed","execution_plan","failover","failure","gateway_exception","header_empty_while_waiting","header_ok","header_stale_while_idle","imported","loaded_waiting_build","monitor_divergence","no_valid_answer","offline","ok","out_of_order","paused","recorded","remote_changed","restored","retry","sink_dropped","skill_load","stale_ask_repair","starting","streaming","superseded","superseded_by_new_request","terminal","text_protocol","timed","tool_repair","truncated","updated","uptodate","warning",
        }, StringComparer.Ordinal);
        public static JObject Analyze(IEnumerable<JObject> input)
        {
            return Analyze(input, false);
        }
        // mon1337: Collect cleans each line, then Analyze
        // cleaned AGAIN: sheet decode is not idempotent, so a
        // real _enc_Sales_s2026 sheet displayed as Sales 2026.
        private static JObject Analyze(IEnumerable<JObject> input,
            bool alreadyCleaned)
        {
            var retained=new Queue<JObject>(); int ignored=0, evicted=0;
            int strippedStatusFields=0;
            var ignoredByEvent=new Dictionary<string,int>();
            foreach(var raw in input ?? Enumerable.Empty<JObject>())
            {
                var clean=alreadyCleaned ? raw : Clean(raw);
                if(raw!=null && Folded(raw,"status")!=null &&
                   !Statuses.Contains(Folded(raw,"status")) &&
                   Folded(raw,"event")!="ui_click" &&
                   Folded(raw,"event")!="chat_text")
                    strippedStatusFields++;
                if(clean==null) {ignored++; CountIgnored(ignoredByEvent,raw); continue;}
                retained.Enqueue(clean); if(retained.Count>MaxRetainedEvents) {retained.Dequeue(); evicted++;}
            }
            var requests=new JArray();
            // Keep the 1000 most recently ACTIVE traces: skipping by
            // first appearance dropped a long-lived trace that was
            // still producing events while keeping idle newer ones.
            var indexed=retained.Select((e,i)=>new{Event=e,Index=i}).ToList();
            // mon0807: grouping by trace alone merged every
            // session's "no-trace" particles into one fake
            // trace: one session's stage start paired with
            // another's end and the missing end vanished.
            // Session is part of trace identity.
            var allGroups=indexed.GroupBy(x =>
                    // No-trace events are not one request
                    // (integration mon1907): each stands alone.
                    (string)x.Event["traceId"] == "no-trace" &&
                    string.IsNullOrEmpty(
                        (string)x.Event["sessionId"])
                        ? "no-trace|" + x.Index
                        : (string)x.Event["traceId"] + "|" +
                    ((string)x.Event["sessionId"] ?? ""))
                .Select(g=>new{Key=(string)g.First().Event["traceId"],
                    Events=g.Select(x=>x.Event).ToList(),
                    First=g.Min(x=>x.Index), Last=g.Max(x=>x.Index)})
                .ToList();
            int omitted=Math.Max(0,allGroups.Count-1000);
            var shownFirst=new HashSet<int>(allGroups
                .OrderByDescending(g=>g.Last).Take(1000)
                .Select(g=>g.First));
            // Findings/summary are computed for EVERY trace; only
            // the timeline is capped at 1000 shown traces. The cap
            // used to silently exclude omitted traces' failures
            // from every summary count.
            var summaryCounts=new Dictionary<string,long>();
            int totalGroups=0, omittedGroups=0;
            var truncatedByCode=new Dictionary<string,long>();
            long findingsTruncated=0;
            foreach(var groupInfo in allGroups.OrderBy(g=>g.First))
            {
                // Timeline in timestamp order (stable; untimestamped
                // events keep input order): multi-process interleaving
                // otherwise paired an end before its start and
                // exported a scrambled timeline.
                // Untimestamped events inherit the previous
                // event's stamp for ordering: MinValue sorted an
                // untimestamped *_end before its *_start and
                // flagged a stage that demonstrably ended.
                var stampKeys=new List<DateTime>();
                DateTime carry=DateTime.MinValue;
                foreach(var ev in groupInfo.Events)
                {
                    DateTime st=ParseStamp(ev);
                    if(st!=DateTime.MinValue) carry=st;
                    stampKeys.Add(carry);
                }
                var group=groupInfo.Events
                    .Select((e,i)=>new{Event=e,Stamp=stampKeys[i]})
                    .OrderBy(x=>x.Stamp).Select(x=>x.Event).ToList();
                // Segment at each request_start: same trace
                // reused across hosts/requests merged into
                // one fake request (mon0937).
                var segments=new List<List<JObject>>();
                List<JObject> currentSegment=null;
                foreach(var ev in group)
                {
                    if((string)ev["event"]=="request_start" ||
                       currentSegment==null)
                    {
                        currentSegment=new List<JObject>();
                        segments.Add(currentSegment);
                    }
                    currentSegment.Add(ev);
                }
                int segmentIndex=0;
                foreach(var segment in segments)
                {
                totalGroups++;
                if(!shownFirst.Contains(groupInfo.First))
                    omittedGroups++;
                // Session id grouped the trace; it is not a
                // new export surface.
                var timeline=new JArray(segment.Select(e=>{
                    var clone=(JObject)e.DeepClone();
                    clone.Remove("sessionId"); return clone; }));
                var findings=new JArray(); int omittedFindings=0;
                var omittedByCode=new Dictionary<string,int>();
                // List, not dict: two concurrent same-tool stages
                // overwrote one pending entry, so one unfinished
                // stage was never flagged.
                var pending=new List<KeyValuePair<string,JObject>>();
                // mon1337: a terminal BEFORE the start (or a
                // second start after a terminal) read as cleanly
                // finished. Pair in order: a terminal closes
                // only a prior unmatched start.
                var unmatchedStarts=new List<JObject>();
                bool started=false, terminal=false;
                foreach(var e in segment)
                {
                    string name=(string)e["event"], tool=(string)e["tool"]??"", status=(string)e["status"];
                    if(name=="request_start")
                    { started=true; unmatchedStarts.Add(e); }
                    if(name=="request_complete" || name=="request_abort")
                    {
                        terminal=true;
                        if(unmatchedStarts.Count>0)
                            unmatchedStarts.RemoveAt(0);
                    }
                    if(name!="request_start" && name.EndsWith("_start",StringComparison.Ordinal)) pending.Add(new KeyValuePair<string,JObject>(name+"|"+tool,e));
                    if(name.EndsWith("_end",StringComparison.Ordinal)) RemovePending(pending,name.Substring(0,name.Length-4)+"_start|"+tool,e);
                    // Stages whose terminator is not *_end:
                    // preflight_complete/error and
                    // pane_create_ok/null/fallback left their
                    // *_start pending forever, flagging every
                    // mutation trace stage_without_end_event.
                    if(name=="preflight_complete" || name=="preflight_error") RemovePending(pending,"preflight_start|"+tool,e);
                    if(name=="pane_create_ok" || name=="pane_create_null" || name=="pane_create_fallback") RemovePending(pending,"pane_create_start|"+tool,e);
                    if(name=="executor_dispatch") pending.Add(new KeyValuePair<string,JObject>("executor|"+tool,e));
                    if(name=="executor_result") RemovePending(pending,"executor|"+tool,e);
                    string code=null;
                    // Specific codes before generic ones: incomplete
                    // write_verification and page_setup apply_failed
                    // were swallowed by ambiguous/recorded_failure and
                    // their dedicated codes were unreachable.
                    if(name=="write_verification" && status=="incomplete") code="result_not_verified";
                    else if(name=="page_setup" && new[]{"warning_continued","apply_failed","readback_mismatch","rollback_failed","snapshot_failed"}.Contains(status)) code="page_setup_warning_continued";
                    else if(name=="proactive_audit" && status=="incomplete") code="proactive_audit";
                    else if((string)e["outcome"]=="ambiguous" || new[]{"ambiguous","ambiguous_unverified","uncertain","unverified","unknown_outcome","no_verified_progress","final_before_readback","model_tools_not_verified","partial","incomplete"}.Contains(status)) code="ambiguous_outcome";
                    // mon2307: dedicated reject codes before the
                    // generic failure code, like write_verification
                    // above: malformed_arguments/plan_mismatch
                    // statuses shadowed them into recorded_failure.
                    // mon2337d26: dual disagreement is a
                    // monitor bug in its own right, not a
                    // generic recorded_failure (and the
                    // event was whitelist-dropped before).
                    else if(name=="dual_monitor_disagreement") code="dual_monitor_disagreement";
                    // mon0007d27: audit run summary warn/fail
                    // produced no finding code at all (warn is
                    // not a failure status, incomplete read as
                    // generic ambiguous), so the export summary
                    // never counted a non-pass audit run.
                    // Per-finding check_* particles keep
                    // their own codes.
                    else if(name=="proactive_audit" && new[]{"warn","fail","incomplete"}.Contains(status)) code="proactive_audit";
                    else if(name=="execution_plan_reject") code="execution_plan_rejected";
                    else if(name=="tool_protocol_reject") code="tool_protocol_rejected";
                    else if((string)e["outcome"]=="failure" ||
                        (e["errorCode"]!=null &&
                         !string.Equals((string)e["errorCode"], "None", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals((string)e["errorCode"], "S_OK", StringComparison.OrdinalIgnoreCase)) ||
                        RuntimeDiagnosticJournal.IsFailureStatus(status) ||
                        // Integration failure statuses the
                        // journal classifier does not carry:
                        // header violations, chronology and
                        // gateway abort are recorded failures.
                        new[]{"header_empty_while_waiting","header_stale_while_idle","header_suffix_after_waiting","header_forbidden_waiting_text","header_not_waiting_only","out_of_order","gateway_exception","pane_show_failed","pane_show_failed_final","pane_visible_still_false","stale_ask_repair","journal_failed","privacy_blocked","ask_blocked_write","ask_mode_blocked","warn_blocked","snapshot_failed","rollback_failed","check_failed","check_error","gate_reject","before_write_rejected","needs_repair","readback_mismatch"}.Contains(status)) code="recorded_failure";
                    else if(name=="ui_dispatcher_gap") code="ui_delay_observed";
                    else if((long?)e["elapsedMs"]>=15000 && name!="request_complete" && name!="request_abort") code="long_stage_observed";
                    // The 256-finding cap was silent: summary counts
                    // under-reported with no omission marker.
                    if(code!=null)
                    {
                        if(findings.Count<256) findings.Add(Finding(code,e,"observed"));
                        else { omittedFindings++; CountOmitted(omittedByCode,code); }
                    }
                }
                foreach(var unmatched in unmatchedStarts)
                {
                    if(findings.Count<256) findings.Add(Finding("request_without_terminal_event",unmatched,"incomplete_evidence"));
                    else { omittedFindings++; CountOmitted(omittedByCode,"request_without_terminal_event"); }
                }
                // A terminal event does not prove every stage ended:
                // a *_start with no *_end is incomplete evidence even
                // when request_complete was recorded.
                // Also for partial traces: request_start rotated
                // away does not prove the stage ended.
                foreach(var pair in pending)
                    {
                        if(findings.Count<256) findings.Add(Finding("stage_without_end_event",pair.Value,"incomplete_evidence"));
                        else { omittedFindings++; CountOmitted(omittedByCode,"stage_without_end_event"); }
                    }
                foreach(var f in findings.OfType<JObject>())
                { long n; summaryCounts.TryGetValue((string)f["code"],out n); summaryCounts[(string)f["code"]]=n+1; }
                foreach(var pair in omittedByCode)
                { long n; truncatedByCode.TryGetValue(pair.Key,out n); truncatedByCode[pair.Key]=n+pair.Value; findingsTruncated+=pair.Value; }
                if(shownFirst.Contains(groupInfo.First))
                {
                    var request=new JObject(); request["traceId"]=groupInfo.Key;
                    request["host"]=segment.Count>0 ? segment[0]["host"] : null;
                    request["segment"]=segmentIndex;
                    request["state"]=unmatchedStarts.Count>0?"no_terminal_event":!started&&!terminal?"partial_trace":terminal?"terminal_event_recorded":"no_terminal_event";
                    request["findings"]=findings;
                    request["omittedFindings"]=omittedFindings;
                    var omittedObj=new JObject();
                    foreach(var pair in omittedByCode) omittedObj[pair.Key]=pair.Value;
                    request["omittedFindingsByCode"]=omittedObj;
                    request["timeline"]=timeline; requests.Add(request);
                }
                segmentIndex++;
                }
            }
            var report=new JObject(); report["schema"]=1; report["generatedUtc"]=DateTime.UtcNow.ToString("o");
            report["coreVersion"]=typeof(DiagnosticReport).Assembly.GetName().Version.ToString(2);
            report["retainedEvents"]=retained.Count; report["ignoredEvents"]=ignored; report["evictedEvents"]=evicted; report["omittedTraces"]=omitted;
            // mon0307: WHICH events the whitelist dropped was
            // invisible; support could not tell a missing ribbon
            // particle from a never-emitted one.
            var ignoredObj=new JObject();
            foreach(var pair in ignoredByEvent) ignoredObj[pair.Key]=pair.Value;
            report["ignoredByEvent"]=ignoredObj;
            report["droppedEvents"]=ignored+evicted;
            // Integration reconciliation fields:
            // retained = timeline shown + omitted by
            // the 1000-trace timeline cap.
            int omittedEvents=allGroups
                .Where(g=>!shownFirst.Contains(g.First))
                .Sum(g=>g.Events.Count);
            report["omittedEvents"]=omittedEvents;
            report["timelineEvents"]=retained.Count-omittedEvents;
            report["strippedStatusFields"]=strippedStatusFields;
            report["limitations"]="A missing end event may mean an active request, log rotation, interruption or crash; it does not prove a root cause. Timing thresholds are diagnostic heuristics. No document, prompt, endpoint, model ID, raw exception or credential content is exported.";
            var summary=new JObject();summary["traces"]=requests.Count;
            summary["totalTraces"]=allGroups.Count;
            summary["totalGroups"]=totalGroups;
            summary["keptGroups"]=totalGroups-omittedGroups;
            summary["omittedGroups"]=omittedGroups;
            summary["distinctTraces"]=allGroups
                .Select(g=>g.Key).Distinct().Count();
            long shownFindings=0;
            foreach(string code in new[]{"recorded_failure","ambiguous_outcome","ui_delay_observed","result_not_verified","execution_plan_rejected","request_without_terminal_event","stage_without_end_event","long_stage_observed","tool_protocol_rejected","page_setup_warning_continued","dual_monitor_disagreement","proactive_audit"})
            { long n; summaryCounts.TryGetValue(code,out n); summary[code]=n; shownFindings+=n;
              long t; truncatedByCode.TryGetValue(code,out t); summary[code+"Total"]=n+t; }
            var truncObj=new JObject();
            foreach(var pair in truncatedByCode) truncObj[pair.Key]=pair.Value;
            summary["findingsTruncatedByCode"]=truncObj;
            summary["findingsTruncated"]=findingsTruncated;
            summary["totalFindings"]=shownFindings+findingsTruncated;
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
            guide["proactive_audit"]="ممیزی پیشگیرانه پاس نشده؛ overall و شمارش بررسی‌ها و یافته‌ها بررسی شود.";
            guide["dual_monitor_disagreement"]="دو مانیتور با هم اختلاف دارند؛ خودِ اختلاف یک باگ مانیتور است، نوع‌ها و وجه‌های تغییریافته بررسی شود.";
            guide["page_setup_warning_continued"]="تنظیم صفحه با هشدار ادامه یافته؛ نتیجهٔ بازخوانی و مرحلهٔ برگشت بررسی شود.";
            report["readingGuide"]=guide;report["requests"]=requests; return report;
        }
        private static DateTime ParseStamp(JObject e)
        {
            string text=e["tsUtc"]!=null?(string)e["tsUtc"]:null;
            DateTime utc;
            return text!=null && BugMonitor.TryParseUtc(text,out utc)
                ? utc : DateTime.MinValue;
        }
        private static string PairId(JObject e)
        {
            // mon2137d26: concurrent same-tool stages
            // paired FIFO, attributing the unmatched
            // finding to the wrong start. Pair by
            // step/activity identity when present.
            string id=(string)e["stepId"];
            if(string.IsNullOrEmpty(id) && e["activityId"]!=null)
                id="activity:"+e["activityId"].ToString();
            return id;
        }
        private static void RemovePending(List<KeyValuePair<string,JObject>> pending,string key)
        {
            RemovePending(pending,key,null);
        }
        private static void RemovePending(List<KeyValuePair<string,JObject>> pending,string key,JObject end)
        {
            string id=end==null?null:PairId(end);
            if(!string.IsNullOrEmpty(id))
            {
                for(int i=0;i<pending.Count;i++)
                    if(pending[i].Key==key &&
                       PairId(pending[i].Value)==id)
                    { pending.RemoveAt(i); return; }
                // mon2207d26: an identified end with no
                // matching start (rotated out/duplicate)
                // fell back to FIFO and consumed another
                // stage's start, hiding its missing end.
                // Only identity-less pending starts may
                // pair FIFO with an identified end.
                for(int i=0;i<pending.Count;i++)
                    if(pending[i].Key==key &&
                       string.IsNullOrEmpty(
                           PairId(pending[i].Value)))
                    { pending.RemoveAt(i); return; }
                return;
            }
            for(int i=0;i<pending.Count;i++)
                if(pending[i].Key==key) { pending.RemoveAt(i); return; }
            for(int i=0;i<pending.Count;i++)
                if(pending[i].Key==key) { pending.RemoveAt(i); return; }
        }
        private static void CountIgnored(Dictionary<string,int> byEvent,JObject raw)
        {
            // mon1137: a case/padding variant of an unknown
            // event folded into invalid_event, losing which
            // particle the whitelist dropped.
            string name=raw!=null && raw["event"]!=null && raw["event"].Type==JTokenType.String
                ? ((string)raw["event"]).Trim().ToLowerInvariant() : null;
            // mon0737: overflow folded into a real event named
            // "other", invalid names into a real "invalid_event",
            // and a real "other_omitted" merged with the bucket.
            // Synthetic buckets keep their names; real keys in
            // either family are escaped (and bypass the cap:
            // only a bounded _real chain of them exists).
            bool synthetic=name==null || name.Length>64 ||
               !Regex.IsMatch(name,@"\A[a-z0-9_]+\z") || SecretShaped(name);
            if(synthetic) name="invalid_event";
            else name=BugMonitor.EscapeSyntheticKey(
                BugMonitor.EscapeOverflowKey(name),
                "invalid_event", false);
            bool family=BugMonitor.IsOverflowFamilyKey(name) ||
                name.StartsWith("invalid_event_real",
                    StringComparison.Ordinal);
            if(!synthetic && !family &&
               !byEvent.ContainsKey(name) && byEvent.Count>=64)
                name="other_omitted";
            int n; byEvent.TryGetValue(name,out n); byEvent[name]=n+1;
        }
        private static void CountOmitted(Dictionary<string,int> byCode,string code)
        {
            int n; byCode.TryGetValue(code,out n); byCode[code]=n+1;
        }
        private static JObject Finding(string code,JObject e,string evidence)
        {
            var o=new JObject();o["code"]=code;o["evidence"]=evidence;o["event"]=e["event"];
            // "model" is deliberately absent: model IDs are never
            // exported (see Clean/limitations), even in findings.
            // mon0837: wait/check identity and the journal
            // fields below were in the timeline but dropped
            // from the finding, so a finding could not be
            // joined to its wait phase or audit run.
            foreach(string key in new[]{"sessionId","status","tool","capability","skill","mode","outcome","category","host","tsUtc","seq","durationMs","elapsedMs","durationMsCapped","waitMsCapped","phaseElapsedMsCapped","previousElapsedMsCapped","errorCode","processId","thread","threadId","threadConflict","hresult","critical","stage","sheet","range","property","provider","rootCause","phase","step","target","successfulWrites","failedWrites","verified","hresultHex","exceptionType","errorType","valueKind","expected","observed","before","explicit","activityId","transition","fromState","toState","stepId","stepIndex","stepCount","attempt","checkKind","checkKinds","checkCount","provenance","aspect","surface","waitingFor","waitMs","phaseElapsedMs","previousPhase","previousElapsedMs","checkId","auditCategory","auditRunId","continued","properties","generation","lines","kind","reason","version","rejections","stepMs","totalMs","click","suppressedRepeats","breadcrumbsOmitted","innerExceptionsOmitted","clockSkewMs","whyNoValidAnswer","truncated","originalChars","recordedChars","detailTruncated","detailChars","disagreements","disagreementsOmitted","disagreementKinds","facetsChanged","previousRunId","overall","checksRun","checksSkipped","findingCount","auditErrors","auditWarnings","auditInfos","dualDisagreements","findingsPersisted","findingsQueued","skippedAreas","snapshotPersisted","snapshotQueued"}) if(e[key]!=null) o[key]=e[key].DeepClone();
            // mon2137d26: identity truncation stamps were
            // in the timeline but dropped from findings.
            foreach(var prop in e.Properties())
                if((prop.Name.EndsWith("Truncated",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Capped",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Chars",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Omitted",StringComparison.Ordinal) ||
                    prop.Name.StartsWith("omitted",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Count",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Ms",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Events",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Bytes",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Index",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Writes",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Persisted",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Queued",StringComparison.Ordinal) ||
                    // mon1037d27: duration-unit/plural-count/
                    // bool-suffix/offset-length parity.
                    prop.Name.EndsWith("Seconds",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Minutes",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Errors",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Warnings",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Failures",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Rows",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Items",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Records",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Turns",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Calls",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Attempts",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Retries",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Requests",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Offset",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Length",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Visible",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Enabled",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Succeeded",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Attempted",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Shown",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Pending",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Available",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Activated",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Collapsed",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Clicked",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Requested",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Offered",StringComparison.Ordinal)) &&
                   o[prop.Name]==null)
                    o[prop.Name]=prop.Value.DeepClone();
            return o;
        }
        // mon0807d27: any float counted as a bool
        // particle and SafeBool truncated it
        // (verified=0.5 exported false, critical=1.5
        // true), while the integral string "1.0"
        // dropped. One bool-particle rule with the
        // monitor (BugMonitor.TryBoolParticle).
        private static bool TryBoolParticle(
            JToken token, out bool value)
        {
            return BugMonitor.TryBoolParticle(
                token, out value);
        }
        private static bool SecretShaped(string value)
        {
            string v=(value??"").ToLowerInvariant();
            if(v.IndexOf("api_key")>=0 || v.IndexOf("apikey")>=0)
                return true;
            // mon0907: head-only prefix checks exported a key
            // embedded after a token prefix (stage_hf_...) and
            // vendor prefixes LogRedactor already knows
            // (glpat-/dop_v1_/npm_/whsec_/shpat_/sbp_/ya29.).
            // A prefix counts at a token boundary (start or
            // after _/-/.), length-gated so short look-alike
            // tokens survive.
            // AWS access-key ids: AKIA/ASIA + 16 alnum, no
            // separator (asia_pacific_region is a place).
            foreach(string prefix in new[]{"akia","asia"})
            {
                // mon1407: a decoy first occurrence (akia_short_)
                // hid a real second key; scan every occurrence.
                int from=0;
                while(from<=v.Length-prefix.Length)
                {
                    int at=v.IndexOf(prefix,from,StringComparison.Ordinal);
                    if(at<0) break;
                    if((at==0 || !char.IsLetterOrDigit(v[at-1])) &&
                       v.Length-at>=20)
                    {
                        bool alnum=true;
                        for(int i=at+4;i<at+20;i++)
                            if(!char.IsLetterOrDigit(v[i])) alnum=false;
                        if(alnum) return true;
                    }
                    from=at+1;
                }
            }
            // mon1137: fc-<hex32>/BSA<31> shape-gated like
            // LogRedactor; distinctive prefixes join the list.
            if(Regex.IsMatch(v,@"fc-[0-9a-f]{32}") ||
               Regex.IsMatch(v,@"bsa[a-z0-9_\-]{24,}")) return true;
            foreach(string prefix in new[]{"sk-","sk_","ghp_","gho_","ghu_","ghs_","ghr_","github_pat_","xoxb-","xoxa-","xoxp-","xoxr-","xoxs-","xoxe","hf_","hf-","aiza","xai-","xai_","gsk_","gsk-","nvapi-","csk-","pplx-","r8_","gocspx-","fw_","aq.","glpat-","glpat_","whsec-","whsec_","shpat_","shpca_","shppa_","shpss_","sbp_","sbp-","ya29.","npm_","dop_v1_","sg.","pa-","pa_","tvly-","dapi","bearer","dp.pt.","dp.st.","dp.ct.","pk-lf-","pat-na1-","pat-eu1-","lin_api_","ntn_","pcsk_","jina_","apify_api_","lsv2_pt_","lsv2_sk_"})
            {
                int at=0;
                while(at<=v.Length-prefix.Length)
                {
                    int found=v.IndexOf(prefix,at,StringComparison.Ordinal);
                    if(found<0) break;
                    bool boundary=found==0 ||
                        !char.IsLetterOrDigit(v[found-1]);
                    if(boundary &&
                       v.Length-found>=prefix.Length+10)
                        return true;
                    at=found+1;
                }
            }
            // JWT shape.
            if(v.StartsWith("eyj") && v.Length>20 &&
               v.IndexOf('.')>0) return true;
            return false;
        }
        // mon1007: whitelist matching was case-exact, so
        // legacy Groq/excel/Success/Ask particles (and a
        // case-variant event name) lost fields or the whole
        // event in the export. Fold tokens, canonicalise host.
        private static string Folded(JObject raw,string key)
        {
            return raw[key]!=null && raw[key].Type==JTokenType.String
                ? ((string)raw[key]).Trim().ToLowerInvariant() : null;
        }
        private static JObject Clean(JObject raw)
        {
            if(raw==null || Folded(raw,"event")==null || !Events.Contains(Folded(raw,"event"))) return null;
            // mon1137: padded trace/session ids dropped the
            // whole event / split the trace grouping while
            // every other whitelist field already folded.
            string trace=raw["traceId"]!=null && raw["traceId"].Type==JTokenType.String?(string)raw["traceId"]:null;
            if(trace!=null) trace=trace.Trim().ToLowerInvariant();
            if(trace!="no-trace" && (trace==null || !Regex.IsMatch(trace,"\\A[0-9a-f]{16}\\z"))) return null;
            var e=new JObject();e["traceId"]=trace;e["event"]=Folded(raw,"event");
            if(raw["sessionId"]!=null && raw["sessionId"].Type==JTokenType.String &&
                Regex.IsMatch(((string)raw["sessionId"]).Trim().ToLowerInvariant(),@"\A[0-9a-f]{16}\z"))
                e["sessionId"]=((string)raw["sessionId"]).Trim().ToLowerInvariant();
            if(raw["provider"]!=null && raw["provider"].Type==JTokenType.String &&
                new[]{"custom","agentrouter","kilo","zai","cohere","qwen","sambanova","nvidia","siliconflow","cloudflare","gemini","groq","openrouter","mistral","huggingface","cerebras","ollama","lmstudio"}.Contains(Folded(raw,"provider"))) e["provider"]=Folded(raw,"provider");
            DateTime stamp;
            // JObject.Parse (the Collect path) converts ISO tsUtc to
            // a Date token; requiring String silently dropped every
            // timestamp from the exported timeline.
            if(raw["tsUtc"]!=null && raw["tsUtc"].Type==JTokenType.Date)
                { DateTime dt=(DateTime)raw["tsUtc"]; if(dt.Kind==DateTimeKind.Unspecified) dt=DateTime.SpecifyKind(dt,DateTimeKind.Utc); e["tsUtc"]=dt.ToUniversalTime().ToString("o"); }
            else if(raw["tsUtc"]!=null && raw["tsUtc"].Type==JTokenType.String && BugMonitor.TryParseUtc((string)raw["tsUtc"],out stamp)) e["tsUtc"]=stamp.ToString("o");
            foreach(string key in new[]{"seq","durationMs","elapsedMs","thread","threadId","processId"})
            {
                // Float (20000.0) and numeric-string producers:
                // requiring Integer dropped elapsedMs and hid the
                // long-stage finding.
                // mon2137d26: seq/durationMs dropped whole;
                // negative/huge elapsedMs dropped silently
                // instead of clamped + stamped.
                long n; double d; bool have=false;
                if(raw[key]==null) continue;
                if(raw[key].Type==JTokenType.Integer && long.TryParse(raw[key].ToString(),out n)) have=true;
                else if((raw[key].Type==JTokenType.Float || raw[key].Type==JTokenType.String)
                    && double.TryParse(raw[key].ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out d)
                    && Math.Abs(d)<=9007199254740991.0
                    // mon0707d27: fractional elapsedMs was
                    // rounded into invented evidence; the
                    // integral rule drops it (stepMs/totalMs
                    // below already require integral).
                    // mon0737d27: seq/durationMs/thread/
                    // processId rounded the same way.
                    && d==Math.Floor(d))
                { n=(long)Math.Round(d); have=true; }
                else if((key=="durationMs"||key=="elapsedMs") &&
                    raw[key].Type==JTokenType.String &&
                    BugMonitor.IsMsOverflowToken((string)raw[key]))
                {
                    e[key]=((string)raw[key]).Trim().StartsWith("-")
                        ? 0 : BugMonitor.MaxDurationMs;
                    e["durationMsCapped"]=true;
                    continue;
                }
                else continue;
                if(!have) continue;
                if(key=="durationMs"||key=="elapsedMs")
                {
                    if(n<0||n>BugMonitor.MaxDurationMs)
                        e["durationMsCapped"]=true;
                    e[key]=BugMonitor.CapDurationMs(n);
                }
                // mon0837d27: thread/threadId/processId
                // are positive identities (0/fractional
                // is no identity); threadId is the
                // spelling BugMonitor writes, thread
                // the journal's -- export both.
                else if(key=="thread"||key=="threadId"||
                        key=="processId")
                { if(n>=1 && n<=int.MaxValue) e[key]=n; }
                else if(n>=0) e[key]=n;
            }
            // mon0907d27: a differing thread/threadId
            // pair exported two contradictory
            // identities silently; threadId is
            // canonical, the conflict is flagged.
            if(e["thread"]!=null && e["threadId"]!=null &&
               (long)e["thread"]!=(long)e["threadId"])
            { e["thread"]=e["threadId"].DeepClone();
              e["threadConflict"]=true; }
            else if(e["thread"]!=null && e["threadId"]==null)
                e["threadId"]=e["thread"].DeepClone();
            else if(e["threadId"]!=null && e["thread"]==null)
                e["thread"]=e["threadId"].DeepClone();
            string hostFold=Folded(raw,"host")==null?null:LogRedactor.RemoveChars(Folded(raw,"host"),' ','-','_'); if(hostFold=="excel") e["host"]="Excel"; else if(hostFold=="word") e["host"]="Word"; else if(hostFold=="powerpoint") e["host"]="PowerPoint";
            if(Folded(raw,"tool")!=null && (ToolNames.IsWhitelisted(Folded(raw,"tool")) || new[]{"cell_value","formula","heading","table","no_errors","format","text","paragraph_style","table_count","table_content","paragraph_format","slide_count","shape_bounds","text_alignment","page_setup"}.Contains(Folded(raw,"tool")))) e["tool"]=Folded(raw,"tool");
            if(Folded(raw,"status")!=null && Statuses.Contains(Folded(raw,"status"))) e["status"]=Folded(raw,"status");
            // mon0307: ui_click status IS the click action
            // (on_new_chat, journal_accept, ...); the closed
            // status list stripped every click's identity.
            // mon2137d26: unknown token-shaped statuses
            // were stripped from every event (only
            // ui_click kept its identity), so findings
            // lost the exact failure kind.
            else if(Folded(raw,"status")!=null &&
                    Regex.IsMatch(Folded(raw,"status"),@"\A[a-z0-9_]{1,64}\z") &&
                    !SecretShaped(Folded(raw,"status")))
                e["status"]=Folded(raw,"status");
            // Structured particles: ids/enums only, pattern-validated.
            // Length caps: the unbounded patterns exported a
            // token-shaped secret placed in skill/capability
            // verbatim, against the no-credential claim.
            if(Folded(raw,"capability")!=null && Folded(raw,"capability").Length<=64 && Regex.IsMatch(Folded(raw,"capability"),@"\A[a-z0-9_]{1,32}\.[a-z0-9_]{1,32}\z")) e["capability"]=Folded(raw,"capability");
            if(Folded(raw,"skill")!=null && Folded(raw,"skill").Length<=40 && !SecretShaped(Folded(raw,"skill")) && Regex.IsMatch(Folded(raw,"skill"),@"\A[a-z0-9][a-z0-9+\-]*\z")) e["skill"]=Folded(raw,"skill");
            if(Folded(raw,"mode")!=null && new[]{"plan","ask","edit","agent","full"}.Contains(Folded(raw,"mode"))) e["mode"]=Folded(raw,"mode");
            if(Folded(raw,"outcome")!=null && new[]{"success","failure","ambiguous","other"}.Contains(Folded(raw,"outcome"))) e["outcome"]=Folded(raw,"outcome");
            if(raw["category"]!=null && raw["category"].Type==JTokenType.String && new[]{"install","uninstall","startup","ribbon","pane","ui","activity","settings","provider","model","skill","plan","confirmation","stage","reveal","verify","undo","performance","tool","formula","export","chat","error","request","general","imperfection","update","audit","self_check"}.Contains(Folded(raw,"category"))) e["category"]=Folded(raw,"category");
            int hr; double hrd;
            if(raw["hresult"]!=null && int.TryParse(raw["hresult"].ToString(),out hr)) e["hresult"]=hr;
            else if(raw["hresult"]!=null && double.TryParse(raw["hresult"].ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out hrd) && hrd==Math.Floor(hrd) && hrd>=int.MinValue && hrd<=int.MaxValue) e["hresult"]=(int)hrd; // mon0737d27: fractional hresult rounded into a different error
            // mon0837: kind/reason/version are journal
            // structured fields; the export dropped them.
            foreach(string key in new[]{"stage","sheet","range","property","rootCause","phase","step","target","hresultHex","exceptionType","errorType","valueKind","expected","observed","before","transition","fromState","toState","stepId","checkKind","checkKinds","provenance","aspect","surface","waitingFor","previousPhase","checkId","auditCategory","auditRunId","kind","reason","version","whyNoValidAnswer","disagreementKinds","facetsChanged","previousRunId","overall","skippedAreas"})
            {
                if(raw[key]==null || raw[key].Type!=JTokenType.String) continue;
                // mon1137: padded structured particles failed
                // the token pattern and were dropped whole.
                string value=((string)raw[key]).Trim();
                // Redacted marker from a first Clean pass
                // survives the second (Collect -> Analyze).
                if(Regex.IsMatch(value,@"\A<redacted(-[a-z]+)?>\z") ||
                   Regex.IsMatch(value,@"\A[a-z]{2,16}:<redacted(-[a-z]+)?>\z"))
                { e[key]=value; continue; }
                if(SecretShaped(value)) continue;
                // Phone/card/email-shaped particle exports
                // as its redaction marker, not verbatim.
                if(value.Length<=100 &&
                   value.IndexOfAny(new[]{'0','1','2','3','4','5','6','7','8','9','@'})>=0)
                {
                    string exported=
                        LogRedactor.RedactForExport(value);
                    if(Regex.IsMatch(exported,
                        @"\A<redacted-(phone|card|email|sid|mac|ip|iban)>\z"))
                    { e[key]=exported; continue; }
                }
                // mon0907 backlog: sheet display is the
                // decoded name (spaces/Persian), never a path.
                if(key=="sheet")
                {
                    if(Regex.IsMatch(value,@"\A[^\x00-\x1F\x7F/\\]{1,100}\z"))
                        e[key]=RuntimeDiagnosticJournal.DecodeSheetToken(value);
                    continue;
                }
                // target/expected/observed/before are ranges, enums
                // or chars:N — never paths; a slash there is a
                // leaked file path, not a particle.
                // mon1237: same for every structured field:
                // rootCause=C:/Users/... and stage=https://...
                // exported verbatim against the limitations.
                if(value.IndexOf('/')>=0 && !Regex.IsMatch(value,@"\A\d{1,6}/\d{1,6}\z")) continue;
                // Bare hostname particle (endpoint host the
                // export promises never to carry).
                if((key=="target"||key=="stage"||key=="phase"||key=="step"||key=="property") &&
                   Regex.IsMatch(value,@"\A(?i)[a-z0-9][a-z0-9-]{0,62}(\.[a-z0-9][a-z0-9-]{0,62})+\.[a-z]{2,24}\z")) continue;
                if(Regex.IsMatch(value,@"\A[A-Za-z0-9_\-\.\+/:$!,]{1,100}\z")) e[key]=value;
            }
            // Model ID is never exported (see limitations): a
            // token-shaped secret placed in "model" must not leak
            // through the sanitized report. It stays in the
            // internal BugMonitor/journal structured fields only.
            // mon0837: properties/generation/lines/rejections/
            // stepMs/totalMs/click/suppressedRepeats likewise.
            foreach(string key in new[]{"successfulWrites","failedWrites","activityId","stepIndex","stepCount","attempt","checkCount","waitMs","phaseElapsedMs","previousElapsedMs","properties","generation","lines","rejections","stepMs","totalMs","click","suppressedRepeats","originalChars","recordedChars","detailChars","disagreements","disagreementsOmitted","breadcrumbsOmitted","innerExceptionsOmitted","clockSkewMs","checksRun","checksSkipped","findingCount","auditErrors","auditWarnings","auditInfos","dualDisagreements"})
            {
                long n;
                // mon2137d26: 1e8 cap dropped exact counts
                // (detailChars/successfulWrites) and
                // negative ms evidence whole. Counts are
                // typed numbers, exported exact; ms values
                // clamp with a capped stamp, negative
                // phase evidence kept as recorded.
                bool isMs=key=="waitMs"||key=="phaseElapsedMs"||key=="previousElapsedMs";
                string capFlag=key=="phaseElapsedMs"?"phaseElapsedMsCapped"
                    :key=="previousElapsedMs"?"previousElapsedMsCapped":"waitMsCapped";
                if(raw[key]==null) continue;
                if(isMs && raw[key].Type==JTokenType.String &&
                   BugMonitor.IsMsOverflowToken((string)raw[key]))
                { e[capFlag]=true; continue; }
                // mon0807d27: the epsilon test rounded
                // a near-integral fraction (1.9999999
                // exported stepIndex=2) and a bool
                // count relied on "True" failing to
                // parse. Exact integral rule: integral
                // string/float counts kept (activityId
                // is a positive identity), bool/
                // fractional/garbage dropped. Ms fields
                // keep signed integral evidence for the
                // clamp below.
                bool have=isMs
                    ? BugMonitor.ValidIntegralToken(
                        raw[key], -9007199254740991L,
                        9007199254740991L, out n)
                    : BugMonitor.TryIntegralField(
                        key, raw[key], out n);
                if(!have) continue;
                if(isMs)
                {
                    if(n<0||n>BugMonitor.MaxDurationMs)
                        e[capFlag]=true;
                    e[key]=key=="waitMs"
                        ? BugMonitor.CapDurationMs(n)
                        : Math.Max(-BugMonitor.MaxDurationMs,
                            Math.Min(BugMonitor.MaxDurationMs,n));
                }
                else e[key]=n;
            }
            // mon2137d26: capped/truncation stamps and
            // officeVersion dropped from the export.
            foreach(string key in new[]{"durationMsCapped","waitMsCapped","phaseElapsedMsCapped","previousElapsedMsCapped","evidenceTruncated","findingsPersisted","findingsQueued","snapshotPersisted","snapshotQueued"})
            {
                bool stampBool;
                if(TryBoolParticle(raw[key],out stampBool))
                    e[key]=stampBool;
            }
            foreach(var prop in raw.Properties())
            {
                bool propBool;
                if((prop.Name.EndsWith("Truncated",StringComparison.Ordinal) ||
                    prop.Name.EndsWith("Capped",StringComparison.Ordinal)) &&
                   Regex.IsMatch(prop.Name,@"\A[a-zA-Z]{1,40}(Truncated|Capped)\z") &&
                   TryBoolParticle(prop.Value,out propBool))
                    e[prop.Name]=propBool;
                else if((prop.Name.EndsWith("Omitted",StringComparison.Ordinal) ||
                         prop.Name.StartsWith("omitted",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Count",StringComparison.Ordinal)) &&
                   Regex.IsMatch(prop.Name,@"\A([a-zA-Z]{1,40}(Omitted|Count)|omitted[A-Z][a-zA-Z]{0,39})\z"))
                {
                    // mon0937d27: generic omitted/count
                    // particles dropped from the export
                    // (breadcrumbsOmitted was whitelisted
                    // in Finding but never produced).
                    long on;
                    if(BugMonitor.TryIntegralField(
                           prop.Name, prop.Value, out on))
                        e[prop.Name]=on;
                }
                else if((prop.Name.EndsWith("Persisted",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Queued",StringComparison.Ordinal) ||
                         // mon1037d27: generic bool suffixes.
                         prop.Name.EndsWith("Visible",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Enabled",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Succeeded",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Attempted",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Shown",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Pending",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Available",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Activated",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Collapsed",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Clicked",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Requested",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Offered",StringComparison.Ordinal)) &&
                   Regex.IsMatch(prop.Name,@"\A[a-zA-Z]{1,40}(Persisted|Queued|Visible|Enabled|Succeeded|Attempted|Shown|Pending|Available|Activated|Collapsed|Clicked|Requested|Offered)\z"))
                {
                    bool pb;
                    if(TryBoolParticle(prop.Value,out pb))
                        e[prop.Name]=pb;
                }
                else if(prop.Name.EndsWith("Chars",StringComparison.Ordinal) &&
                   Regex.IsMatch(prop.Name,@"\A[a-zA-Z]{1,40}Chars\z"))
                {
                    // mon0807d27: *Chars dropped the
                    // integral float/string forms the
                    // count loop kept (detailChars=5.0
                    // vanished, successfulWrites=5.0
                    // exported). Same exact rule.
                    long cn;
                    if(BugMonitor.TryIntegralField(
                           prop.Name, prop.Value, out cn))
                        e[prop.Name]=cn;
                }
                // mon1007d27: generic *Ms/*Events/
                // *Bytes/*Index/*Writes dropped from
                // the export. Named ms/write/index
                // particles keep their rules above.
                else if(prop.Name.EndsWith("Ms",StringComparison.Ordinal) &&
                   Regex.IsMatch(prop.Name,@"\A[a-zA-Z]{1,40}Ms\z") &&
                   !new[]{"durationMs","elapsedMs","waitMs","phaseElapsedMs","previousElapsedMs","stepMs","totalMs","clockSkewMs"}.Contains(prop.Name))
                {
                    long mn;
                    if(prop.Value.Type==JTokenType.String &&
                       BugMonitor.IsMsOverflowToken((string)prop.Value))
                    {
                        e[prop.Name]=((string)prop.Value).Trim().StartsWith("-")
                            ? 0 : BugMonitor.MaxDurationMs;
                        e[prop.Name+"Capped"]=true;
                    }
                    else if(BugMonitor.TryIntegralField(
                                prop.Name, prop.Value, out mn))
                    {
                        if(mn>BugMonitor.MaxDurationMs)
                            e[prop.Name+"Capped"]=true;
                        e[prop.Name]=BugMonitor.CapDurationMs(mn);
                    }
                }
                else if((prop.Name.EndsWith("Events",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Bytes",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Index",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Writes",StringComparison.Ordinal) ||
                         // mon1037d27: duration units, plural
                         // count nouns, offset/length.
                         prop.Name.EndsWith("Seconds",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Minutes",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Errors",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Warnings",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Failures",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Rows",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Items",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Records",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Turns",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Calls",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Attempts",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Retries",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Requests",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Offset",StringComparison.Ordinal) ||
                         prop.Name.EndsWith("Length",StringComparison.Ordinal)) &&
                   Regex.IsMatch(prop.Name,@"\A[a-zA-Z]{1,40}(Events|Bytes|Index|Writes|Seconds|Minutes|Errors|Warnings|Failures|Rows|Items|Records|Turns|Calls|Attempts|Retries|Requests|Offset|Length)\z") &&
                   prop.Name!="stepIndex" &&
                   prop.Name!="successfulWrites" &&
                   prop.Name!="failedWrites" &&
                   prop.Name!="auditErrors" &&
                   prop.Name!="auditWarnings")
                {
                    long gn;
                    if(BugMonitor.TryIntegralField(
                           prop.Name, prop.Value, out gn))
                        e[prop.Name]=gn;
                }
            }
            if(Folded(raw,"officeVersion")!=null &&
               Regex.IsMatch(Folded(raw,"officeVersion"),@"\A[a-z0-9._\-]{1,40}\z") &&
               !SecretShaped(Folded(raw,"officeVersion")))
                e["officeVersion"]=Folded(raw,"officeVersion");
            // mon0307: stored critical="true" dropped (summary
            // already accepted it; export disagreed).
            // mon1237: numeric critical=1/verified=1 likewise;
            // one reader for every boolean particle.
            bool criticalBool;
            if(TryBoolParticle(raw["critical"],out criticalBool))
                e["critical"]=criticalBool;
            foreach(string key in new[]{"verified","explicit","continued","truncated","detailTruncated"})
            {
                bool keyBool;
                if(TryBoolParticle(raw[key],out keyBool))
                    e[key]=keyBool;
            }
            // mon0937d27: outcome=success exported
            // verbatim over verified=false /
            // fractional failedWrites / a failed
            // status, so no ambiguous/failure finding
            // was raised. Worst evidence wins, same
            // rule as the BugMonitor summary.
            if((string)e["outcome"]=="success")
            {
                bool badEvidence=false;
                if(raw["verified"]!=null &&
                   raw["verified"].Type!=JTokenType.Null)
                {
                    bool vv;
                    badEvidence=!TryBoolParticle(
                        raw["verified"],out vv) || !vv;
                }
                if(raw["failedWrites"]!=null &&
                   raw["failedWrites"].Type!=JTokenType.Null)
                {
                    long fv;
                    badEvidence=badEvidence ||
                        !BugMonitor.TryIntegralField(
                            "failedWrites",
                            raw["failedWrites"],out fv) ||
                        fv!=0;
                }
                string st=(string)e["status"];
                if(st!=null &&
                   RuntimeDiagnosticJournal.IsFailureStatus(st))
                    e["outcome"]="failure";
                else if(badEvidence)
                    e["outcome"]="ambiguous";
            }
            ErrorCode error;
            if(raw["errorCode"]!=null && raw["errorCode"].Type==JTokenType.String && Enum.TryParse(((string)raw["errorCode"]).Trim(),true,out error) && Enum.IsDefined(typeof(ErrorCode),error) && error!=ErrorCode.None) e["errorCode"]=error.ToString();
            return e;
        }
        public static JObject Collect()
        {
            int malformed=0, skippedFiles=0, dropped=0, truncatedMarkers=0, tailTruncatedFiles=0; long discardedHeadBytes=0; var rows=new List<JObject>();
            var collectIgnored=new Dictionary<string,int>();
            foreach(string name in new[]{"runtime-events.jsonl.3","runtime-events.jsonl.2","runtime-events.jsonl.1","runtime-events.jsonl"})
            {
                string path=Path.Combine(Logger.LogsDir,name); if(!File.Exists(path)) continue;
                try
                {
                    using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                    {
                        bool tail=false;
                        if(file.Length>32L*1024*1024)
                        {
                            // Tail, never head: newest terminal
                            // evidence lives at the end; head
                            // discard accounted separately.
                            discardedHeadBytes+=file.Length-32L*1024*1024;
                            file.Seek(-32L*1024*1024,SeekOrigin.End);
                            tail=true; tailTruncatedFiles++;
                        }
                        using(var reader=new StreamReader(file))
                        {
                            if(tail) reader.ReadLine();
                            // mon0707: the old condition consumed
                            // the 100001st line in ReadLine()
                            // before the cap test failed, then
                            // counted only lines after it: one
                            // dropped line was never counted.
                            int lines=0, rest=0; string line;
                            while((line=reader.ReadLine())!=null)
                            {
                                if(lines>=100000) {rest++;continue;}
                                lines++;
                                if(line.Length>65536) {malformed++;continue;}
                                try { var parsed=JObject.Parse(line); if(parsed["truncated"]!=null && parsed["truncated"].Type==JTokenType.Boolean && (bool)parsed["truncated"] && (parsed["event"]==null || (parsed["originalChars"]!=null && parsed["summary"]==null && parsed["recordedChars"]==null && parsed["text"]==null && parsed["chatText"]==null && parsed["detail"]==null && parsed["message"]==null && parsed["userVisibleText"]==null && parsed["breadcrumbs"]==null))) { truncatedMarkers++; continue; } var row=Clean(parsed);if(row!=null) rows.Add(row);else {malformed++; CountIgnored(collectIgnored,parsed);} }
                                catch {malformed++;}
                                if(rows.Count>20000) {rows.RemoveRange(0,1000);dropped+=1000;}
                            }
                            // mon0307: lines past the 100k cap were
                            // dropped uncounted; count the rest
                            // (file is <=32MB, so this is bounded).
                            if(rest>0)
                            {
                                dropped+=rest;
                                skippedFiles++;
                            }
                        }
                    }
                }
                catch(IOException) {skippedFiles++;}
                catch(UnauthorizedAccessException) {skippedFiles++;}
            }
            var report=Analyze(rows, true); report["unreadableOrTruncatedFiles"]=skippedFiles;report["malformedOrUnknownLines"]=malformed;report["truncatedEventMarkers"]=truncatedMarkers;report["tailTruncatedFiles"]=tailTruncatedFiles;report["discardedHeadBytes"]=discardedHeadBytes;report["discardedOlderEvents"]=dropped;
            // mon0137: headline droppedEvents counted only
            // Analyze-stage loss; Collect-stage malformed/discarded
            // lines were dropped too but reported as 0 loss.
            report["droppedEvents"]=BugMonitor.SafeInt(report["droppedEvents"],0)+malformed+dropped;
            // mon0307: a rejected (>32MB/unreadable) file's events
            // are uncountable; droppedEvents must not claim exact.
            report["droppedEventsExact"]=skippedFiles==0;
            var mergedIgnored=report["ignoredByEvent"] as JObject ?? new JObject();
            foreach(var pair in collectIgnored)
                mergedIgnored[pair.Key]=BugMonitor.SafeInt(mergedIgnored[pair.Key],0)+pair.Value;
            report["ignoredByEvent"]=mergedIgnored;
            try {
                using(var binary=File.OpenRead(typeof(DiagnosticReport).Assembly.Location))
                using(var sha=SHA256.Create()) report["currentCoreSha256"]=LogRedactor.RemoveChars(BitConverter.ToString(sha.ComputeHash(binary)),'-').ToLowerInvariant();
            } catch { report["currentCoreFingerprintUnavailable"]=true; }
            return report;
        }
    }
}
