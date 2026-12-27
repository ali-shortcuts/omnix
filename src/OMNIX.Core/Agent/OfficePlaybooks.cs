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
            string name=(string)options["name"];
            if(host==HostType.Excel) return Template(name,(string)options["sheet"],host);
            bool rtl=true;
            if(options["rtl"]!=null) { if(options["rtl"].Type!=JTokenType.Boolean) throw new ArgumentException("rtl must be boolean."); rtl=(bool)options["rtl"]; }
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
                string customTitle=(string)options["title"];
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
            string title=(string)options["title"]??(string)template["title"];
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
        private static int StartIndex(JObject options)
        {
            if(options["startIndex"]==null || options["startIndex"].Type!=JTokenType.Integer || (int)options["startIndex"]<1 || (int)options["startIndex"]>9997)
                throw new ArgumentException("PowerPoint templates/decks require an inspected startIndex between 1 and 9997.");
            return (int)options["startIndex"];
        }
        // Validate compiled steps exactly as submit_execution_plan will:
        // full Submit for an initial-size plan; per-check validation
        // plus a submit hint for a longer one (submit the first 12,
        // then append:true in segments of at most 12).
        private static string CompiledPlan(JArray steps,HostType host)
        {
            var plan=new JObject { ["steps"]=steps };
            if(steps.Count<=Tools.PlanLimits.MaxInitialModelSteps)
            {
                var validator=new ExecutionPlan(); validator.Begin("template sample",true); validator.Submit(plan.ToString(),host);
            }
            else
            {
                foreach(JObject step in steps)
                    foreach(JObject check in (JArray)step["checks"])
                        ExecutionPlan.ValidateCheck(check,host);
                plan["submitHint"]="This compiled plan has "+steps.Count+" steps: submit_execution_plan with the first "+
                    Tools.PlanLimits.MaxInitialModelSteps+" steps, then append:true with the next at most "+
                    Tools.PlanLimits.MaxInitialModelSteps+" at a time, retaining every step id and check exactly.";
            }
            return plan.ToString(Newtonsoft.Json.Formatting.None);
        }
        public static string Template(string name,string sheet,HostType host)
        {
            if(host!=HostType.Excel) throw new ArgumentException("Typed templates currently available for Excel: gold, gold_shop, inventory, invoice. Use the host guide for other documents.");
            if(name!="gold" && name!="gold_shop" && name!="inventory" && name!="invoice") throw new ArgumentException("Available templates: gold, gold_shop, inventory, invoice.");
            if(string.IsNullOrWhiteSpace(sheet)) throw new ArgumentException("An exact new sheet name is required.");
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
