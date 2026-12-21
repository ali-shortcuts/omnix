using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Lane DATABASE/SKILL deepening (v0.1): composition completion
// correctness (right actor per transaction, gov-only registers get no
// customer/payment sheet), new gov digits (cash_book / asset_register /
// petition), weak-model compose wrappers + digit aliases, load_skill
// gate signals, slice budgets, Dari lexicon headings. Pure logic.
internal static class LaneDbSkillTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool c, string name, string detail = null)
    {
        _check(c, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    private static List<string> SelectedIds(string request)
    {
        return CompositionPrimitives.Select(request)
            .Select(p => p.Id).ToList();
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        CompletionTests();
        NewDigitTests();
        WeakModelSpecTests();
        GateTests();
        SliceAndLexiconTests();
    }

    private static void CompletionTests()
    {
        // Purchase pulls supplier+product+payment, never customer.
        var purchase = SelectedIds("دیتابیس خرید بساز");
        Check(purchase.Contains("purchase") &&
              purchase.Contains("supplier") &&
              purchase.Contains("product") &&
              purchase.Contains("payment") &&
              !purchase.Contains("customer"),
            "dbskill completion: purchase -> supplier+product+payment",
            string.Join(",", purchase));
        // Canonical digit order: actors, things, transactions, money.
        Check(purchase.IndexOf("supplier") < purchase.IndexOf("product") &&
              purchase.IndexOf("product") < purchase.IndexOf("purchase") &&
              purchase.IndexOf("purchase") < purchase.IndexOf("payment"),
            "dbskill completion: canonical digit order",
            string.Join(",", purchase));

        // Sale beside a supplier still pulls its own customer.
        var both = SelectedIds("دیتابیس فروش و خرید از تأمین‌کننده بساز");
        Check(both.Contains("customer") && both.Contains("supplier") &&
              both.Contains("sale") && both.Contains("purchase"),
            "dbskill completion: sale+purchase keep both actors",
            string.Join(",", both));

        // Gov-only registers: no invented customer/payment sheet.
        foreach (string request in new[]
                 {
                     "دیتابیس وارده و صادره بساز",
                     "دیتابیس عریضه‌ها بساز",
                     "دیتابیس تحویلخانه بساز",
                     "دیتابیس رخصتی کارمندان بساز"
                 })
        {
            var ids = SelectedIds(request);
            Check(!ids.Contains("customer") && !ids.Contains("payment"),
                "dbskill completion: gov-only no customer/payment: " +
                request, string.Join(",", ids));
        }
        // Procurement pulls its supplier, still no payment sheet.
        var proc = SelectedIds("دیتابیس تدارکات بساز");
        Check(proc.Contains("procurement") && proc.Contains("supplier") &&
              !proc.Contains("payment") && !proc.Contains("customer"),
            "dbskill completion: procurement -> supplier only",
            string.Join(",", proc));

        // Shared companion rules agree for parser-side id lists.
        Eq("supplier,product,payment",
            string.Join(",", CompositionPrimitives
                .CompanionIds(new[] { "purchase" })),
            "dbskill companions: purchase list");
        Eq("customer,product,payment",
            string.Join(",", CompositionPrimitives
                .CompanionIds(new[] { "sale" })),
            "dbskill companions: sale list");
        Eq(0, CompositionPrimitives
                .CompanionIds(new[] { "correspondence" }).Count,
            "dbskill companions: correspondence none");
        Eq(0, CompositionPrimitives
                .CompanionIds(new[] { "cash_book" }).Count,
            "dbskill companions: cash_book none");
    }

    private static void NewDigitTests()
    {
        Eq(34, CompositionPrimitives.All.Length,
            "dbskill catalogue: 34 primitives");
        foreach (string id in new[]
                 { "cash_book", "asset_register", "petition" })
        {
            Check(CompositionPrimitives.ById(id) != null,
                "dbskill digit exists " + id);
            Check(CompositionPrimitives.IsGovFamilyId(id),
                "dbskill digit gov family " + id);
        }
        foreach (string request in new[]
                 {
                     "دیتابیس دفتر نقدی شعبه بساز",
                     "دیتابیس ثبت دارایی ثابت بساز",
                     "دیتابیس عریضه‌ها بساز"
                 })
        {
            Check(CompositionPrimitives.IsNovelDomain(request),
                "dbskill novel: " + request);
            string slice = CompositionPrimitives.RenderSlice(request, true);
            Check(slice.Length <= 2600 && slice.Contains("Build:"),
                "dbskill novel slice bounded: " + request,
                slice.Length.ToString());
        }

        // Cash book: cumulative مانده نقدی = 10000 - 2500.
        var cash = Parse(CompositionPrimitives.ComposeSpecJson(
            "دفتر نقدی نمونه", "fa", new[] { "cash_book" }).ToString(),
            "dbskill cash_book compose parses");
        if (cash != null)
        {
            var entity = cash.Entity("cash_book");
            double value;
            Check(DatabaseCompiler.TryEvaluateFormula(cash, entity,
                      entity.Field("balance"), entity.Rows[0], out value),
                "dbskill cash_book balance evaluates");
            Eq(7500.0, value, "dbskill cash_book مانده نقدی reconciles");
            Check(entity.Fields.Any(f => f.Label.Contains("مانده نقدی")),
                "dbskill cash_book Dari heading مانده نقدی");
        }

        // Asset register custodian lookup resolves to gov_employee.
        var assets = Parse(CompositionPrimitives.ComposeSpecJson(
            "دارایی‌ها", "fa",
            new[] { "gov_employee", "asset_register" }).ToString(),
            "dbskill asset_register compose parses");
        if (assets != null)
        {
            var custodian = assets.Entity("asset_register")
                .Field("custodian");
            Check(custodian.Type == "lookup" &&
                  custodian.LookupEntity == "gov_employee",
                "dbskill asset custodian lookup -> gov_employee",
                custodian.Type + "/" + custodian.LookupEntity);
        }

        // Petition register keeps عارض/ولد/اجراات audit shape.
        var petition = CompositionPrimitives.ById("petition");
        Check(petition.Fields.Any(f => f.Key == "petitioner") &&
              petition.Fields.Any(f => f.Key == "father") &&
              petition.Fields.First(f => f.Key == "status")
                  .ChoicesFa.Contains("اجرا شد"),
            "dbskill petition عارض/ولد/اجراات");
    }

    private static void WeakModelSpecTests()
    {
        // Digit aliases: plurals, synonyms, Dari/English titles.
        Eq("customer", CompositionPrimitives.ById("customers").Id,
            "dbskill alias customers");
        Eq("supplier", CompositionPrimitives.ById("vendor").Id,
            "dbskill alias vendor");
        Eq("delivery", CompositionPrimitives.ById("deliveries").Id,
            "dbskill alias deliveries");
        Eq("customer", CompositionPrimitives.ById("مشتریان").Id,
            "dbskill alias مشتریان");
        Eq("correspondence",
            CompositionPrimitives.ById("وارده و صادره").Id,
            "dbskill alias وارده و صادره");
        Eq("cash_book", CompositionPrimitives.ById("دفتر نقدی").Id,
            "dbskill alias دفتر نقدی");
        Eq("customer", CompositionPrimitives.SuggestId("custmer"),
            "dbskill suggest custmer -> customer");
        Eq(null, CompositionPrimitives.SuggestId("xyzzy"),
            "dbskill suggest unknown null");

        // Compose wrappers a weak model actually emits.
        var comma = Parse(
            "{\"title\":\"کرایه\",\"language\":\"fa\"," +
            "\"compose\":\"customer,rental,payment\"}",
            "dbskill compose comma string parses");
        if (comma != null)
            Check(comma.Entities.Any(e => e.Primitive == "rental"),
                "dbskill compose comma string expands rental");
        var primitivesKey = Parse(
            "{\"title\":\"کرایه\",\"language\":\"fa-IR\"," +
            "\"primitives\":[\"customers\",\"rentals\"]}",
            "dbskill primitives key + alias ids + fa-IR parses");
        if (primitivesKey != null)
        {
            Check(primitivesKey.Entities.Any(
                      e => e.Primitive == "customer") &&
                  primitivesKey.Entities.Any(
                      e => e.Primitive == "payment"),
                "dbskill primitives key completes payment");
            Eq("fa", primitivesKey.Language,
                "dbskill language fa-IR -> fa");
        }
        var dari = Parse(
            "{\"title\":\"دفتر\",\"language\":\"دری\"," +
            "\"compose\":[\"correspondence\"]}",
            "dbskill language دری parses");
        if (dari != null)
        {
            Eq("fa", dari.Language, "dbskill language دری -> fa");
            Eq(1, dari.Entities.Count,
                "dbskill parser: correspondence alone, no companions");
        }
        var english = Parse(
            "{\"title\":\"Cash\",\"language\":\"en-US\"," +
            "\"compose\":[\"cash_book\"]}",
            "dbskill language en-US parses");
        if (english != null)
            Eq("en", english.Language, "dbskill language en-US -> en");

        // Parser completion mirrors Select.
        var purchase = Parse(
            "{\"title\":\"خرید\",\"language\":\"fa\"," +
            "\"compose\":[\"purchase\"]}",
            "dbskill parser purchase compose parses");
        if (purchase != null)
        {
            var keys = purchase.Entities.Select(e => e.Primitive).ToList();
            Check(keys.Contains("supplier") && keys.Contains("product") &&
                  keys.Contains("payment") && !keys.Contains("customer"),
                "dbskill parser purchase companions",
                string.Join(",", keys));
        }

        // Unknown digit error names the closest digit.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\"," +
            "\"compose\":[\"custmer\"]}", out errors);
        Check(bad == null && errors.Any(e =>
                  e.Contains("did you mean \"customer\"")),
            "dbskill unknown digit suggests customer",
            string.Join("; ", errors));
    }

    private static void GateTests()
    {
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(LaneDbSkillTests).Assembly),
            new List<KeyValuePair<string, string>>());
        SkillLoader.AttachReferences(packs,
            SkillLoader.BundledReferences(
                typeof(LaneDbSkillTests).Assembly));

        // Compose wrappers all require afghan-business.
        foreach (string args in new[]
                 {
                     "{\"spec\":{\"title\":\"کرایه\",\"compose\":\"customer,rental\"}}",
                     "{\"spec\":{\"title\":\"کرایه\",\"primitives\":[\"rental\"]}}",
                     "{\"compose\":[\"rental\"]}"
                 })
        {
            var req = SkillGate.RequirementFor(packs, SkillHost.Excel,
                ToolNames.BuildDatabase, args, "یک سیستم بساز");
            Check(req != null && req.PreferredId == "afghan-business",
                "dbskill gate: compose wrapper requires afghan", args);
        }

        // Afghan/gov headings inside the arguments gate the build even
        // when the request text was vague; a generic table does not.
        var govTable = SkillGate.RequirementFor(packs, SkillHost.Excel,
            ToolNames.CreateDataTable,
            "{\"title\":\"وارده و صادره\",\"headers\":[\"بست\",\"مکتوب\"]}",
            "یک جدول بساز");
        Check(govTable != null &&
              govTable.PreferredId == "afghan-business",
            "dbskill gate: gov headings in args require afghan");
        var generic = SkillGate.RequirementFor(packs, SkillHost.Excel,
            ToolNames.CreateDataTable,
            "{\"title\":\"جدول\",\"headers\":[\"نام\",\"تاریخ\"]}",
            "یک جدول بساز");
        Check(generic != null &&
              generic.PreferredId == "excel-database",
            "dbskill gate: generic Dari table stays excel-database");

        var packaging = SkillGate.RequirementFor(packs, SkillHost.Excel,
            ToolNames.CreateDataTable,
            "{\"title\":\"بسته‌بندی\",\"headers\":[\"مقدمه\"]}",
            "یک جدول بساز");
        Check(packaging != null &&
              packaging.PreferredId == "excel-database",
            "dbskill gate: بسته‌بندی/مقدمه are not بست/قدم");

        // Rejections are per requirement, not shared across tools.
        var state = new SkillGateState();
        var slide = new SkillRequirement
        {
            ToolName = ToolNames.InsertSlide,
            PreferredId = "powerpoint-deck",
            AcceptableIds = new[] { "powerpoint-deck" }
        };
        var build = new SkillRequirement
        {
            ToolName = ToolNames.BuildDatabase,
            PreferredId = "afghan-business",
            AcceptableIds = new[] { "afghan-business" }
        };
        Eq(SkillGateDecision.RejectLoadFirst, state.Check(slide),
            "dbskill gate: slide reject 1");
        Eq(SkillGateDecision.RejectLoadFirst, state.Check(slide),
            "dbskill gate: slide reject 2");
        Eq(SkillGateDecision.AutoLoadAndRetry, state.Check(slide),
            "dbskill gate: slide auto-load after bound");
        Eq(SkillGateDecision.RejectLoadFirst, state.Check(build),
            "dbskill gate: build gets its own rejections");
        Eq(3, state.Rejections, "dbskill gate: total rejections sum");

        // load_skill resolution: typo'd ids and new gov terms.
        var typo = SkillGate.Resolve(packs, SkillHost.Excel,
            "afghan-busines", "");
        Check(typo != null && typo.Id == "afghan-business",
            "dbskill resolve typo afghan-busines");
        var typoExcel = SkillGate.Resolve(packs, SkillHost.Excel,
            "excel-databse", "");
        Check(typoExcel != null && typoExcel.Id == "excel-database",
            "dbskill resolve typo excel-databse");
        var petition = SkillGate.Resolve(packs, SkillHost.Excel,
            "عریضه", "دیتابیس عریضه‌ها بساز");
        Check(petition != null && petition.Id == "afghan-business",
            "dbskill resolve عریضه -> afghan-business");

        // Auto-load wrapper + slice stay inside the 2,600 cap.
        var afghan = packs.First(p => p.Id == "afghan-business");
        string slice = SkillGate.RenderSlice(afghan,
            "دیتابیس دفتر نقدی و عریضه بساز", true,
            SkillGate.AutoLoadSliceBudget(build));
        string autoText = SkillGate.AutoLoadText(build, slice);
        Check(autoText.Length <= 2600,
            "dbskill gate: auto-load text within cap",
            autoText.Length.ToString());
        Check(slice.Contains("دفتر نقدی") && slice.Contains("عریضه"),
            "dbskill slice: new gov terms surface");
    }

    private static void SliceAndLexiconTests()
    {
        // Small budgets keep the Build skeleton whole.
        foreach (int budget in new[] { 600, 900, 1400 })
        {
            string slice = CompositionPrimitives.RenderSlice(
                "فروش خرید انبار حاضری سفارش کرایه ترمیم مشتری " +
                "تأمین‌کننده جنس قرض دیتابیس بساز", true, budget);
            Check(slice.Length <= budget &&
                  slice.Contains("Build:") &&
                  slice.Contains("\"compose\"") &&
                  slice.Contains("payment"),
                "dbskill slice budget " + budget + " keeps Build+payment",
                slice.Length.ToString());
        }
        // Compose skeleton order is canonical (customer before rental).
        string rental = CompositionPrimitives.RenderSlice(
            "دیتابیس کرایه موتر بساز", true);
        int customerAt = rental.IndexOf("\"customer\"",
            StringComparison.Ordinal);
        int rentalAt = rental.IndexOf("\"rental\"",
            StringComparison.Ordinal);
        int paymentAt = rental.IndexOf("\"payment\"",
            StringComparison.Ordinal);
        Check(customerAt >= 0 && customerAt < rentalAt &&
              rentalAt < paymentAt,
            "dbskill slice compose order customer<rental<payment",
            rental);

        // Lexicon: printed headings normalize to themselves; unit
        // suffixes are stripped before lookup.
        Eq("پیش‌پرداخت", DariLexicon.NormalizeHeading("پیش‌پرداخت"),
            "dbskill lexicon پیش‌پرداخت canonical");
        Eq("باقی‌مانده", DariLexicon.NormalizeHeading("باقی‌مانده"),
            "dbskill lexicon باقی‌مانده canonical");
        Eq("مبلغ", DariLexicon.NormalizeHeading("مبلغ (افغانی)"),
            "dbskill lexicon unit suffix stripped");
        Eq("نرخ فی واحد",
            DariLexicon.NormalizeHeading("نرخ فی واحد (افغانی)"),
            "dbskill lexicon نرخ فی واحد heading");
        Eq("قابل تادیه", DariLexicon.NormalizeHeading("قابل تادیه"),
            "dbskill lexicon قابل تادیه");
        Eq("دفتر نقدی", DariLexicon.NormalizeHeading("رسیدات"),
            "dbskill lexicon رسیدات -> دفتر نقدی");
        Eq("شماره تماس", DariLexicon.NormalizeHeading("تماس"),
            "dbskill lexicon تماس -> شماره تماس");

        // Novel composition domains are known Afghan domains with no
        // template (compose, never force a template).
        foreach (string domain in new[]
                 {
                     "خیاطی", "کتابخانه", "لابراتوار", "عریضه",
                     "دفتر نقدی", "رخصتی", "تدارکات"
                 })
        {
            var detected = AfghanIntent.Detect(domain);
            Check(detected.IsKnownDomain && detected.Template == null,
                "dbskill intent novel domain known: " + domain,
                detected.DomainFa + "/" + detected.Template);
        }
    }
}
