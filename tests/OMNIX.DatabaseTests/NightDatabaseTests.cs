using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Overnight hardening (v0.2): learning consumption, duplicate-call
// breaker, composition payment completion, derived stock, accounting
// semantics, gov attendance lookup, design cap, single-source lexicon,
// primary/second skill.
internal static class NightDatabaseTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;
    private static void Check(bool ok, string name, string detail = null) { _check(ok, name, detail); }
    private static void Eq(object expected, object actual, string name) { _eq(expected, actual, name); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check; _eq = eq;
        LearningConsumption();
        DuplicateBreaker();
        CompositionCompletion();
        GovAttendance();
        DerivedStock();
        Accounting();
        DesignCap();
        SingleSourceLexicon();
        SecondSkill();
    }

    private static DatabaseSpec Parse(string json)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, "night parse", string.Join("; ", errors));
        return spec;
    }

    private static DatabaseSpec Template(string name)
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load(name, new JObject(), out errors,
            file =>
            {
                using (var stream = typeof(Program).Assembly
                           .GetManifestResourceStream("OMNIX.Agent." + file))
                using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
            });
        Check(spec != null, "night template " + name, string.Join("; ", errors));
        return spec;
    }

    // ---------- learning consumption ----------

    private static void LearningConsumption()
    {
        var spec = Template("grocery");
        var proven = RecipeMemory.FromSpec(spec, "grocery", true, 0, 90, "0.1");
        proven.SuccessCount = 3;
        var advice = RecipeAdvisor.AdviseForSpec(spec, "grocery",
            new[] { proven }, null);
        Check(advice != null && advice.ExactShape && advice.Proven,
            "learn-consume: exact proven shape advised");
        Check(advice.Text.Contains("verified 3") && advice.Text.Length <= 600,
            "learn-consume: advice bounded with count", advice.Text);
        Check(!advice.Text.Contains("برنج") && !advice.Text.Contains("اجناس"),
            "learn-consume: advice structure only, no labels/values", advice.Text);

        var failed = RecipeMemory.FromSpec(spec, "grocery", false, 2, 90, "0.1");
        failed.SuccessCount = 0; failed.FailureCount = 2;
        advice = RecipeAdvisor.AdviseForSpec(spec, "grocery", new[] { failed }, null);
        Check(advice != null && advice.RepeatedFailure &&
              advice.Text.Contains("WARNING"),
            "learn-consume: repeated exact failure warns, never blocks");

        // Similar (not exact) proven shape still advises.
        var similarSpec = Template("pharmacy");
        advice = RecipeAdvisor.AdviseForSpec(similarSpec, "pharmacy",
            new[] { proven }, null);
        Check(advice == null || advice.Score >= 0.45,
            "learn-consume: similarity threshold respected");

        // Request advice names the proven template for the retry.
        advice = RecipeAdvisor.AdviseForRequest("برای خوراکه فروشی دیتابیس بساز",
            new[] { proven }, null);
        Check(advice != null && advice.SuggestedTemplate == "grocery" &&
              advice.Text.Contains("\"template\":\"grocery\""),
            "learn-consume: failed-spec retry gets proven template");
        Check(RecipeAdvisor.AdviseForRequest("یک چیز نامعلوم بساز",
                new[] { proven }, null) == null,
            "learn-consume: unknown domain gets no invented advice");
        Check(RecipeAdvisor.AdviseForSpec(spec, "grocery",
                new BuildRecipe[0], null) == null,
            "learn-consume: empty memory advises nothing");

        // Pack defaults fill missing only, validated.
        var pack = KnowledgePack.BundledPack();
        pack.TemplateDefaults["grocery.capacity"] = "350";
        pack.TemplateDefaults["grocery.language"] = "fa";
        pack.TemplateDefaults["default.capacity"] = "9999"; // invalid, ignored
        var args = new JObject();
        var applied = RecipeAdvisor.ApplyTemplateDefaults(args, "grocery", pack);
        Eq(350, (int)args["capacity"], "learn-consume: pack capacity fills missing");
        Eq("fa", (string)args["language"], "learn-consume: pack language fills missing");
        Check(applied.Count == 2, "learn-consume: applied keys reported");
        args = new JObject { ["capacity"] = 120, ["language"] = "en" };
        RecipeAdvisor.ApplyTemplateDefaults(args, "grocery", pack);
        Eq(120, (int)args["capacity"], "learn-consume: supplied capacity never overridden");
        Eq("en", (string)args["language"], "learn-consume: supplied language never overridden");
        args = new JObject();
        RecipeAdvisor.ApplyTemplateDefaults(args, "nope", pack);
        Check(args["capacity"] == null,
            "learn-consume: invalid pack default (9999) rejected");
        pack.TemplateDefaults["default.language"] = "ps; DROP";
        args = new JObject();
        RecipeAdvisor.ApplyTemplateDefaults(args, "nope", pack);
        Check(args["language"] == null,
            "learn-consume: non-whitelist pack language rejected");

        // Service-level consumption + cache invalidation by file stamp.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-night-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string recipes = Path.Combine(dir, "recipes.json");
            var store = new RecipeStore(recipes); store.Load();
            store.Record(spec, "grocery", true, 1, 90, "0.1");
            var service = new LearningService(
                Path.Combine(dir, "pack.json"), recipes);
            Check(service.AdviseForSpec(spec, "grocery") != null,
                "learn-consume: service advises from local recipes");
            var first = service.LoadCurrentPackCached();
            Check(!ReferenceEquals(first, service.LoadCurrentPackCached()) &&
                  first.Version == service.LoadCurrentPackCached().Version,
                "learn-consume: cached pack cloned on the way out");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ---------- duplicate circuit breaker ----------

    // One gateway round: Check, then report the outcome if allowed.
    private static DuplicateCallDecision RunCall(DuplicateCallBreaker b,
        string name, string args, bool isWrite, ToolCallOutcome outcome)
    {
        var decision = b.Check(name, args, isWrite);
        if (decision == DuplicateCallDecision.Allow)
            b.NoteOutcome(name, args, isWrite, outcome);
        return decision;
    }

    private static void DuplicateBreaker()
    {
        // Successful write: identical repeat warn-blocked (canonical
        // args), intervening read does not legitimize re-applying it,
        // repeat after warning trips (a write has succeeded).
        var b = new DuplicateCallBreaker();
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: first write allowed and executed");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "read_document_map", "{\"offset\":0}", false,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: intervening read allowed");
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("build_database", "{ \"template\" : \"shop\" }", true),
            "breaker: identical successful write blocked after read");
        Eq(DuplicateCallDecision.Trip,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: repeat after warning trips when a write succeeded");

        // A different successful write clears the protection (revert).
        b = new DuplicateCallBreaker();
        RunCall(b, "write_to_cell", "{\"address\":\"A1\",\"value\":1}", true,
            ToolCallOutcome.ExecutedSuccess);
        RunCall(b, "write_to_cell", "{\"address\":\"A1\",\"value\":2}", true,
            ToolCallOutcome.ExecutedSuccess);
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "write_to_cell", "{\"address\":\"A1\",\"value\":1}", true,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: identical write allowed after different successful write");

        // Regression (Ali's Excel photo, 0 writes): first attempt never
        // started (skill gate / plan / approval block), so the identical
        // retry the rejection asks for must execute, not warn-block.
        b = new DuplicateCallBreaker();
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
                ToolCallOutcome.NotStarted),
            "breaker: not-started first attempt allowed");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: identical retry after not-started executes");
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: identical repeat after that success blocked");

        // Ignoring a not-started rejection forever still cannot loop:
        // two identical not-started attempts, third warn-blocked, repeat
        // recovers (0 writes), repeat again trips.
        b = new DuplicateCallBreaker();
        RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
            ToolCallOutcome.NotStarted);
        RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
            ToolCallOutcome.NotStarted);
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: third identical not-started attempt blocked");
        Eq(DuplicateCallDecision.Recover,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: repeat after warning recovers when 0 writes");
        Eq(DuplicateCallDecision.Trip,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: repeat after recovery trips");

        // Executed failure: one identical retry allowed, second failure
        // warn-blocks the next identical attempt, then recover, then trip.
        b = new DuplicateCallBreaker();
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
                ToolCallOutcome.ExecutedFailure),
            "breaker: failed first attempt allowed");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
                ToolCallOutcome.ExecutedFailure),
            "breaker: identical retry after executed failure allowed");
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: third identical attempt after two failures blocked");
        Eq(DuplicateCallDecision.Recover,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: failed-loop repeat recovers when 0 writes succeeded");
        Eq(DuplicateCallDecision.Trip,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: failed-loop repeat after recovery trips");

        // User-cancelled write: identical retry warn-blocked (never
        // re-pop the confirmation), then recover, then trip.
        b = new DuplicateCallBreaker();
        RunCall(b, "write_to_cell", "{\"address\":\"A1\",\"value\":1}", true,
            ToolCallOutcome.CancelledByUser);
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("write_to_cell", "{\"address\":\"A1\",\"value\":1}", true),
            "breaker: identical retry after user cancel blocked");
        Eq(DuplicateCallDecision.Recover,
            b.Check("write_to_cell", "{\"address\":\"A1\",\"value\":1}", true),
            "breaker: cancelled-loop repeat recovers when 0 writes");

        // load_skill -> build sequence: load, build blocked by skill
        // gate, load again, build executes. load_skill is idempotent
        // and must not be treated like a write.
        b = new DuplicateCallBreaker();
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "load_skill", "{\"domain\":\"excel-database\"}", false,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: load_skill allowed");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
                ToolCallOutcome.NotStarted),
            "breaker: build blocked by gate not counted");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "load_skill", "{\"domain\":\"excel-database\"}", false,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: identical load_skill after blocked build allowed");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: build executes after load_skill sequence");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "load_skill", "{\"domain\":\"excel-database\"}", false,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: load_skill again after build allowed");

        // Consecutive identical load_skill: 3 allowed, 4th blocked.
        b = new DuplicateCallBreaker();
        for (int i = 0; i < 3; i++)
            Eq(DuplicateCallDecision.Allow,
                RunCall(b, "load_skill", "{\"domain\":\"excel-database\"}", false,
                    ToolCallOutcome.ExecutedSuccess),
                "breaker: consecutive load_skill " + (i + 1));
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("load_skill", "{\"domain\":\"excel-database\"}", false),
            "breaker: fourth identical load_skill blocked");

        // Identical reads: 3 executed allowed, 4th warn-blocked;
        // different executed call clears the warning; identical read
        // after a write (state changed) allowed.
        b = new DuplicateCallBreaker();
        for (int i = 0; i < 3; i++)
            Eq(DuplicateCallDecision.Allow,
                RunCall(b, "read_document_map", "{\"offset\":0}", false,
                    ToolCallOutcome.ExecutedSuccess),
                "breaker: identical read " + (i + 1));
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("read_document_map", "{\"offset\":0}", false),
            "breaker: fourth identical read blocked");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "read_selection", "{}", false,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: different call after warning allowed");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "read_document_map", "{\"offset\":0}", false,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: warning cleared by different executed call");
        b = new DuplicateCallBreaker();
        RunCall(b, "read_document_map", "{\"offset\":0}", false,
            ToolCallOutcome.ExecutedSuccess);
        RunCall(b, "write_to_cell", "{\"address\":\"A1\",\"value\":1}", true,
            ToolCallOutcome.ExecutedSuccess);
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "read_document_map", "{\"offset\":0}", false,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: identical read after write allowed");

        // Recovery path works: read loop warns, repeat recovers (0
        // writes), model changes approach and the build succeeds.
        b = new DuplicateCallBreaker();
        for (int i = 0; i < 3; i++)
            RunCall(b, "read_document_map", "{\"offset\":0}", false,
                ToolCallOutcome.ExecutedSuccess);
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("read_document_map", "{\"offset\":0}", false),
            "breaker: read loop warned before recovery");
        Eq(DuplicateCallDecision.Recover,
            b.Check("read_document_map", "{\"offset\":0}", false),
            "breaker: read loop recovers instead of tripping at 0 writes");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "load_skill", "{\"domain\":\"excel-database\"}", false,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: changed approach after recovery allowed");
        Eq(DuplicateCallDecision.Allow,
            RunCall(b, "build_database", "{\"template\":\"shop\"}", true,
                ToolCallOutcome.ExecutedSuccess),
            "breaker: build succeeds after recovery");
        Check(b.Recoveries == 1 && b.Trips == 0,
            "breaker: recovery counted, no trip");

        // Duplicate inside one batch: second identical Check before the
        // first outcome is warn-blocked; after the write succeeds an
        // identical repeat trips.
        b = new DuplicateCallBreaker();
        Eq(DuplicateCallDecision.Allow,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: batch first write allowed");
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: duplicate batch write blocked");
        b.NoteOutcome("build_database", "{\"template\":\"shop\"}", true,
            ToolCallOutcome.ExecutedSuccess);
        Eq(DuplicateCallDecision.Trip,
            b.Check("build_database", "{\"template\":\"shop\"}", true),
            "breaker: batch duplicate repeat trips after success");
        b = new DuplicateCallBreaker();
        Eq(DuplicateCallDecision.Allow,
            b.Check("read_document_map", "{\"offset\":0}", false),
            "breaker: batch first read allowed");
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("read_document_map", "{\"offset\":0}", false),
            "breaker: duplicate batch read blocked");
        b.NoteOutcome("read_document_map", "{\"offset\":0}", false,
            ToolCallOutcome.ExecutedSuccess);
        Eq(DuplicateCallDecision.Recover,
            b.Check("read_document_map", "{\"offset\":0}", false),
            "breaker: batch read repeat recovers at 0 writes");

        // Alternating executed cycle A-B-A-B-A, candidate B blocked;
        // continuing recovers at 0 writes, then trips.
        b = new DuplicateCallBreaker();
        for (int i = 0; i < 5; i++)
            RunCall(b, i % 2 == 0 ? "read_document_map" : "read_selection",
                i % 2 == 0 ? "{\"offset\":0}" : "{}", false,
                ToolCallOutcome.ExecutedSuccess);
        Eq(DuplicateCallDecision.WarnBlock,
            b.Check("read_selection", "{}", false),
            "breaker: A-B cycle blocked at 6");
        Eq(DuplicateCallDecision.Recover,
            b.Check("read_selection", "{}", false),
            "breaker: continuing cycle recovers at 0 writes");
        Eq(DuplicateCallDecision.Trip,
            b.Check("read_document_map", "{\"offset\":0}", false),
            "breaker: continuing cycle after recovery trips");

        // Verify exempt; verified progress resets.
        b = new DuplicateCallBreaker();
        for (int i = 0; i < 5; i++)
            Eq(DuplicateCallDecision.Allow,
                b.Check("verify_execution_plan", "{}", false),
                "breaker: verify exempt " + i);
        b = new DuplicateCallBreaker();
        RunCall(b, "write_to_cell", "{\"address\":\"A1\",\"value\":1}", true,
            ToolCallOutcome.ExecutedSuccess);
        Eq(DuplicateCallDecision.Allow,
            b.Check("write_to_cell", "{\"address\":\"A1\",\"value\":1}", true, 3),
            "breaker: verified progress resets duplicate count");
        Check(DuplicateCallBreaker.Fingerprint("x", "{\"b\":1,\"a\":2}") ==
              DuplicateCallBreaker.Fingerprint("x", "{\"a\":2,\"b\":1}"),
            "breaker: fingerprint canonical key order");

        // fa/en texts: selected language, clear next step, no mixing.
        string warnEn = DuplicateCallBreaker.WarningText("build_database");
        Check(warnEn.Contains("NOT executed") && warnEn.Contains("Next step:"),
            "breaker: en warning says not executed + next step");
        string warnFa = DuplicateCallBreaker.WarningText("build_database", true);
        Check(warnFa.Contains("اجرا نشد") && warnFa.Contains("گام بعدی") &&
              !warnFa.Contains("Next step"),
            "breaker: fa warning says not executed + next step");
        string recEn = DuplicateCallBreaker.RecoveryText("build_database");
        Check(recEn.Contains("NOT executed") && recEn.Contains("Next step:") &&
              recEn.Contains("load_skill"),
            "breaker: en recovery guided next step");
        string recFa = DuplicateCallBreaker.RecoveryText("build_database", true);
        Check(recFa.Contains("اجرا نشد") && recFa.Contains("گام بعدی") &&
              recFa.Contains("load_skill") && !recFa.Contains("Next step"),
            "breaker: fa recovery guided next step");
        string tripEn = DuplicateCallBreaker.TripText("build_database", 2, 1);
        Check(tripEn.Contains("2 write(s) succeeded") &&
              tripEn.Contains("Next step:"),
            "breaker: en trip counts + next step");
        string tripFa = DuplicateCallBreaker.TripText("build_database", 2, 1, true);
        Check(tripFa.Contains("۲") && tripFa.Contains("۱") &&
              tripFa.Contains("گام بعدی") && !tripFa.Contains("Next step"),
            "breaker: fa trip Persian-digit counts + next step");
    }

    // ---------- composition completion ----------

    private static void CompositionCompletion()
    {
        // Select: payment survives truncation under a crowded request.
        var selected = CompositionPrimitives.Select(
            "فروش خرید انبار حاضری سفارش کرایه ترمیم مشتری تأمین‌کننده جنس قرض", 7);
        Check(selected.Any(p => p.Id == "payment"),
            "compose-night: payment survives Select truncation",
            string.Join(",", selected.Select(p => p.Id)));
        Check(selected.Count <= 9, "compose-night: Select still bounded",
            selected.Count.ToString());

        // Parser: compose transaction without payment auto-adds it.
        var spec = Parse("{\"title\":\"کرایه موتر\",\"language\":\"fa\"," +
                         "\"compose\":[\"customer\",\"vehicle\",\"rental\"]}");
        Check(spec != null && spec.Entity("payment") != null,
            "compose-night: parser auto-adds payment digit");
        // At the cap: precise error instead of silent drop.
        List<string> errors;
        spec = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"compose\":[\"customer\",\"supplier\"," +
            "\"product\",\"inventory\",\"sale\",\"purchase\",\"expense\",\"employee\"]}",
            out errors);
        Check(spec == null && errors.Any(e => e.Contains("payment")),
            "compose-night: full composition names payment fix",
            string.Join("; ", errors));
        // Gov composition does not get a customer payment sheet forced in.
        spec = Template("gov_payroll");
        Check(spec != null && spec.Entity("payment") == null &&
              spec.Entity("gov_payroll") != null,
            "compose-night: gov payroll not forced payment sheet");
        foreach (string govTemplate in new[] { "correspondence", "warehouse" })
        {
            var govSpec = Template(govTemplate);
            Check(govSpec != null && govSpec.Entity("payment") == null,
                "compose-night: " + govTemplate + " not forced payment sheet");
        }
    }

    // ---------- gov attendance lookup ----------

    private static void GovAttendance()
    {
        var spec = Template("gov_payroll");
        var attendance = spec.Entity("attendance");
        Check(attendance != null, "gov-night: attendance entity present");
        var employee = attendance.Field("employee");
        Eq("lookup", employee.Type,
            "gov-night: attendance employee is a lookup, not downgraded text");
        Eq("gov_employee", employee.LookupEntity,
            "gov-night: attendance lookup targets gov_employee");
        var plan = DatabaseCompiler.Compile(spec);
        Check(StageLookup.ValidationItem(plan, spec, "attendance", "employee") != null,
            "gov-night: attendance drop-down validation stage compiled");
        // Plain attendance still targets employee.
        spec = Parse("{\"title\":\"حاضری\",\"language\":\"fa\"," +
                     "\"compose\":[\"employee\",\"attendance\"]}");
        Eq("employee", spec.Entity("attendance").Field("employee").LookupEntity,
            "gov-night: plain attendance targets employee");
        // Select in gov context inserts gov_employee, not employee.
        var selected = CompositionPrimitives.Select(
            "حاضری و معاش دولتی وزارت بست قدم", 7);
        Check(selected.Any(p => p.Id == "gov_employee"),
            "gov-night: Select gov context picks gov_employee",
            string.Join(",", selected.Select(p => p.Id)));
    }

    // ---------- derived stock ----------

    private static void DerivedStock()
    {
        foreach (string name in new[] { "grocery", "pharmacy", "mobile_shop", "shop", "clinic" })
        {
            var spec = Template(name);
            var stockEntity = spec.Entities.FirstOrDefault(e => e.Field("stock") != null);
            Check(stockEntity != null, "stock-night: " + name + " has stock");
            var stock = stockEntity.Field("stock");
            Check(stock.IsAggregate && stock.Type == "formula",
                "stock-night: " + name + " stock derived, not typed");
            Check(stockEntity.Field("opening_stock") != null,
                "stock-night: " + name + " opening_stock is the typed base");
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan.Stages.Any(s => s.Id.StartsWith("db-aggregate-")),
                "stock-night: " + name + " aggregate stage compiled");
            string formula = DatabaseCompiler.FormulaFor(spec, stockEntity, stock,
                DatabaseCompiler.DataStartRow, 304);
            Check(formula.Contains("SUMIFS(") || formula.Contains("COUNTIFS("),
                "stock-night: " + name + " SUMIFS/COUNTIFS formula", formula);
            double value;
            Check(DatabaseCompiler.TryEvaluateFormula(spec, stockEntity, stock,
                    stockEntity.Rows[0], out value),
                "stock-night: " + name + " sample stock evaluates");
        }
        // Grocery arithmetic: برنج opening 21 + purchase 20 - sale 1 = 40.
        var grocery = Template("grocery");
        var goods = grocery.Entity("goods");
        double v;
        Check(DatabaseCompiler.TryEvaluateFormula(grocery, goods,
                goods.Field("stock"), goods.Rows[0], out v) && Math.Abs(v - 40) < 0.001,
            "stock-night: grocery stock = opening+purchases-sales", v.ToString());
        // Cancelled sale does not move stock (evaluator + formula criteria).
        var sales = grocery.Entity("sales");
        sales.Rows[0]["status"] = "لغو";
        Check(DatabaseCompiler.TryEvaluateFormula(grocery, goods,
                goods.Field("stock"), goods.Rows[0], out v) && Math.Abs(v - 41) < 0.001,
            "stock-night: cancelled sale excluded from stock", v.ToString());
        string f = DatabaseCompiler.FormulaFor(grocery, goods, goods.Field("stock"), 5, 304);
        Check(f.Contains("<>لغو") && f.Contains("<>برگشتی"),
            "stock-night: formula excludes لغو/برگشتی", f);

        // Custom aggregate validation errors are precise.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"x\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":" +
            "{\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"nope\",\"matchField\":\"good\",\"sign\":3}]}}]}]}",
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("aggregate entity")) &&
              errors.Any(e => e.Contains("sign must be")),
            "stock-night: aggregate errors precise", string.Join("; ", errors));

        // Product primitive: derived when sale/purchase composed, typed alone.
        var composed = Parse("{\"title\":\"دکان\",\"language\":\"fa\"," +
            "\"compose\":[\"customer\",\"supplier\",\"product\",\"sale\",\"purchase\",\"payment\"]}");
        Check(composed.Entity("product").Field("stock").IsAggregate,
            "stock-night: product primitive stock derived with movements");
        var alone = Parse("{\"title\":\"اجناس\",\"language\":\"fa\"," +
                          "\"entities\":[{\"primitive\":\"product\"}]}");
        Eq("number", alone.Entity("product").Field("stock").Type,
            "stock-night: product alone downgrades stock to typed number");
    }

    // ---------- accounting semantics ----------

    private static void Accounting()
    {
        var spec = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"capacity\":20,\"entities\":[" +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"برگشتی\",\"لغو\"]}],\"rows\":[" +
            "{\"item\":\"الف\",\"total\":1000,\"status\":\"تکمیل\"}," +
            "{\"item\":\"ب\",\"total\":500,\"status\":\"لغو\"}," +
            "{\"item\":\"ج\",\"total\":300,\"status\":\"برگشتی\"}]}]}");
        var plan = DatabaseCompiler.Compile(spec);
        var totals = plan.Stages.FirstOrDefault(s =>
            s.Id.StartsWith("ds-totals-0-"));
        Check(totals != null, "acct-night: totals stage present");
        string formula = StageLookup.CellFormula(plan, "total") ?? "";
        Check(formula.Contains("SUMIFS(") && formula.Contains("<>لغو") &&
              formula.Contains("<>برگشتی"),
            "acct-night: totals exclude cancelled/returned", formula);
        double expected = Convert.ToDouble(totals.Checks
            .OfType<JObject>()
            .First(c => (string)c["kind"] == "formula")["value"]);
        Eq(1000.0, expected, "acct-night: expected total excludes cancelled rows");
        var summary = plan.Stages.First(s => s.Id == "db-summary");
        Check(summary.Args.ToString().Contains("SUMIFS("),
            "acct-night: summary sum excludes cancelled rows");

        // Mixed currency: payment primitive totals split per currency.
        spec = Parse("{\"title\":\"قرض\",\"language\":\"fa\"," +
                     "\"compose\":[\"customer\",\"payment\"]}");
        var payment = spec.Entity("payment");
        Check(AccountingSemantics.CurrencyField(payment) != null,
            "acct-night: payment currency detected");
        Check(spec.Summary.Metrics.Any(m => m.Aggregate == "sumif" &&
                m.Criteria == "افغانی") &&
              spec.Summary.Metrics.Any(m => m.Aggregate == "sumif" &&
                m.Criteria == "دالر"),
            "acct-night: auto summary splits افغانی/دالر");
        Check(!spec.Summary.Metrics.Any(m => m.Aggregate == "sum" &&
                AccountingSemantics.IsMoneyLike(payment.Field(m.Field ?? ""))),
            "acct-night: no combined-currency summary sum");
        plan = DatabaseCompiler.Compile(spec);
        var labels = plan.Stages
            .Where(s => s.Id.StartsWith("ds-totals-") &&
                        s.Args["cells"] is JArray)
            .SelectMany(s => ((JArray)s.Args["cells"])
                .OfType<JObject>())
            .Where(c => c["value"] != null)
            .Select(c => (string)c["value"]).ToList();
        Check(labels.Any(l => l.Contains("افغانی")) &&
              labels.Any(l => l.Contains("دالر")),
            "acct-night: totals rows per currency", string.Join(",", labels));
        Check(plan.Stages.Where(s => s.Id.StartsWith("ds-totals-") &&
                        s.Args["cells"] is JArray)
                .SelectMany(s => ((JArray)s.Args["cells"])
                    .OfType<JObject>())
                .Where(c => c["formula"] != null)
                .All(c => ((string)c["formula"]).Contains("SUMIFS(")),
            "acct-night: currency totals are SUMIFS, never plain SUM");

        // Explicit mixed-currency sum metric is rejected with the fix.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"قرض\",\"language\":\"fa\",\"compose\":[\"customer\",\"payment\"]," +
            "\"summary\":{\"metrics\":[{\"label\":\"مجموع\",\"entity\":\"payment\"," +
            "\"field\":\"paid\",\"aggregate\":\"sum\"}]}}", out errors);
        Check(bad == null && errors.Any(e => e.Contains("mixes currencies")),
            "acct-night: explicit mixed sum rejected precisely",
            string.Join("; ", errors));
    }

    // ---------- design cap ----------

    private static void DesignCap()
    {
        var spec = Template("fuel_station");
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
            "design-night: fuel within stage bound", plan.Stages.Count.ToString());
        Check(plan.Stages.Any(s => s.Id.StartsWith("ds-hdr-")),
            "design-night: large template gets header design tier");
        Check(plan.Stages.Any(s => s.Id.StartsWith("ds-totals-")),
            "design-night: large template gets totals tier");
        // db0137: guard CF (required/negative-stock) outranks tab
        // colour at the 160 cap; tab colour still travels in design args.
        Check(plan.Stages.Any(s => s.Id.StartsWith("db-req-") ||
                                   s.Id.StartsWith("ds-negative-")),
            "design-night: large template gets guard tier");
        foreach (string name in DatabaseTemplates.Names)
        {
            var p = DatabaseCompiler.Compile(Template(name));
            Check(p.Stages.Count <= DatabaseCompiler.MaxCompiledStages &&
                  p.Stages.Any(s => s.Id.StartsWith("ds-")),
                "design-night: " + name + " designed within bound",
                p.Stages.Count.ToString());
            Check(p.Stages.Select(s => s.Id).Distinct().Count() == p.Stages.Count,
                "design-night: " + name + " stage ids unique");
        }
    }

    // ---------- single-source lexicon ----------

    private static void SingleSourceLexicon()
    {
        Check(AfghanIntent.Domains.Count >= 20, "lexicon-night: domains exposed");
        Check(AfghanIntent.Domains.All(d => d.Aliases.Length > 0),
            "lexicon-night: every domain has aliases");
        string prompt = DatabaseTemplates.PromptSection();
        foreach (var domain in AfghanIntent.Domains.Where(d => d.Template != null))
            Check(prompt.Contains(domain.DomainFa + "=" + domain.Template),
                "lexicon-night: prompt lists " + domain.Template);
        var keywords = AfghanIntent.KeywordsForText("دیتابیس تانگ تیل بساز");
        Check(keywords.Contains("تانگ تیل") && keywords.Contains("fuel station"),
            "lexicon-night: keywords derive from AfghanIntent");
        Eq("تانگ تیل", DariLexicon.NormalizeHeading("بنزین فروشی"),
            "lexicon-night: forbidden term normalizes via single source");
        // Every forbidden replacement is a DariLexicon canonical heading.
        for (int i = 0; i < AfghanIntent.ForbiddenTerms.GetLength(0); i++)
            Check(DariLexicon.Find(AfghanIntent.ForbiddenTerms[i, 1]) != null,
                "lexicon-night: replacement canonical " +
                AfghanIntent.ForbiddenTerms[i, 1]);
        // SkillGate resolve via lexicon for a term not in old alias list.
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(Program).Assembly),
            new List<KeyValuePair<string, string>>());
        var resolved = SkillGate.Resolve(packs, SkillHost.Excel,
            "درملتون", "دیتابیس بساز");
        Check(resolved != null && resolved.Id == "afghan-business",
            "lexicon-night: درملتون resolves afghan-business via lexicon",
            resolved == null ? "null" : resolved.Id);
        resolved = SkillGate.Resolve(packs, SkillHost.Excel,
            "tang tel", "database");
        Check(resolved != null && resolved.Id == "afghan-business",
            "lexicon-night: tang tel resolves afghan-business");
    }

    // ---------- primary / second skill ----------

    private static void SecondSkill()
    {
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(Program).Assembly),
            new List<KeyValuePair<string, string>>());
        var selected = SkillSelector.Select(packs, SkillHost.Excel,
            "دیتابیس تانگ تیل با فرمول و جدول بساز");
        var ordered = SkillGate.OrderedForAutoLoad(selected, SkillHost.Excel);
        Check(ordered.Count >= 1 && ordered[0].Id == "afghan-business",
            "skill-night: Excel Afghan primary is afghan-business",
            string.Join(",", selected.Select(p => p.Id)));
        if (selected.Count > 1)
        {
            Check(ordered.Count == 2 && ordered[1].Id != ordered[0].Id,
                "skill-night: second skill loaded alongside primary",
                string.Join(",", ordered.Select(p => p.Id)));
            Eq(ordered[1].Id, SkillGate.Secondary(selected, SkillHost.Excel).Id,
                "skill-night: Secondary matches ordered[1]");
        }
        // Word: host pack primary, afghan lexicon second when selected.
        selected = SkillSelector.Select(packs, SkillHost.Word,
            "نامه رسمی قرض مشتری دکان بنویس");
        ordered = SkillGate.OrderedForAutoLoad(selected, SkillHost.Word);
        Check(ordered.Count == 0 || ordered[0].Host == SkillHost.Word ||
              ordered[0].Host == SkillHost.Any,
            "skill-night: Word primary host-compatible",
            string.Join(",", ordered.Select(p => p.Id)));
        if (selected.Any(p => p.Id == "word-document") &&
            selected.Any(p => p.Id == "afghan-business"))
            Check(ordered[0].Id == "word-document" &&
                  ordered.Count == 2 && ordered[1].Id == "afghan-business",
                "skill-night: Word letter loads word + afghan lexicon",
                string.Join(",", ordered.Select(p => p.Id)));
        Eq(0, SkillGate.OrderedForAutoLoad(new List<SkillPack>(),
            SkillHost.Excel).Count, "skill-night: empty selection safe");
    }
}
