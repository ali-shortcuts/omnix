using System;
using System.IO;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
namespace OMNIX.Core.Agent
{
    public static class OfficePlaybooks
    {
        // Embedded resources are immutable for the process life;
        // re-reading contract/host/business every gateway round
        // (round 16 segment slowness) was pure repeated IO+decode.
        private static readonly Dictionary<string, string> Cache =
            new Dictionary<string, string>();
        private static readonly object CacheGate = new object();

        private static string Read(string name)
        {
            using(var stream=typeof(OfficePlaybooks).Assembly.GetManifestResourceStream("OMNIX.Agent."+name))
            {
                if(stream==null) throw new InvalidOperationException("Missing Office playbook: "+name);
                using(var reader=new StreamReader(stream)) return reader.ReadToEnd();
            }
        }
        public static string Load(HostType host,string request)
        {
            string q=(request??"").ToLowerInvariant();
            bool business=false;
            foreach(string term in new[]{"shop","sale","invoice","stock","gold","inventory","business","school","clinic","payroll","attendance","دکان","طلا","فروش","مشتری","انبار","دیتابیس","مکتب","کلینیک","معاش","حاضری","database"})
                if(q.Contains(term)) { business=true; break; }
            string key=host+"|"+(business?"business":"plain");
            lock(CacheGate)
            {
                string cached;
                if(Cache.TryGetValue(key,out cached)) return cached;
                string result=Read("contract.md")+"\n"+Read(host+".md");
                if(business) result+="\n"+Read("business.md");
                Cache[key]=result;
                return result;
            }
        }
        public static string Template(JObject options,HostType host)
        {
            if(options==null) throw new ArgumentException("Template options are required.");
            // Mistyped/conflicting options were silently ignored
            // (titel -> canned title, rtl dropped for PowerPoint,
            // name+slides ignored the name).
            string[] known = host==HostType.Excel
                ? new[]{"name","sheet"}
                : host==HostType.Word
                    ? new[]{"name","title","rtl","paragraphs","sections"}
                    : new[]{"name","title","startIndex","slides"};
            foreach(var prop in options.Properties())
                if(!known.Contains(prop.Name,StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("unknown template option \""+prop.Name+"\" for "+host+" (it would be ignored). Fix: use one of: "+string.Join(", ",known)+".");
            // The known check above is case-insensitive but
            // every lookup below is exact: {"Name":"report"}
            // passed and the name was silently dropped.
            // Normalise to the canonical spelling once;
            // case-variant duplicates refuse by name.
            options=NormalizeOptionKeys(options,known);
            // Null means absent, as every other reader
            // reads it: name + sections:null is the
            // canned template, not a conflict. Non-array
            // content fell through to the canned list and
            // non-string name/title/sheet threw cast
            // errors instead of a repair hint.
            bool hasName=HasContent(options,"name");
            bool hasContent=HasContent(options,"slides") || HasContent(options,"sections") || HasContent(options,"paragraphs");
            if(hasName && hasContent)
                throw new ArgumentException("Send a template name or your own content, not both.");
            if(HasContent(options,"paragraphs") && HasContent(options,"sections"))
                throw new ArgumentException("Send paragraphs or sections, not both.");
            // A title beside paragraphs/slides was silently
            // ignored (it only names a canned template or
            // heads sections): refuse instead of dropping.
            if(HasContent(options,"title") && HasContent(options,"paragraphs"))
                throw new ArgumentException("title would be ignored with paragraphs. Fix: put the title in paragraphs as {text,role:\"title\"}, or send {title,sections} instead.");
            if(HasContent(options,"title") && HasContent(options,"slides"))
                throw new ArgumentException("title would be ignored with slides. Fix: put the deck title in the first slide's title.");
            foreach(string contentKey in new[]{"paragraphs","sections","slides"})
                if(HasContent(options,contentKey) && !(options[contentKey] is JArray))
                    throw new ArgumentException(contentKey+" must be an array of objects. Fix: send "+contentKey+":[{...}].");
            string name=TextOption(options,"name");
            if(host==HostType.Excel) return Template(name,TextOption(options,"sheet"),host);
            bool rtl=true;
            if(HasContent(options,"rtl")) { if(options["rtl"].Type!=JTokenType.Boolean) throw new ArgumentException("rtl must be boolean."); rtl=(bool)options["rtl"]; }
            // Deterministic compiler path: the model supplies its own
            // content and code compiles exact steps+checks, instead of
            // the model hand-authoring plan JSON (DocumentCompiler).
            // Canned templates below are the same compiler fed with
            // sample content.
            JArray steps;
            if(host==HostType.Word && options["paragraphs"] is JArray)
            {
                steps=DocumentCompiler.CompileWordParagraphs((JArray)options["paragraphs"],rtl);
                return CompiledPlan(steps,host);
            }
            if(host==HostType.Word && options["sections"] is JArray)
            {
                string customTitle=TextOption(options,"title");
                if(string.IsNullOrWhiteSpace(customTitle) || customTitle.Length>200 || customTitle.Any(char.IsControl))
                    throw new ArgumentException("A document title requires 1–200 characters without control characters.");
                steps=DocumentCompiler.CompileWordSections(customTitle,(JArray)options["sections"],rtl);
                return CompiledPlan(steps,host);
            }
            if(host==HostType.PowerPoint && options["slides"] is JArray)
            {
                steps=DocumentCompiler.CompileDeck((JArray)options["slides"],StartIndex(options));
                return CompiledPlan(steps,host);
            }
            var catalog=JObject.Parse(Read("office_documents.json"));
            var template=catalog[host.ToString()]?[name??""] as JObject;
            if(template==null) throw new ArgumentException(host==HostType.Word
                ?"Word templates: report, letter, meeting — or supply {title, sections:[{heading,body}]} / {paragraphs:[{text,role}]} for a compiled document."
                :"PowerPoint templates: briefing, training, sales — or supply {startIndex, slides:[{title,body,notes?}]} for a compiled deck.");
            string title=TextOption(options,"title")??(string)template["title"];
            if(string.IsNullOrWhiteSpace(title) || title.Length>200 || title.Any(char.IsControl))
                throw new ArgumentException("A template title requires 1–200 characters without control characters.");
            if(host==HostType.Word)
            {
                steps=DocumentCompiler.CompileWordSections(title,(JArray)template["sections"],rtl);
            }
            else
            {
                // First canned slide takes the requested title.
                var slides=(JArray)template["slides"].DeepClone();
                if(slides.Count>0 && slides[0] is JObject) ((JObject)slides[0])["title"]=title;
                steps=DocumentCompiler.CompileDeck(slides,StartIndex(options));
            }
            return CompiledPlan(steps,host);
        }
        private static JObject NormalizeOptionKeys(JObject options,string[] known)
        {
            var normalized=new JObject();
            foreach(var prop in options.Properties())
            {
                string canonical=known.First(k=>string.Equals(k,prop.Name,StringComparison.OrdinalIgnoreCase));
                if(normalized[canonical]!=null)
                    throw new ArgumentException("duplicate template option \""+prop.Name+"\" (one value would be ignored). Fix: send "+canonical+" once.");
                normalized[canonical]=prop.Value.DeepClone();
            }
            return normalized;
        }
        private static bool HasContent(JObject options,string key)
        {
            return options[key]!=null && options[key].Type!=JTokenType.Null;
        }
        private static string TextOption(JObject options,string key)
        {
            if(!HasContent(options,key)) return null;
            if(options[key].Type!=JTokenType.String)
                throw new ArgumentException(key+" must be text. Fix: send "+key+":\"...\".");
            return (string)options[key];
        }
        private static int StartIndex(JObject options)
        {
            // A huge integer overflowed the (int) cast
            // instead of naming the bound.
            long value=0;
            // Schema accepts localized digit strings ("۲") for
            // integer props and the executor coerces them; the
            // compiler path refused exactly that Dari shape.
            bool parsed=false;
            if(HasContent(options,"startIndex"))
            {
                var token=options["startIndex"];
                if(token.Type==JTokenType.Integer)
                    parsed=long.TryParse(token.ToString(),out value);
                else if(token.Type==JTokenType.String)
                {
                    int localized=0;
                    parsed=Util.LocalizedNumber.TryParseInteger(
                        (string)token,out localized);
                    value=localized;
                }
            }
            if(!parsed || value<1 || value>9997)
                throw new ArgumentException("startIndex must be an integer between 1 and 9997 (inspect the presentation first).");
            return (int)value;
        }
        // Validate compiled steps exactly as submit_execution_plan will:
        // full Submit for an initial-size plan; per-check validation
        // plus a submit hint for a longer one (submit the first 12,
        // then append:true in segments of at most 12).
        private static string CompiledPlan(JArray steps,HostType host)
        {
            var plan=new JObject { ["steps"]=steps };
            // Segment size is char-bound too: a 12-step plan
            // over MaxModelPlanChars was refused whole by the
            // validator although smaller segments submit fine.
            int segment=DocumentCompiler.SegmentSteps(steps);
            if(steps.Count<=segment)
            {
                var validator=new ExecutionPlan(); validator.Begin("template sample",true); validator.Submit(plan.ToString(),host);
            }
            else
            {
                foreach(JObject step in steps)
                    foreach(JObject check in (JArray)step["checks"])
                        ExecutionPlan.ValidateCheck(check,host);
                long totalChars=plan.ToString(Newtonsoft.Json.Formatting.None).Length;
                // Over the checkpoint cap append can never
                // hold the plan whole, and over the 36-step
                // model-plan cap append is refused outright;
                // Word/PPT instead run verified fresh
                // segments (a new plan after each segment
                // completes, no append).
                plan["submitHint"]=totalChars>Tools.PlanLimits.MaxCheckpointChars || steps.Count>Tools.PlanLimits.MaxModelPlanSteps
                    ? "This compiled plan has "+steps.Count+" steps ("+totalChars+" characters, over the "+
                      Tools.PlanLimits.MaxCheckpointChars+"-character combined-plan cap or the "+
                      Tools.PlanLimits.MaxModelPlanSteps+"-step plan cap, so append cannot hold it whole): submit_execution_plan with the first "+
                      segment+" steps, let that segment finish and verify completely, then submit the next at most "+
                      segment+" steps as a fresh new plan (no append), repeating until done, retaining every step id and check exactly."
                    : "This compiled plan has "+steps.Count+" steps: submit_execution_plan with the first "+
                      segment+" steps, then append:true with the next at most "+
                      segment+" at a time (segment size keeps each submit under "+
                      Tools.PlanLimits.MaxModelPlanChars+" characters), retaining every step id and check exactly.";
            }
            return plan.ToString(Newtonsoft.Json.Formatting.None);
        }
        public static string Template(string name,string sheet,HostType host)
        {
            if(host!=HostType.Excel) throw new ArgumentException("Typed templates currently available for Excel: gold, gold_shop, inventory, invoice. Use the host guide for other documents.");
            if(name!="gold" && name!="gold_shop" && name!="inventory" && name!="invoice") throw new ArgumentException("Available templates: gold, gold_shop, inventory, invoice.");
            if(string.IsNullOrWhiteSpace(sheet)) throw new ArgumentException("An exact new sheet name is required.");
            // gold_shop appends a suffix per sheet
            // ( — محصولات), so a base name over 21 chars
            // can never fit Excel's 31-char sheet cap;
            // say so up front instead of a raw refusal.
            if(name=="gold_shop" && sheet.Length>21) throw new ArgumentException("gold_shop adds a suffix to each sheet name (for example — محصولات), so the base sheet name must be at most 21 characters (Excel sheet names hold 31). Shorten the sheet name.");
            var plan=JObject.Parse(Read(name+".json"));
            if(name=="gold_shop")
            {
                var names=new Dictionary<string,string> {
                    {"@SALES@",sheet+" — فروش"}, {"@PRODUCTS@",sheet+" — محصولات"},
                    {"@CUSTOMERS@",sheet+" — مشتریان"}, {"@SUMMARY@",sheet+" — گزارش"}
                };
                foreach(var value in plan.Descendants().OfType<JValue>().Where(v=>v.Type==JTokenType.String).ToList())
                {
                    string text=(string)value;
                    var property=value.Parent as JProperty;
                    bool formula=property!=null && property.Name=="formula";
                    foreach(var pair in names) text=text.Replace(pair.Key,formula?pair.Value.Replace("'","''"):pair.Value);
                    value.Value=text;
                }
            }
            foreach(JObject step in (JArray)plan["steps"])
            {
                if(name!="gold_shop")
                {
                    step["args"]["sheet"]=sheet;
                    foreach(JObject check in (JArray)step["checks"]) check["sheet"]=sheet;
                }
                Tools.ExcelTableBuilder.ValidatePlan(step["args"].ToString());
                foreach(JObject check in (JArray)step["checks"]) ExecutionPlan.ValidateCheck(check,host);
            }
            return plan.ToString(Newtonsoft.Json.Formatting.None);
        }
    }
}
