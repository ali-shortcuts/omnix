using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Compositional skill tests: unknown domains (no template) composed from
// primitives like digits 0-9. Mocked model chain per novel domain:
// request -> IsNovelDomain -> composition slice (needed digits present,
// token-bounded) -> compose spec -> parse/expand -> compile -> formula
// totals reconciled against hand arithmetic. Plus weak-model variants.
internal static class CompositionTests
{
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

    private sealed class Novel
    {
        public string Name;
        public string Request;
        public string[] Compose;
        public string[] SliceMustContain;
    }

    private static readonly Novel[] Domains =
    {
        new Novel { Name = "car-rental", Request = "برای کرایه موترم یک دیتابیس بساز",
            Compose = new[] { "customer", "vehicle", "rental", "payment", "expense" },
            SliceMustContain = new[] { "rental", "vehicle", "customer" } },
        new Novel { Name = "tailoring", Request = "دیتابیس خیاطی بساز سفارش و پیش‌پرداخت",
            Compose = new[] { "customer", "order", "payment", "expense" },
            SliceMustContain = new[] { "order", "customer", "payment" } },
        new Novel { Name = "real-estate", Request = "سیستم رهنمای معاملات خانه و کرایه",
            Compose = new[] { "customer", "property_room", "rental", "payment" },
            SliceMustContain = new[] { "property_room", "rental" } },
        new Novel { Name = "hotel-rooms", Request = "دیتابیس هوتل اتاق‌ها و رزرو مهمان",
            Compose = new[] { "customer", "property_room", "appointment", "payment", "expense" },
            SliceMustContain = new[] { "property_room", "appointment" } },
        new Novel { Name = "lab", Request = "دیتابیس لابراتوار آزمایش مریض",
            Compose = new[] { "patient_record", "payment", "expense" },
            SliceMustContain = new[] { "patient_record", "payment" } },
        new Novel { Name = "printing", Request = "دیتابیس چاپخانه سفارش چاپ و انبار کاغذ",
            Compose = new[] { "customer", "order", "product", "inventory", "payment" },
            SliceMustContain = new[] { "order", "inventory" } },
        new Novel { Name = "wedding-hall", Request = "دیتابیس سالون عروسی رزرو و پیش‌پرداخت",
            Compose = new[] { "customer", "appointment", "payment", "expense" },
            SliceMustContain = new[] { "appointment", "payment" } },
        new Novel { Name = "training-course", Request = "دیتابیس کورس آموزشی شاگرد و فیس و حاضری",
            Compose = new[] { "customer", "employee", "course", "payment", "attendance" },
            SliceMustContain = new[] { "course", "payment" } },
        new Novel { Name = "farm", Request = "دیتابیس زراعت فروش محصول و انبار و مصارف",
            Compose = new[] { "customer", "supplier", "product", "inventory", "sale", "payment", "expense" },
            SliceMustContain = new[] { "inventory", "sale", "expense" } },
        new Novel { Name = "livestock", Request = "دیتابیس مالداری خرید و فروش مواشی و موجودی",
            Compose = new[] { "customer", "supplier", "product", "inventory", "sale", "purchase", "payment" },
            SliceMustContain = new[] { "inventory", "sale", "purchase" } },
        new Novel { Name = "library", Request = "دیتابیس کتابخانه امانت کتاب",
            Compose = new[] { "customer", "document", "payment" },
            SliceMustContain = new[] { "document", "customer" } },
        new Novel { Name = "repair-workshop", Request = "دیتابیس ورکشاپ ترمیم موتر و پرزه",
            Compose = new[] { "customer", "vehicle", "service_job", "product", "inventory", "payment" },
            SliceMustContain = new[] { "service_job", "vehicle" } }
    };

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        CatalogueTests();
        foreach (var domain in Domains) NovelDomainTest(domain);
        WeakModelTests();
        GateTests();
    }

    private static void CatalogueTests()
    {
        Eq(134, CompositionPrimitives.All.Length, "compose: 134 primitives (digits)");
        foreach (var p in CompositionPrimitives.All)
        {
            Check(!string.IsNullOrWhiteSpace(p.TitleFa) &&
                  !string.IsNullOrWhiteSpace(p.TitleEn) &&
                  !string.IsNullOrWhiteSpace(p.When) &&
                  !string.IsNullOrWhiteSpace(p.Forbidden) &&
                  p.Keywords.Length >= 3,
                "compose: primitive complete " + p.Id);
            if (p.IsEntity)
                Check(p.Fields.Length >= 3 && p.Sample != null &&
                      p.Fields.All(f => !string.IsNullOrWhiteSpace(f.LabelFa) &&
                                        !string.IsNullOrWhiteSpace(f.LabelEn)),
                    "compose: primitive fields fa/en " + p.Id);
        }
        // Every lookup digit resolves to a real primitive + field.
        foreach (var p in CompositionPrimitives.All)
            foreach (var f in p.Fields.Where(f => f.LookupPrimitive != null))
            {
                var target = CompositionPrimitives.ById(f.LookupPrimitive);
                Check(target != null &&
                      target.Fields.Any(tf => tf.Key == f.LookupField),
                    "compose: lookup resolves " + p.Id + "." + f.Key);
            }
        Check(CompositionPrimitives.ById("rental") != null &&
              CompositionPrimitives.ById("nope") == null,
            "compose: ById known/unknown");
        // Known template domains are NOT novel; composition must not steal them.
        Check(!CompositionPrimitives.IsNovelDomain("برای تانگ تیلم دیتابیس بساز"),
            "compose: fuel station stays template");
        Check(!CompositionPrimitives.IsNovelDomain("دیتابیس طلا فروشی بساز"),
            "compose: gold shop stays template");
    }

    private static void NovelDomainTest(Novel domain)
    {
        string at = "compose[" + domain.Name + "]: ";
        Check(CompositionPrimitives.IsNovelDomain(domain.Request),
            at + "detected novel (no template)");

        string slice = CompositionPrimitives.RenderSlice(domain.Request, true);
        Check(slice.Length <= 2600, at + "slice token-bounded", slice.Length.ToString());
        foreach (string id in domain.SliceMustContain)
            Check(slice.Contains(id), at + "slice contains digit " + id);
        Check(slice.Contains("compose"), at + "slice teaches compose spec");

        // Mocked weak model: it only lists the digits from the slice.
        var specJson = CompositionPrimitives.ComposeSpecJson(
            "دیتابیس " + domain.Name, "fa", domain.Compose);
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(specJson.ToString(), out errors);
        Check(spec != null, at + "compose spec parses", string.Join("; ", errors));
        if (spec == null) return;
        Eq(domain.Compose.Length, spec.Entities.Count, at + "entity count");
        Check(spec.Entities.All(e => e.Primitive != null),
            at + "every entity from a primitive");
        Check(spec.Summary != null && spec.Summary.Metrics.Count >= domain.Compose.Length,
            at + "summary metrics generated");

        var plan = DatabaseCompiler.Compile(spec);
        Check(plan != null && plan.Stages.Count > 0, at + "compiles to stages");

        // Totals reconciled: every formula field's sample value equals
        // hand arithmetic over the sample inputs.
        foreach (var entity in spec.Entities)
        {
            if (entity.Rows.Count == 0) continue;
            foreach (var field in entity.Fields.Where(f => f.Type == "formula"))
            {
                double value;
                bool ok = DatabaseCompiler.TryEvaluateFormula(
                    spec, entity, field, entity.Rows[0], out value);
                Check(ok, at + entity.Key + "." + field.Key + " evaluates");
                if (!ok) continue;
                double expected = ExpectedFormula(entity, field);
                if (!double.IsNaN(expected))
                    Check(Math.Abs(value - expected) < 0.001,
                        at + entity.Key + "." + field.Key + " reconciles",
                        "expected " + expected + " got " + value);
            }
        }
    }

    // Independent arithmetic for the catalogue's formula shapes.
    private static double ExpectedFormula(DbEntity entity, DbField field)
    {
        var row = entity.Rows[0];
        Func<string, double> num = key =>
        {
            var token = row[key];
            return token == null ? double.NaN : token.Value<double>();
        };
        switch (field.Formula)
        {
            case "{qty}*{rate}": return num("qty") * num("rate");
            case "{days}*{daily_rate}": return num("days") * num("daily_rate");
            case "{total}-{paid}":
                return ExpectedFormula(entity, entity.Field("total")) - num("paid");
            case "{total}-{advance}":
                return ExpectedFormula(entity, entity.Field("total")) - num("advance");
            case "{price}-{advance}": return num("price") - num("advance");
            case "{amount_due}-{paid}": return num("amount_due") - num("paid");
            case "{fee}-{paid}": return num("fee") - num("paid");
            case "{stock_in}-{stock_out}": return num("stock_in") - num("stock_out");
            case "{labour}+{parts}": return num("labour") + num("parts");
            default: return double.NaN;
        }
    }

    private static void WeakModelTests()
    {
        List<string> errors;

        // Partial spec: one primitive entity, nothing else.
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"کرایه\",\"language\":\"fa\",\"entities\":[{\"primitive\":\"rental\"}]}",
            out errors);
        Check(spec != null, "compose-weak: single primitive entity builds",
            string.Join("; ", errors));
        if (spec != null)
        {
            var rental = spec.Entity("rental");
            Check(rental != null && rental.Sheet == "کرایه‌ها",
                "compose-weak: Dari sheet from digit");
            // customer digit not composed in: lookup downgrades to text.
            Eq("text", rental.Field("customer").Type,
                "compose-weak: missing lookup target downgrades to text");
            Eq("formula", rental.Field("balance").Type,
                "compose-weak: balance stays formula");
        }

        // Unknown digit: repair hint names the catalogue.
        spec = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"compose\":[\"customer\",\"spaceship\"]}",
            out errors);
        Check(spec == null && errors.Any(e => e.Contains("spaceship") &&
                                              e.Contains("customer")),
            "compose-weak: unknown primitive hint lists digits",
            string.Join("; ", errors));

        // summary_metrics digit in compose adds no sheet, still builds.
        spec = DatabaseSpecParser.Parse(
            "{\"title\":\"کتابخانه\",\"language\":\"fa\",\"compose\":[\"customer\",\"document\",\"summary_metrics\"]}",
            out errors);
        Check(spec != null && spec.Entities.Count == 3 &&
              spec.Entities.Any(e => e.Primitive == "payment"),
            "compose-weak: summary digit adds no sheet (payment companion does)",
            string.Join("; ", errors));

        // Model extends a digit with an extra field + overrides a label.
        spec = DatabaseSpecParser.Parse(
            "{\"title\":\"خیاطی\",\"language\":\"fa\",\"entities\":[" +
            "{\"primitive\":\"customer\"}," +
            "{\"primitive\":\"order\",\"fields\":[" +
            "{\"key\":\"fabric\",\"label\":\"نوع پارچه\",\"type\":\"text\"}," +
            "{\"key\":\"details\",\"label\":\"اندازه و مدل\",\"type\":\"text\"}]}]}",
            out errors);
        Check(spec != null, "compose-weak: extend/override digit fields",
            string.Join("; ", errors));
        if (spec != null)
        {
            var order = spec.Entity("order");
            Check(order.Field("fabric") != null &&
                  order.Field("details").Label == "اندازه و مدل" &&
                  order.Field("customer").Type == "lookup",
                "compose-weak: extra field kept, override applied, lookup resolved");
        }

        // English composition: English sheets/headings, no Dari leak.
        spec = DatabaseSpecParser.Parse(
            CompositionPrimitives.ComposeSpecJson(
                "Car rental", "en",
                new[] { "customer", "vehicle", "rental" }).ToString(),
            out errors);
        Check(spec != null && spec.Entity("rental").Sheet == "Rentals" &&
              spec.Entity("customer").Field("name").Label == "Customer name",
            "compose-weak: English composition headings",
            string.Join("; ", errors));

        // Duplicate digit without rename: precise duplicate error.
        spec = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"compose\":[\"customer\",\"customer\"]}",
            out errors);
        Check(spec == null && errors.Any(e => e.Contains("duplicate")),
            "compose-weak: duplicate digit rejected precisely",
            string.Join("; ", errors));
    }

    private static void GateTests()
    {
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(Program).Assembly),
            new List<KeyValuePair<string, string>>());
        Check(packs.Count >= 5, "compose-gate: packs loaded", packs.Count.ToString());

        // Novel build_database is gated; composition load satisfies it.
        var requirement = SkillGate.RequirementFor(packs, SkillHost.Excel,
            ToolNames.BuildDatabase,
            "{\"spec\":{\"title\":\"کرایه موتر\",\"compose\":[\"customer\",\"rental\"]}}",
            "برای کرایه موترم دیتابیس بساز");
        Check(requirement != null, "compose-gate: novel build gated");
        var state = new SkillGateState();
        Eq(SkillGateDecision.AutoLoadAndRetry, state.Check(requirement),
            "compose-gate: blocked before load_skill");
        // What ExecuteLoadSkill marks for a novel domain:
        state.MarkLoaded("excel-database");
        state.MarkLoaded("afghan-business");
        Eq(SkillGateDecision.Allow, state.Check(requirement),
            "compose-gate: composition load satisfies gate");

        // Slice is background/model-only content: bounded, no UI strings.
        string slice = CompositionPrimitives.RenderSlice(
            "دیتابیس کرایه موتر بساز", true);
        Check(slice.Length <= SkillGate.MaxSliceChars &&
              slice.Contains("digits") && slice.Contains("rental"),
            "compose-gate: slice bounded with digits analogy");
    }
}
