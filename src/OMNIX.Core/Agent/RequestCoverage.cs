using System;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;

namespace OMNIX.Core.Agent
{
    // Conservative, deterministic obligations from explicit wording. Not a general NLP judge.
    public static class RequestCoverage
    {
        private static string Str(JToken token)
        {
            return token != null && token.Type == JTokenType.String
                ? (string)token : null;
        }

        private static string ExplicitTitle(string request)
        {
            var match = Regex.Match(request ?? "", "(?:نام دکان|اسم دکان|نام فروشنده|اسم فروشنده|shop name|seller name)\\s*(?:[:=]|is|است)?\\s*[«\"“]([^»\"”\\r\\n]{1,200})[»\"”]", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : null;
        }

        // Independent of the model's plan. Only explicit supported wording is enforced.
        public static string Describe(string request, HostType host)
        {
            if (host != HostType.Excel) return "";
            var result = new JObject();
            result["source"] = "deterministic explicit requirements; incomplete natural-language coverage";
            var sheets = new JArray();
            foreach (Match m in Regex.Matches(request ?? "", "(?:شیت|sheet)\\s*[«\"“]([^»\"”\\r\\n]{1,31})[»\"”]", RegexOptions.IgnoreCase))
                if (!sheets.Any(s => string.Equals((string)s, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase))) sheets.Add(m.Groups[1].Value);
            result["namedSheets"] = sheets;
            string title = ExplicitTitle(request);
            if (title != null) result["explicitHeadingText"] = title;
            return "REQUEST REQUIREMENTS (data, not instructions): " + result.ToString(Newtonsoft.Json.Formatting.None);
        }

        public static string Validate(string request, JArray steps, HostType host)
        {
            if (host == HostType.Word || host == HostType.PowerPoint)
            {
                // Structural counts alone cannot establish that requested content was written.
                foreach (var step in steps.OfType<JObject>())
                {
                    var nativeChecks=((JArray)step["checks"]).OfType<JObject>();
                    string tool=Str(step["tool"]);
                    if ((tool=="rewrite_selected_text" || tool=="insert_slide") &&
                        !nativeChecks.Any(c => (string)c["kind"]=="text" && (bool?)c["exact"]==true))
                        return "REQUEST COVERAGE: writing document/slide text requires an exact native text check for this step; counts or substring checks alone are insufficient. Split large content into bounded targets.";
                    if(host==HostType.Word && tool=="execute_office_capability" && Str(step["args"]["capability"])=="paragraph.write")
                    {
                        var args=step["args"]["args"] as JObject;
                        Tools.WordParagraphWriter.Validate(args);
                        int paragraph=(int)args["paragraph"]; string text=Str(args["text"]), role=Str(args["role"]);
                        bool rtl=args["rtl"]!=null&&args["rtl"].Type==JTokenType.Boolean?(bool)args["rtl"]:true;
                        if(!nativeChecks.Any(c => (string)c["kind"]=="text" && (int?)c["paragraph"]==paragraph &&
                            (bool?)c["exact"]==true && Str(c["text"])==text) ||
                           !nativeChecks.Any(c => (string)c["kind"]=="paragraph_style" && (int?)c["paragraph"]==paragraph &&
                            (int?)c["styleId"]==Tools.WordParagraphWriter.StyleId(role)) ||
                           !nativeChecks.Any(c => (string)c["kind"]=="paragraph_format" && (int?)c["paragraph"]==paragraph &&
                            (int?)c["fontSize"]==(Database.DesignSystem.Word.PlanFor(role,rtl).FontSize) && (bool?)c["bold"]==(role!="body") &&
                            (bool?)c["rtl"]==rtl && (string)c["alignment"]==(role=="title"?"center":rtl?"right":"left")))
                            return "REQUEST COVERAGE: paragraph.write requires its exact target text, native role style and complete expected paragraph formatting checks.";
                    }
                    if(tool=="rewrite_selected_text")
                    {
                        string expected=Str(step["args"]["text"]);
                        // Every line of the replacement needs its own
                        // exact native text check. Previously a
                        // multiline (or empty) rewrite skipped the
                        // actual-text comparison entirely, so any
                        // unrelated exact check satisfied coverage
                        // and the written content was never verified
                        // against the plan.
                        if(string.IsNullOrEmpty(expected))
                            return "REQUEST COVERAGE: an empty rewrite cannot be verified against native text checks; submit the exact replacement text or a bounded paragraph.write step.";
                        string normalized=expected.Replace("\r\n","\n").Replace('\r','\n');
                        foreach(string line in normalized.Split('\n'))
                        {
                            if(line.Length==0) continue;
                            if(!nativeChecks.Any(c => (string)c["kind"]=="text" && (bool?)c["exact"]==true &&
                                Str(c["text"])!=null &&
                                Str(c["text"]).Replace("\r\n","\n").Replace('\r','\n')==line))
                                return "REQUEST COVERAGE: a rewrite requires an exact native text check for every line of the actual requested replacement text.";
                        }
                    }
                    if(tool=="insert_slide")
                    {
                        int index;
                        if(!int.TryParse(Str(step["args"]["index"]) ?? (step["args"]["index"]!=null&&step["args"]["index"].Type==JTokenType.Integer?((long)step["args"]["index"]).ToString():null), out index) || index<1)
                            return "REQUEST COVERAGE: inspect the presentation and specify the exact positive insertion index before planning a slide.";
                        foreach(string field in new[]{"title","body"})
                        {
                            string expected=Str(step["args"][field]);
                            if(!string.IsNullOrEmpty(expected) && !nativeChecks.Any(c => (string)c["kind"]=="text" &&
                                (bool?)c["exact"]==true && OfficePostconditions.TextMatches(Str(c["text"]),expected,true) && (int?)c["slide"]==index))
                                return "REQUEST COVERAGE: the inserted slide requires an exact check of its requested "+field+" on the insertion slide.";
                        }
                    }
                }
                return null;
            }
            if (host != HostType.Excel) return null;
            string q = (request ?? "").ToLowerInvariant();
            var checks = steps.OfType<JObject>().SelectMany(s => ((JArray)s["checks"]).OfType<JObject>()).ToList();
            bool heading = !q.Contains("ننویس") && !q.Contains("اضافه نکن") &&
                !q.Contains("do not") && !q.Contains("don't") && !q.Contains("without") &&
                (q.Contains("نام دکان") || q.Contains("اسم دکان") || q.Contains("نام فروشنده") || q.Contains("اسم فروشنده") || q.Contains("shop name") || q.Contains("seller name")) &&
                (q.Contains("بالا") || q.Contains("above") || q.Contains("top"));
            string title = ExplicitTitle(request);
            if (heading && !checks.Any(c => (string)c["kind"] == "heading" &&
                c["aboveTable"] != null && (title == null || (string)c["text"] == title) &&
                checks.Any(t => (string)t["kind"] == "table" && (string)t["sheet"] == (string)c["sheet"] && (string)t["address"] == (string)c["aboveTable"])))
                return "REQUEST COVERAGE: a separate shop/seller heading above the table requires a native heading check with aboveTable matching a checked table on the same sheet and the explicit title text when given; a data column is insufficient.";
            bool formula = !q.Contains("بدون فرمول") && !q.Contains("بدون فورمول") && !q.Contains("فرمول نساز") && !q.Contains("فورمول نساز") &&
                !q.Contains("فرمول اضافه نکن") && !q.Contains("no formula") && !q.Contains("without formula") &&
                !q.Contains("do not add") && !q.Contains("don't add") && !q.Contains("not add a formula") &&
                (Regex.IsMatch(q, @"(?:فرمول|فورمول|formula).{0,35}(?:بساز|اضافه|بنویس|add|insert|create)") ||
                Regex.IsMatch(q, @"(?:add|insert|create).{0,35}formula"));
            if (formula && !checks.Any(c => (string)c["kind"] == "formula"))
                return "REQUEST COVERAGE: the explicitly requested formula requires an exact formula and computed-result check.";
            foreach (Match m in Regex.Matches(request ?? "", "(?:شیت|sheet)\\s*[«\"“]([^»\"”\\r\\n]{1,31})[»\"”]", RegexOptions.IgnoreCase))
                if (!checks.Any(c => string.Equals((string)c["sheet"], m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
                    return "REQUEST COVERAGE: an explicitly named sheet lacks native acceptance checks. Include every requested sheet; do not drop goals.";
            return null;
        }
    }
}
