using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Skill evaluation harness (v0.2 hardening): fixed fa/en prompts with expected pack,
// slice must-fit and must-contain rules. Scores routing + slicing quality
// per skill version; a regression here means a skill edit made weak-model
// guidance worse. Pure logic, no live model.
internal static class SkillEvalTests
{
    private sealed class Case
    {
        public string Prompt; public SkillHost Host;
        public string ExpectPack; public string[] SliceMustContain;
    }

    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(SkillEvalTests).Assembly),
            new List<KeyValuePair<string, string>>());
        SkillLoader.AttachReferences(packs,
            SkillLoader.BundledReferences(typeof(SkillEvalTests).Assembly));

        check(packs.All(p => p.References != null), "skilleval: references attached", null);
        var word = packs.FirstOrDefault(p => p.Id == "word-document");
        check(word != null && word.References.ContainsKey("afghan-official-letter")
              && word.References.ContainsKey("meeting-minutes"),
            "skilleval: word references bundled", null);
        var ppt = packs.FirstOrDefault(p => p.Id == "powerpoint-deck");
        check(ppt != null && ppt.References.ContainsKey("educational-deck"),
            "skilleval: ppt reference bundled", null);

        var cases = new[]
        {
            new Case { Prompt="برای تانگ تیلم دیتابیس بساز", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"تانگ تیل","بنزین فروشی"} },
            new Case { Prompt="دیتابیس طلا فروشی احمد", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"عیار","اجرت"} },
            new Case { Prompt="معاش دولتی کارمندان شعبه را بساز", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"بست","قابل تادیه"} },
            new Case { Prompt="وارده و صادره مکتوب‌ها", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"وارده","صادره"} },
            new Case { Prompt="مکتوب رسمی به ریاست معارف بنویس", Host=SkillHost.Word,
                ExpectPack="word-document",
                SliceMustContain=new[]{"مکتوب","موضوع"} },
            new Case { Prompt="صورت‌جلسه امروز را بساز", Host=SkillHost.Word,
                ExpectPack="word-document",
                SliceMustContain=new[]{"فیصله"} },
            new Case { Prompt="ارائه آموزشی حسابداری برای صنف بساز", Host=SkillHost.PowerPoint,
                ExpectPack="powerpoint-deck",
                SliceMustContain=new[]{"هدف درس"} },
            new Case { Prompt="build a shop database", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"قرض"} },
            // Semantic fallback: concept words, no trigger noun.
            new Case { Prompt="یک عریضه برای اداره آماده کن", Host=SkillHost.Word,
                ExpectPack="word-document", SliceMustContain=new string[0] },
            new Case { Prompt="برای تدریس در صنف اسلاید می‌خواهم", Host=SkillHost.PowerPoint,
                ExpectPack="powerpoint-deck", SliceMustContain=new string[0] },
        };

        int routed = 0;
        foreach (var c in cases)
        {
            var selected = SkillSelector.Select(packs, c.Host, c.Prompt);
            bool ok = selected.Any(p => p.Id == c.ExpectPack);
            if (ok) routed++;
            check(ok, "skilleval route: " + c.Prompt,
                string.Join(",", selected.Select(p => p.Id).ToArray()));
            var pack = packs.FirstOrDefault(p => p.Id == c.ExpectPack);
            string slice = SkillGate.RenderSlice(pack, c.Prompt, true);
            check(slice.Length <= 2600, "skilleval slice cap: " + c.Prompt,
                slice.Length.ToString());
            foreach (string must in c.SliceMustContain)
                check(slice.Contains(must),
                    "skilleval slice contains " + must + ": " + c.Prompt, null);
        }
        eq(cases.Length, routed, "skilleval: routing score full");

        // Forbidden rules survive slicing for every pack/query.
        foreach (var pack in packs)
        {
            string slice = SkillGate.RenderSlice(pack, pack.Id, true);
            check(slice.Length <= 2600, "skilleval cap " + pack.Id, slice.Length.ToString());
            bool hasForbidden = (pack.Checks ?? new string[0]).Any(x =>
                x.IndexOf("FORBIDDEN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                x.IndexOf("No forbidden", StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasForbidden)
                check(slice.IndexOf("FORBIDDEN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                      slice.IndexOf("No forbidden", StringComparison.OrdinalIgnoreCase) >= 0,
                    "skilleval forbidden survives " + pack.Id, null);
        }

        // Typo tolerance: one-letter typo in a trigger still routes.
        var typo = SkillSelector.Select(packs, SkillHost.PowerPoint,
            "presentaton for training");
        check(typo.Any(p => p.Id == "powerpoint-deck"),
            "skilleval: typo routing", string.Join(",", typo.Select(p => p.Id).ToArray()));

        // Risk tiers: Edit confirms destructive/password ops, not routine.
        check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                "execute_office_capability",
                "{\"capability\":\"workbook.protect_structure\"}"),
            "risk: Edit confirms protect", null);
        check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                "execute_office_capability",
                "{\"capability\":\"slide.delete\"}"),
            "risk: Edit confirms slide.delete", null);
        check(!AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                "write_to_cell", "{}"),
            "risk: Edit routine write no confirm", null);
        check(AgentModePolicy.RequiresConfirmation(AgentMode.Plan,
                "write_to_cell", "{}"),
            "risk: Plan confirms routine write", null);

        // References are text-only: script files in references/ are ignored
        // by loader contract (only *.md globbed / .md resources accepted).
        check(SkillLoader.BundledReferences(typeof(SkillEvalTests).Assembly)
                .Values.All(r => r.Keys.All(k => !k.Contains("."))),
            "skilleval: reference names clean", null);

        WorkedCompositionEval();
        EdgeRoutingEval(packs);
        CatalogueEval();
        GateBudgetEval(packs);
        AccessConversationLearnEval(packs);
    }

    // Standard structure + governed access + conversation + safe learning:
    // every pack carries the same sections, and the slice surfaces the
    // exact-question/no-reintro/no-garbled rule, the settings access map
    // and the learn/self-improve guardrails on their queries, in cap.
    private static void AccessConversationLearnEval(List<SkillPack> packs)
    {
        string[] sections = { "## access map", "## conversation rules",
            "## learn / self-improve", "## dari dictionary" };
        foreach (var pack in packs)
        {
            string instructions = (pack.Instructions ?? "").ToLowerInvariant();
            foreach (string section in sections)
                Check(instructions.Contains(section),
                    "skilleval standard section " + section + ": " + pack.Id);
            Check(instructions.Contains("exact question") &&
                  instructions.Contains("reintroduce") &&
                  instructions.Contains("garbled"),
                "skilleval conversation rule: " + pack.Id);
            Check(instructions.Contains("list_omnix_tools") &&
                  instructions.Contains("read_omnix_settings") &&
                  instructions.Contains("update_omnix_settings") &&
                  instructions.Contains("list_office_capabilities") &&
                  instructions.Contains("show_office_tool") &&
                  instructions.Contains("search_document"),
                "skilleval access map tools: " + pack.Id);
            Check(instructions.Contains("never silently self-modify") &&
                  instructions.Contains("verified success") &&
                  instructions.Contains("anonymized"),
                "skilleval safe learning: " + pack.Id);
            // Forbidden check guarantees the rule survives any slice.
            string slice = SkillGate.RenderSlice(pack, pack.Id, true);
            Check(slice.Length <= 2600 &&
                  slice.Contains("reintroduce") &&
                  slice.Contains("garbled") &&
                  slice.Contains("API keys"),
                "skilleval slice conversation/access: " + pack.Id,
                slice.Length.ToString());
            string settings = SkillGate.RenderSlice(pack,
                "تنظیمات مدل زبان settings", true);
            Check(settings.Length <= 2600 &&
                  settings.Contains("update_omnix_settings"),
                "skilleval slice settings access: " + pack.Id,
                settings.Length.ToString());
            string learn = SkillGate.RenderSlice(pack,
                "یادگیری learn success pattern", true);
            Check(learn.Length <= 2600 && learn.Contains("LEARN"),
                "skilleval slice learn: " + pack.Id,
                learn.Length.ToString());
        }
        // Deep Afghan dictionary surfaces by domain.
        var afghan = packs.First(p => p.Id == "afghan-business");
        string gov = SkillGate.RenderSlice(afghan,
            "معاش دولتی کارمندان شعبه را بساز", true);
        Check(gov.Contains("بست") && gov.Contains("قابل تادیه"),
            "skilleval dictionary gov payroll surfaces");
        string gold = SkillGate.RenderSlice(afghan,
            "دیتابیس طلا فروشی احمد", true);
        Check(gold.Contains("عیار") && gold.Contains("اجرت"),
            "skilleval dictionary gold surfaces");
    }
    // ---- weak-model mocked end-to-end: slice skeleton -> compose -> compile ----

    private static string[] SliceComposeIds(string slice)
    {
        int at = slice.IndexOf("\"compose\":[", StringComparison.Ordinal);
        if (at < 0) return new string[0];
        int end = slice.IndexOf(']', at);
        if (end < 0) return new string[0];
        return slice.Substring(at, end - at).Split('"')
            .Where(t => CompositionPrimitives.ById(t) != null)
            .Distinct().ToArray();
    }

    private static void WeakModelBuild(string request, string name)
    {
        string slice = CompositionPrimitives.RenderSlice(request, true);
        Check(slice.Length <= 2600, name + ": slice <=2600",
            slice.Length.ToString());
        Check(slice.Contains("Build:") && slice.Contains("\"compose\""),
            name + ": slice keeps Build skeleton");
        var ids = SliceComposeIds(slice);
        Check(ids.Length >= 1, name + ": skeleton lists digits",
            string.Join(",", ids));
        BuildCompose(ids, name + " skeleton");
    }

    private static void BuildCompose(string[] ids, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            CompositionPrimitives.ComposeSpecJson(
                "دیتابیس " + name, "fa", ids).ToString(), out errors);
        Check(spec != null, name + ": compose parses",
            string.Join(",", ids) + " :: " +
            string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan != null && plan.Stages.Count > 0,
            name + ": compiles");
        Check(spec.Summary != null &&
              spec.Summary.Metrics.Count >= spec.Entities.Count,
            name + ": summary metrics generated");
        foreach (var entity in spec.Entities)
            foreach (var field in entity.Fields.Where(f => f.Type == "formula"))
            {
                double value;
                Check(DatabaseCompiler.TryEvaluateFormula(
                        spec, entity, field, entity.Rows[0], out value),
                    name + ": formula evaluates " + entity.Key + "." + field.Key);
            }
    }

    // All 15 worked novel compositions: detection, slice budget, every
    // worked digit visible in the slice, skeleton build, full worked
    // composition build with formula evaluation.
    private static void WorkedCompositionEval()
    {
        Eq(15, CompositionPrimitives.WorkedCompositions.Length,
            "skilleval: 15 worked compositions");
        foreach (string[] worked in CompositionPrimitives.WorkedCompositions)
        {
            string name = "skilleval worked[" + worked[0] + "]";
            string request = worked[0] + " دیتابیس بساز";
            Check(CompositionPrimitives.IsNovelDomain(request),
                name + ": detected novel");
            string slice = CompositionPrimitives.RenderSlice(request, true);
            Check(slice.Length <= 2600, name + ": slice <=2600",
                slice.Length.ToString());
            foreach (string id in worked[1].Split('+'))
                Check(slice.Contains(id), name + ": slice shows digit " + id);
            WeakModelBuild(request, name);
            BuildCompose(worked[1].Split('+'), name + " full");
        }
    }

    private static bool Selects(List<SkillPack> packs, SkillHost host,
        string request, string packId)
    {
        return SkillSelector.Select(packs, host, request)
            .Any(p => p.Id == packId);
    }

    private static bool SelectsPrimitive(string request, string primitiveId)
    {
        return CompositionPrimitives.Select(request)
            .Any(p => p.Id == primitiveId);
    }

    private static void EdgeRoutingEval(List<SkillPack> packs)
    {
        // Mixed fa/en + English plurals.
        const string mixed = "برای car rentals دیتابیس بساز، customers و payments هم باشد";
        Check(CompositionPrimitives.IsNovelDomain(mixed),
            "skilleval edge: mixed fa/en novel");
        Check(SelectsPrimitive(mixed, "rental") &&
              SelectsPrimitive(mixed, "customer") &&
              SelectsPrimitive(mixed, "payment"),
            "skilleval edge: mixed fa/en plurals select digits",
            string.Join(",", CompositionPrimitives.Select(mixed)
                .Select(p => p.Id).ToArray()));
        WeakModelBuild(mixed, "skilleval edge mixed");

        // Arabic keyboard ي/ك everywhere.
        string arabic = "\u0643رايه موتر د\u064aتاب\u064aس بساز"
            .Replace("ي", "\u064a");
        Check(CompositionPrimitives.IsNovelDomain(arabic),
            "skilleval edge: Arabic keyboard novel");
        Check(SelectsPrimitive(arabic, "rental") &&
              SelectsPrimitive(arabic, "vehicle"),
            "skilleval edge: Arabic keyboard selects rental+vehicle",
            string.Join(",", CompositionPrimitives.Select(arabic)
                .Select(p => p.Id).ToArray()));
        string arabicGold = "د\u064aتاب\u064aس طلا فروش\u064a";
        Check(Selects(packs, SkillHost.Excel, arabicGold, "afghan-business"),
            "skilleval edge: Arabic keyboard طلا فروشی routes afghan");
        string arabicLetter = "م\u0643توب رسم\u064a بنو\u064aس";
        Check(Selects(packs, SkillHost.Word, arabicLetter, "word-document"),
            "skilleval edge: Arabic keyboard مکتوب routes word");

        // ZWNJ / space / joined variants select identically.
        foreach (string variant in new[]
                 { "پیش\u200cپرداخت", "پیش پرداخت", "پیشپرداخت" })
        {
            string request = "دیتابیس خیاطی سفارش و " + variant;
            Check(SelectsPrimitive(request, "order") &&
                  SelectsPrimitive(request, "payment"),
                "skilleval edge: ZWNJ variant " + variant,
                string.Join(",", CompositionPrimitives.Select(request)
                    .Select(p => p.Id).ToArray()));
        }
        foreach (string variant in new[]
                 { "صورت\u200cجلسه", "صورت جلسه", "صورتجلسه" })
            Check(Selects(packs, SkillHost.Word,
                    variant + " امروز را بساز", "word-document"),
                "skilleval edge: ZWNJ صورت‌جلسه variant " + variant);
        Check(SelectsPrimitive("خرید از تأمین کننده", "supplier") &&
              SelectsPrimitive("خرید از تامینکننده", "supplier"),
            "skilleval edge: تأمین‌کننده ZWNJ variants select supplier");

        // Ambiguous noun-only: domain noun composes, generic nouns keep
        // pack routing, حساب alone is formulas, دفتر حساب is a ledger.
        Check(CompositionPrimitives.IsNovelDomain("خیاطی"),
            "skilleval edge: noun-only خیاطی composes");
        Check(!CompositionPrimitives.IsNovelDomain("قرض") &&
              Selects(packs, SkillHost.Excel, "قرض", "afghan-business"),
            "skilleval edge: noun-only قرض stays afghan pack");
        Check(!CompositionPrimitives.IsNovelDomain("فروش") &&
              Selects(packs, SkillHost.Excel, "فروش", "afghan-business"),
            "skilleval edge: noun-only فروش stays afghan pack");
        Check(!CompositionPrimitives.IsNovelDomain("حساب") &&
              Selects(packs, SkillHost.Excel, "حساب", "excel-formulas"),
            "skilleval edge: noun-only حساب routes formulas");
        var ledger = SkillSelector.Select(packs, SkillHost.Excel, "دفتر حساب");
        Check(ledger.Count > 0 && ledger[0].Id == "excel-database",
            "skilleval edge: دفتر حساب ledger beats حساب formula trigger",
            string.Join(",", ledger.Select(p => p.Id).ToArray()));
        Check(Selects(packs, SkillHost.Excel, "جدول", "excel-database"),
            "skilleval edge: noun-only جدول routes excel-database");
        Check(Selects(packs, SkillHost.Excel, "مکتوب", "afghan-business"),
            "skilleval edge: noun-only مکتوب in Excel routes afghan");
        var wordPrimary = SkillGate.Primary(
            SkillSelector.Select(packs, SkillHost.Word, "مکتوب"),
            SkillHost.Word);
        Check(wordPrimary != null && wordPrimary.Id == "word-document",
            "skilleval edge: noun-only مکتوب in Word primary is word");

        // Short novel requests (one domain digit) reach composition and
        // build end-to-end from the slice skeleton.
        foreach (string request in new[]
                 {
                     "دیتابیس خیاطی بساز", "دیتابیس لابراتوار بساز",
                     "دیتابیس کورس آموزشی بساز", "دیتابیس کتابخانه بساز",
                     "دیتابیس سالون عروسی بساز", "دیتابیس رهنمای معاملات بساز",
                     "دیتابیس زراعت بساز", "دیتابیس صرافی بساز",
                     "دیتابیس نانوایی بساز", "دیتابیس قصابی بساز",
                     "دیتابیس سلمانی بساز", "دیتابیس رخصتی بساز",
                     "دیتابیس تخصیص بودجه بساز"
                 })
        {
            Check(CompositionPrimitives.IsNovelDomain(request),
                "skilleval edge: short novel " + request);
            WeakModelBuild(request, "skilleval edge short " + request);
        }

        // Companions for single-digit domains.
        Check(SelectsPrimitive("دیتابیس کورس آموزشی بساز", "customer") &&
              SelectsPrimitive("دیتابیس کورس آموزشی بساز", "employee") &&
              SelectsPrimitive("دیتابیس کورس آموزشی بساز", "payment"),
            "skilleval edge: course companions customer+employee+payment");
        Check(SelectsPrimitive("کتابخانه", "customer") &&
              SelectsPrimitive("کتابخانه", "payment"),
            "skilleval edge: library companions customer+payment");
        Check(SelectsPrimitive("صرافی", "customer"),
            "skilleval edge: payment companion customer");

        // Formula question must not steal composition/formulas routing.
        Check(!CompositionPrimitives.IsNovelDomain(
                "فرمول مجموع فروش و قرض را بنویس"),
            "skilleval edge: formula question not novel composition");
        Check(Selects(packs, SkillHost.Excel,
                "فرمول مجموع فروش را بنویس", "excel-formulas"),
            "skilleval edge: formula question routes formulas");

        // Typo with punctuation + semantic concepts.
        Check(Selects(packs, SkillHost.PowerPoint,
                "presentaton, for training", "powerpoint-deck"),
            "skilleval edge: typo with comma routes deck");
        Check(Selects(packs, SkillHost.Excel, "موجودی جنس", "afghan-business"),
            "skilleval edge: concept موجودی جنس routes afghan");
        Check(Selects(packs, SkillHost.Excel, "قرضداری مشتری", "afghan-business"),
            "skilleval edge: concept قرضداری routes afghan");

        // Afghan/gov/Dari routing.
        Check(Selects(packs, SkillHost.Excel, "لیست رخصتی", "afghan-business"),
            "skilleval gov: رخصتی routes afghan");
        Check(Selects(packs, SkillHost.Excel, "تخصیص بودجه شعبه", "afghan-business"),
            "skilleval gov: بودجه routes afghan");
        Check(SelectsPrimitive("حاضری کارمندان دولتی بست", "gov_employee") &&
              !SelectsPrimitive("حاضری کارمندان دولتی بست", "employee"),
            "skilleval gov: gov attendance selects gov_employee only");
        Check(SelectsPrimitive("تحویلخانه و حاضری", "gov_employee"),
            "skilleval gov: warehouse+attendance selects gov_employee");
        Check(CompositionPrimitives.IsNovelDomain(
                "دیتابیس دفتر دولتی وارده و صادره تحویلخانه تدارکات تخصیص بساز"),
            "skilleval gov: ministry multi-register composes");
        WeakModelBuild(
            "دیتابیس دفتر دولتی وارده و صادره تحویلخانه تدارکات تخصیص بساز",
            "skilleval gov ministry");
        Check(!CompositionPrimitives.IsNovelDomain("دیتابیس معاش دولتی بساز"),
            "skilleval gov: gov payroll stays template");

        // Typo fallback for digits and pack triggers.
        Check(SelectsPrimitive("دیتابیس خیاتی بساز", "order"),
            "skilleval edge: typo خیاتی selects order");
        Check(CompositionPrimitives.IsNovelDomain("دیتابیس خیاتی بساز"),
            "skilleval edge: typo novel domain composes");
        Check(SelectsPrimitive("دیتابیس لابراتور بساز", "patient_record"),
            "skilleval edge: typo لابراتور selects patient_record");
        Check(Selects(packs, SkillHost.Excel, "دیتابس", "excel-database"),
            "skilleval edge: typo دیتابس routes excel-database");

        // Companions never invent the wrong actor sheet.
        Check(!SelectsPrimitive("خرید از تأمین‌کننده قرض", "customer"),
            "skilleval edge: supplier purchase invents no customer");
        Check(!SelectsPrimitive("دیتابیس دوسیه و آرشیف بساز", "customer"),
            "skilleval edge: gov archive invents no customer");
    }

    // 34-primitive catalogue integrity: ids, sheets, samples, choices,
    // formula placeholders, aggregate terms, lookup alternatives.
    private static void CatalogueEval()
    {
        var all = CompositionPrimitives.All;
        Eq(134, all.Length, "skilleval catalogue: 134 primitives");
        Eq(134, all.Select(p => p.Id).Distinct().Count(),
            "skilleval catalogue: ids unique");
        var categories = new HashSet<string>
            { "actor", "thing", "transaction", "money", "time", "status", "summary" };
        foreach (var p in all)
        {
            Check(categories.Contains(p.Category),
                "skilleval catalogue: category " + p.Id, p.Category);
            Check(!string.IsNullOrWhiteSpace(p.SheetFa) &&
                  !string.IsNullOrWhiteSpace(p.SheetEn),
                "skilleval catalogue: sheets fa/en " + p.Id);
            var keywordKeys = p.Keywords
                .Select(k => SkillSelector.NormalizeText(k).Replace(" ", ""))
                .ToList();
            Eq(keywordKeys.Count, keywordKeys.Distinct().Count(),
                "skilleval catalogue: keywords distinct " + p.Id);
            if (!p.IsEntity) continue;
            Eq(p.Fields.Length, p.Fields.Select(f => f.Key).Distinct().Count(),
                "skilleval catalogue: field keys unique " + p.Id);
            foreach (var f in p.Fields)
            {
                if (f.Formula != null)
                    foreach (string placeholder in f.Formula.Split('{', '}')
                                 .Where(t => t.Length > 0 &&
                                     !t.Contains("+") && !t.Contains("-") &&
                                     !t.Contains("*") && !t.Contains("/")))
                        Check(p.Fields.Any(x => x.Key == placeholder),
                            "skilleval catalogue: formula placeholder " +
                            p.Id + "." + f.Key + " {" + placeholder + "}");
                if (f.AggregateTerms != null)
                    foreach (var term in f.AggregateTerms)
                    {
                        var target = CompositionPrimitives.ById(term.Entity);
                        Check(target != null &&
                              target.Fields.Any(x => x.Key == term.MatchField) &&
                              target.Fields.Any(x => x.Key == term.ValueField) &&
                              (term.ExcludeField == null ||
                               target.Fields.Any(x => x.Key == term.ExcludeField)),
                            "skilleval catalogue: aggregate term " +
                            p.Id + "." + f.Key + " -> " + term.Entity);
                    }
                var lookupIds = new List<string>();
                if (f.LookupPrimitive != null) lookupIds.Add(f.LookupPrimitive);
                if (f.LookupPrimitiveAlternatives != null)
                    lookupIds.AddRange(f.LookupPrimitiveAlternatives);
                foreach (string lookupId in lookupIds)
                {
                    var target = CompositionPrimitives.ById(lookupId);
                    Check(target != null &&
                          target.Fields.Any(x => x.Key == f.LookupField),
                        "skilleval catalogue: lookup resolves " +
                        p.Id + "." + f.Key + " -> " + lookupId);
                }
            }
            // Sample row: inputs only, known keys, required present,
            // choice values from the Dari choice list.
            Check(p.Sample != null, "skilleval catalogue: sample " + p.Id);
            if (p.Sample == null) continue;
            foreach (var pair in p.Sample)
            {
                var field = p.Fields.FirstOrDefault(f => f.Key == pair.Key);
                Check(field != null,
                    "skilleval catalogue: sample key known " + p.Id + "." + pair.Key);
                if (field == null) continue;
                Check(field.Type != "formula",
                    "skilleval catalogue: sample omits formula " +
                    p.Id + "." + pair.Key);
                if (field.ChoicesFa != null && pair.Value is string)
                    Check(field.ChoicesFa.Contains((string)pair.Value),
                        "skilleval catalogue: sample choice valid " +
                        p.Id + "." + pair.Key, pair.Value.ToString());
            }
            foreach (var f in p.Fields.Where(f => f.Required))
                Check(p.Sample.ContainsKey(f.Key),
                    "skilleval catalogue: sample has required " +
                    p.Id + "." + f.Key);
        }
        // Only known sheet collision: employee/gov_employee (کارمندان),
        // resolved by Select dedupe + parser title rename.
        var sheetDupes = all.Where(p => p.IsEntity)
            .GroupBy(p => p.SheetFa).Where(g => g.Count() > 1)
            .Select(g => string.Join("+", g.Select(p => p.Id)
                .OrderBy(id => id).ToArray())).ToArray();
        Eq(1, sheetDupes.Length, "skilleval catalogue: one sheet collision");
        if (sheetDupes.Length == 1)
            Eq("employee+gov_employee", sheetDupes[0],
                "skilleval catalogue: collision is employee pair");
        List<string> errors;
        var both = DatabaseSpecParser.Parse(
            CompositionPrimitives.ComposeSpecJson("دفتر", "fa",
                new[] { "employee", "gov_employee", "attendance" }).ToString(),
            out errors);
        Check(both != null, "skilleval catalogue: employee+gov compose parses",
            string.Join("; ", errors));
        if (both != null)
            Eq(3, both.Entities.Select(e => e.Sheet).Distinct().Count(),
                "skilleval catalogue: employee+gov sheets distinct");
    }

    // Mandatory gate + token budget for load_skill outputs.
    private static void GateBudgetEval(List<SkillPack> packs)
    {
        var afghan = packs.First(p => p.Id == "afghan-business");
        var excel = packs.First(p => p.Id == "excel-database");
        string ordered = SkillGate.RenderOrderedSlices(
            new List<SkillPack> { afghan, excel },
            "برای تانگ تیلم دیتابیس بساز", true);
        Check(ordered.Length <= 2600,
            "skilleval budget: two-skill load_skill <=2600",
            ordered.Length.ToString());
        Check(ordered.Contains("SECOND SKILL"),
            "skilleval budget: second skill present");
        string single = SkillGate.RenderOrderedSlices(
            new List<SkillPack> { afghan }, "تانگ تیل", true);
        Check(single.Length <= 2600, "skilleval budget: single <=2600",
            single.Length.ToString());
        string small = SkillGate.RenderOrderedSlices(
            new List<SkillPack> { afghan, excel }, "تانگ تیل", true, 900);
        Check(small.Length <= 900, "skilleval budget: small ordered <=900",
            small.Length.ToString());

        // Crowded composition slice keeps budget + Build + payment.
        string crowded = CompositionPrimitives.RenderSlice(
            "فروش خرید انبار حاضری سفارش کرایه ترمیم مشتری تأمین‌کننده جنس قرض دیتابیس بساز",
            true);
        Check(crowded.Length <= 2600,
            "skilleval budget: crowded composition <=2600",
            crowded.Length.ToString());
        Check(crowded.Contains("Build:") && crowded.Contains("payment"),
            "skilleval budget: crowded keeps Build+payment");

        // Compose build requires afghan-business (composition digits),
        // in compose, entities.primitive and string-spec forms.
        foreach (string args in new[]
                 {
                     "{\"spec\":{\"title\":\"کرایه\",\"compose\":[\"customer\",\"rental\"]}}",
                     "{\"spec\":{\"title\":\"کرایه\",\"entities\":[{\"primitive\":\"rental\"}]}}",
                     "{\"spec\":\"{\\\"title\\\":\\\"کرایه\\\",\\\"compose\\\":[\\\"rental\\\"]}\"}"
                 })
        {
            var req = SkillGate.RequirementFor(packs, SkillHost.Excel,
                ToolNames.BuildDatabase, args, "یک سیستم بساز");
            Check(req != null && req.PreferredId == "afghan-business",
                "skilleval gate: compose requires afghan-business", args);
            var state = new SkillGateState();
            state.MarkLoaded("excel-database");
            Eq(SkillGateDecision.AutoLoadAndRetry, state.Check(req),
                "skilleval gate: excel alone insufficient for compose");
            state.MarkLoaded("afghan-business");
            Eq(SkillGateDecision.Allow, state.Check(req),
                "skilleval gate: afghan/composition load allows compose");
        }
        // Custom spec without primitives keeps generic requirement.
        var custom = SkillGate.RequirementFor(packs, SkillHost.Excel,
            ToolNames.BuildDatabase,
            "{\"spec\":{\"title\":\"x\",\"entities\":[{\"key\":\"a\",\"sheet\":\"الف\",\"fields\":[{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}]}]}}",
            "یک جدول بساز");
        Check(custom != null && custom.PreferredId == "excel-database",
            "skilleval gate: custom spec prefers excel-database");

        // Missing afghan pack must not fail the gate open.
        var noAfghan = packs.Where(p => p.Id != "afghan-business").ToList();
        var fallback = SkillGate.RequirementFor(noAfghan, SkillHost.Excel,
            ToolNames.BuildDatabase, "{\"template\":\"fuel_station\"}",
            "برای تانگ تیلم دیتابیس بساز");
        Check(fallback != null && fallback.PreferredId == "excel-database",
            "skilleval gate: missing afghan falls back to excel-database");
    }

}
