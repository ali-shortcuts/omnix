using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Security;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>One deterministic build stage: an existing whitelisted tool call + native checks.</summary>
    public sealed class CompiledStage
    {
        public string Id;
        /// <summary>Id before NormalizeStageIds hash-renamed it past
        /// 40 chars; citations/journal look stages up by this.</summary>
        public string OriginalId;
        public string Description;   // user-facing, Persian or English per spec language
        public string Tool;          // create_data_table | format_range | execute_office_capability
        public JObject Args;
        public JArray Checks;
        public string RevealSheet;
        public string RevealAddress;
        // Cosmetic finishing stage (freeze/format/tab/print/banding):
        // a COM failure warns and the build continues, exactly like an
        // isolated PageSetup property. Functional stages (create,
        // validation, fill-down, aggregates, totals, summary) never
        // carry this flag and still fail the build honestly.
        public bool Cosmetic;
    }

    public sealed class CompiledDatabasePlan
    {
        public string Title;
        public List<string> Sheets = new List<string>();
        public List<CompiledStage> Stages = new List<CompiledStage>();
        /// <summary>Non-fatal omissions (design tiers dropped at the
        /// stage cap) surfaced in the preview; never silent.</summary>
        public List<string> Warnings = new List<string>();

        /// <summary>ExecutionPlan step JSON (id/tool/args/checks) for the existing plan machinery.</summary>
        public JArray ToPlanSteps()
        {
            var steps = new JArray();
            foreach (var stage in Stages)
                steps.Add(new JObject
                {
                    ["id"] = stage.Id,
                    ["tool"] = stage.Tool,
                    ["args"] = stage.Args.DeepClone(),
                    ["checks"] = stage.Checks.DeepClone(),
                    ["cosmetic"] = stage.Cosmetic
                });
            return steps;
        }
    }

    /// <summary>
    /// Turns a validated DatabaseSpec into an ordered staged build. All cell
    /// addresses, formula references, validation sources, totals and formats are
    /// computed here in code — the model never computes an Excel reference.
    /// Layout convention (same as existing templates): title rows 1-2, header
    /// row 4, data from row 5, capacity blank rows formatted/validated.
    /// Pure logic: no Office dependency, golden-testable.
    /// </summary>
    public static class DatabaseCompiler
    {
        public const int HeaderRow = 4;
        public const int DataStartRow = 5;

        /// <summary>Last data row for display consumers (preview,
        /// citations, explainer). Parser/compiler reject capacity
        /// outside 20..500, but a direct spec with
        /// Capacity=int.MaxValue overflowed DataStartRow+Capacity-1
        /// negative in every display range; clamp to the same
        /// bound instead of emitting a negative row.</summary>
        public static int DataEndFor(DatabaseSpec spec)
        {
            int capacity = spec == null ? 200
                : Math.Max(20, Math.Min(500, spec.Capacity));
            return DataStartRow + capacity - 1;
        }

        /// <summary>
        /// Hard bound on compiled stages, mirrored by
        /// ExecutionPlan.SubmitCompiled. Design finishing tiers
        /// degrade inside the same bound, totals first. It was 160
        /// until the Jalali helper stages (check+fill+validate per
        /// jalali-date field) pushed fuel_station's base build to
        /// ~147, leaving 13 stages for every sheet's totals: most
        /// totals rows silently vanished while the plan reported
        /// success. 240 fits the shipped templates with totals and
        /// guards; a custom spec beyond it fails here with a repair
        /// hint instead of dying later inside plan submission.
        /// </summary>
        public const int MaxCompiledStages = 240;

        private static readonly HashSet<string> KnownFieldTypes =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "id", "text", "number", "money", "date",
                "jalali-date", "phone", "choice", "lookup",
                "formula"
            };

        public static CompiledDatabasePlan Compile(DatabaseSpec spec, string listsSuffix = "")
        {
            GuardSpecBounds(spec);
            ResolveAggregateMoneyFixpoint(spec);
            var plan = new CompiledDatabasePlan { Title = spec.Title };
            int dataEnd = DataStartRow + spec.Capacity - 1;
            var ordered = DatabaseSpecParser.DependencyOrder(spec);
            if (ordered == null) throw new ArgumentException("lookup/autoFrom/snapshotFrom references form a cycle.");

            // Design finishing stages are collected in priority tiers and
            // appended after the build stages, inside the plan bound.
            var designSheets = new List<DesignSheet>();

            // Long choice lists (provinces) live on a reference sheet; inline
            // validation sources are capped at 255 characters by Excel.
            var listColumns = CollectListColumns(spec);
            var listColumnIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < listColumns.Count; i++)
                foreach (string key in listColumns[i].Keys)
                    listColumnIndex[key] = i;
            string listsSheet = (spec.IsPersian ? "فهرست‌ها" : "Lists") + (listsSuffix ?? "");
            if (listsSheet.Length > 31)
            {
                listsSheet = listsSheet.Substring(0, 31);
                // Excel's 31 counts UTF-16 units; never split
                // an astral pair at the cut (lone surrogate is
                // not a name Excel/COM can store) — same guard
                // TruncateSheet/ResolveUniqueSheetName carry.
                if (char.IsHighSurrogate(listsSheet[30]))
                    listsSheet = listsSheet.Substring(0, 30);
                listsSheet = listsSheet.TrimEnd();
            }
            // Workbook navigation tabs (top row of every sheet):
            // lists, entities in dependency order, summary last.
            // A summary whose every metric is zero filler is not
            // built at all (no empty گزارش sheet, no tab to it).
            int keptMetricCount = KeptSummaryMetrics(spec).Count;
            bool hasSummary = spec.Summary != null &&
                keptMetricCount > 0;
            var navSheets = new List<string>();
            if (listColumns.Count > 0) navSheets.Add(listsSheet);
            navSheets.AddRange(ordered.Select(e => e.Sheet));
            if (hasSummary)
                navSheets.Add(spec.Summary.Sheet);
            if (listColumns.Count > 0)
            {
                plan.Sheets.Add(listsSheet);
                // Reference sheet ends at its longest list, not at
                // entity capacity: capacity dataEnd put the design
                // notes row (and banding/print used-range) ~170 rows
                // below a 34-row province list.
                int listsEnd = HeaderRow +
                    listColumns.Max(c => c.Values.Count);
                plan.Stages.Add(ListsStage(spec, listsSheet, listColumns, listsEnd, navSheets));
                designSheets.Add(new DesignSheet
                {
                    Sheet = listsSheet, Title = spec.IsPersian ? "فهرست‌های مرجع" : "Reference lists",
                    Role = "reference", DataEnd = listsEnd,
                    Fields = listColumns.Select(c => new DbField
                        { Key = c.Keys[0], Label = c.Header, Type = "text" }).ToList()
                });
            }

            var freezeItems = new List<SheetBatchItem>();
            // Guard conditional-format stages batch ACROSS
            // sheets by kind (cycle10 speed): blank-required,
            // duplicate-IMEI, invalid-Jalali and leave-mismatch
            // rules were one stage per entity run — 22 of
            // fuel_station's 93 stages, each paying reveal +
            // pace yield + journal + deferred-verify round
            // trips for one FormatConditions.Add. They collect
            // here and land as conditional.formula items stages
            // once every sheet exists (below); the IMEI
            // validation half (db-uniqval-*) is functional, not
            // cosmetic, and stays inline per entity.
            var reqGuardStages = new List<CompiledStage>();
            var uniqGuardStages = new List<CompiledStage>();
            var jalaliGuardStages = new List<CompiledStage>();
            var leaveGuardStages = new List<CompiledStage>();
            // Typed validation batches ACROSS sheets too
            // (cycle12 speed): validation was one
            // validation.batch stage per entity even though
            // every item already names its own sheet and the
            // apply path re-enters per item — fuel paid ~9
            // stage round trips (reveal, pace yield, journal
            // particles, deferred-verify bookkeeping) for
            // items that pack into 12-check chunks. Collected
            // here and landed once every sheet exists (lookup
            // sources included), exactly like the guards.
            var validationStages = new List<CompiledStage>();
            foreach (var entity in ordered)
            {
                plan.Sheets.Add(entity.Sheet);
                plan.Stages.Add(CreateTableStage(spec, entity, dataEnd, navSheets));
                plan.Stages.AddRange(FormatStages(spec, entity, dataEnd));
                validationStages.AddRange(ValidationStages(spec, entity, dataEnd, listsSheet, listColumns, listColumnIndex));
                reqGuardStages.AddRange(RequiredMissingStages(spec, entity, dataEnd));
                foreach (var imeiStage in UniqueImeiStages(spec, entity, dataEnd))
                {
                    if (imeiStage.Id.StartsWith("db-uniq-",
                            StringComparison.Ordinal))
                        uniqGuardStages.Add(imeiStage);
                    else
                        plan.Stages.Add(imeiStage);
                }
                jalaliGuardStages.AddRange(JalaliHighlightStages(spec, entity, dataEnd));
                leaveGuardStages.AddRange(LeaveMismatchStages(spec, entity, dataEnd));
                plan.Stages.AddRange(FillDownStages(spec, entity, dataEnd));
                freezeItems.Add(FreezeBatchItem(spec, entity));
                designSheets.Add(new DesignSheet
                {
                    Sheet = entity.Sheet, Title = entity.Title, Role = "data",
                    Fields = entity.Fields, DataEnd = dataEnd, Entity = entity
                });
            }
            plan.Stages.AddRange(BatchValidationStages(
                spec, validationStages));
            plan.Stages.AddRange(BatchGuardStages(spec,
                reqGuardStages, "db-req",
                "برجسته‌کردن خانه‌های ضروری خالی در {0} برگ",
                "Highlight blank required cells in {0} sheets"));
            plan.Stages.AddRange(BatchGuardStages(spec,
                uniqGuardStages, "db-uniq",
                "برجسته‌کردن IMEI تکراری در {0} برگ",
                "Highlight duplicate IMEI in {0} sheets"));
            plan.Stages.AddRange(BatchGuardStages(spec,
                jalaliGuardStages, "db-jalali",
                "برجسته‌کردن تاریخ جلالی نامعتبر در {0} برگ",
                "Highlight invalid Jalali dates in {0} sheets"));
            plan.Stages.AddRange(BatchGuardStages(spec,
                leaveGuardStages, "db-leave",
                "برجسته‌کردن ناهماهنگی روزهای رخصتی در {0} برگ",
                "Highlight leave-day mismatches in {0} sheets"));

            // Derived aggregate fields (stock) reference movement sheets
            // that may be created after their own sheet (sales lookup ->
            // goods, goods stock aggregates sales): insert their formulas
            // only once every entity sheet exists.
            plan.Stages.AddRange(AggregateStages(spec, ordered, dataEnd));

            if (hasSummary)
            {
                plan.Sheets.Add(spec.Summary.Sheet);
                plan.Stages.Add(SummaryStage(spec, dataEnd, navSheets));
                freezeItems.Add(FreezeBatchItem(spec, null));
                designSheets.Add(new DesignSheet
                {
                    Sheet = spec.Summary.Sheet, Title = spec.Summary.Title, Role = "summary",
                    DataEnd = HeaderRow + keptMetricCount +
                              (spec.SampleData ? 1 : 0),
                    Fields = new List<DbField>
                    {
                        new DbField { Key = "metric", Type = "text",
                            Label = spec.IsPersian ? "شاخص" : "Metric" },
                        new DbField { Key = "value", Type = "formula",
                            Label = spec.IsPersian ? "مقدار" : "Value" }
                    }
                });
            }
            // Freeze every sheet in ONE batched stage (cycle9):
            // per-entity freeze stages were 5-9 stage round
            // trips (reveal, pace yield, journal, deferred
            // verify) for one Activate+FreezePanes each. The
            // batch still activates each sheet in turn inside
            // Apply and ends on the summary/last sheet, exactly
            // where the per-sheet stages ended; it must wait
            // until every sheet exists, so it lands here.
            plan.Stages.AddRange(SheetBatchStages(spec,
                "db-freeze", "window.freeze_panes", freezeItems,
                "ثابت‌کردن سرستون‌ها در {0} برگ",
                "Freeze headers in {0} sheets"));
            // Sheet collisions after suffix/truncation: the parser
            // checks uniqueness pre-suffix, but listsSuffix (" 2"
            // retry) or 31-char truncation can land the lists sheet
            // on an entity sheet ("Lists 2") — the plan then emitted
            // two create stages for one sheet and died mid-build.
            var sheetSeen = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (string sheet in plan.Sheets)
                if (!sheetSeen.Add(sheet ?? ""))
                    throw new ArgumentException(
                        "sheet name \"" + sheet + "\" would be created " +
                        "twice (lists suffix/truncation collision). " +
                        "Fix: rename that entity/summary sheet.");
            GuardCreateTableStages(plan);
            AppendDesignStages(spec, plan, designSheets);
            ReorderStagesForEarlyFormulas(spec, plan);
            GuardStageFormulas(plan);
            NormalizeStageIds(plan);
            // Typed-validation stages yield to the cap before the build
            // itself fails: they are an addition, never a reason a spec
            // that compiled before stops compiling.
            while (plan.Stages.Count > MaxCompiledStages)
            {
                int drop = plan.Stages.FindLastIndex(
                    st => st.Id.StartsWith("db-typeval-", StringComparison.Ordinal));
                if (drop < 0)
                    drop = plan.Stages.FindLastIndex(
                        st => st.Id.StartsWith("db-req-", StringComparison.Ordinal));
                if (drop < 0)
                    drop = plan.Stages.FindLastIndex(
                        st => st.Id.StartsWith("db-uniq-", StringComparison.Ordinal));
                if (drop < 0)
                    drop = plan.Stages.FindLastIndex(
                        st => st.Id.StartsWith("db-jalali-", StringComparison.Ordinal));
                if (drop < 0)
                    drop = plan.Stages.FindLastIndex(
                        st => st.Id.StartsWith("db-leave-", StringComparison.Ordinal));
                if (drop < 0) break;
                plan.Stages.RemoveAt(drop);
            }
            if (plan.Stages.Count > MaxCompiledStages)
                throw new ArgumentException(
                    "spec compiles to " + plan.Stages.Count + " stages; at most " +
                    MaxCompiledStages + " are supported. Fix: fewer entities/fields " +
                    "(each field adds format/validation/fill stages), or split the system.");
            return plan;
        }

        /// <summary>ResolveAggregateMoney runs only 4 internal passes,
        /// so an aggregate money chain deeper than 4 (balance over
        /// balance over ... over a money field, declared in reverse
        /// order) stayed unresolved and its totals summed across
        /// افغانی/دالر. Repeat until no term's money-ness changes;
        /// bounded well past any real chain (spec caps: 8 entities).</summary>
        private static void ResolveAggregateMoneyFixpoint(DatabaseSpec spec)
        {
            for (int round = 0; round < 32; round++)
            {
                var before = new List<bool?>();
                foreach (var entity in spec.Entities)
                    foreach (var field in entity.Fields)
                        if (field.IsAggregate && field.AggregateTerms != null)
                            foreach (var term in field.AggregateTerms)
                                before.Add(term.ValueIsMoney);
                AccountingSemantics.ResolveAggregateMoney(spec);
                int i = 0;
                bool changed = false;
                foreach (var entity in spec.Entities)
                    foreach (var field in entity.Fields)
                        if (field.IsAggregate && field.AggregateTerms != null)
                            foreach (var term in field.AggregateTerms)
                                if (term.ValueIsMoney != before[i++])
                                    changed = true;
                if (!changed) return;
            }
        }

        /// <summary>
        /// Bounds for specs built in code (templates, composition, tests),
        /// which bypass DatabaseSpecParser's caps. Without this, a spec with
        /// Capacity=int.MaxValue overflowed dataEnd negative and a spec with
        /// a huge entity/field/row count built an unbounded stage list
        /// before the MaxCompiledStages check ever ran. Bounds are generous
        /// versus the parser (8 entities/16 fields/20 rows) so shipped
        /// templates are unaffected.
        /// </summary>
        private static void GuardSpecBounds(DatabaseSpec spec)
        {
            if (spec == null) throw new ArgumentException("spec is null. Fix: send a database spec.");
            if (spec.Capacity < 20 || spec.Capacity > 500)
                throw new ArgumentException("capacity must be 20..500 (got " + spec.Capacity + "). Fix: use 200.");
            if (spec.Entities == null || spec.Entities.Count < 1 || spec.Entities.Count > 32)
                throw new ArgumentException("spec must have 1..32 entities. Fix: one object per sheet.");
            var entityKeys = new HashSet<string>(
                StringComparer.Ordinal);
            foreach (var entity in spec.Entities)
            {
                if (entity == null || entity.Fields == null ||
                    entity.Fields.Count < 1 || entity.Fields.Count > 64)
                    throw new ArgumentException("each entity must have 1..64 fields.");
                // Duplicate entity keys silently dropped the
                // second entity in DependencyOrder (its state
                // dict is keyed by entity key): the build
                // "succeeded" with a whole sheet missing.
                if (string.IsNullOrEmpty(entity.Key) ||
                    !entityKeys.Add(entity.Key))
                    throw new ArgumentException(
                        "entity keys must be non-empty and unique " +
                        "(got '" + entity.Key + "'). Fix: rename " +
                        "one entity.");
                if (entity.Rows == null) entity.Rows = new List<JObject>();
                if (entity.Rows.Count > 1000)
                    throw new ArgumentException("entity '" + entity.Key + "' has too many sample rows (max 1000).");
                // Sample rows past capacity sit below every
                // format/validation/fill range and under the
                // totals row, which overwrote one: the create
                // cap (50) alone allowed 30 rows at capacity 20.
                if (entity.Rows.Count > spec.Capacity)
                    throw new ArgumentException(
                        "entity '" + entity.Key + "' has " +
                        entity.Rows.Count + " sample rows but " +
                        "capacity is " + spec.Capacity +
                        ". Fix: raise capacity or keep fewer " +
                        "sample rows.");
                var fieldKeys = new HashSet<string>(
                    StringComparer.Ordinal);
                foreach (var field in entity.Fields)
                {
                    if (field == null) throw new ArgumentException("entity '" + entity.Key + "' has a null field.");
                    if (string.IsNullOrEmpty(field.Key) ||
                        !fieldKeys.Add(field.Key))
                        throw new ArgumentException(
                            "field keys in entity '" + entity.Key +
                            "' must be non-empty and unique (got '" +
                            field.Key + "'). Fix: rename one field.");
                    if (!KnownFieldTypes.Contains(field.Type ?? ""))
                        throw new ArgumentException(
                            "field '" + entity.Key + "." + field.Key +
                            "' has unknown type '" + field.Type +
                            "'. Fix: use id|text|number|money|date|" +
                            "jalali-date|phone|choice|lookup|formula.");
                    if (field.AutoFromEntity != null &&
                        field.Type != "number" &&
                        field.Type != "money" &&
                        field.Type != "text")
                        throw new ArgumentException(
                            "field '" + entity.Key + "." + field.Key +
                            "': autoFrom is only for number/money/" +
                            "text fields.");
                    if (field.SnapshotFromEntity != null &&
                        field.Type != "number" &&
                        field.Type != "money")
                        throw new ArgumentException(
                            "field '" + entity.Key + "." + field.Key +
                            "': snapshotFrom is only for number/" +
                            "money fields.");
                    if (field.IsAggregate && field.Type != "formula")
                        throw new ArgumentException(
                            "field '" + entity.Key + "." + field.Key +
                            "': aggregate derived fields use type " +
                            "\"formula\".");
                    if (field.Choices != null && field.Choices.Count > 500)
                        throw new ArgumentException("field '" + field.Key + "' has too many choices (max 500).");
                    // Programmatic choice lists bypass the parser:
                    // null/empty compiled to no drop-down at all, a
                    // null entry crashed inline-source building, and
                    // blank/duplicate/unsafe/'=' entries died in
                    // Excel after earlier sheets existed.
                    if (field.Type == "choice")
                    {
                        // Parser shape (2..60 choices of 1-80
                        // chars): a one-option drop-down is a
                        // dead control, and over-long choices
                        // overflow validation sources/cells the
                        // parser caps (db1537d26). Exception: a
                        // synonym list collapsed to its one kept
                        // spelling (افغانی/AFN) is a single
                        // currency, not a dead control.
                        if (field.Choices == null ||
                            (field.Choices.Count < 2 &&
                             !field.ChoicesCollapsedToOne) ||
                            field.Choices.Count > 60)
                            throw new ArgumentException(
                                "choice field '" + field.Key +
                                "' needs 2-60 choices. Fix: give " +
                                "it a choices list of 2-60 plain " +
                                "values.");
                        var seenChoices = new HashSet<string>(
                            StringComparer.OrdinalIgnoreCase);
                        foreach (string choice in field.Choices)
                        {
                            if (string.IsNullOrWhiteSpace(choice) ||
                                choice.Length > 80 ||
                                DatabaseSpecParser.HasUnsafeText(choice) ||
                                choice.TrimStart().StartsWith("=",
                                    StringComparison.Ordinal) ||
                                !seenChoices.Add(choice.Trim()))
                                throw new ArgumentException(
                                    "choice field '" + field.Key +
                                    "' has a blank, duplicate, unsafe " +
                                    "or formula-looking choice. Fix: " +
                                    "plain distinct choice text, none " +
                                    "starting with '='.");
                        }
                    }
                }
            }
            if (spec.Summary != null && spec.Summary.Metrics == null)
                spec.Summary.Metrics = new List<DbMetric>();
            if (spec.Summary != null && spec.Summary.Metrics.Count > 200)
                throw new ArgumentException("summary has too many metrics (max 200).");
            // Programmatic specs bypass parser Normalize: padded
            // choices, +93/fa-digit phones, Arabic-fold spellings
            // and padded/localized criteria compiled verbatim
            // while formulas/mirrors used canonical forms, so
            // totals read verified zeros (db0137d27). Same
            // canonicalisation the parser runs, before the
            // semantic guards judge the spec. Idempotent for
            // parser-built specs.
            DatabaseSpecParser.CanonicalizeStoredValues(spec);
            DatabaseSpecParser.CanonicalizeMetricCriteria(spec);
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                    if (field.Type == "choice" &&
                        (field.Choices == null ||
                         (field.Choices.Count < 2 &&
                          !field.ChoicesCollapsedToOne)))
                        throw new ArgumentException(
                            "choice field '" + field.Key +
                            "' needs 2-60 choices after " +
                            "canonicalisation. Fix: give it " +
                            "distinct plain values.");
            GuardReferences(spec);
            GuardSemantics(spec);
        }

        /// <summary>
        /// Semantic mirror of the parser guards for programmatic
        /// specs (templates/composition/post-mutation), which
        /// bypass DatabaseSpecParser: bounds+references alone let
        /// malformed formulas, silently-dropped total/required/
        /// unique flags, pull fields with no lookup companion
        /// (InvalidOperationException from First(), or a dropped
        /// also2 dimension), numeric lookup targets text can
        /// never MATCH, dead summary metrics, wrong-signed
        /// aggregates, wrong-typed sample cells and formula-
        /// looking labels/titles compile clean and fail or
        /// silently misreport in Excel (db1407d26).
        /// </summary>
        private static bool IsSnakeKey(string key)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 40 ||
                key[0] < 'a' || key[0] > 'z') return false;
            foreach (char c in key)
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' ||
                      c == '_')) return false;
            return true;
        }

        private static void GuardDariTerm(string text, string at)
        {
            string replacement;
            string forbidden = AfghanIntent.ForbiddenTermIn(
                text, out replacement);
            if (forbidden != null)
                throw new ArgumentException(
                    at + ": \"" + forbidden + "\" is not the " +
                    "Afghan Dari term. Fix: use \"" +
                    replacement + "\".");
        }

        private static void GuardSemantics(DatabaseSpec spec)
        {
            // db1437d26 siblings: identity the parser enforces but
            // programmatic specs bypassed — a "de" language silently
            // built Persian (IsPersian is != "en"), blank/over-long/
            // formula titles and non-snake keys (placeholder and
            // stage-id collisions) compiled clean.
            if (spec.Language != "fa" && spec.Language != "en")
                throw new ArgumentException(
                    "language must be \"fa\" or \"en\" (got '" +
                    spec.Language + "').");
            if (string.IsNullOrWhiteSpace(spec.Title) ||
                spec.Title.Length > 120 ||
                DatabaseSpecParser.HasUnsafeText(spec.Title) ||
                spec.Title.TrimStart().StartsWith("=",
                    StringComparison.Ordinal))
                throw new ArgumentException(
                    "spec title must be plain text of 1-120 " +
                    "characters, not starting with '='.");
            // Afghan Dari terms (parser mirror): programmatic
            // specs carried بیمارستان/نام خانوادگی headings the
            // parser refuses with the Afghan term named.
            GuardDariTerm(spec.Title, "spec title");
            if ((spec.Kind ?? "").Length > 40 ||
                DatabaseSpecParser.HasUnsafeText(spec.Kind))
                throw new ArgumentException(
                    "kind must be a short plain identifier.");
            // Parser mirror: sampleData=false strips sample rows.
            // Programmatic specs kept them, so the build wrote the
            // very samples the user turned off (db1507d26).
            if (!spec.SampleData)
                foreach (var e in spec.Entities)
                    if (e != null && e.Rows != null) e.Rows.Clear();
            foreach (var entity in spec.Entities)
            {
                if (!IsSnakeKey(entity.Key))
                    throw new ArgumentException(
                        "entity key '" + entity.Key + "' must be " +
                        "lowercase ASCII snake_case.");
                if (string.IsNullOrWhiteSpace(entity.Title) ||
                    entity.Title.Length > 120)
                    throw new ArgumentException(
                        "entity '" + entity.Key + "' title is " +
                        "required, at most 120 characters.");
                var foldedLabels = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var f in entity.Fields)
                    if (!string.IsNullOrWhiteSpace(f.Label) &&
                        !foldedLabels.Add(FoldedKey(f.Label)))
                        throw new ArgumentException(
                            "entity '" + entity.Key +
                            "' has duplicate label '" + f.Label +
                            "' (folded). Fix: give each field a " +
                            "distinct heading.");
                if (entity.Fields.Count(f => f.Type == "id") > 1)
                    throw new ArgumentException(
                        "entity '" + entity.Key + "' has more " +
                        "than one id field.");
                if (DatabaseSpecParser.HasUnsafeText(entity.Title) ||
                    (entity.Title ?? "").TrimStart().StartsWith("=",
                        StringComparison.Ordinal))
                    throw new ArgumentException(
                        "entity '" + entity.Key + "' title must be " +
                        "plain text not starting with '='. Fix: " +
                        "rename the title.");
                GuardDariTerm(entity.Sheet,
                    "entity '" + entity.Key + "' sheet");
                GuardDariTerm(entity.Title,
                    "entity '" + entity.Key + "' title");
                // Mixed-dimension headings (parser mirror): a
                // money heading naming only افغانی on a sheet
                // that also takes دالر mislabels every دالر
                // row; a لیتر/کیلو total with no unit column
                // adds litres and kilos in one SUM.
                var headingCurrency =
                    AccountingSemantics.CurrencyField(entity);
                if (headingCurrency != null)
                    foreach (var mf in entity.Fields.Where(
                                 f => AccountingSemantics
                                     .IsMoneyLike(entity, f)))
                    {
                        string label = mf.Label ?? "";
                        var labelCodes = AccountingSemantics
                            .CurrenciesNamedInLabel(label);
                        var named = headingCurrency.Choices
                            .Where(c => label.IndexOf(c,
                                        StringComparison
                                            .OrdinalIgnoreCase) >= 0 ||
                                AccountingSemantics
                                    .CurrenciesNamedInLabel(c)
                                    .Any(code => labelCodes
                                        .Contains(code)))
                            .ToList();
                        if (named.Count > 0 &&
                            named.Count <
                                headingCurrency.Choices.Count)
                            throw new ArgumentException(
                                "field '" + entity.Key + "." +
                                mf.Key + "': label names only " +
                                string.Join("/", named) +
                                " but '" + entity.Key +
                                "' mixes " + string.Join("/",
                                    headingCurrency.Choices) +
                                ". Fix: head it \"(" +
                                string.Join("/",
                                    headingCurrency.Choices) +
                                ")\" so no row is mislabelled.");
                    }
                if (AccountingSemantics.UnitField(entity) == null)
                    foreach (var qf in entity.Fields.Where(
                                 f => f.Total && f.IsNumeric &&
                                      AccountingSemantics
                                          .IsQuantityLike(entity, f)))
                    {
                        var mixed = AccountingSemantics
                            .MixedUnitsInLabel(qf.Label);
                        if (mixed.Length >= 2)
                            throw new ArgumentException(
                                "field '" + entity.Key + "." +
                                qf.Key + "': label mixes units (" +
                                string.Join("/", mixed) +
                                ") but '" + entity.Key +
                                "' has no unit choice column, so " +
                                "its total would add different " +
                                "units together. Fix: add a unit " +
                                "choice field or drop total.");
                    }
                foreach (var field in entity.Fields)
                {
                    string at = "field '" + entity.Key + "." +
                                field.Key + "'";
                    if (!IsSnakeKey(field.Key))
                        throw new ArgumentException(
                            at + ": key must be lowercase ASCII " +
                            "snake_case.");
                    if ((field.Label ?? "").Length > 60)
                        throw new ArgumentException(
                            at + ": label is at most 60 characters.");
                    if (field.AutoFromEntity != null &&
                        field.SnapshotFromEntity != null &&
                        !field.IsSnapshotHelper)
                        throw new ArgumentException(
                            at + ": autoFrom and snapshotFrom are " +
                            "alternatives; keep one.");
                    if (field.IsAggregate &&
                        !string.IsNullOrWhiteSpace(field.Formula))
                        throw new ArgumentException(
                            at + ": aggregate and formula are " +
                            "alternatives; keep one.");
                    // Payload the declared type does not consume
                    // would be silently dropped (parser mirror):
                    // money+formula built a blank typed column,
                    // money+choices lost the drop-down, a lookup
                    // payload on money never offered the list.
                    if (!string.IsNullOrWhiteSpace(field.Formula) &&
                        field.Type != "formula")
                        throw new ArgumentException(
                            at + ": type \"" + field.Type +
                            "\" contradicts its formula payload " +
                            "(it would be ignored). Fix: set type " +
                            "\"formula\" or drop the formula.");
                    if (field.Choices != null &&
                        field.Choices.Count > 0 &&
                        field.Type != "choice" &&
                        // Computed unit helper carries choices for
                        // the per-unit split; they are consumed.
                        field.AutoFromEntity == null)
                        throw new ArgumentException(
                            at + ": type \"" + field.Type +
                            "\" contradicts its choices payload " +
                            "(the drop-down would be ignored). " +
                            "Fix: set type \"choice\" or drop " +
                            "the choices.");
                    if (field.LookupEntity != null &&
                        field.Type != "lookup")
                        throw new ArgumentException(
                            at + ": type \"" + field.Type +
                            "\" contradicts its lookup payload " +
                            "(it would be ignored). Fix: set type " +
                            "\"lookup\" or drop the lookup.");
                    // Orphan companions: match/value/also fields
                    // with no pull entity, and aggregate base/self
                    // with no terms, silently did nothing. The
                    // optional-aggregate downgrade (movement digit
                    // not composed) keeps base/self legitimately.
                    if (field.AutoFromEntity == null &&
                        (field.AutoFromMatchField != null ||
                         field.AutoFromValueField != null ||
                         field.AutoFromAlsoMatchField != null ||
                         field.AutoFromAlsoSelfField != null ||
                         field.AutoFromAlso2MatchField != null ||
                         field.AutoFromAlso2SelfField != null))
                        throw new ArgumentException(
                            at + ": autoFrom companion fields " +
                            "without autoFrom entity would be " +
                            "ignored. Fix: give the autoFrom " +
                            "entity or drop the companions.");
                    if (field.SnapshotFromEntity == null &&
                        (field.SnapshotFromMatchField != null ||
                         field.SnapshotFromValueField != null ||
                         field.SnapshotAlsoMatchField != null ||
                         field.SnapshotAlsoSelfField != null ||
                         field.SnapshotAlso2MatchField != null ||
                         field.SnapshotAlso2SelfField != null))
                        throw new ArgumentException(
                            at + ": snapshotFrom companion " +
                            "fields without snapshotFrom entity " +
                            "would be ignored. Fix: give the " +
                            "snapshotFrom entity or drop the " +
                            "companions.");
                    if (!field.IsAggregate &&
                        !field.AggregateOptional &&
                        (field.AggregateBaseField != null ||
                         field.AggregateSelfMatchField != null))
                        throw new ArgumentException(
                            at + ": aggregate base/selfMatch " +
                            "without aggregate terms would be " +
                            "ignored. Fix: give aggregate terms " +
                            "or drop the companions.");
                    if (spec.IsPersian && field.Type == "date" &&
                        !(field.Label ?? "").Contains("میلادی"))
                        throw new ArgumentException(
                            at + ": Persian specs use Jalali " +
                            "dates. Fix: type \"jalali-date\", " +
                            "or label the field میلادی if it is " +
                            "a printed Gregorian date.");
                    if (field.Type == "formula" &&
                        !string.IsNullOrWhiteSpace(field.Formula) &&
                        System.Text.RegularExpressions.Regex.IsMatch(
                            field.Formula,
                            @"\{(purity|karat|ayar)[a-z0-9_]*\}"))
                        throw new ArgumentException(
                            at + ": formula multiplies by " +
                            "purity/karat. Fix: rate is already " +
                            "per gram for that عیار; keep عیار " +
                            "a choice field.");
                    if (DatabaseSpecParser.HasUnsafeText(field.Label) ||
                        (field.Label ?? "").TrimStart().StartsWith(
                            "=", StringComparison.Ordinal))
                        throw new ArgumentException(
                            at + " label must be plain text not " +
                            "starting with '='. Fix: rename the " +
                            "heading.");
                    GuardDariTerm(field.Label, at + " label");
                    if (field.Choices != null)
                        foreach (string choice in field.Choices)
                            GuardDariTerm(choice,
                                at + " choice");
                    if ((field.Required || field.Unique) &&
                        field.IsComputed)
                        throw new ArgumentException(
                            at + ": required/unique on a computed " +
                            "field can never fire. Fix: drop the " +
                            "flag, or guard its input field.");
                    if (field.Total && !field.IsNumeric)
                        throw new ArgumentException(
                            at + ": total on a " + field.Type +
                            " field cannot be summed. Fix: drop " +
                            "total.");
                    if (field.Total &&
                        AccountingSemantics.IsPercentLike(field))
                        throw new ArgumentException(
                            at + ": total on a percent field sums " +
                            "percentages. Fix: drop total; use a " +
                            "summary average.");
                    if (field.Total && field.Type == "formula" &&
                        DatabaseSpecParser.DerivesFromId(entity,
                            field, new HashSet<string>()))
                        throw new ArgumentException(
                            at + ": total on a formula over {id} " +
                            "sums the row-number sequence. Fix: " +
                            "drop total.");
                    if (field.Total && field.Type == "id")
                        throw new ArgumentException(
                            at + ": total on the id field sums " +
                            "the row-number sequence. Fix: drop " +
                            "total.");
                    if (field.Type == "formula" &&
                        !field.IsAggregate)
                    {
                        if (string.IsNullOrWhiteSpace(field.Formula))
                            throw new ArgumentException(
                                at + ": formula field needs a " +
                                "formula like \"{fee}-{paid}\".");
                        var errors = new List<string>();
                        DatabaseSpecParser.ValidateFormula(
                            entity, field, at, errors);
                        if (errors.Count > 0)
                            throw new ArgumentException(
                                string.Join(" ", errors));
                    }
                    if (field.Type == "lookup")
                    {
                        var target = spec.Entity(field.LookupEntity);
                        if (target != null &&
                            target.Key == entity.Key)
                            throw new ArgumentException(
                                at + ": lookup cannot target its " +
                                "own entity.");
                        var offered = target == null ? null
                            : target.Field(field.LookupField ?? "");
                        if (offered != null &&
                            (offered.Type == "id" ||
                             offered.Type == "number" ||
                             offered.Type == "money" ||
                             offered.Type == "date" ||
                             offered.Type == "formula"))
                            throw new ArgumentException(
                                at + ": lookup field '" +
                                field.LookupField + "' is numeric (" +
                                offered.Type + ") — text keys never " +
                                "match numeric values. Fix: look " +
                                "up a text code/name field.");
                    }
                    GuardPull(spec, entity, field, at,
                        field.AutoFromEntity,
                        field.AutoFromMatchField,
                        field.AutoFromValueField,
                        field.AutoFromAlsoMatchField,
                        field.AutoFromAlsoSelfField,
                        field.AutoFromAlso2MatchField,
                        field.AutoFromAlso2SelfField, "autoFrom");
                    GuardPull(spec, entity, field, at,
                        field.SnapshotFromEntity,
                        field.SnapshotFromMatchField,
                        field.SnapshotFromValueField,
                        field.SnapshotAlsoMatchField,
                        field.SnapshotAlsoSelfField,
                        field.SnapshotAlso2MatchField,
                        field.SnapshotAlso2SelfField,
                        "snapshotFrom");
                    if (field.IsAggregate)
                        GuardAggregate(spec, entity, field, at);
                }
                // Formula chains are fine; cycles compile to
                // circular Excel references (aa={bb}+1, bb={aa}+1).
                foreach (var f in entity.Fields.Where(
                             x => x.Type == "formula" &&
                                  !string.IsNullOrWhiteSpace(x.Formula)))
                {
                    var visiting = new HashSet<string>(
                        StringComparer.Ordinal);
                    string cur = f.Key;
                    while (cur != null)
                    {
                        if (!visiting.Add(cur))
                            throw new ArgumentException(
                                "entity '" + entity.Key + "' field '" +
                                f.Key + "': formula references form " +
                                "a cycle. Fix: compute one from " +
                                "typed inputs.");
                        var cf = entity.Field(cur);
                        if (cf == null || cf.Type != "formula" ||
                            string.IsNullOrWhiteSpace(cf.Formula))
                            break;
                        // Follow every placeholder depth-first via
                        // an explicit stack seeded from this field.
                        cur = null;
                        var stack = new Stack<string>(
                            PlaceholderKeys(cf.Formula));
                        var seen = new HashSet<string>(
                            StringComparer.Ordinal) { f.Key };
                        while (stack.Count > 0)
                        {
                            string k = stack.Pop();
                            if (k == f.Key)
                                throw new ArgumentException(
                                    "entity '" + entity.Key +
                                    "' field '" + f.Key +
                                    "': formula references form a " +
                                    "cycle. Fix: compute one from " +
                                    "typed inputs.");
                            if (!seen.Add(k)) continue;
                            var kf = entity.Field(k);
                            if (kf != null && kf.Type == "formula" &&
                                !string.IsNullOrWhiteSpace(kf.Formula))
                                foreach (string pk in
                                         PlaceholderKeys(kf.Formula))
                                    stack.Push(pk);
                        }
                    }
                }
                GuardSampleRows(spec, entity);
            }
            GuardDuplicateMatchKeys(spec);
            GuardCrossEntityCycle(spec);
            GuardLiveMoney(spec);
            if (spec.Summary == null) return;
            if (DatabaseSpecParser.HasUnsafeText(spec.Summary.Title) ||
                (spec.Summary.Title ?? "").Length > 120 ||
                (spec.Summary.Title ?? "").TrimStart().StartsWith(
                    "=", StringComparison.Ordinal))
                throw new ArgumentException(
                    "summary title must be plain text of at " +
                    "most 120 characters not starting with '='.");
            var metricLabels = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var metric in spec.Summary.Metrics)
            {
                string at = "summary metric '" + metric.Label + "'";
                if (string.IsNullOrWhiteSpace(metric.Label) ||
                    metric.Label.Length > 120 ||
                    DatabaseSpecParser.HasUnsafeText(metric.Label) ||
                    metric.Label.TrimStart().StartsWith("=",
                        StringComparison.Ordinal) ||
                    !metricLabels.Add(FoldedKey(metric.Label)))
                    throw new ArgumentException(
                        at + ": metric labels must be distinct " +
                        "plain text of 1-120 characters, none " +
                        "starting with '='.");
                GuardDariTerm(metric.Label, at + " label");
                var entity = spec.Entity(metric.Entity);
                // Metric label relabelling (parser mirror): an
                // افغانی-labelled total over دالر money, or a
                // کیلو total over کارتن quantities (db1637d26).
                string metricRelabel = AccountingSemantics
                    .MetricDimensionMismatch(entity, metric);
                if (metricRelabel != null)
                    throw new ArgumentException(
                        at + ": " + metricRelabel);
                // Payload the aggregate does not consume would be
                // silently ignored: count+field counted every
                // row, sum+criteria summed unfiltered.
                if ((metric.Aggregate == "count" &&
                     (metric.Field != null ||
                      metric.SumField != null ||
                      !string.IsNullOrWhiteSpace(metric.Criteria) ||
                      metric.CriteriaBlank)) ||
                    ((metric.Aggregate == "sum" ||
                      metric.Aggregate == "average") &&
                     (metric.SumField != null ||
                      !string.IsNullOrWhiteSpace(metric.Criteria) ||
                      metric.CriteriaBlank)) ||
                    (metric.Aggregate == "countif" &&
                     metric.SumField != null) ||
                    (metric.CriteriaBlank &&
                     !string.IsNullOrWhiteSpace(metric.Criteria)))
                    throw new ArgumentException(
                        at + ": " + metric.Aggregate +
                        " does not use every field/criteria " +
                        "given; the extra payload would be " +
                        "ignored. Fix: keep only the fields " +
                        "this aggregate reads.");
                // Mixed currency/unit dimensions (parser mirror):
                // a plain sum/average, or a sumif split by some
                // other column, adds افغانی+دالر / کیلو+کارتن.
                {
                    var sumTarget = metric.Aggregate == "sumif"
                        ? entity.Field(metric.SumField ?? "")
                        : (metric.Aggregate == "sum" ||
                           metric.Aggregate == "average")
                            ? entity.Field(metric.Field ?? "")
                            : null;
                    if (sumTarget != null)
                    {
                        var currencyField = AccountingSemantics
                            .CurrencyField(entity);
                        if (currencyField != null &&
                            AccountingSemantics.IsMoneyLike(
                                entity, sumTarget) &&
                            !(metric.Aggregate == "sumif" &&
                              metric.Field == currencyField.Key))
                            throw new ArgumentException(
                                at + ": '" + entity.Key +
                                "' mixes currencies; this " +
                                metric.Aggregate + " would add " +
                                "افغانی and دالر together. Fix: " +
                                "one sumif metric per currency.");
                        var unitField = AccountingSemantics
                            .UnitField(entity);
                        if (unitField != null &&
                            AccountingSemantics.IsQuantityLike(
                                entity, sumTarget) &&
                            !(metric.Aggregate == "sumif" &&
                              metric.Field == unitField.Key))
                            throw new ArgumentException(
                                at + ": '" + entity.Key +
                                "' mixes units; this " +
                                metric.Aggregate + " would add " +
                                "quantities in different units " +
                                "together. Fix: one sumif metric " +
                                "per unit.");
                    }
                }
                if ((metric.Aggregate == "countif" ||
                     metric.Aggregate == "sumif") &&
                    string.IsNullOrWhiteSpace(metric.Criteria) &&
                    !metric.CriteriaBlank)
                    throw new ArgumentException(
                        at + ": countif/sumif need criteria " +
                        "text. Fix: give the value to match.");
                if (metric.Aggregate == "sum" ||
                    metric.Aggregate == "average")
                {
                    var f = entity.Field(metric.Field ?? "");
                    if (f == null || !f.IsNumeric ||
                        f.Type == "id")
                        throw new ArgumentException(
                            at + ": " + metric.Aggregate +
                            " needs a numeric field (not id).");
                }
                if (metric.Aggregate == "sumif")
                {
                    var f = entity.Field(metric.SumField ?? "");
                    if (f == null || !f.IsNumeric ||
                        f.Type == "id")
                        throw new ArgumentException(
                            at + ": sumif needs a numeric " +
                            "sumField (not id).");
                    if (AccountingSemantics.IsPercentLike(f) ||
                        DatabaseSpecParser.DerivesFromId(entity, f,
                            new HashSet<string>()))
                        throw new ArgumentException(
                            at + ": sumif over a percent/id-derived " +
                            "field adds percentages/row numbers.");
                }
                if (metric.Aggregate == "sum" ||
                    metric.Aggregate == "average")
                {
                    var f = entity.Field(metric.Field ?? "");
                    if (f != null &&
                        DatabaseSpecParser.DerivesFromId(entity, f,
                            new HashSet<string>()))
                        throw new ArgumentException(
                            at + ": " + metric.Aggregate +
                            " over an id-derived field sums the " +
                            "row-number sequence.");
                    if (metric.Aggregate == "sum" &&
                        AccountingSemantics.IsPercentLike(f))
                        throw new ArgumentException(
                            at + ": sum over a percent field adds " +
                            "percentages. Fix: use average.");
                }
                // Dead criteria: typo'd choice / text on a numeric
                // column / wrong-shaped date or phone can never
                // match, so the metric reported a plausible zero.
                if ((metric.Aggregate == "countif" ||
                     metric.Aggregate == "sumif") &&
                    !metric.CriteriaBlank &&
                    !string.IsNullOrWhiteSpace(metric.Criteria) &&
                    entity.Field(metric.Field ?? "") != null)
                {
                    var cf = entity.Field(metric.Field);
                    string criteria = metric.Criteria.Trim();
                    bool dead = false;
                    // >80 chars cannot be a choice (cap) but the
                    // chunked-constant path is pinned legal for
                    // long criteria (db0737d26); only typo-length
                    // criteria are dead here.
                    if (cf.Type == "choice" && cf.Choices != null &&
                        criteria.Length <= 80)
                        dead = !cf.Choices.Any(c =>
                            string.Equals((c ?? "").Trim(), criteria,
                                StringComparison.OrdinalIgnoreCase));
                    else if (cf.IsNumeric)
                    {
                        string normalized =
                            Util.LocalizedNumber.Normalize(criteria);
                        double parsed;
                        dead = normalized == null ||
                            !double.TryParse(normalized,
                                System.Globalization.NumberStyles
                                    .Float,
                                CultureInfo.InvariantCulture,
                                out parsed);
                    }
                    else if (spec.EffectiveType(cf) == "jalali-date")
                    {
                        int jy, jm, jd;
                        dead = !JalaliCalendar.TryParse(criteria,
                            out jy, out jm, out jd);
                    }
                    else if (spec.EffectiveType(cf) == "phone")
                        dead = AfghanReference.CanonicalPhone(
                            criteria) == null;
                    else if (cf.Type == "date")
                    {
                        DateTime day;
                        dead = !DateTime.TryParseExact(criteria,
                                "yyyy-MM-dd",
                                CultureInfo.InvariantCulture,
                                DateTimeStyles.None, out day) ||
                            day < new DateTime(1900, 1, 1);
                    }
                    if (dead)
                        throw new ArgumentException(
                            at + ": criteria '" + criteria +
                            "' can never match field '" + cf.Key +
                            "' (" + cf.Type + ") — it would always " +
                            "count zero. Fix: use a value the " +
                            "column can hold.");
                }
            }
        }

        // Folded identity (parser FoldedNameKey mirror): ZWNJ/
        // space and Arabic-keyboard spellings are one name, so
        // نام‌خانوادگی beside نام خانوادگی is a duplicate heading.
        private static string FoldedKey(string text)
        {
            return string.Join(" ",
                AccountingSemantics.FoldFa(text ?? "")
                    .Split(new[] { ' ' },
                        StringSplitOptions.RemoveEmptyEntries));
        }

        // Cross-entity computed cycles (parser mirror): a.stock
        // aggregates b.stock while b.stock aggregates a.stock
        // (or through a formula/autoFrom chain) compiles to
        // circular Excel references; the intra-entity formula
        // cycle check cannot see it (db1507d26).
        private static void GuardCrossEntityCycle(DatabaseSpec spec)
        {
            var edges = new Dictionary<string, List<string>>(
                StringComparer.Ordinal);
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (!field.IsComputed) continue;
                    var deps = new List<string>();
                    if (!string.IsNullOrWhiteSpace(field.Formula))
                        foreach (string key in
                                 PlaceholderKeys(field.Formula))
                        {
                            var dep = entity.Field(key);
                            if (dep != null && dep.IsComputed)
                                deps.Add(entity.Key + "." + dep.Key);
                        }
                    if (field.IsAggregate)
                        foreach (var term in field.AggregateTerms)
                        {
                            if (term == null) continue;
                            var target = spec.Entity(
                                term.Entity ?? "");
                            var dep = target == null ||
                                term.ValueField == null
                                ? null
                                : target.Field(term.ValueField);
                            if (dep != null && dep.IsComputed)
                                deps.Add(target.Key + "." + dep.Key);
                        }
                    if (field.AutoFromEntity != null)
                    {
                        var target = spec.Entity(
                            field.AutoFromEntity);
                        var dep = target == null ? null
                            : target.Field(
                                field.AutoFromValueField ?? "");
                        if (dep != null && dep.IsComputed)
                            deps.Add(target.Key + "." + dep.Key);
                    }
                    edges[entity.Key + "." + field.Key] = deps;
                }
            // Iterative DFS colouring (no recursion depth risk).
            var state = new Dictionary<string, int>(
                StringComparer.Ordinal);
            foreach (string root in edges.Keys.ToList())
            {
                if (state.ContainsKey(root)) continue;
                var stack = new List<string> { root };
                var index = new List<int> { 0 };
                state[root] = 1;
                while (stack.Count > 0)
                {
                    string node = stack[stack.Count - 1];
                    List<string> deps;
                    if (!edges.TryGetValue(node, out deps))
                        deps = new List<string>();
                    int i = index[index.Count - 1];
                    if (i >= deps.Count)
                    {
                        state[node] = 2;
                        stack.RemoveAt(stack.Count - 1);
                        index.RemoveAt(index.Count - 1);
                        continue;
                    }
                    index[index.Count - 1] = i + 1;
                    string dep = deps[i];
                    int mark;
                    if (state.TryGetValue(dep, out mark))
                    {
                        if (mark == 1)
                            throw new ArgumentException(
                                "computed fields form a cross-" +
                                "entity cycle at '" + dep +
                                "'. Fix: compute one side from " +
                                "typed inputs, not from the other " +
                                "side's derived column.");
                        continue;
                    }
                    state[dep] = 1;
                    stack.Add(dep);
                    index.Add(0);
                }
            }
        }

        // نرخ ثابت هر فروش (parser mirror): a live money pull
        // (autoFrom) may be displayed, but must never feed a
        // total/formula/metric/aggregate — editing the catalogue
        // price would silently rewrite past rows (db1507d26).
        private static void GuardLiveMoney(DatabaseSpec spec)
        {
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (field.AutoFromEntity == null) continue;
                    var pullTarget = spec.Entity(
                        field.AutoFromEntity);
                    var pullValue = pullTarget == null ? null
                        : pullTarget.Field(
                            field.AutoFromValueField ?? "");
                    if (!AccountingSemantics.IsMoneyLike(
                            entity, field) &&
                        !(pullValue != null &&
                          AccountingSemantics.IsMoneyLike(
                              pullTarget, pullValue)))
                        continue;
                    bool feeds = field.Total ||
                        entity.Fields.Any(f =>
                            f.Type == "formula" &&
                            (f.Formula ?? "").Contains(
                                "{" + field.Key + "}")) ||
                        spec.Entities.Any(e => e.Fields.Any(f =>
                            f.IsAggregate &&
                            f.AggregateTerms.Any(t =>
                                t.Entity == entity.Key &&
                                t.ValueField == field.Key))) ||
                        (spec.Summary != null &&
                         spec.Summary.Metrics.Any(m =>
                             m.Entity == entity.Key &&
                             (m.Field == field.Key ||
                              m.SumField == field.Key) &&
                             (m.Aggregate == "sum" ||
                              m.Aggregate == "average" ||
                              m.Aggregate == "sumif")));
                    if (feeds)
                        throw new ArgumentException(
                            "field '" + entity.Key + "." +
                            field.Key + "': live autoFrom money " +
                            "pull feeds a total — changing the " +
                            "catalogue price would rewrite past " +
                            "rows. Fix: use snapshotFrom (نرخ " +
                            "ثابت هر فروش) so each row stores " +
                            "its own rate; autoFrom stays for " +
                            "live display only.");
                }
        }

        // Match-key category: SUMIFS/INDEX-MATCH criteria from a
        // text key can never match a numeric/date column (and
        // vice versa), so the pull/aggregate silently read zero.
        private static string MatchCategory(DbField field)
        {
            if (field == null) return null;
            if (field.IsNumeric) return "numeric";
            if (field.Type == "date") return "date";
            return "text";
        }

        private static void GuardMatchPair(string at,
            DbField selfField, DbField targetField, string what)
        {
            if (selfField == null || targetField == null) return;
            if (MatchCategory(selfField) !=
                MatchCategory(targetField))
                throw new ArgumentException(
                    at + ": " + what + " matches '" +
                    selfField.Key + "' (" + selfField.Type +
                    ") against '" + targetField.Key + "' (" +
                    targetField.Type + ") — values of one " +
                    "kind can never match the other, so it " +
                    "would always read zero/blank. Fix: match " +
                    "on fields of the same kind.");
        }

        // Catalogue/self key values pulls and aggregates match on
        // must be unique in sample rows: two اجناس with one name
        // silently share one price/stock (parser mirror).
        private static void GuardDuplicateMatchKeys(DatabaseSpec spec)
        {
            var keySets = new List<KeyValuePair<string, string[]>>();
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (field.AutoFromEntity != null &&
                        !string.IsNullOrEmpty(field.AutoFromMatchField))
                        keySets.Add(new KeyValuePair<string, string[]>(
                            field.AutoFromEntity,
                            new[] { field.AutoFromMatchField,
                                field.AutoFromAlsoMatchField,
                                field.AutoFromAlso2MatchField }
                            .Where(x => x != null).ToArray()));
                    if (field.SnapshotFromEntity != null &&
                        !string.IsNullOrEmpty(
                            field.SnapshotFromMatchField))
                        keySets.Add(new KeyValuePair<string, string[]>(
                            field.SnapshotFromEntity,
                            new[] { field.SnapshotFromMatchField,
                                field.SnapshotAlsoMatchField,
                                field.SnapshotAlso2MatchField }
                            .Where(x => x != null).ToArray()));
                    if (field.IsAggregate &&
                        !string.IsNullOrEmpty(
                            field.AggregateSelfMatchField) &&
                        !field.AggregateTerms.Any(t =>
                            string.Equals(t.Entity, entity.Key,
                                StringComparison.OrdinalIgnoreCase)))
                    {
                        var parts = new List<string>
                            { field.AggregateSelfMatchField };
                        foreach (var term in field.AggregateTerms)
                        {
                            if (!string.IsNullOrEmpty(
                                    term.AlsoSelfField) &&
                                !parts.Contains(term.AlsoSelfField))
                                parts.Add(term.AlsoSelfField);
                            if (!string.IsNullOrEmpty(
                                    term.Also2SelfField) &&
                                !parts.Contains(term.Also2SelfField))
                                parts.Add(term.Also2SelfField);
                        }
                        keySets.Add(new KeyValuePair<string, string[]>(
                            entity.Key, parts.ToArray()));
                    }
                }
            foreach (var pair in keySets
                         .GroupBy(k => k.Key + "|" +
                                       string.Join("+", k.Value))
                         .Select(g => g.First()))
            {
                var entity = spec.Entity(pair.Key);
                if (entity == null) continue;
                var seen = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var row in entity.Rows)
                {
                    if (row == null) continue;
                    var values = pair.Value.Select(k =>
                    {
                        var token = row[k];
                        return token == null ||
                               token.Type == JTokenType.Null
                            ? "" : token.ToString().Trim();
                    }).ToArray();
                    if (values.All(v => v.Length == 0)) continue;
                    if (!seen.Add(string.Join(" + ", values)))
                        throw new ArgumentException(
                            "entity '" + entity.Key +
                            "': duplicate sample " +
                            string.Join("+", pair.Value) + " '" +
                            string.Join(" + ", values) +
                            "'. Fix: match-key values must be " +
                            "unique in sample rows.");
                }
            }
        }

        private static void GuardPull(DatabaseSpec spec,
            DbEntity entity, DbField field, string at,
            string targetKey, string matchField, string valueField,
            string alsoMatch, string alsoSelf,
            string also2Match, string also2Self, string kind)
        {
            if (targetKey == null) return;
            var target = spec.Entity(targetKey);
            if (target == null) return; // GuardReferences threw
            if (!entity.Fields.Any(f => f.Type == "lookup" &&
                    f.LookupEntity == target.Key &&
                    f.LookupField == matchField))
                throw new ArgumentException(
                    at + ": " + kind + " needs a lookup field " +
                    "in this entity offering '" + matchField +
                    "' from '" + target.Key + "' first.");
            var value = target.Field(valueField ?? "");
            // Pull currency (parser mirror): a دالر catalogue
            // price pulled into an افغانی-labelled field
            // relabels the amount. Snapshot helper exempt,
            // exactly as the parser exempts it.
            if (value != null && !field.IsSnapshotHelper)
            {
                var here = AccountingSemantics
                    .CurrenciesNamedInLabel(field.Label);
                var there = AccountingSemantics
                    .CurrenciesNamedInLabel(value.Label);
                if (here.Length == 1 && there.Length == 1 &&
                    here[0] != there[0])
                    throw new ArgumentException(
                        at + ": " + kind + " pulls '" +
                        value.Key + "' (" + there[0] +
                        ") into a field labelled " + here[0] +
                        " — the amount would be relabelled " +
                        "in the wrong currency. Fix: name " +
                        "the same currency in both headings.");
            }
            // Snapshot currency separation (parser mirror):
            // one catalogue price cannot default rows in two
            // currencies, nor carry a mixed catalogue's two.
            if (kind == "snapshotFrom")
            {
                var ownCurrency = AccountingSemantics
                    .CurrencyField(entity);
                if (ownCurrency != null)
                    throw new ArgumentException(
                        at + ": snapshotFrom in '" +
                        entity.Key + "', which mixes " +
                        string.Join("/", ownCurrency.Choices) +
                        " — one catalogue price cannot " +
                        "default both currencies. Fix: one " +
                        "sales sheet per currency, or a " +
                        "typed نرخ ثابت هر فروش per row.");
                var catalogueCurrency = AccountingSemantics
                    .CurrencyField(target);
                if (catalogueCurrency != null)
                    throw new ArgumentException(
                        at + ": snapshotFrom catalogue '" +
                        target.Key + "' mixes currencies (" +
                        string.Join("/",
                            catalogueCurrency.Choices) +
                        ") — one snapshot rate cannot carry " +
                        "both. Fix: one catalogue sheet per " +
                        "currency, or a typed نرخ ثابت هر فروش.");
            }
            if (value != null && kind == "autoFrom")
            {
                if (field.Type == "text" &&
                    (value.IsNumeric || value.Type == "date"))
                    throw new ArgumentException(
                        at + ": autoFrom valueField '" +
                        valueField + "' is numeric/date but " +
                        "this field is text. Fix: make this " +
                        "field number/money, or pull text.");
                if (field.IsNumeric && !value.IsNumeric)
                    throw new ArgumentException(
                        at + ": autoFrom valueField '" +
                        valueField + "' is not numeric but " +
                        "this field is — totals would sum " +
                        "zero. Fix: point valueField at the " +
                        "numeric field.");
            }
            if (value != null && kind == "snapshotFrom" &&
                (!value.IsNumeric || value.IsComputed))
                throw new ArgumentException(
                    at + ": snapshotFrom valueField '" +
                    valueField + "' must be a typed numeric " +
                    "catalogue price, not a formula/live pull.");
            if (also2Match != null && alsoMatch == null)
                throw new ArgumentException(
                    at + ": " + kind + " also2* needs " +
                    "alsoMatchField/alsoSelfField first " +
                    "(dimensions in order).");
            if (alsoSelf == field.Key && alsoSelf != null ||
                also2Self == field.Key && also2Self != null)
                throw new ArgumentException(
                    at + ": " + kind + " alsoSelfField cannot " +
                    "be the pulled field itself.");
            GuardMatchPair(at,
                alsoSelf == null ? null : entity.Field(alsoSelf),
                alsoMatch == null ? null
                    : target.Field(alsoMatch),
                kind + " also dimension");
            GuardMatchPair(at,
                also2Self == null ? null
                    : entity.Field(also2Self),
                also2Match == null ? null
                    : target.Field(also2Match),
                kind + " also2 dimension");
        }

        private static void GuardAggregate(DatabaseSpec spec,
            DbEntity entity, DbField field, string at)
        {
            // Parser term shape: 1..4 terms, and an identical
            // term twice double-counts every movement row.
            if (field.AggregateTerms.Count > 4)
                throw new ArgumentException(
                    at + ": aggregate terms must list 1-4 " +
                    "movement terms. Fix: combine movements " +
                    "or split the derived field.");
            var seenTerms = new HashSet<string>(
                StringComparer.Ordinal);
            foreach (var t in field.AggregateTerms)
            {
                if (t == null) continue;
                string shape = string.Join("|", new[]
                {
                    t.Entity, t.MatchField, t.ValueField,
                    t.Sign.ToString(CultureInfo.InvariantCulture),
                    t.ExcludeField,
                    t.ExcludeValues == null ? null
                        : string.Join(",", t.ExcludeValues),
                    t.AlsoMatchField, t.AlsoSelfField,
                    t.Also2MatchField, t.Also2SelfField
                }.Select(x => x ?? ""));
                if (!seenTerms.Add(shape))
                    throw new ArgumentException(
                        at + ": duplicate aggregate term (" +
                        t.Entity + "." + t.ValueField +
                        ") would double-count every movement. " +
                        "Fix: list each movement once.");
            }
            if (string.IsNullOrWhiteSpace(
                    field.AggregateSelfMatchField) ||
                entity.Field(field.AggregateSelfMatchField) == null)
                throw new ArgumentException(
                    at + ": aggregate selfMatchField must " +
                    "name the key field here.");
            if (field.AggregateSelfMatchField == field.Key)
                throw new ArgumentException(
                    at + ": aggregate selfMatchField cannot " +
                    "be the aggregate field itself. Fix: " +
                    "match on the key field here.");
            if (field.AggregateBaseField != null)
            {
                var baseField =
                    entity.Field(field.AggregateBaseField);
                if (baseField == null || !baseField.IsNumeric ||
                    baseField.IsComputed ||
                    AccountingSemantics.IsPercentLike(baseField))
                    throw new ArgumentException(
                        at + ": aggregate baseField '" +
                        field.AggregateBaseField + "' must be " +
                        "a typed numeric field here (not a " +
                        "percent).");
            }
            foreach (var term in field.AggregateTerms)
            {
                if (term.Sign != 1 && term.Sign != -1)
                    throw new ArgumentException(
                        at + ": aggregate sign must be 1 (in) " +
                        "or -1 (out), got " + term.Sign + ".");
                var target = spec.Entity(term.Entity ?? "");
                if (term.ValueField != null && target != null)
                {
                    var v = target.Field(term.ValueField);
                    if (v == null || !v.IsNumeric ||
                        v.Type == "id")
                        throw new ArgumentException(
                            at + ": aggregate valueField '" +
                            term.ValueField + "' must be a " +
                            "numeric field (omit it to count " +
                            "rows).");
                    if (AccountingSemantics.IsPercentLike(v) ||
                        DatabaseSpecParser.DerivesFromId(
                            target, v, new HashSet<string>()))
                        throw new ArgumentException(
                            at + ": aggregate valueField '" +
                            term.ValueField + "' is percent/" +
                            "id-derived — summing it adds " +
                            "percentages/row numbers. Fix: sum " +
                            "the underlying amount.");
                }
                // Acyclic computed same-sheet columns are not
                // circular (balance over balance over a typed
                // amount); GuardCrossEntityCycle refuses real
                // cycles. Matching/summing the aggregate field
                // itself stays circular (parser mirror).
                if (target != null && target.Key == entity.Key &&
                    (term.ValueField == null ||
                     target.Field(term.ValueField) == null ||
                     term.ValueField == field.Key ||
                     term.MatchField == field.Key))
                    throw new ArgumentException(
                        at + ": aggregate cannot match or sum " +
                        "its own field (circular). Fix: match " +
                        "on the key field and sum a typed or " +
                        "acyclic derived field.");
                // Mixed-dimension movement sheet (parser
                // mirror): money/quantity summed without
                // matching the currency/unit dimension adds
                // افغانی+دالر / کیلو+کارتن in one balance.
                if (target != null && term.ValueField != null &&
                    target.Field(term.ValueField) != null)
                {
                    var termValue =
                        target.Field(term.ValueField);
                    var targetCurrency = AccountingSemantics
                        .CurrencyField(target);
                    if (targetCurrency != null &&
                        term.AlsoMatchField !=
                            targetCurrency.Key &&
                        term.Also2MatchField !=
                            targetCurrency.Key &&
                        !(term.ExtraMatches != null &&
                          term.ExtraMatches.Any(x =>
                              x.Key == targetCurrency.Key)) &&
                        AccountingSemantics.IsMoneyLike(
                            target, termValue))
                        throw new ArgumentException(
                            at + ": aggregate sums money " +
                            "field '" + term.ValueField +
                            "' of '" + target.Key +
                            "', which mixes currencies — " +
                            "one derived total would add " +
                            "currencies together. Fix: match " +
                            "the currency dimension " +
                            "(alsoMatchField) or use " +
                            "single-currency movement sheets.");
                    var targetUnit = AccountingSemantics
                        .UnitField(target);
                    if (targetUnit != null &&
                        AccountingSemantics.IsQuantityLike(
                            target, termValue) &&
                        term.AlsoMatchField != targetUnit.Key &&
                        term.Also2MatchField != targetUnit.Key &&
                        !(term.ExtraMatches != null &&
                          term.ExtraMatches.Any(x =>
                              x.Key == targetUnit.Key)))
                        throw new ArgumentException(
                            at + ": aggregate sums quantity " +
                            "field '" + term.ValueField +
                            "' of '" + target.Key +
                            "', which mixes units (" +
                            string.Join("/",
                                targetUnit.Choices) +
                            ") without matching the unit " +
                            "dimension — different units " +
                            "would add together. Fix: " +
                            "alsoMatchField/alsoSelfField " +
                            "on the unit fields.");
                }
                // excludeValues shape (parser mirror, db1637d26):
                // over the 16 cap, duplicated, over-long or
                // unsafe values exclude nothing silently.
                if (term.ExcludeValues != null &&
                    (term.ExcludeValues.Length > 16 ||
                     term.ExcludeValues.Distinct(
                         StringComparer.OrdinalIgnoreCase).Count() !=
                         term.ExcludeValues.Length ||
                     term.ExcludeValues.Any(v => v != null &&
                          (v.Length > 255 ||
                           DatabaseSpecParser.HasUnsafeText(v)))))
                    throw new ArgumentException(
                        at + ": aggregate excludeValues must list " +
                        "1-16 distinct plain values of at most " +
                        "255 characters. Fix: exclude by a status " +
                        "choice with fewer values.");
                var excludeTarget = term.ExcludeField == null ||
                    target == null ? null
                    : target.Field(term.ExcludeField);
                if (excludeTarget != null &&
                    excludeTarget.Type == "choice" &&
                    excludeTarget.Choices != null &&
                    term.ExcludeValues != null)
                    foreach (string v in term.ExcludeValues)
                        if (!string.IsNullOrWhiteSpace(v) && v.Length <= 80 &&
                            !AccountingSemantics
                                .IsKnownExcludedValue(v) &&
                            !excludeTarget.Choices.Any(c =>
                                string.Equals((c ?? "").Trim(), v,
                                    StringComparison
                                        .OrdinalIgnoreCase)))
                            throw new ArgumentException(
                                at + ": aggregate excludeValues " +
                                "entry '" + v + "' is not a choice " +
                                "of '" + term.ExcludeField +
                                "' — it would exclude nothing.");
                bool hasExcludeField = term.ExcludeField != null;
                bool hasExcludeValues = term.ExcludeValues != null &&
                    term.ExcludeValues.Length > 0;
                // One half may be omitted only when the other
                // derives (ResolveExclusions): excludeField alone
                // takes that field's cancelled choices (status
                // تکمیل/برگشتی/لغو), values alone take the status
                // field. A lone excludeField over Cash/Card
                // derives nothing and excluded nothing silently
                // (db1407d26); lone values with no status field
                // are dropped the same way.
                bool deadExcludeHalf =
                    (hasExcludeField && !hasExcludeValues &&
                     AccountingSemantics.ExcludedValuesFor(
                         excludeTarget).Length == 0) ||
                    (hasExcludeValues && !hasExcludeField &&
                     (target == null ||
                      AccountingSemantics.ExcludedStatusFields(
                          target).Count == 0));
                // "" is a real exclusion (blank status never
                // moves leave balance, gov_payroll primitive);
                // only null/whitespace-only values are dead.
                if (deadExcludeHalf ||
                    (hasExcludeValues && term.ExcludeValues.Any(
                        v => v == null ||
                             (v.Length > 0 &&
                              string.IsNullOrWhiteSpace(v)))))
                    throw new ArgumentException(
                        at + ": aggregate excludeField and " +
                        "excludeValues must be given together " +
                        "with plain values.");
                if (term.Also2MatchField != null &&
                    term.AlsoMatchField == null)
                    throw new ArgumentException(
                        at + ": aggregate also2* needs " +
                        "alsoMatchField/alsoSelfField first.");
                if (term.AlsoSelfField == field.Key ||
                    term.Also2SelfField == field.Key)
                    throw new ArgumentException(
                        at + ": aggregate alsoSelfField " +
                        "cannot be the aggregate field itself.");
                if (target != null)
                {
                    GuardMatchPair(at,
                        entity.Field(
                            field.AggregateSelfMatchField),
                        target.Field(term.MatchField ?? ""),
                        "aggregate match");
                    GuardMatchPair(at,
                        term.AlsoSelfField == null ? null
                            : entity.Field(term.AlsoSelfField),
                        term.AlsoMatchField == null ? null
                            : target.Field(term.AlsoMatchField),
                        "aggregate also dimension");
                    GuardMatchPair(at,
                        term.Also2SelfField == null ? null
                            : entity.Field(term.Also2SelfField),
                        term.Also2MatchField == null ? null
                            : target.Field(term.Also2MatchField),
                        "aggregate also2 dimension");
                }
            }
            // Cross-sheet currencies (parser mirror): an AFN
            // opening base minus USD payments from a
            // single-currency sheet — two distinct
            // single-currency headings among own label, base
            // and term values add currencies together.
            var aggregateCodes = new List<string>();
            Action<DbField> collectCode = f =>
            {
                if (f == null) return;
                var codes = AccountingSemantics
                    .CurrenciesNamedInLabel(f.Label);
                if (codes.Length == 1 &&
                    !aggregateCodes.Contains(codes[0]))
                    aggregateCodes.Add(codes[0]);
            };
            collectCode(field);
            collectCode(entity.Field(
                field.AggregateBaseField ?? ""));
            foreach (var term in field.AggregateTerms)
            {
                if (term == null) continue;
                var termTarget = spec.Entity(term.Entity ?? "");
                if (termTarget != null &&
                    term.ValueField != null)
                    collectCode(termTarget.Field(
                        term.ValueField));
            }
            if (aggregateCodes.Count > 1)
                throw new ArgumentException(
                    at + ": aggregate mixes currencies (" +
                    string.Join("/", aggregateCodes) +
                    ") across its base/terms — one derived " +
                    "total would add currencies together. " +
                    "Fix: one aggregate field per currency " +
                    "over single-currency movement sheets.");
        }

        private static void GuardSampleRows(DatabaseSpec spec,
            DbEntity entity)
        {
            foreach (var row in entity.Rows)
            {
                if (row == null)
                    throw new ArgumentException(
                        "entity '" + entity.Key + "' has a null " +
                        "sample row.");
                foreach (var property in row.Properties())
                {
                    var field = entity.Field(property.Name);
                    string at = "entity '" + entity.Key +
                        "' sample '" + property.Name + "'";
                    if (field == null)
                        throw new ArgumentException(
                            at + ": unknown field key. Fix: " +
                            "key sample rows by field key.");
                    if (property.Value == null ||
                        property.Value.Type == JTokenType.Null)
                        continue;
                    if (field.IsComputed)
                        throw new ArgumentException(
                            at + ": computed field (" + field.Type +
                            ") must not appear in sample rows; " +
                            "code generates it.");
                    var value = property.Value;
                    if (value.Type == JTokenType.String &&
                        DatabaseSpecParser.HasUnsafeText(
                            (string)value))
                        throw new ArgumentException(
                            at + ": sample text contains " +
                            "control or bidi-override " +
                            "characters. Fix: plain text only.");
                    if (value.Type == JTokenType.Object ||
                        value.Type == JTokenType.Array)
                        throw new ArgumentException(
                            at + ": sample value must be a " +
                            "scalar (text or number).");
                    switch (field.Type)
                    {
                        case "number":
                        case "money":
                            if (value.Type != JTokenType.Integer &&
                                value.Type != JTokenType.Float)
                                throw new ArgumentException(
                                    at + ": sample must be a " +
                                    "number, not text.");
                            // Parser cap mirror: a programmatic
                            // 1e20/Infinity sample compiled clean
                            // and landed past Excel's 15-digit
                            // precision (db0137d27).
                            double sampleAmount = Convert.ToDouble(
                                value, CultureInfo.InvariantCulture);
                            if (double.IsNaN(sampleAmount) ||
                                double.IsInfinity(sampleAmount) ||
                                Math.Abs(sampleAmount) >
                                    999999999999999d)
                                throw new ArgumentException(
                                    at + ": sample number is not " +
                                    "finite or exceeds Excel's " +
                                    "15-digit precision. Fix: use " +
                                    "a realistic amount.");
                            break;
                        case "text":
                            if (value.Type != JTokenType.String)
                                throw new ArgumentException(
                                    at + ": sample must be text.");
                            break;
                        case "lookup":
                            if (value.Type != JTokenType.String)
                                throw new ArgumentException(
                                    at + ": sample must be text.");
                            var target = spec.Entity(
                                field.LookupEntity ?? "");
                            if (target != null &&
                                target.Rows.Count > 0)
                            {
                                var known = target.Rows
                                    .Select(tr => tr[field
                                        .LookupField] == null ? null
                                        : tr[field.LookupField]
                                            .ToString())
                                    .Where(v => v != null).ToList();
                                if (known.Count > 0 &&
                                    !known.Any(v => string.Equals(v,
                                        value.ToString(),
                                        StringComparison
                                            .OrdinalIgnoreCase)))
                                    throw new ArgumentException(
                                        at + ": lookup value '" +
                                        value + "' matches no " +
                                        "sample " +
                                        field.LookupField +
                                        " in entity '" +
                                        target.Key + "'.");
                            }
                            break;
                        case "jalali-date":
                            int jy, jm, jd;
                            if (value.Type != JTokenType.String ||
                                !JalaliCalendar.TryParse(
                                    (string)value,
                                    out jy, out jm, out jd))
                                throw new ArgumentException(
                                    at + ": sample must be a " +
                                    "Jalali date like " +
                                    "\"1403/07/15\".");
                            break;
                        case "choice":
                            if (value.Type != JTokenType.String ||
                                field.Choices == null ||
                                !field.Choices.Contains(
                                    (string)value))
                                throw new ArgumentException(
                                    at + ": sample \"" + value +
                                    "\" is not one of the " +
                                    "choices for this field.");
                            break;
                        case "phone":
                            if (value.Type != JTokenType.String ||
                                !AfghanReference.IsPhone(
                                    (string)value))
                                throw new ArgumentException(
                                    at + ": sample must be an " +
                                    "Afghan mobile like " +
                                    "\"0700 123 456\".");
                            break;
                    }
                }
            }
        }

        /// <summary>
        /// Every cross-reference a programmatic spec carries
        /// must resolve before any stage is built: a lookup/
        /// autoFrom/snapshot/aggregate/metric pointing at a
        /// missing entity or field crashed with
        /// NullReference (or compiled a silently wrong range)
        /// instead of the parser's repair hint. Optional
        /// primitive aggregates keep the parser's downgrade:
        /// movement digit not composed in = typed number.
        /// </summary>
        private static void GuardReferences(DatabaseSpec spec)
        {
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    string at = "field '" + entity.Key + "." +
                                field.Key + "'";
                    if (field.IsAggregate &&
                        field.AggregateOptional &&
                        field.AggregateTerms.Any(t => t == null ||
                            spec.Entity(t.Entity ?? "") == null))
                    {
                        field.AggregateTerms = null;
                        field.Type = "number";
                    }
                    if (field.Type == "lookup")
                        RequireField(spec, field.LookupEntity,
                            field.LookupField, at + " lookup");
                    if (field.AutoFromEntity != null)
                    {
                        var target = RequireEntity(spec,
                            field.AutoFromEntity, at + " autoFrom");
                        RequireField(target,
                            field.AutoFromMatchField, at);
                        RequireField(target,
                            field.AutoFromValueField, at);
                        RequirePair(entity, target,
                            field.AutoFromAlsoSelfField,
                            field.AutoFromAlsoMatchField, at);
                        RequirePair(entity, target,
                            field.AutoFromAlso2SelfField,
                            field.AutoFromAlso2MatchField, at);
                    }
                    if (field.SnapshotFromEntity != null)
                    {
                        var target = RequireEntity(spec,
                            field.SnapshotFromEntity,
                            at + " snapshotFrom");
                        RequireField(target,
                            field.SnapshotFromMatchField, at);
                        RequireField(target,
                            field.SnapshotFromValueField, at);
                        RequirePair(entity, target,
                            field.SnapshotAlsoSelfField,
                            field.SnapshotAlsoMatchField, at);
                        RequirePair(entity, target,
                            field.SnapshotAlso2SelfField,
                            field.SnapshotAlso2MatchField, at);
                    }
                    if (field.IsAggregate)
                    {
                        if (field.AggregateBaseField != null)
                            RequireField(entity,
                                field.AggregateBaseField, at);
                        if (field.AggregateSelfMatchField != null)
                            RequireField(entity,
                                field.AggregateSelfMatchField, at);
                        foreach (var term in field.AggregateTerms)
                        {
                            if (term == null)
                                throw new ArgumentException(
                                    at + " has a null aggregate " +
                                    "term. Fix: drop it.");
                            var target = RequireEntity(spec,
                                term.Entity, at + " aggregate");
                            RequireField(target, term.MatchField,
                                at);
                            if (term.ValueField != null)
                                RequireField(target,
                                    term.ValueField, at);
                            if (term.ExcludeField != null)
                                RequireField(target,
                                    term.ExcludeField, at);
                            RequirePair(entity, target,
                                term.AlsoSelfField,
                                term.AlsoMatchField, at);
                            RequirePair(entity, target,
                                term.Also2SelfField,
                                term.Also2MatchField, at);
                        }
                    }
                    if (field.Type == "formula" &&
                        !string.IsNullOrWhiteSpace(field.Formula))
                        foreach (string key in
                                 PlaceholderKeys(field.Formula))
                            if (entity.Field(key) == null)
                                throw new ArgumentException(
                                    at + " formula references " +
                                    "unknown field {" + key +
                                    "}. Fix: use a field key " +
                                    "from this entity.");
                }
            if (spec.Summary == null) return;
            foreach (var metric in spec.Summary.Metrics)
            {
                if (metric == null)
                    throw new ArgumentException(
                        "summary has a null metric. Fix: drop it.");
                string at = "summary metric '" + metric.Label + "'";
                var entity = RequireEntity(spec, metric.Entity, at);
                if (!new[] { "count", "sum", "average",
                             "countif", "sumif" }
                        .Contains(metric.Aggregate))
                    throw new ArgumentException(
                        at + ": aggregate must be count|sum|" +
                        "average|countif|sumif (got '" +
                        metric.Aggregate + "').");
                if (metric.Field != null)
                    RequireField(entity, metric.Field, at);
                if (metric.SumField != null)
                    RequireField(entity, metric.SumField, at);
                if ((metric.Aggregate == "countif" ||
                     metric.Aggregate == "sumif") &&
                    metric.Field == null)
                    throw new ArgumentException(
                        at + ": countif/sumif need field " +
                        "(criteria column).");
                if (metric.Aggregate == "sumif" &&
                    metric.SumField == null)
                    throw new ArgumentException(
                        at + ": sumif needs sumField.");
                if ((metric.Aggregate == "sum" ||
                     metric.Aggregate == "average") &&
                    metric.Field == null)
                    throw new ArgumentException(
                        at + ": sum/average need field.");
            }
        }

        private static DbEntity RequireEntity(DatabaseSpec spec,
            string key, string at)
        {
            var entity = key == null ? null : spec.Entity(key);
            if (entity == null)
                throw new ArgumentException(
                    at + " references unknown entity '" + key +
                    "'. Fix: use an entity key from this spec.");
            return entity;
        }

        private static void RequireField(DatabaseSpec spec,
            string entityKey, string fieldKey, string at)
        {
            RequireField(RequireEntity(spec, entityKey, at),
                fieldKey, at);
        }

        private static void RequireField(DbEntity entity,
            string fieldKey, string at)
        {
            if (fieldKey == null || entity.Field(fieldKey) == null)
                throw new ArgumentException(
                    at + " references unknown field '" + fieldKey +
                    "' in entity '" + entity.Key +
                    "'. Fix: use a field key from that entity.");
        }

        private static void RequirePair(DbEntity self,
            DbEntity target, string selfField, string targetField,
            string at)
        {
            if (selfField == null && targetField == null) return;
            RequireField(self, selfField, at);
            RequireField(target, targetField, at);
        }


        /// <summary>
        /// Every create_data_table stage must satisfy ExcelTableBuilder's
        /// bounds (24 headers, 50 rows, 512 cells, 32000 argument chars,
        /// unique trimmed headers) BEFORE any sheet is written. Parser caps
        /// alone do not guarantee this: snapshot helpers + the inserted id
        /// can push an entity past 24 columns, auto-generated summary
        /// metrics past 50 rows, and long sample text past 32000 chars —
        /// each previously compiled cleanly and then died mid-build in
        /// Excel, after earlier sheets already existed.
        /// </summary>
        private static void GuardCreateTableStages(CompiledDatabasePlan plan)
        {
            // One create stage per sheet: duplicate names (entity/
            // entity, entity/lists, summary/entity, incl. case and
            // ZWNJ/space folds the parser already refuses) compiled
            // clean for programmatic specs and died mid-build when
            // the second create hit the sheet the first one made.
            var createSheets = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var stage in plan.Stages)
            {
                if (stage.Tool != "create_data_table") continue;
                var headers = stage.Args["headers"] as JArray;
                var rows = stage.Args["rows"] as JArray;
                int headerCount = headers == null ? 0 : headers.Count;
                int rowCount = rows == null ? 0 : rows.Count;
                if (headerCount < 1 || headerCount > 24 || rowCount > 50 ||
                    (rowCount + 1) * headerCount > 512)
                    throw new ArgumentException(
                        "stage '" + stage.Id + "' needs " + headerCount +
                        " columns x " + rowCount + " rows; one create_data_table " +
                        "stage allows at most 24 headers, 50 rows and 512 cells. " +
                        "Fix: fewer fields, sample rows or summary metrics " +
                        "(send an explicit summary with fewer metrics), or split the system.");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var header in headers)
                {
                    string text = header.Type == JTokenType.String
                        ? (string)header : null;
                    if (string.IsNullOrWhiteSpace(text) || text.Length > 100 ||
                        !seen.Add(text.Trim()))
                        throw new ArgumentException(
                            "stage '" + stage.Id + "' has a blank, over-long or " +
                            "duplicate table header. Fix: give every field a " +
                            "unique label of at most 100 characters.");
                }
                int argChars = stage.Args.ToString(Formatting.None).Length;
                if (argChars > 32000)
                    throw new ArgumentException(
                        "stage '" + stage.Id + "' arguments are " + argChars +
                        " characters; at most 32000 are supported. Fix: " +
                        "shorter or fewer sample rows / choice lists.");
                // Mirror ExcelTableBuilder.ValidateCell / sheet /
                // title rules too: bounds+headers alone let
                // "=..." choice/metric/sample cells, over-long
                // text, invalid typed dates and over-precise
                // numbers compile clean and die at apply, after
                // earlier sheets already existed. Programmatic
                // specs (templates/composition) bypass the
                // parser caps that cover the model path.
                string sheet = stage.Args["sheet"] != null &&
                    stage.Args["sheet"].Type == JTokenType.String
                    ? (string)stage.Args["sheet"] : null;
                if (!DatabaseSpecParser.IsValidSheetName(sheet) ||
                    string.Equals(sheet, "History",
                        StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(
                        "stage '" + stage.Id + "' sheet name is not " +
                        "one Excel allows. Fix: 1-31 plain characters, " +
                        "none of : \\ / ? * [ ] |.");
                string foldedSheet = string.Join(" ",
                    AccountingSemantics.FoldFa(sheet).Split(
                        new[] { ' ' },
                        StringSplitOptions.RemoveEmptyEntries));
                if (!createSheets.Add(foldedSheet))
                    throw new ArgumentException(
                        "stage '" + stage.Id + "' sheet \"" + sheet +
                        "\" duplicates an earlier sheet in this " +
                        "build. Fix: give each table its own sheet " +
                        "name (the reference-lists sheet counts).");
                var titleToken = stage.Args["title"];
                if (titleToken != null &&
                    titleToken.Type != JTokenType.Null &&
                    (titleToken.Type != JTokenType.String ||
                     ((string)titleToken).Length > 200))
                    throw new ArgumentException(
                        "stage '" + stage.Id + "' title must be text " +
                        "of at most 200 characters.");
                if (rows != null)
                    foreach (var row in rows)
                    {
                        var cells = row as JArray;
                        if (cells == null || cells.Count != headerCount)
                            throw new ArgumentException(
                                "stage '" + stage.Id + "' has a row " +
                                "that does not match its headers.");
                        foreach (var cell in cells)
                            GuardCell(stage, cell);
                    }
            }
        }

        private static void GuardCell(CompiledStage stage, JToken cell)
        {
            if (cell == null || cell.Type == JTokenType.Null) return;
            string Bad(string why)
            {
                return "stage '" + stage.Id + "' cell " + why +
                    " Fix: shorten or correct the sample/choice/" +
                    "metric value before building.";
            }
            if (cell.Type == JTokenType.String)
            {
                string text = (string)cell;
                if (text.Length > 500)
                    throw new ArgumentException(
                        Bad("text exceeds 500 characters."));
                if (text.TrimStart().StartsWith("=",
                        StringComparison.Ordinal))
                    throw new ArgumentException(Bad(
                        "text starts with '=' (formula-looking)."));
                return;
            }
            if (cell.Type == JTokenType.Integer ||
                cell.Type == JTokenType.Float)
            {
                double number = Convert.ToDouble(cell,
                    CultureInfo.InvariantCulture);
                if (double.IsNaN(number) || double.IsInfinity(number) ||
                    Math.Abs(number) > 9.99999999999999e307 ||
                    (cell.Type == JTokenType.Integer &&
                     Math.Abs(number) > 999999999999999d))
                    throw new ArgumentException(Bad(
                        "number is not finite or exceeds Excel " +
                        "precision."));
                return;
            }
            if (cell.Type == JTokenType.Boolean) return;
            var obj = cell as JObject;
            if (obj == null)
                throw new ArgumentException(Bad(
                    "must be text, a number, or a typed " +
                    "formula/date object."));
            bool hasFormula = obj["formula"] != null &&
                obj["formula"].Type != JTokenType.Null;
            bool hasDate = obj["date"] != null &&
                obj["date"].Type != JTokenType.Null;
            if (hasFormula == hasDate)
                throw new ArgumentException(Bad(
                    "typed cell must contain exactly one of " +
                    "'formula' or 'date'."));
            if (hasFormula)
            {
                string formula = obj["formula"].Type ==
                    JTokenType.String ? (string)obj["formula"] : null;
                if (string.IsNullOrWhiteSpace(formula) ||
                    !formula.TrimStart().StartsWith("=",
                        StringComparison.Ordinal) ||
                    formula.Length > 8192)
                    throw new ArgumentException(Bad(
                        "formula must begin with '=' and fit " +
                        "8192 characters."));
                // Mirror ExcelTableBuilder.ValidateCell
                // exactly: '=' + length alone let a formula
                // with a >255 string constant (long metric
                // criteria) compile clean and die at apply,
                // after earlier sheets already existed.
                try
                {
                    OfficeWriteSafety.ValidateExcelFormula(
                        formula);
                }
                catch (ArgumentException ex)
                {
                    throw new ArgumentException(
                        Bad("formula refused: " + ex.Message));
                }
            }
            else
            {
                DateTime parsed;
                string date = obj["date"].Type == JTokenType.String
                    ? (string)obj["date"] : null;
                if (date == null ||
                    !DateTime.TryParseExact(date, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out parsed) ||
                    parsed < new DateTime(1900, 1, 1))
                    throw new ArgumentException(Bad(
                        "date must be ISO yyyy-MM-dd on or after " +
                        "1900-01-01."));
            }
            var format = obj["numberFormat"];
            if (format != null && format.Type != JTokenType.Null &&
                (format.Type != JTokenType.String ||
                 format.ToString().Length > 80 ||
                 format.ToString().Trim() == "@"))
                throw new ArgumentException(Bad(
                    "numberFormat must be short numeric/date " +
                    "format text."));
            if (format != null &&
                format.Type == JTokenType.String)
            {
                // Builder also refuses hiding/literal formats
                // (";;;", "\"Paid\"") that falsify display.
                try
                {
                    OfficeWriteSafety.ValidateNumberFormat(
                        (string)format);
                }
                catch (ArgumentException ex)
                {
                    throw new ArgumentException(Bad(
                        "numberFormat refused: " + ex.Message));
                }
            }
        }

        /// <summary>
        /// Every non-create stage carrying a formula or a
        /// number format must pass the same validators apply
        /// will run, BEFORE any sheet is written: insert_
        /// formula seeds/aggregates/totals, conditional-
        /// formatting guards, validation formulas/sources
        /// (255 cap) and format ranges previously compiled
        /// clean however Excel would refuse them mid-build.
        /// </summary>
        private static void GuardCapabilityArgs(
            string capability, JObject args)
        {
            string formula = (string)args["formula"];
            if (capability == "conditional.formula")
                OfficeWriteSafety.ValidateConditionalFormula(formula);
            else if (capability == "validation.custom_formula")
                OfficeWriteSafety.ValidateValidationCustomFormula(
                    formula);
            else if (capability == "validation.list")
            {
                string source = (string)args["source"];
                if (source == null || source.Length > 255)
                    throw new ArgumentException(
                        "validation list source " +
                        "exceeds Excel's 255-" +
                        "character limit; put the " +
                        "choices on the reference-" +
                        "lists sheet.");
            }
            else if (formula != null)
                OfficeWriteSafety.ValidateExcelFormula(formula);
            var format = args["numberFormat"];
            if (format != null &&
                format.Type == JTokenType.String)
                OfficeWriteSafety.ValidateNumberFormat(
                    (string)format);
        }

        private static void GuardStageFormulas(
            CompiledDatabasePlan plan)
        {
            foreach (var stage in plan.Stages)
            {
                if (stage.Args == null) continue;
                try
                {
                    if (stage.Tool == "insert_formula")
                    {
                        // Batched cells stage: every cell formula
                        // is guarded, not only a top-level one.
                        var cells = stage.Args["cells"] as JArray;
                        if (cells != null)
                        {
                            foreach (var cell in
                                     cells.OfType<JObject>())
                                if (cell["formula"] != null)
                                    OfficeWriteSafety
                                        .ValidateExcelFormula(
                                            (string)cell["formula"]);
                        }
                        else
                            OfficeWriteSafety.ValidateExcelFormula(
                                (string)stage.Args["formula"]);
                    }
                    else if (stage.Tool == "format_range")
                    {
                        // Batched ranges stage: guard every item's
                        // number format.
                        var ranges = stage.Args["ranges"] as JArray;
                        var formatObjects = ranges != null
                            ? ranges.OfType<JObject>().ToList()
                            : new List<JObject> { stage.Args };
                        foreach (var formatObject in formatObjects)
                        {
                            var format = formatObject["numberFormat"];
                            if (format != null &&
                                format.Type == JTokenType.String)
                                OfficeWriteSafety
                                    .ValidateNumberFormat(
                                        (string)format);
                        }
                    }
                    else if (stage.Tool ==
                             "execute_office_capability")
                    {
                        string capability =
                            (string)stage.Args["capability"];
                        var args = stage.Args["args"] as JObject;
                        if (args == null) continue;
                        // validation.batch: guard each item under
                        // its own capability (custom formula,
                        // list source 255 cap, number format).
                        var batchItems = args["items"] as JArray;
                        if (capability == "validation.batch" &&
                            batchItems != null)
                        {
                            foreach (var item in
                                     batchItems.OfType<JObject>())
                                GuardCapabilityArgs(
                                    (string)item["capability"], item);
                            continue;
                        }
                        // Sheet-batch finishers (tab/freeze/
                        // print/banding) and guard CF batches:
                        // guard each item under the stage
                        // capability (banding/guard formulas
                        // live in the items now, not top level).
                        if (batchItems != null &&
                            (capability == "worksheet.tab_color" ||
                             capability == "window.freeze_panes" ||
                             capability == "page.setup" ||
                             capability == "conditional.formula" ||
                             capability ==
                                 "conditional.cell_value"))
                        {
                            foreach (var item in
                                     batchItems.OfType<JObject>())
                                GuardCapabilityArgs(
                                    capability, item);
                            continue;
                        }
                        GuardCapabilityArgs(capability, args);
                    }
                }
                catch (ArgumentException ex)
                {
                    throw new ArgumentException(
                        "stage '" + stage.Id + "' refused " +
                        "before any write: " + ex.Message);
                }
            }
        }

        /// <summary>ExecutionPlan step ids are at most 40 chars and unique;
        /// legal 40-char entity/field keys pushed composed ids past that and
        /// the whole build was rejected before any write. Shorten with a
        /// deterministic hash suffix, keeping short ids untouched.</summary>
        private static void NormalizeStageIds(CompiledDatabasePlan plan)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var stage in plan.Stages)
            {
                string id = stage.Id ?? "stage";
                stage.OriginalId = id;
                if (id.Length > 40 || used.Contains(id))
                {
                    int hash = 17;
                    foreach (char c in id) hash = hash * 31 + c;
                    string suffix = "-" + (hash & 0x7fffffff).ToString("x8");
                    string baseId = id.Length > 40 - suffix.Length
                        ? id.Substring(0, 40 - suffix.Length) : id;
                    id = baseId + suffix;
                    int n = 2;
                    while (used.Contains(id))
                    {
                        // Re-truncate: appending "-2" to an already
                        // 40-char id pushed it past the step-id bound.
                        string tail = suffix + "-" + (n++);
                        string stem = baseId.Length > 40 - tail.Length
                            ? baseId.Substring(0, 40 - tail.Length) : baseId;
                        id = stem + tail;
                    }
                    stage.Id = id;
                }
                used.Add(stage.Id);
            }
        }

        // ---------- reference lists sheet ----------

        private sealed class ListColumn
        {
            public string Header;
            public List<string> Values;
            public List<string> Keys = new List<string>(); // entityKey.fieldKey
        }

        private static readonly char[] InlineUnsafeChars = { ',', '"', '|' };

        private static readonly string[] ExcelErrorLiterals =
        {
            "#DIV/0!", "#N/A", "#NAME?", "#NULL!", "#NUM!", "#REF!",
            "#VALUE!", "#GETTING_DATA", "#SPILL!", "#CALC!",
            "#FIELD!", "#BLOCKED!", "#CONNECT!", "#UNKNOWN!"
        };

        private static readonly string[] MonthNames =
        {
            "jan", "january", "feb", "february", "mar", "march",
            "apr", "april", "may", "jun", "june", "jul", "july",
            "aug", "august", "sep", "sept", "september", "oct",
            "october", "nov", "november", "dec", "december"
        };

        /// <summary>True when Excel would re-type this choice if it
        /// travelled inside an inline validation source (number,
        /// percent, date, time, boolean, error, formula-shaped or
        /// apostrophe-prefixed text), losing the exact spelling.
        /// Plain text ("Cash", "A1", "12.5kg") stays inline.</summary>
        private static bool IsTypedLookingChoice(string choice)
        {
            if (string.IsNullOrEmpty(choice)) return false;
            // Excel trims inline items; padded text is not exact.
            if (choice != choice.Trim()) return true;
            char first = choice[0];
            if (first == '+' || first == '-' || first == '@' ||
                first == '=' || first == '\'')
                return true;
            if (string.Equals(choice, "TRUE",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(choice, "FALSE",
                    StringComparison.OrdinalIgnoreCase))
                return true;
            foreach (string error in ExcelErrorLiterals)
                if (string.Equals(choice, error,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            // Normalise Dari/Arabic/fullwidth digits so a choice
            // like ۰۰۱ is recognised in a fa locale too.
            var sb = new StringBuilder(choice.Length);
            foreach (char c in choice)
            {
                if (c >= '۰' && c <= '۹') sb.Append((char)('0' + c - '۰'));
                else if (c >= '٠' && c <= '٩') sb.Append((char)('0' + c - '٠'));
                else if (c >= '０' && c <= '９') sb.Append((char)('0' + c - '０'));
                else sb.Append(c);
            }
            string t = sb.ToString();
            string core = t;
            if (core.EndsWith("%", StringComparison.Ordinal))
                core = core.Substring(0, core.Length - 1);
            if (core.Length > 1 && core[0] == '(' &&
                core[core.Length - 1] == ')')
                core = core.Substring(1, core.Length - 2);
            if (core.Length > 1 &&
                "$€£¥".IndexOf(core[0]) >= 0)
                core = core.Substring(1);
            if (core.Length > 1 &&
                "$€£¥".IndexOf(core[core.Length - 1]) >= 0)
                core = core.Substring(0, core.Length - 1);
            if (IsPlainNumber(core)) return true;
            // Date/fraction shapes: 7/23, 1-2, 2024-01-01,
            // 1403/07/15, 1 1/2. A dot is decimal (above), so
            // 1.2.3 stays text here.
            if (IsDigitSeparated(core, '/', '-') ||
                IsDigitSeparated(core, '-', '/'))
                return true;
            int space = core.IndexOf(' ');
            if (space > 0 && IsPlainNumber(core.Substring(0, space)) &&
                IsDigitSeparated(core.Substring(space + 1), '/', '-'))
                return true;
            // Time: 12:30, 12:30:45, 12:30 PM.
            string timeCore = core;
            if (timeCore.EndsWith(" AM", StringComparison.OrdinalIgnoreCase) ||
                timeCore.EndsWith(" PM", StringComparison.OrdinalIgnoreCase))
                timeCore = timeCore.Substring(0, timeCore.Length - 3);
            if (IsDigitSeparated(timeCore, ':', ':')) return true;
            // Month-name dates: JAN1, 1-Jan, Jan-1, 1 Jan 2024.
            string letters = new string(core
                .Where(char.IsLetter).ToArray()).ToLowerInvariant();
            bool hasDigit = core.Any(c => c >= '0' && c <= '9');
            if (hasDigit && letters.Length >= 3 &&
                MonthNames.Contains(letters) &&
                core.All(c => char.IsLetterOrDigit(c) ||
                              c == ' ' || c == '-' || c == '.'))
                return true;
            return false;
        }

        private static bool IsPlainNumber(string t)
        {
            if (t.Length == 0) return false;
            int i = 0;
            bool digits = false, dot = false;
            for (; i < t.Length; i++)
            {
                char c = t[i];
                if (c >= '0' && c <= '9') { digits = true; continue; }
                if (c == '.' && !dot) { dot = true; continue; }
                break;
            }
            if (!digits) return false;
            if (i == t.Length) return true;
            if (t[i] != 'e' && t[i] != 'E') return false;
            i++;
            if (i < t.Length && (t[i] == '+' || t[i] == '-')) i++;
            bool expDigits = false;
            for (; i < t.Length; i++)
            {
                if (t[i] < '0' || t[i] > '9') return false;
                expDigits = true;
            }
            return expDigits;
        }

        // digits sep digits (sep2 digits)? and nothing else.
        private static bool IsDigitSeparated(string t, char sep, char sep2)
        {
            int parts = 0, digits = 0;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (c >= '0' && c <= '9') { digits++; continue; }
                if ((c == sep || c == sep2) && digits > 0 && parts < 2)
                { parts++; digits = 0; continue; }
                return false;
            }
            return parts >= 1 && digits > 0;
        }

        private static List<ListColumn> CollectListColumns(DatabaseSpec spec)
        {
            var columns = new List<ListColumn>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var columnsBySignature =
                new Dictionary<string, ListColumn>(StringComparer.Ordinal);
            var usedHeaders =
                new HashSet<string>(StringComparer.Ordinal);
            foreach (var entity in spec.Entities)
                foreach (var field in entity.Fields)
                {
                    if (field.Type != "choice" || field.Choices == null) continue;
                    // Inline length arithmetically: joining up to 500
                    // choices per field just to measure it allocated the
                    // whole validation source on every compile.
                    int inlineLength = Math.Max(0, field.Choices.Count - 1);
                    bool unsafeInline = false;
                    foreach (string choice in field.Choices)
                    {
                        inlineLength += (choice ?? "").Length;
                        if (!unsafeInline && choice != null &&
                            (choice.IndexOfAny(InlineUnsafeChars) >= 0 ||
                             IsTypedLookingChoice(choice)))
                            unsafeInline = true;
                        if (inlineLength > 200) break; // already sheet-bound
                    }
                    // Inline validation sources are comma-separated: a choice
                    // containing a comma/quote would silently split into two
                    // drop-down entries, so those lists go to the sheet too.
                    // Excel also parses each inline item itself, so a
                    // typed-looking choice ("001", "7/23", "TRUE",
                    // "10%", "1E5") is stored as number/date/boolean
                    // and the exact text is lost; on the lists sheet
                    // it lands as a text cell and stays verbatim.
                    bool needsSheet = field.ChoicesAreProvinces ||
                        inlineLength > 200 || unsafeInline;
                    if (!needsSheet) continue;
                    string key = entity.Key + "." + field.Key;
                    if (!seen.Add(key)) continue;
                    // Identical lists share ONE column: every template has
                    // several ولایت province fields, and one column per field
                    // made duplicate "ولایت" headers, which the table builder
                    // (unique headers) rejects before any write in Excel.
                    // Indexed by length-prefixed choice signature and by
                    // header set instead of rescanning columns per field.
                    string signature = string.Join("\u0001",
                        field.Choices.Select(c =>
                            (c ?? "").Length + ":" + (c ?? "")).ToArray());
                    ListColumn shared;
                    if (columnsBySignature.TryGetValue(signature, out shared))
                    {
                        if (!shared.Keys.Contains(key)) shared.Keys.Add(key);
                        continue;
                    }
                    // Folded: ولایت vs ولايت (Arabic ي) are the same
                    // visible header on the lists sheet.
                    string header = field.Label;
                    if (usedHeaders.Contains(
                            DatabaseSpecParser.FoldKey(header)))
                        header = field.Label + " (" + entity.Sheet + ")";
                    int n = 2;
                    string unique = header;
                    while (usedHeaders.Contains(
                               DatabaseSpecParser.FoldKey(unique)))
                        unique = header + " " + (n++);
                    usedHeaders.Add(DatabaseSpecParser.FoldKey(unique));
                    var column = new ListColumn
                    {
                        Header = unique,
                        Values = field.Choices
                    };
                    column.Keys.Add(key);
                    columns.Add(column);
                    columnsBySignature[signature] = column;
                }
            // The lists sheet is one create_data_table stage: enforce its
            // bounds here as a repair hint instead of dying in Excel.
            int rowCount = columns.Count == 0 ? 0 :
                columns.Max(c => c.Values.Count);
            if (columns.Count > 24 || rowCount > 50 ||
                (rowCount + 1) * columns.Count > 512)
                throw new ArgumentException(
                    "reference lists need " + columns.Count + " columns x " +
                    rowCount + " rows; one table stage allows at most 24 " +
                    "headers, 50 rows and 512 cells. Fix: shorten long " +
                    "choice lists (at most 50 choices) or use fewer of them.");
            return columns;
        }

        private static CompiledStage ListsStage(DatabaseSpec spec, string sheet, List<ListColumn> columns, int dataEnd, List<string> navSheets)
        {
            int rowCount = columns.Max(c => c.Values.Count);
            var headers = new JArray(columns.Select(c => (JToken)c.Header));
            var rows = new JArray();
            for (int r = 0; r < rowCount; r++)
            {
                var row = new JArray();
                foreach (var column in columns)
                    row.Add(r < column.Values.Count ? (JToken)column.Values[r] : JValue.CreateNull());
                rows.Add(row);
            }
            string title = spec.IsPersian ? "فهرست‌های مرجع" : "Reference lists";
            string lastCol = ColumnLetter(columns.Count);
            return new CompiledStage
            {
                Id = "db-lists",
                Description = spec.IsPersian ? "ساخت شیت فهرست‌های مرجع" : "Create reference lists sheet",
                Tool = "create_data_table",
                Args = TableArgs(sheet, title, headers, rows, DesignSystem.SheetDesign(spec,
                    "reference", title, columns.Select(c => new DbField
                        { Key = c.Keys[0], Label = c.Header, Type = "text" }).ToList(), dataEnd,
                    navSheets, sheet)),
                Checks = new JArray(
                    HeadingCheck(sheet, title, lastCol, rowCount),
                    TableCheck(sheet, headers, rowCount, lastCol)),
                RevealSheet = sheet,
                RevealAddress = "A1:" + lastCol + (HeaderRow + rowCount)
            };
        }

        // ---------- entity table ----------

        private static CompiledStage CreateTableStage(DatabaseSpec spec, DbEntity entity, int dataEnd, List<string> navSheets)
        {
            var headers = new JArray(entity.Fields.Select(f => (JToken)f.Label));
            var rows = new JArray();
            foreach (var sample in entity.Rows)
            {
                var row = new JArray();
                for (int c = 0; c < entity.Fields.Count; c++)
                    row.Add(CellValue(spec, entity, entity.Fields[c], sample, DataStartRow + rows.Count, dataEnd));
                rows.Add(row);
            }
            int tableRows = Math.Max(1, rows.Count);
            string lastCol = ColumnLetter(entity.Fields.Count);
            var checks = new JArray(
                HeadingCheck(entity.Sheet, entity.Title, lastCol, tableRows),
                TableCheck(entity.Sheet, headers, tableRows, lastCol),
                new JObject
                {
                    ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                    ["address"] = "A" + HeaderRow + ":" + lastCol + (HeaderRow + tableRows)
                });

            // Exact formula checks for the first sample row where code can compute the value.
            if (entity.Rows.Count > 0)
                for (int c = 0; c < entity.Fields.Count && checks.Count < 12; c++)
                {
                    var field = entity.Fields[c];
                    // Formula fields and numeric autoFrom pulls both land as
                    // real Excel formulas; both get exact postconditions.
                    if (field.IsAggregate) continue; // checked in AggregateStages
                    if (field.Type != "formula" &&
                        !(field.AutoFromEntity != null && field.IsNumeric)) continue;
                    double expected;
                    if (TryEvaluateFormula(spec, entity, field, entity.Rows[0], out expected))
                        checks.Add(new JObject
                        {
                            ["kind"] = "formula", ["sheet"] = entity.Sheet,
                            ["address"] = ColumnLetter(c + 1) + DataStartRow,
                            ["formula"] = FormulaFor(spec, entity, field, DataStartRow, dataEnd),
                            ["value"] = expected
                        });
                }

            return new CompiledStage
            {
                Id = "db-create-" + entity.Key,
                Description = (spec.IsPersian ? "ساخت جدول «" : "Create table \"") + entity.Sheet +
                              (spec.IsPersian ? "»" : "\""),
                Tool = "create_data_table",
                Args = TableArgs(entity.Sheet, entity.Title, headers, rows,
                    DesignSystem.SheetDesign(spec, "data", entity.Title, entity.Fields, dataEnd,
                        navSheets, entity.Sheet)),
                Checks = checks,
                RevealSheet = entity.Sheet,
                RevealAddress = "A1:" + lastCol + (HeaderRow + tableRows)
            };
        }

        private static JToken CellValue(DatabaseSpec spec, DbEntity entity, DbField field,
            JObject sample, int row, int dataEnd)
        {
            if (field.IsAggregate)
                return JValue.CreateNull(); // formula inserted by AggregateStages
            if (field.IsComputed)
            {
                var cell = new JObject { ["formula"] = FormulaFor(spec, entity, field, row, dataEnd) };
                string format = NumberFormatFor(spec, entity, field);
                // "@" on a formula cell can store the formula as
                // inert text and the table builder refuses it: an
                // autoFrom text pull wore it and a legal spec died
                // at compile/apply. A formula's text result stays
                // text under General, so omit "@" here.
                if (format != null && format != AfghanReference.TextFormat)
                    cell["numberFormat"] = format;
                return cell;
            }
            var value = sample[field.Key];
            if (value == null || value.Type == JTokenType.Null) return JValue.CreateNull();
            if (field.Type == "date")
                return new JObject { ["date"] = value.ToString(), ["numberFormat"] = AfghanReference.DateFormat };
            if (field.Type == "jalali-date")
            {
                // Canonical yyyy/mm/dd text: unpadded or Persian-digit
                // samples ("1403/7/5", "۱۴۰۳/۰۷/۱۵") otherwise sort wrong
                // and display inconsistently next to typed rows.
                int y, m, d;
                if (JalaliCalendar.TryParse(value.ToString(), out y, out m, out d))
                    return new JValue(JalaliCalendar.Format(y, m, d));
            }
            if (field.Type == "money" || field.Type == "number")
                return value.DeepClone();
            return new JValue(value.ToString());
        }

        /// <summary>The one place Excel formulas are generated. Model never writes references.</summary>
        public static string FormulaFor(DatabaseSpec spec, DbEntity entity, DbField field, int row, int dataEnd)
        {
            if (field.Type == "id")
                return FormulaCatalog.SequenceId(HeaderRow);

            if (field.AutoFromEntity != null)
            {
                var target = spec.Entity(field.AutoFromEntity);
                var lookupField = entity.Fields.FirstOrDefault(f =>
                        f.Type == "lookup" && f.LookupEntity == target.Key &&
                        f.LookupField == field.AutoFromMatchField)
                    ?? entity.Fields.First(f => f.Type == "lookup" &&
                        f.LookupEntity == target.Key);
                string matchColumn = ColumnLetter(entity.FieldIndex(lookupField.Key) + 1);
                string targetMatch = ColumnLetter(target.FieldIndex(field.AutoFromMatchField) + 1);
                string targetValue = ColumnLetter(target.FieldIndex(field.AutoFromValueField) + 1);
                if (field.AutoFromAlsoMatchField != null &&
                    field.AutoFromAlsoSelfField != null &&
                    field.AutoFromAlso2MatchField != null &&
                    field.AutoFromAlso2SelfField != null)
                {
                    return FormulaCatalog.LookupValueComposite3(
                        "$" + matchColumn + row,
                        "$" + ColumnLetter(entity.FieldIndex(
                            field.AutoFromAlsoSelfField) + 1) + row,
                        "$" + ColumnLetter(entity.FieldIndex(
                            field.AutoFromAlso2SelfField) + 1) + row,
                        target.Sheet, targetMatch,
                        ColumnLetter(target.FieldIndex(
                            field.AutoFromAlsoMatchField) + 1),
                        ColumnLetter(target.FieldIndex(
                            field.AutoFromAlso2MatchField) + 1),
                        targetValue, DataStartRow, dataEnd,
                        IsJalaliField(spec, target.Field(
                            field.AutoFromMatchField)),
                        IsJalaliField(spec, target.Field(
                            field.AutoFromAlsoMatchField)) ||
                        IsJalaliField(spec, entity.Field(
                            field.AutoFromAlsoSelfField)),
                        IsJalaliField(spec, target.Field(
                            field.AutoFromAlso2MatchField)) ||
                        IsJalaliField(spec, entity.Field(
                            field.AutoFromAlso2SelfField)));
                }
                if (field.AutoFromAlsoMatchField != null &&
                    field.AutoFromAlsoSelfField != null)
                {
                    string alsoColumn = ColumnLetter(
                        entity.FieldIndex(field.AutoFromAlsoSelfField) + 1);
                    string targetAlso = ColumnLetter(
                        target.FieldIndex(field.AutoFromAlsoMatchField) + 1);
                    // Jalali dimension typed in Persian digits must
                    // match the ASCII catalogue row (aggregate/
                    // summary/unique paths already canonicalise;
                    // the live نرخ فعلی pull compared raw text).
                    return FormulaCatalog.LookupValueComposite(
                        "$" + matchColumn + row, "$" + alsoColumn + row,
                        target.Sheet, targetMatch, targetAlso,
                        targetValue, DataStartRow, dataEnd,
                        IsJalaliField(spec, target.Field(
                            field.AutoFromMatchField)),
                        IsJalaliField(spec, target.Field(
                            field.AutoFromAlsoMatchField)) ||
                        IsJalaliField(spec, entity.Field(
                            field.AutoFromAlsoSelfField)));
                }
                return FormulaCatalog.LookupValue("$" + matchColumn + row, target.Sheet,
                    targetMatch, targetValue, DataStartRow, dataEnd,
                    IsJalaliField(spec, target.Field(
                        field.AutoFromMatchField)));
            }

            if (field.IsAggregate)
                return AggregateFormula(spec, entity, field, row, dataEnd);

            // formula field: {fee}-{paid} -> guarded arithmetic on this row.
            // One manual placeholder scan (FormulaFor runs per sample row
            // per formula field; two Regex passes + Distinct/Select
            // allocations per call were the compile hot spot).
            var inputs = new List<string>();
            var inputKeys = new List<string>();
            var seenInputs = new HashSet<string>(StringComparer.Ordinal);
            string body = ReplacePlaceholders(field.Formula, key =>
            {
                int index = entity.FieldIndex(key);
                if (index < 0)
                    throw new ArgumentException(
                        "formula references unknown field {" + key +
                        "} in '" + entity.Key + "'.");
                string cell = "$" + ColumnLetter(index + 1) + row;
                if (seenInputs.Add(key)) { inputs.Add(cell); inputKeys.Add(key); }
                return cell;
            });
            // Computed money is stored rounded to its currency precision
            // (AFN whole, USD/mixed cents) so displayed lines add up to
            // the displayed total; see AccountingSemantics.MoneyDecimals.
            int? decimals = AccountingSemantics.MoneyDecimals(entity, field);
            if (decimals != null)
                body = "ROUND(" + body + "," + decimals.Value + ")";
            // Only required operands gate the COUNT guard: a blank
            // پرداخت‌شده on a full-credit sale is 0, so the balance must
            // still show (and SUM must count it). See RequiredFormulaKeys.
            var requiredKeys = RequiredFormulaKeys(entity, field);
            var requiredCells = new List<string>();
            for (int i = 0; i < inputKeys.Count; i++)
                if (requiredKeys.Contains(inputKeys[i]))
                    requiredCells.Add(inputs[i]);
            // Optional additive operands compile blank-as-zero
            // explicitly, so the formula itself carries the rule.
            for (int i = 0; i < inputKeys.Count; i++)
                if (!requiredKeys.Contains(inputKeys[i]))
                    body = body.Replace(inputs[i],
                        "IF(COUNT(" + inputs[i] + ")=0,0," + inputs[i] + ")");
            return FormulaCatalog.GuardedArithmetic(body, inputs, requiredCells);
        }

        // Additive operands that are genuinely optional when blank
        // (blank = 0): payments, discounts, deductions, movements…
        // Deliberately an allowlist, not "every +/- operand": a blank
        // meter_start or book_stock is an incomplete row, and treating
        // it as 0 would poison litres/variance and every total over
        // them. Unknown keys stay required (blank-until-complete).
        private static readonly HashSet<string> OptionalAdditiveTokens =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "paid", "payment", "payments", "cash", "discount",
                "advance", "stone", "making", "received", "sold",
                "deduction", "deductions", "tax", "pension",
                "allowance", "allowances", "overtime", "bonus",
                "points", "spent", "parts", "lodging", "food", "other"
            };

        /// <summary>
        /// Which placeholder keys must be present for a formula field to
        /// show a value. The first top-level additive term anchors the
        /// row (all its operands required, so capacity rows stay
        /// blank); a later term that is one bare placeholder is
        /// optional only when its key is a known optional additive
        /// (paid, discount, stone_weight…) and the field is a plain
        /// typed input — computed/snapshot/required fields and every
        /// multiplicative or division operand stay required, as does a
        /// key required by any other occurrence. If nothing would be
        /// required (e.g. "100-{paid}"), every key is required.
        /// TryEvaluateFormula mirrors this exactly.
        /// </summary>
        private static HashSet<string> RequiredFormulaKeys(DbEntity entity,
            DbField field)
        {
            var required = new HashSet<string>(StringComparer.Ordinal);
            if (field == null || string.IsNullOrEmpty(field.Formula))
                return required;
            List<string> terms = AdditiveTerms(field.Formula);
            for (int t = 0; t < terms.Count; t++)
            {
                List<string> keys = PlaceholderKeys(terms[t]);
                if (keys.Count == 0) continue;
                if (t > 0 && keys.Count == 1 && IsBarePlaceholderTerm(terms[t]) &&
                    IsOptionalAdditiveKey(entity, keys[0]))
                    continue; // optional: blank reads as 0
                foreach (string key in keys) required.Add(key);
            }
            if (required.Count == 0)
                foreach (string key in PlaceholderKeys(field.Formula))
                    required.Add(key);
            return required;
        }

        private static bool IsOptionalAdditiveKey(DbEntity entity, string key)
        {
            DbField dependency = entity == null ? null : entity.Field(key);
            // A computed/snapshot cell blank means its own inputs are
            // missing (book_stock, making_total…), never a typed 0;
            // an explicitly required field is the spec author's word.
            if (dependency != null && (dependency.IsComputed ||
                dependency.IsSnapshot || dependency.Required))
                return false;
            // Explicit optionalZero in the spec is the author's word:
            // false waits for the operand even for paid/discount
            // keys; true opts an unknown key into blank-as-zero.
            if (dependency != null && dependency.OptionalZeroSet)
                return dependency.OptionalZero;
            if (key == "stock_in" || key == "stock_out") return true;
            foreach (string token in key.Split('_'))
                if (OptionalAdditiveTokens.Contains(token)) return true;
            return false;
        }

        /// <summary>Top-level additive terms: split on binary +/-
        /// outside parentheses. Unary signs stay with their term.</summary>
        private static List<string> AdditiveTerms(string formula)
        {
            var terms = new List<string>();
            int depth = 0, start = 0;
            char prev = '\0'; // last non-space char
            for (int i = 0; i < formula.Length; i++)
            {
                char c = formula[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && (c == '+' || c == '-') &&
                         (prev == '}' || prev == ')' || char.IsDigit(prev)))
                {
                    terms.Add(formula.Substring(start, i - start));
                    start = i + 1;
                }
                if (!char.IsWhiteSpace(c)) prev = c;
            }
            terms.Add(formula.Substring(start));
            return terms;
        }

        /// <summary>True when a term is one placeholder with only
        /// unary signs/parentheses around it — no * or / scaling it.</summary>
        private static bool IsBarePlaceholderTerm(string term)
        {
            string s = term.Replace(" ", "").Replace("\t", "");
            while (s.Length > 1 &&
                   ((s[0] == '(' && s[s.Length - 1] == ')') ||
                    s[0] == '+' || s[0] == '-'))
                s = s[0] == '(' ? s.Substring(1, s.Length - 2) : s.Substring(1);
            return s.Length > 2 && s[0] == '{' && s[s.Length - 1] == '}' &&
                   PlaceholderKeys(s).Count == 1;
        }

        /// <summary>Distinct {placeholder} keys in first-use order,
        /// scanned manually: exactly the old Regex
        /// \{([a-z][a-z0-9_]*)\} language, no match objects.</summary>
        private static List<string> PlaceholderKeys(string formula)
        {
            var keys = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            ReplacePlaceholders(formula, key =>
            {
                if (seen.Add(key)) keys.Add(key);
                return key;
            });
            return keys;
        }

        /// <summary>Replace each {placeholder} with replace(key);
        /// non-placeholder braces pass through untouched, as Regex did.</summary>
        private static string ReplacePlaceholders(string formula,
            Func<string, string> replace)
        {
            if (string.IsNullOrEmpty(formula)) return formula;
            int brace = formula.IndexOf('{');
            if (brace < 0) return formula;
            var sb = new StringBuilder(formula.Length);
            int i = 0;
            while (i < formula.Length)
            {
                if (formula[i] == '{' && i + 2 < formula.Length &&
                    formula[i + 1] >= 'a' && formula[i + 1] <= 'z')
                {
                    int j = i + 2;
                    while (j < formula.Length &&
                           ((formula[j] >= 'a' && formula[j] <= 'z') ||
                            (formula[j] >= '0' && formula[j] <= '9') ||
                            formula[j] == '_'))
                        j++;
                    if (j < formula.Length && formula[j] == '}')
                    {
                        sb.Append(replace(formula.Substring(i + 1, j - i - 1)));
                        i = j + 1;
                        continue;
                    }
                }
                sb.Append(formula[i]);
                i++;
            }
            return sb.ToString();
        }

        private static bool IsJalaliField(DatabaseSpec spec, DbField f)
        {
            // Effective type: a text autoFrom pulling a jalali-date
            // value (or a lookup offering one) carries Jalali text
            // verbatim, digit script included.
            return f != null && spec != null &&
                   spec.EffectiveType(f) == "jalali-date";
        }

        /// <summary>Aggregate match condition. A jalali-date dimension
        /// stores the typed digit script verbatim (validation accepts
        /// Dari/Arabic/fullwidth), so raw equality missed every
        /// cross-script row and the total showed zero; canonicalise
        /// digits on BOTH sides (SUMPRODUCT form only: SUMIFS
        /// criteria cannot transform the range).</summary>
        private static string AggregateMatchCondition(
            string rangeExpr, string cell, bool jalali)
        {
            // Blank equals 0/FALSE: aggregate for key 0 included
            // movement rows with a blank key cell. Exclude blanks.
            return jalali
                ? "--((" + rangeExpr + "<>\"\")*(" +
                  CanonicalDigitsExpr(rangeExpr) + "=" +
                  CanonicalDigitsExpr(cell) + "))"
                : "--((" + rangeExpr + "<>\"\")*(" + rangeExpr +
                  "=" + cell + "))";
        }

        /// <summary>
        /// Derived stock formula: base +/- SUMIFS/COUNTIFS per movement
        /// term, matched on the self key, cancelled/returned movement rows
        /// excluded. Blank until the key (and base) are present; negative
        /// stock stays visible to expose errors (never MAX-hidden).
        /// </summary>
        private static string AggregateFormula(DatabaseSpec spec, DbEntity entity,
            DbField field, int row, int dataEnd)
        {
            string selfColumn = ColumnLetter(entity.FieldIndex(field.AggregateSelfMatchField) + 1);
            string selfCell = "$" + selfColumn + row;
            var body = new StringBuilder();
            string guard = selfCell + "=\"\"";
            // Composite terms (name+unit, +batch/year): a blank
            // also-self cell must blank the whole aggregate, like
            // the composite lookup pull. As a SUMIFS criteria a
            // blank reference reads as 0 in Excel and matched
            // blank/zero-unit movements, while the evaluator below
            // counted none — formula and mirror disagreed on the
            // stock of a row whose unit was not chosen yet.
            var guardedCells = new HashSet<string> { selfCell };
            foreach (var term in field.AggregateTerms)
            {
                var termTarget = spec.Entity(term.Entity);
                if (termTarget == null) continue;
                foreach (var pair in new[]
                {
                    new[] { term.AlsoMatchField, term.AlsoSelfField },
                    new[] { term.Also2MatchField, term.Also2SelfField }
                })
                {
                    if (pair[0] == null || pair[1] == null ||
                        termTarget.Field(pair[0]) == null ||
                        entity.Field(pair[1]) == null) continue;
                    string alsoCell = "$" + ColumnLetter(
                        entity.FieldIndex(pair[1]) + 1) + row;
                    if (guardedCells.Add(alsoCell))
                        guard += "," + alsoCell + "=\"\"";
                }
            }
            if (field.AggregateBaseField != null)
            {
                string baseCell = "$" + ColumnLetter(
                    entity.FieldIndex(field.AggregateBaseField) + 1) + row;
                var baseField = entity.Field(field.AggregateBaseField);
                if (baseField != null && baseField.OptionalZero)
                    // Blank موجودی اول دوره = starts at zero; guarding
                    // on it blanked the whole stock of a new item.
                    body.Append("IF(COUNT(" + baseCell + ")=0,0," +
                                baseCell + ")");
                else
                {
                    guard += ",COUNT(" + baseCell + ")=0";
                    body.Append(baseCell);
                }
            }
            else body.Append('0');
            foreach (var term in field.AggregateTerms)
            {
                var target = spec.Entity(term.Entity);
                // Second-dimension lock (unit/leave_type): honour
                // alsoMatchField/alsoSelfField as an extra match.
                if (term.AlsoMatchField != null &&
                    term.AlsoSelfField != null &&
                    (term.ExtraMatches == null ||
                     !term.ExtraMatches.Any(
                         x => x.Key == term.AlsoMatchField)))
                {
                    if (term.ExtraMatches == null)
                        term.ExtraMatches =
                            new List<KeyValuePair<string, string>>();
                    term.ExtraMatches.Add(
                        new KeyValuePair<string, string>(
                            term.AlsoMatchField, term.AlsoSelfField));
                }
                // Third dimension (leave year / batch): same lock.
                // The lane formula honoured also2* explicitly; the
                // ExtraMatches form must not drop it (the evaluator
                // already respects it, so formula and expected value
                // would disagree).
                if (term.Also2MatchField != null &&
                    term.Also2SelfField != null &&
                    (term.ExtraMatches == null ||
                     !term.ExtraMatches.Any(
                         x => x.Key == term.Also2MatchField)))
                {
                    if (term.ExtraMatches == null)
                        term.ExtraMatches =
                            new List<KeyValuePair<string, string>>();
                    term.ExtraMatches.Add(
                        new KeyValuePair<string, string>(
                            term.Also2MatchField, term.Also2SelfField));
                }
                var criteria = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>(
                        ColumnLetter(target.FieldIndex(term.MatchField) + 1), null)
                };
                // Self-register term (دفتر نقدی مانده): a running
                // balance sums only rows up to THIS row — absolute
                // start, relative end so fill-down expands it. Summing
                // the whole account repeated the final balance on
                // every row.
                bool selfTerm = string.Equals(target.Key, entity.Key,
                    StringComparison.OrdinalIgnoreCase);
                Func<string, string> range = column => selfTerm
                    ? SheetRef(target.Sheet) + "!$" + column + "$" +
                      DataStartRow + ":$" + column + row
                    : FormulaCatalog.Range(target.Sheet, column,
                        DataStartRow, dataEnd);
                // Match criteria is a cell reference, not a literal: build
                // the SUMIFS manually instead of FormulaCatalog quoting.
                var args = new StringBuilder();
                // Exact-text criteria: a جنس name containing * or ? must
                // not wildcard-match other items' movements (stock would
                // silently include them; see FormulaCatalog).
                args.Append(range(criteria[0].Key)).Append(',')
                    .Append(FormulaCatalog.ExactSumIfsCriteria(selfCell));
                // Extra matches (leave year+type, warehouse unit):
                // same exact SUMIFS criteria ("=" prefix: a key like
                // ">30" is a literal, not a comparison), same blank guard — a
                // blank year/unit must blank the balance, not match
                // every blank-year movement row.
                var extraCells = new List<string>();
                if (term.ExtraMatches != null)
                    foreach (var extra in term.ExtraMatches)
                    {
                        string extraCell = "$" + ColumnLetter(
                            entity.FieldIndex(extra.Value) + 1) + row;
                        extraCells.Add(extraCell);
                        if (!guard.Contains(extraCell + "=\"\""))
                            guard += "," + extraCell + "=\"\"";
                        args.Append(',').Append(range(
                                ColumnLetter(target.FieldIndex(extra.Key) + 1)))
                            .Append(',').Append(
                                FormulaCatalog.ExactSumIfsCriteria(extraCell));
                    }
                var exclusionPairs = ResolveExclusions(spec, target, term);
                foreach (var pair in exclusionPairs)
                    foreach (string value in pair.Value)
                        args.Append(',').Append(range(ColumnLetter(target.FieldIndex(pair.Key) + 1)))
                            .Append(",\"<>").Append(value.Replace("\"", "\"\"")
                                .Replace("~", "~~").Replace("*", "~*").Replace("?", "~?"))
                            .Append("\"");
                string matchRange = range(criteria[0].Key);
                // A جنس/مشتری name typed longer than 255 characters
                // makes SUMIFS/COUNTIFS return #VALUE! for the whole
                // stock column (criteria-string limit), so long keys
                // take a SUMPRODUCT equality term instead: "=" is
                // wildcard-free, type-sensitive like the expected-value
                // evaluator, and has no length limit. Exclusions keep
                // the same "<>لغو" meaning (blank status still counts
                // as not-cancelled); the comma form ignores text in
                // the value range exactly as SUMIFS does.
                // IFERROR per factor: one error cell in the movement
                // match/status column poisoned the whole long-key
                // SUMPRODUCT stock term; SUMIFS simply does not
                // match that row. The value range stays unwrapped
                // so a matching row's error still surfaces.
                bool forceProduct = IsJalaliField(spec,
                        target.Field(term.MatchField)) ||
                    IsJalaliField(spec, entity.Field(
                        field.AggregateSelfMatchField));
                var factors = new StringBuilder("(IFERROR(" +
                    AggregateMatchCondition(matchRange, selfCell,
                        forceProduct) + ",0))");
                if (term.ExtraMatches != null)
                    for (int x = 0; x < term.ExtraMatches.Count; x++)
                    {
                        bool extraJalali = IsJalaliField(spec,
                                target.Field(term.ExtraMatches[x].Key)) ||
                            IsJalaliField(spec, entity.Field(
                                term.ExtraMatches[x].Value));
                        forceProduct = forceProduct || extraJalali;
                        factors.Append("*(IFERROR(").Append(
                                AggregateMatchCondition(
                                    range(ColumnLetter(target.FieldIndex(
                                        term.ExtraMatches[x].Key) + 1)),
                                    extraCells[x], extraJalali))
                            .Append(",0))");
                    }
                bool typedExclusion = false;
                foreach (var pair in exclusionPairs)
                    foreach (string value in pair.Value)
                    {
                        bool excludeJalali = IsJalaliField(spec,
                            target.Field(pair.Key));
                        if (excludeJalali) forceProduct = true;
                        string trimmedValue = (value ?? "").Trim();
                        if (CriteriaLooksTyped(value) ||
                            (trimmedValue.Length > 0 &&
                             (trimmedValue[0] == '>' ||
                              trimmedValue[0] == '<' ||
                              trimmedValue[0] == '=')))
                            typedExclusion = true;
                        string excludeRange = range(ColumnLetter(
                            target.FieldIndex(pair.Key) + 1));
                        factors.Append("*(IFERROR((").Append(
                                excludeJalali
                                    ? CanonicalDigitsExpr(excludeRange)
                                    : excludeRange)
                            .Append("<>").Append(FormulaCatalog.TextLiteral(value))
                            .Append("),0))");
                    }
                // "--" is load-bearing: a lone boolean array passed to
                // SUMPRODUCT is treated as zeroes, not 1/0.
                // IF form, not comma form: an error in a
                // non-matching movement row must not poison stock
                // (0*error), a matching row's error still surfaces.
                string longTerm = term.ValueField != null
                    ? "SUMPRODUCT(IF(--" + factors + "," +
                      range(ColumnLetter(
                          target.FieldIndex(term.ValueField) + 1)) +
                      ",0))"
                    : "SUMPRODUCT(--" + factors + ")";
                string termFormula = term.ValueField != null
                    ? "SUMIFS(" + range(ColumnLetter(target.FieldIndex(term.ValueField) + 1)) + "," + args + ")"
                    : "COUNTIFS(" + args + ")";
                // A compile-time excluded value whose escaped
                // "<>..." criteria exceeds 255 (weak models send
                // excludeValues uncapped, unlike 80-char choices)
                // breaks SUMIFS for EVERY key, so that term is
                // SUMPRODUCT-only; otherwise branch on the key's
                // escaped criteria length, not its raw length.
                bool exclusionTooLong = typedExclusion ||
                    exclusionPairs
                    .SelectMany(pair => pair.Value)
                    .Any(v => FormulaCatalog.ExcludedValueTooLong(v));
                body.Append(term.Sign < 0 ? "-" : "+");
                if (forceProduct || exclusionTooLong)
                    body.Append(longTerm);
                else
                {
                    // Numeric/date/bool-looking TEXT keys also take
                    // the twin: *IF(S) criteria "=001" matches text
                    // "1" and numeric 1 too (type-loose), merging
                    // distinct codes/phones.
                    string longCondition = "OR(" +
                        FormulaCatalog.ExactTwinCondition(selfCell) +
                        ")";
                    foreach (string extraCell in extraCells)
                        longCondition = "OR(" + longCondition + "," +
                            FormulaCatalog.ExactTwinCondition(
                                extraCell) + ")";
                    body.Append("IF(").Append(longCondition)
                        .Append(',').Append(longTerm).Append(',')
                        .Append(termFormula).Append(')');
                }
            }
            int? decimals = AccountingSemantics.MoneyDecimals(entity, field);
            string core = decimals == null ? body.ToString()
                : "ROUND(" + body + "," + decimals.Value + ")";
            return "=IF(OR(" + guard + "),\"\",IFERROR(" + core + ",\"\"))";
        }


        /// <summary>Aggregate-term exclusions, deriving whichever half a
        /// weak model omitted: excludeField without values takes that
        /// field's cancelled choices; values without a field take the
        /// entity's status field; neither takes the status field + values.
        /// (Previously either omission silently counted لغو rows in stock.)
        /// EVERY status field excludes, as in totals/summary: a second
        /// record_status حذف‌شده still deducted stock while totals
        /// excluded the same row.</summary>
        private static List<KeyValuePair<string, string[]>>
            ResolveExclusions(DatabaseSpec spec, DbEntity target,
                AggregateTerm term)
        {
            var pairs = new List<KeyValuePair<string, string[]>>();
            string excludeField = term.ExcludeField;
            string[] excluded = term.ExcludeValues;
            if (excludeField != null)
            {
                // Union, never replace: naming excludeField with a
                // partial/wrong value list suppressed the field's own
                // cancelled choices, so لغو deducted stock while
                // money totals excluded the same row.
                var union = new List<string>(
                    excluded ?? new string[0]);
                foreach (string v in AccountingSemantics
                             .ExcludedValuesFor(target.Field(excludeField)))
                    if (!union.Any(u => string.Equals(u, v,
                            StringComparison.OrdinalIgnoreCase)))
                        union.Add(v);
                excluded = union.ToArray();
            }
            if (excludeField == null && excluded != null &&
                excluded.Length > 0)
            {
                string[] statusValues;
                var status = AccountingSemantics.ExcludedStatusField(
                    target, out statusValues);
                if (status != null) excludeField = status.Key;
            }
            if (excludeField != null && excluded != null && excluded.Length > 0)
            {
                // Excel criteria compare codepoints: an explicit
                // لغو‌شده (ZWNJ) never excludes a لغو شده (space) cell.
                // Map each value to the field's own choice spelling
                // when a folded match exists.
                var choiceField = target.Field(excludeField);
                if (choiceField != null && choiceField.Choices != null)
                    excluded = excluded.Select(v => choiceField.Choices
                        .FirstOrDefault(c =>
                            DatabaseSpecParser.FoldKey(c) ==
                            DatabaseSpecParser.FoldKey(v)) ?? v).ToArray();
                pairs.Add(new KeyValuePair<string, string[]>(
                    excludeField, excluded));
            }
            foreach (var pair in AccountingSemantics.ExcludedStatusFields(target))
                if (!string.Equals(pair.Key.Key, excludeField,
                        StringComparison.OrdinalIgnoreCase) &&
                    pair.Value != null && pair.Value.Length > 0)
                    pairs.Add(new KeyValuePair<string, string[]>(
                        pair.Key.Key, pair.Value));
            // Jalali exclude literals canonicalise once here so the
            // formula and the evaluator mirror agree (fa-digit /
            // unpadded / dash forms never equalled stored dates).
            for (int i = 0; i < pairs.Count; i++)
            {
                if (!IsJalaliField(spec, target.Field(pairs[i].Key)))
                    continue;
                pairs[i] = new KeyValuePair<string, string[]>(
                    pairs[i].Key,
                    pairs[i].Value.Select(v =>
                    {
                        int y, m, d;
                        return JalaliCalendar.TryParse(
                                (v ?? "").Trim(), out y, out m, out d)
                            ? JalaliCalendar.Format(y, m, d) : v;
                    }).ToArray());
            }
            return pairs;
        }

        private static IEnumerable<CompiledStage> AggregateStages(
            DatabaseSpec spec, List<DbEntity> ordered, int dataEnd)
        {
            // Seeds batch per entity into insert_formula cells
            // stages (checks: no_errors + exact formula/value per
            // field, so chunk 6); contiguous aggregate columns
            // fill in ONE range.fill_down like FillDownStages.
            // Per-field seed+fill pairs were 2 stages per derived
            // stock column.
            foreach (var entity in ordered)
            {
                var aggregates = entity.Fields
                    .Select((f, i) => new { Field = f, Index = i })
                    .Where(x => x.Field.IsAggregate).ToList();
                if (aggregates.Count == 0) continue;
                for (int chunk = 0; chunk < aggregates.Count;
                     chunk += 6)
                {
                    int chunkLast = Math.Min(aggregates.Count - 1,
                        chunk + 5);
                    var cells = new JArray();
                    var checks = new JArray();
                    for (int k = chunk; k <= chunkLast; k++)
                    {
                        var field = aggregates[k].Field;
                        string cell = ColumnLetter(
                            aggregates[k].Index + 1) + DataStartRow;
                        string formula = FormulaFor(spec, entity,
                            field, DataStartRow, dataEnd);
                        cells.Add(new JObject
                        {
                            ["address"] = cell,
                            ["field"] = field.Key,
                            ["formula"] = formula
                        });
                        checks.Add(new JObject
                        {
                            ["kind"] = "no_errors",
                            ["sheet"] = entity.Sheet,
                            ["address"] = cell
                        });
                        double expected;
                        if (entity.Rows.Count > 0 &&
                            TryEvaluateFormula(spec, entity, field,
                                entity.Rows[0], out expected))
                            checks.Add(new JObject
                            {
                                ["kind"] = "formula",
                                ["sheet"] = entity.Sheet,
                                ["address"] = cell,
                                ["formula"] = formula,
                                ["value"] = expected
                            });
                    }
                    string labels = string.Join(", ",
                        aggregates.Skip(chunk)
                            .Take(chunkLast - chunk + 1)
                            .Select(x => x.Field.Label).ToArray());
                    yield return new CompiledStage
                    {
                        Id = "db-aggregate-" + entity.Key + "-" +
                            aggregates[chunk].Field.Key,
                        Description = spec.IsPersian
                            ? "موجودی محاسبه‌شده ستون «" + labels +
                              "» در «" + entity.Sheet + "»"
                            : "Derived stock formula for \"" + labels +
                              "\" in \"" + entity.Sheet + "\"",
                        Tool = "insert_formula",
                        Args = new JObject
                        {
                            ["sheet"] = entity.Sheet,
                            ["address"] = ColumnLetter(
                                aggregates[chunk].Index + 1) +
                                DataStartRow,
                            ["cells"] = cells
                        },
                        Checks = checks,
                        RevealSheet = entity.Sheet,
                        RevealAddress = ColumnLetter(
                            aggregates[chunk].Index + 1) + DataStartRow
                    };
                }
                int rows = Math.Max(1, dataEnd - DataStartRow + 1);
                int chunkCols = Math.Max(1,
                    Math.Min(12, 10000 / rows));
                for (int chunk = 0; chunk < aggregates.Count;
                     chunk += chunkCols)
                {
                    int chunkLast = Math.Min(aggregates.Count - 1,
                        chunk + chunkCols - 1);
                    var items = new JArray();
                    for (int k = chunk; k <= chunkLast;)
                    {
                        int runLast = k;
                        while (runLast + 1 <= chunkLast &&
                               aggregates[runLast + 1].Index ==
                                   aggregates[runLast].Index + 1)
                            runLast++;
                        items.Add(new JObject
                        {
                            ["address"] = ColumnLetter(
                                    aggregates[k].Index + 1) +
                                DataStartRow + ":" + ColumnLetter(
                                    aggregates[runLast].Index + 1) +
                                dataEnd
                        });
                        k = runLast + 1;
                    }
                    var checks = new JArray();
                    for (int k = chunk; k <= chunkLast; k++)
                    {
                        string column = ColumnLetter(
                            aggregates[k].Index + 1);
                        checks.Add(new JObject
                        {
                            ["kind"] = "no_errors",
                            ["sheet"] = entity.Sheet,
                            ["address"] = column + DataStartRow +
                                ":" + column +
                                Math.Min(dataEnd, DataStartRow +
                                    Math.Max(1,
                                        entity.Rows.Count) - 1)
                        });
                    }
                    string labels = string.Join(", ",
                        aggregates.Skip(chunk)
                            .Take(chunkLast - chunk + 1)
                            .Select(x => x.Field.Label).ToArray());
                    string firstAddress =
                        (string)items[0]["address"];
                    yield return new CompiledStage
                    {
                        Id = "db-aggregate-fill-" + entity.Key +
                            "-" + aggregates[chunk].Field.Key,
                        Description = spec.IsPersian
                            ? "فرمول خودکار ستون «" + labels + "»"
                            : "Auto formula for \"" + labels + "\"",
                        Tool = "execute_office_capability",
                        Args = new JObject
                        {
                            ["capability"] = "range.fill_down",
                            ["args"] = new JObject
                            {
                                ["sheet"] = entity.Sheet,
                                ["address"] = firstAddress,
                                ["items"] = items
                            }
                        },
                        Checks = checks,
                        RevealSheet = entity.Sheet,
                        RevealAddress = firstAddress
                    };
                }
            }
        }

        /// <summary>Excel key equality for MATCH/SUMIFS: text compares
        /// case-insensitively, numeric keys by value (1 matches 1.0).
        /// The ordinal string compare used before made expected values
        /// diverge from Excel for e.g. "ABC" vs "abc" item names.</summary>
        /// <summary>Missing/null/whitespace key token: the formula
        /// guard (cell="") blanks on it, so the mirror does too.
        /// Numeric 0 is a real key value, never blank.</summary>
        private static bool IsBlankKey(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return true;
            return token.Type == JTokenType.String &&
                   string.IsNullOrWhiteSpace((string)token);
        }

        private static bool KeyEquals(JToken a, JToken b)
        {
            if (a == null || b == null) return false;
            bool aNum = a.Type == JTokenType.Integer || a.Type == JTokenType.Float;
            bool bNum = b.Type == JTokenType.Integer || b.Type == JTokenType.Float;
            if (aNum && bNum)
                return Convert.ToDouble(a, CultureInfo.InvariantCulture) ==
                       Convert.ToDouble(b, CultureInfo.InvariantCulture);
            // MATCH is type-sensitive: numeric 123 never matches text
            // "123" (and vice versa), so the evaluator must not either,
            // or expected values claim a pull Excel leaves blank.
            if (aNum != bNum) return false;
            if (a.Type == JTokenType.Boolean ||
                b.Type == JTokenType.Boolean)
                return a.Type == b.Type && (bool)a == (bool)b;
            return string.Equals(a.ToString(), b.ToString(),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Computes a formula field's expected sample value for postconditions.
        /// Resolves chains recursively ({balance}={total}-{paid} where total
        /// is itself a formula) and autoFrom pulls (matched through the
        /// entity's lookup field against the target's sample rows), so chained
        /// money columns get exact formula/value postconditions instead of
        /// none. Returns false when a required input is missing or the result
        /// is non-finite (Excel shows blank via the COUNT/IFERROR guards;
        /// optional additive operands such as blank paid evaluate as 0).
        /// </summary>
        public static bool TryEvaluateFormula(DatabaseSpec spec, DbEntity entity, DbField field,
            JObject sample, out double result)
        {
            return TryEvaluate(spec, entity, field, sample,
                new HashSet<string>(StringComparer.Ordinal), out result);
        }

        private static bool TryEvaluate(DatabaseSpec spec, DbEntity entity, DbField field,
            JObject sample, HashSet<string> visiting, out double result)
        {
            result = 0;
            if (field == null || sample == null) return false;
            string visitKey = entity.Key + "." + field.Key;
            if (!visiting.Add(visitKey)) return false; // cycle: validator rejects; never loop
            try
            {
                if (field.SnapshotFromEntity != null)
                {
                    // نرخ ثابت هر فروش: the stored row value wins; only a
                    // sample row that omitted it defaults to the current
                    // catalogue price (Normalize normally fills it first).
                    var stored = sample[field.Key];
                    if (stored != null && (stored.Type == JTokenType.Integer ||
                                           stored.Type == JTokenType.Float))
                    {
                        result = Convert.ToDouble(stored, CultureInfo.InvariantCulture);
                        return !double.IsNaN(result) && !double.IsInfinity(result);
                    }
                    var target = spec.Entity(field.SnapshotFromEntity);
                    if (target == null) return false;
                    var lookupField = entity.Fields.FirstOrDefault(
                            f => f.Type == "lookup" && f.LookupEntity == target.Key &&
                                 f.LookupField == field.SnapshotFromMatchField)
                        ?? entity.Fields.FirstOrDefault(
                            f => f.Type == "lookup" && f.LookupEntity == target.Key);
                    var keyToken = lookupField == null ? null : sample[lookupField.Key];
                    if (keyToken == null) return false;
                    foreach (var targetRow in target.Rows)
                    {
                        if (!KeyEquals(targetRow[field.SnapshotFromMatchField], keyToken))
                            continue;
                        if (field.SnapshotAlsoMatchField != null &&
                            field.SnapshotAlsoSelfField != null &&
                            !KeyEquals(targetRow[field.SnapshotAlsoMatchField],
                                sample[field.SnapshotAlsoSelfField]))
                            continue;
                        if (field.SnapshotAlso2MatchField != null &&
                            field.SnapshotAlso2SelfField != null &&
                            !KeyEquals(targetRow[field.SnapshotAlso2MatchField],
                                sample[field.SnapshotAlso2SelfField]))
                            continue;
                        var value = targetRow[field.SnapshotFromValueField];
                        if (value == null || (value.Type != JTokenType.Integer &&
                                               value.Type != JTokenType.Float)) return false;
                        result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        return !double.IsNaN(result) && !double.IsInfinity(result);
                    }
                    return false;
                }
                if (field.AutoFromEntity != null)
                {
                    var target = spec.Entity(field.AutoFromEntity);
                    var lookupField = entity.Fields.FirstOrDefault(
                            f => f.Type == "lookup" && f.LookupEntity == target.Key &&
                                 f.LookupField == field.AutoFromMatchField)
                        ?? entity.Fields.FirstOrDefault(
                            f => f.Type == "lookup" && f.LookupEntity == target.Key);
                    var keyToken = lookupField == null ? null : sample[lookupField.Key];
                    if (keyToken == null) return false;
                    foreach (var targetRow in target.Rows)
                    {
                        var match = targetRow[field.AutoFromMatchField];
                        if (!KeyEquals(match, keyToken)) continue;
                        if (field.AutoFromAlsoMatchField != null &&
                            field.AutoFromAlsoSelfField != null &&
                            !KeyEquals(targetRow[field.AutoFromAlsoMatchField],
                                sample[field.AutoFromAlsoSelfField]))
                            continue;
                        if (field.AutoFromAlso2MatchField != null &&
                            field.AutoFromAlso2SelfField != null &&
                            !KeyEquals(targetRow[field.AutoFromAlso2MatchField],
                                sample[field.AutoFromAlso2SelfField]))
                            continue;
                        var valueField = target.Field(field.AutoFromValueField);
                        if (valueField != null && valueField.IsComputed)
                            return TryEvaluate(spec, target, valueField, targetRow, visiting, out result);
                        var value = targetRow[field.AutoFromValueField];
                        if (value == null || (value.Type != JTokenType.Integer &&
                                               value.Type != JTokenType.Float)) return false;
                        result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        return !double.IsNaN(result) && !double.IsInfinity(result);
                    }
                    return false;
                }
                if (field.IsAggregate)
                {
                    var selfToken = ResolveFieldToken(spec, entity,
                        sample, field.AggregateSelfMatchField);
                    if (IsBlankKey(selfToken)) return false;
                    // Blank also/also2 self key blanks the aggregate
                    // in the formula guard; the mirror must not
                    // report the base alone as the expected value.
                    foreach (var term in field.AggregateTerms)
                    {
                        if (term.AlsoMatchField != null &&
                            term.AlsoSelfField != null &&
                            IsBlankKey(sample[term.AlsoSelfField]))
                            return false;
                        if (term.Also2MatchField != null &&
                            term.Also2SelfField != null &&
                            IsBlankKey(sample[term.Also2SelfField]))
                            return false;
                    }
                    double total = 0;
                    if (field.AggregateBaseField != null)
                    {
                        var baseToken = sample[field.AggregateBaseField];
                        var baseField = entity.Field(field.AggregateBaseField);
                        if (baseToken == null ||
                            (baseToken.Type != JTokenType.Integer &&
                             baseToken.Type != JTokenType.Float))
                        {
                            if (baseField == null || !baseField.OptionalZero)
                                return false;
                            total = 0;
                        }
                        else total = Convert.ToDouble(baseToken, CultureInfo.InvariantCulture);
                    }
                    foreach (var term in field.AggregateTerms)
                    {
                        var target = spec.Entity(term.Entity);
                        if (target == null) return false;
                        var exclusionPairs = ResolveExclusions(spec, target, term);
                        double termSum = 0;
                        // Self-register (دفتر نقدی): running balance —
                        // only rows up to the sample row itself, matching
                        // the expanding-range formula.
                        int rowLimit = target.Rows.Count;
                        if (string.Equals(target.Key, entity.Key,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            int selfIndex = target.Rows.FindIndex(
                                r => ReferenceEquals(r, sample));
                            if (selfIndex >= 0) rowLimit = selfIndex + 1;
                        }
                        foreach (var movement in target.Rows.Take(rowLimit))
                        {
                            var match = ResolveFieldToken(spec, target,
                                movement, term.MatchField);
                            if (!KeyEquals(match, selfToken)) continue;
                            bool extraMismatch = false;
                            if (term.AlsoMatchField != null &&
                                term.AlsoSelfField != null &&
                                !KeyEquals(ResolveFieldToken(spec, target,
                                        movement, term.AlsoMatchField),
                                    ResolveFieldToken(spec, entity,
                                        sample, term.AlsoSelfField)))
                                extraMismatch = true;
                            if (term.Also2MatchField != null &&
                                term.Also2SelfField != null &&
                                !KeyEquals(ResolveFieldToken(spec, target,
                                        movement, term.Also2MatchField),
                                    ResolveFieldToken(spec, entity,
                                        sample, term.Also2SelfField)))
                                extraMismatch = true;
                            if (term.ExtraMatches != null)
                                foreach (var extra in term.ExtraMatches)
                                {
                                    var extraSelf = ResolveFieldToken(
                                        spec, entity, sample, extra.Value);
                                    if (extraSelf == null ||
                                        !KeyEquals(ResolveFieldToken(spec,
                                                target, movement, extra.Key),
                                            extraSelf))
                                    { extraMismatch = true; break; }
                                }
                            if (extraMismatch) continue;
                            bool excludedRow = false;
                            foreach (var pair in exclusionPairs)
                            {
                                var statusToken = ResolveFieldToken(
                                    spec, target, movement, pair.Key);
                                string statusText = statusToken == null ||
                                    statusToken.Type == JTokenType.Null
                                    ? "" : statusToken.ToString().Trim();
                                if (pair.Value.Any(v =>
                                        string.Equals(statusText, v,
                                            StringComparison.OrdinalIgnoreCase)))
                                { excludedRow = true; break; }
                            }
                            if (excludedRow) continue;
                            if (term.ValueField == null) { termSum += 1; continue; }
                            var valueField = target.Field(term.ValueField);
                            double value;
                            if (valueField != null && (valueField.IsComputed || valueField.IsSnapshot))
                            {
                                if (!TryEvaluate(spec, target, valueField, movement,
                                        visiting, out value)) continue;
                            }
                            else
                            {
                                var token = movement[term.ValueField];
                                if (token == null ||
                                    (token.Type != JTokenType.Integer &&
                                     token.Type != JTokenType.Float)) continue;
                                value = Convert.ToDouble(token, CultureInfo.InvariantCulture);
                            }
                            termSum += value;
                        }
                        total += term.Sign * termSum;
                    }
                    result = AccountingSemantics.RoundMoney(entity, field, total);
                    return !double.IsNaN(result) && !double.IsInfinity(result);
                }
                if (field.Type != "formula" || string.IsNullOrWhiteSpace(field.Formula))
                    return false;
                bool missing = false;
                // Mirror the Excel COUNT guard exactly: only required
                // operands missing means blank; an optional additive
                // operand (blank پرداخت‌شده) evaluates as 0, or totals
                // postconditions would understate what Excel shows.
                var requiredKeys = RequiredFormulaKeys(entity, field);
                // Resolve each distinct placeholder once: a chained formula
                // repeating {b} many times must not re-evaluate b per
                // occurrence (exponential over chained fields).
                var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string key in PlaceholderKeys(field.Formula))
                {
                    var dependency = entity.Field(key);
                    double dependencyValue;
                    if (dependency != null && (dependency.IsComputed || dependency.IsSnapshot))
                    {
                        if (!TryEvaluate(spec, entity, dependency, sample, visiting,
                                out dependencyValue))
                        {
                            if (requiredKeys.Contains(key)) missing = true;
                            resolved[key] = "0";
                        }
                        else resolved[key] = dependencyValue.ToString(
                            "R", CultureInfo.InvariantCulture);
                        continue;
                    }
                    var token = sample[key];
                    if (dependency == null)
                    {
                        // Unknown placeholder: a sample token under
                        // that key is not a field; using it made the
                        // mirror evaluator disagree with FormulaFor.
                        missing = true;
                        resolved[key] = "0";
                    }
                    else if (token == null || (token.Type != JTokenType.Integer &&
                                           token.Type != JTokenType.Float))
                    {
                        if (requiredKeys.Contains(key)) missing = true;
                        resolved[key] = "0";
                    }
                    else resolved[key] = Convert.ToDouble(token, CultureInfo.InvariantCulture)
                        .ToString("R", CultureInfo.InvariantCulture);
                }
                string expression = ReplacePlaceholders(field.Formula,
                    key => resolved[key]);
                if (missing) return false;
                result = AccountingSemantics.RoundMoney(entity, field,
                    new ArithmeticParser(expression).Parse());
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            catch { result = 0; return false; }
            finally { visiting.Remove(visitKey); }
        }

        // ---------- format / validation / fill / freeze stages ----------

        private static IEnumerable<CompiledStage> FormatStages(DatabaseSpec spec, DbEntity entity, int dataEnd)
        {
            // Batch per sheet, not per column (stage explosion:
            // fuel_station compiled 63 per-column format stages of
            // its 240-stage cap, starving design tiers). The shared
            // body properties (font, size, ink, vertical centring,
            // thin grid) and every column's differing part
            // (alignment, wrap, number format, derived marking)
            // ride ONE format_range stage per sheet chunk as a
            // ranges array the executor applies in order, body
            // first. Adjacent columns whose differing part is
            // identical still merge into one range item. Checks
            // stay per column (plus the body font check), chunked
            // to the 12-check stage bound and the executor's
            // 10,000-cell format cap (body + column items overlap,
            // so a chunk covers at most 10000/(2*rows) columns).
            int rows = Math.Max(1, dataEnd - DataStartRow + 1);
            int chunkCols = Math.Max(1,
                Math.Min(11, 10000 / (2 * rows)));
            var entries = new List<Tuple<int, DbField, JObject, JObject>>();
            for (int c = 0; c < entity.Fields.Count; c++)
            {
                var field = entity.Fields[c];
                string format = NumberFormatFor(spec, entity, field);
                string column = ColumnLetter(c + 1);
                string alignment = DesignSystem.AlignmentFor(field, spec.IsPersian);
                bool wrap = DesignSystem.WrapFor(field);
                var args = new JObject
                {
                    ["horizontalAlignment"] = alignment,
                    ["wrapText"] = wrap
                };
                if (format != null) args["numberFormat"] = format;
                if (field.IsComputed)
                {
                    args["fillColor"] = DesignSystem.DerivedFill;
                    args["italic"] = true;
                }
                var check = new JObject
                {
                    ["kind"] = "format", ["sheet"] = entity.Sheet,
                    ["address"] = column + DataStartRow,
                    ["horizontalAlignment"] = alignment,
                    ["fontSize"] = DesignSystem.BodyFontSize
                };
                if (format != null) check["numberFormat"] = format;
                entries.Add(Tuple.Create(c, field, args, check));
            }
            for (int chunkStart = 0; chunkStart < entries.Count;
                 chunkStart += chunkCols)
            {
                int chunkEnd = Math.Min(entries.Count - 1,
                    chunkStart + chunkCols - 1);
                string bodyAddress = ColumnLetter(chunkStart + 1) +
                    DataStartRow + ":" + ColumnLetter(chunkEnd + 1) +
                    dataEnd;
                var ranges = new JArray(new JObject
                {
                    ["address"] = bodyAddress,
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.BodyFontSize,
                    ["fontColor"] = DesignSystem.Ink,
                    ["verticalAlignment"] = "center",
                    ["border"] = "thin"
                });
                for (int i = chunkStart; i <= chunkEnd;)
                {
                    int j = i;
                    while (j + 1 <= chunkEnd &&
                           JToken.DeepEquals(entries[j + 1].Item3,
                               entries[i].Item3))
                        j++;
                    var item = (JObject)entries[i].Item3.DeepClone();
                    item["address"] = ColumnLetter(entries[i].Item1 + 1) +
                        DataStartRow + ":" +
                        ColumnLetter(entries[j].Item1 + 1) + dataEnd;
                    ranges.Add(item);
                    i = j + 1;
                }
                var checks = new JArray(new JObject
                {
                    ["kind"] = "format", ["sheet"] = entity.Sheet,
                    ["address"] = ColumnLetter(chunkStart + 1) +
                        DataStartRow,
                    ["fontSize"] = DesignSystem.BodyFontSize
                });
                for (int i = chunkStart; i <= chunkEnd; i++)
                    checks.Add(entries[i].Item4);
                yield return new CompiledStage
                {
                    Id = "db-format-" + entity.Key +
                         (chunkStart == 0 ? "" : "-" + chunkStart),
                    Cosmetic = true,
                    Description = (spec.IsPersian
                        ? "قالب‌بندی «" + entity.Sheet + "»"
                        : "Format \"" + entity.Sheet + "\""),
                    Tool = "format_range",
                    Args = new JObject
                    {
                        ["sheet"] = entity.Sheet,
                        ["address"] = bodyAddress,
                        ["ranges"] = ranges
                    },
                    Checks = checks,
                    RevealSheet = entity.Sheet,
                    RevealAddress = bodyAddress
                };
            }
        }

        /// <summary>
        /// Excel data validation for every typed column, not only
        /// choice/lookup drop-downs: a money/number column accepted
        /// typed text (totals then silently skipped the row), a date
        /// column accepted any text, and a required field could be
        /// left/deleted blank with nothing objecting. Each typed
        /// field gets the matching native validation over the whole
        /// capacity range; required fields additionally carry
        /// ignoreBlank=false so clearing a required cell is refused
        /// by Excel itself. Computed columns are skipped (nobody
        /// types into a formula).
        /// </summary>
        private static IEnumerable<CompiledStage> ValidationStages(DatabaseSpec spec, DbEntity entity,
            int dataEnd, string listsSheet, List<ListColumn> listColumns,
            Dictionary<string, int> listColumnIndex)
        {
            var entries = new List<Tuple<int, DbField, string, JObject>>();
            for (int c = 0; c < entity.Fields.Count; c++)
            {
                var field = entity.Fields[c];
                if (field.IsComputed) continue;
                string capability = null;
                var capArgs = new JObject();
                string source = null;
                if (field.Type == "choice" && field.Choices != null)
                {
                    int listIndex;
                    if (listColumnIndex.TryGetValue(
                            entity.Key + "." + field.Key, out listIndex))
                    {
                        var listColumn = listColumns[listIndex];
                        string column = ColumnLetter(listIndex + 1);
                        source = "=" + SheetRef(listsSheet) + "!$" + column + "$" + DataStartRow +
                                 ":$" + column + "$" + (DataStartRow + listColumn.Values.Count - 1);
                    }
                    else
                    {
                        source = "\"" + string.Join(",", field.Choices.Select(v => v.Replace("\"", "\"\""))) + "\"";
                    }
                    capability = "validation.list";
                    capArgs["source"] = source;
                }
                else if (field.Type == "lookup")
                {
                    var target = spec.Entity(field.LookupEntity);
                    string column = ColumnLetter(target.FieldIndex(field.LookupField) + 1);
                    source = "=" + SheetRef(target.Sheet) + "!$" + column + "$" + DataStartRow +
                             ":$" + column + "$" + dataEnd;
                    capability = "validation.list";
                    capArgs["source"] = source;
                }
                else if (field.Type == "money" || field.Type == "number")
                {
                    capability = "validation.decimal";
                    capArgs["min"] = -999999999999999d;
                    capArgs["max"] = 999999999999999d;
                }
                else if (field.Type == "date")
                {
                    capability = "validation.date";
                    capArgs["min"] = "1900-01-01";
                    capArgs["max"] = "2100-12-31";
                }
                else if (field.Type == "jalali-date" ||
                         field.Type == "phone")
                {
                    capability = "validation.custom_formula";
                    string cell = ColumnLetter(c + 1) + DataStartRow;
                    capArgs["formula"] = field.Type == "phone"
                        ? "=AND(LEN(" + cell + ")=12,LEFT(" + cell +
                          ",2)=\"07\",MID(" + cell + ",5,1)=\" \",MID(" +
                          cell + ",9,1)=\" \",ISNUMBER(VALUE(SUBSTITUTE(" +
                          cell + ",\" \",\"\"))))"
                        : FormulaCatalog.JalaliDateValidationRule(
                              ColumnLetter(c + 1), DataStartRow);
                    capArgs["errorMessage"] = field.Type == "phone"
                        ? (spec.IsPersian
                            ? "شمارهٔ تلفن را مانند 0700 123 456 وارد کنید."
                            : "Enter the phone like 0700 123 456.")
                        : (spec.IsPersian
                            ? "تاریخ شمسی معتبر وارد کنید، مانند 1403/07/15. رقم فارسی هم پذیرفته می‌شود."
                            : "Enter a valid Jalali date, like 1403/07/15. Persian digits are accepted.");
                    if (field.Type == "jalali-date")
                        capArgs["alertStyle"] = "warning";
                }
                else if (field.Type == "text" && field.Required)
                {
                    capability = "validation.text_length";
                    capArgs["min"] = 1;
                    capArgs["max"] = 32767;
                }
                if (capability == null) continue;
                capArgs["sheet"] = entity.Sheet;
                // Required means Excel refuses a blank: without
                // ignoreBlank=false every validation above still
                // lets the user delete the value and walk away.
                capArgs["ignoreBlank"] = !field.Required;
                entries.Add(Tuple.Create(c, field, capability, capArgs));
            }
            // Merge adjacent columns carrying identical validation
            // into one range item, then batch every item of the
            // sheet into validation.batch stages (stage explosion:
            // fuel_station compiled 49 per-column validation
            // stages). The executor applies each item through the
            // same single-range capability path with its read-back
            // verification, so no validation semantics change;
            // only the stage/verify/pacing overhead collapses.
            // Custom-formula items stay per-column (their formula
            // names the column's own first cell). Checks stay one
            // no_errors per item, chunked to the 12-check bound.
            var items = new List<Tuple<JObject, JObject, string>>();
            for (int i = 0; i < entries.Count;)
            {
                int j = i;
                while (j + 1 < entries.Count &&
                       entries[j + 1].Item1 == entries[j].Item1 + 1 &&
                       entries[j + 1].Item3 == entries[i].Item3 &&
                       entries[i].Item3 != "validation.custom_formula" &&
                       JToken.DeepEquals(entries[j + 1].Item4, entries[i].Item4))
                    j++;
                string firstColumn = ColumnLetter(entries[i].Item1 + 1);
                string lastColumn = ColumnLetter(entries[j].Item1 + 1);
                string address = firstColumn + DataStartRow + ":" +
                                 lastColumn + dataEnd;
                var item = (JObject)entries[i].Item4.DeepClone();
                item["capability"] = entries[i].Item3;
                item["address"] = address;
                var check = new JObject
                {
                    ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                    ["address"] = firstColumn + DataStartRow + ":" +
                                  lastColumn +
                                  Math.Min(dataEnd, DataStartRow + Math.Max(1, entity.Rows.Count) - 1)
                };
                items.Add(Tuple.Create(item, check, address));
                i = j + 1;
            }
            for (int chunkStart = 0; chunkStart < items.Count;
                 chunkStart += 12)
            {
                int chunkEnd = Math.Min(items.Count - 1,
                    chunkStart + 11);
                var batch = new JArray();
                var checks = new JArray();
                for (int i = chunkStart; i <= chunkEnd; i++)
                {
                    batch.Add(items[i].Item1);
                    checks.Add(items[i].Item2);
                }
                yield return new CompiledStage
                {
                    Id = "db-validate-" + entity.Key +
                         (chunkStart == 0 ? "" : "-" + chunkStart),
                    Description = (spec.IsPersian
                        ? "اعتبارسنجی «" + entity.Sheet + "»"
                        : "Validation for \"" + entity.Sheet + "\""),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] = "validation.batch",
                        ["args"] = new JObject
                        {
                            ["sheet"] = entity.Sheet,
                            ["address"] = items[chunkStart].Item3,
                            ["items"] = batch
                        }
                    },
                    Checks = checks,
                    RevealSheet = entity.Sheet,
                    RevealAddress = items[chunkStart].Item3
                };
            }
        }

        /// <summary>Duplicate-IMEI highlight: paste bypasses data
        /// validation, so a repeated IMEI (same device registered
        /// or sold twice) glows danger instead of silently
        /// double-counting per-device stock. The sales lookup column
        /// is covered too: its drop-down cannot also carry a custom
        /// uniqueness validation (one validation per range), so the
        /// same device could be sold twice and only negative stock
        /// hinted at it. Returned/cancelled sales do not count: a
        /// returned phone may legitimately be resold. Cosmetic +
        /// droppable.</summary>
        private static IEnumerable<CompiledStage> UniqueImeiStages(
            DatabaseSpec spec, DbEntity entity, int dataEnd)
        {
            for (int c = 0; c < entity.Fields.Count; c++)
            {
                var field = entity.Fields[c];
                if (field.IsComputed ||
                    (field.Type != "text" && field.Type != "lookup") ||
                    field.Key.IndexOf("imei",
                        StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                string column = ColumnLetter(c + 1);
                string address = column + DataStartRow + ":" +
                                 column + dataEnd;
                // SUMPRODUCT exact equality, not COUNTIF: COUNTIF
                // reads the cell as a pattern/comparison, so IMEI
                // "35*123" matched "35x123" and ">5" counted every
                // larger code (db0837 unique guard, IMEI path too).
                string formula = "=AND($" + column + DataStartRow +
                    "<>\"\",SUMPRODUCT(--($" + column + "$" + DataStartRow +
                    ":$" + column + "$" + dataEnd + "=$" + column +
                    DataStartRow + "))>1)";
                if (field.Type == "lookup")
                {
                    // Active-sale duplicates only (see summary): the
                    // status column's returned/cancelled values leave
                    // the count, and a returned row itself never glows.
                    var status = entity.Fields.FirstOrDefault(f =>
                        f.Type == "choice" && f.Choices != null &&
                        f.Choices.Any(v => v == "برگشتی" || v == "لغو" ||
                            string.Equals(v, "Returned",
                                StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(v, "Cancelled",
                                StringComparison.OrdinalIgnoreCase)));
                    if (status != null)
                    {
                        string sc = ColumnLetter(
                            entity.FieldIndex(status.Key) + 1);
                        var excluded = status.Choices.Where(v =>
                            v == "برگشتی" || v == "لغو" ||
                            string.Equals(v, "Returned",
                                StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(v, "Cancelled",
                                StringComparison.OrdinalIgnoreCase)).ToList();
                        string own = string.Join(",", excluded.Select(v =>
                            "$" + sc + DataStartRow + "<>\"" + v + "\""));
                        string count = "SUMPRODUCT(--($" + column + "$" +
                            DataStartRow + ":$" + column + "$" + dataEnd +
                            "=$" + column + DataStartRow + ")" +
                            string.Concat(excluded.Select(v =>
                                ",--($" + sc + "$" + DataStartRow + ":$" + sc +
                                "$" + dataEnd + "<>\"" + v + "\")")) + ")";
                        formula = "=AND($" + column + DataStartRow +
                            "<>\"\"," + own + "," + count + ">1)";
                    }
                }
                yield return new CompiledStage
                {
                    Id = "db-uniqval-" + entity.Key + "-" + field.Key,
                    Description = (spec.IsPersian
                        ? "یکتایی IMEI «" + field.Label + "»"
                        : "Unique IMEI \"" + field.Label + "\""),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] = "validation.custom_formula",
                        ["args"] = new JObject
                        {
                            ["sheet"] = entity.Sheet,
                            ["address"] = address,
                            ["formula"] = "=SUMPRODUCT(--($" + column + "$" +
                                DataStartRow + ":$" + column + "$" +
                                dataEnd + "=$" + column + DataStartRow +
                                "))<=1",
                            ["ignoreBlank"] = true,
                            ["errorMessage"] = spec.IsPersian
                                ? "این IMEI قبلاً ثبت شده است."
                                : "This IMEI is already registered."
                        }
                    },
                    Checks = new JArray(new JObject
                    {
                        ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                        ["address"] = address
                    }),
                    RevealSheet = entity.Sheet,
                    RevealAddress = address
                };
                yield return new CompiledStage
                {
                    Id = "db-uniq-" + entity.Key + "-" + field.Key,
                    Cosmetic = true,
                    Description = (spec.IsPersian
                        ? "برجسته‌کردن IMEI تکراری «" + field.Label +
                          "» در «" + entity.Sheet + "»"
                        : "Highlight duplicate IMEI \"" + field.Label +
                          "\" in \"" + entity.Sheet + "\""),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] = "conditional.formula",
                        ["args"] = new JObject
                        {
                            ["sheet"] = entity.Sheet,
                            ["address"] = address,
                            ["formula"] = formula,
                            ["fillColor"] = DesignSystem.DangerFill
                        }
                    },
                    Checks = new JArray(new JObject
                    {
                        ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                        ["address"] = column + DataStartRow + ":" + column +
                                      Math.Min(dataEnd, DataStartRow + 1)
                    }),
                    RevealSheet = entity.Sheet,
                    RevealAddress = address
                };
            }
        }

        /// <summary>Invalid-Jalali highlight: paste bypasses the
        /// warning validation, so a pasted 1403/13/40 or common-year
        /// 1404/12/30 glows danger; a pasted valid Persian-digit
        /// date stays clean (digit normalisation in the rule).
        /// Cosmetic + droppable.</summary>
        private static IEnumerable<CompiledStage> JalaliHighlightStages(
            DatabaseSpec spec, DbEntity entity, int dataEnd)
        {
            // Contiguous jalali-date columns share ONE rule: the
            // own-cell reference is column-relative, so Excel
            // shifts it per column (the row reference already
            // shifted per row). Checks stay per column.
            int c = 0;
            while (c < entity.Fields.Count)
            {
                var field = entity.Fields[c];
                if (field.IsComputed || field.Type != "jalali-date")
                {
                    c++;
                    continue;
                }
                int last = c;
                while (last + 1 < entity.Fields.Count &&
                       !entity.Fields[last + 1].IsComputed &&
                       entity.Fields[last + 1].Type == "jalali-date")
                    last++;
                for (int chunk = c; chunk <= last; chunk += 12)
                {
                    int chunkLast = Math.Min(last, chunk + 11);
                    string firstColumn = ColumnLetter(chunk + 1);
                    string lastColumn = ColumnLetter(chunkLast + 1);
                    string address = firstColumn + DataStartRow + ":" +
                                     lastColumn + dataEnd;
                    var checks = new JArray();
                    for (int k = chunk; k <= chunkLast; k++)
                    {
                        string column = ColumnLetter(k + 1);
                        checks.Add(new JObject
                        {
                            ["kind"] = "no_errors",
                            ["sheet"] = entity.Sheet,
                            ["address"] = column + DataStartRow + ":" +
                                column +
                                Math.Min(dataEnd, DataStartRow + 1)
                        });
                    }
                    string labels = string.Join(", ",
                        entity.Fields.Skip(chunk)
                            .Take(chunkLast - chunk + 1)
                            .Select(f => f.Label).ToArray());
                    yield return new CompiledStage
                    {
                        Id = "db-jalali-" + entity.Key + "-" +
                             entity.Fields[chunk].Key,
                        Cosmetic = true,
                        Description = (spec.IsPersian
                            ? "برجسته‌کردن تاریخ جلالی نامعتبر «" + labels +
                              "» در «" + entity.Sheet + "»"
                            : "Highlight invalid Jalali date \"" + labels +
                              "\" in \"" + entity.Sheet + "\""),
                        Tool = "execute_office_capability",
                        Args = new JObject
                        {
                            ["capability"] = "conditional.formula",
                            ["args"] = new JObject
                            {
                                ["sheet"] = entity.Sheet,
                                ["address"] = address,
                                ["formula"] =
                                    FormulaCatalog
                                        .JalaliInvalidHighlightRule(
                                            firstColumn, DataStartRow,
                                            chunkLast > chunk),
                                ["fillColor"] = DesignSystem.DangerFill
                            }
                        },
                        Checks = checks,
                        RevealSheet = entity.Sheet,
                        RevealAddress = address
                    };
                }
                c = last + 1;
            }
        }

        /// <summary>Leave-days/date mismatch highlight (see
        /// FormulaCatalog.LeaveDaysMismatchRule): one rule per digit
        /// set (ASCII/Persian/Arabic-Indic) on the days column of a
        /// from_date/to_date/days entity. Cosmetic + droppable.</summary>
        private static IEnumerable<CompiledStage> LeaveMismatchStages(
            DatabaseSpec spec, DbEntity entity, int dataEnd)
        {
            var from = entity.Field("from_date");
            var to = entity.Field("to_date");
            var days = entity.Field("days");
            if (from == null || to == null || days == null ||
                from.Type != "jalali-date" || to.Type != "jalali-date" ||
                days.IsComputed || !days.IsNumeric)
                yield break;
            string fromColumn = ColumnLetter(
                entity.FieldIndex(from.Key) + 1);
            string toColumn = ColumnLetter(entity.FieldIndex(to.Key) + 1);
            string daysColumn = ColumnLetter(
                entity.FieldIndex(days.Key) + 1);
            string address = daysColumn + DataStartRow + ":" +
                             daysColumn + dataEnd;
            string[] sets = { "ascii", "fa", "ar" };
            for (int digitSet = 0; digitSet < 3; digitSet++)
            {
                yield return new CompiledStage
                {
                    Id = "db-leave-" + entity.Key + "-" + days.Key +
                         "-" + sets[digitSet],
                    Cosmetic = true,
                    Description = (spec.IsPersian
                        ? "برجسته‌کردن ناهماهنگی روزهای رخصتی با تاریخ‌ها در «" +
                          entity.Sheet + "»"
                        : "Highlight leave days that disagree with the " +
                          "dates in \"" + entity.Sheet + "\""),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] = "conditional.formula",
                        ["args"] = new JObject
                        {
                            ["sheet"] = entity.Sheet,
                            ["address"] = address,
                            ["formula"] =
                                FormulaCatalog.LeaveDaysMismatchRule(
                                    fromColumn, toColumn, daysColumn,
                                    DataStartRow, digitSet),
                            ["fillColor"] = DesignSystem.DangerFill
                        }
                    },
                    Checks = new JArray(new JObject
                    {
                        ["kind"] = "no_errors", ["sheet"] = entity.Sheet,
                        ["address"] = daysColumn + DataStartRow + ":" +
                                      daysColumn +
                                      Math.Min(dataEnd, DataStartRow + 1)
                    }),
                    RevealSheet = entity.Sheet,
                    RevealAddress = address
                };
            }
        }

        /// <summary>Highlight half of the blank-required guard (see
        /// FormulaCatalog.MissingRequiredCount): one conditional
        /// -format rule per required typed column, danger fill, only
        /// on started rows. Cosmetic + droppable over the stage cap
        /// (after typed validation): the counter and IgnoreBlank=false
        /// still carry the signal if a huge spec sheds these.</summary>
        private static IEnumerable<CompiledStage> RequiredMissingStages(
            DatabaseSpec spec, DbEntity entity, int dataEnd)
        {
            var typed = entity.Fields
                .Select((f, i) => new { Field = f, Index = i })
                .Where(x => !x.Field.IsComputed).ToList();
            if (typed.Count < 2) yield break;
            var required = typed.Where(x => x.Field.Required).ToList();
            // Contiguous required columns share ONE rule: the
            // own-cell reference is column-relative and the
            // started-row anchors are ALL typed columns (the own
            // column contributes 0 exactly when it is blank, so
            // the sum is positive iff some other typed cell is
            // filled — identical verdict per column). This is
            // the only blank-required highlight; the design guard
            // tier used to emit a second, weaker copy per column
            // (ds-required-*) doubling these stages.
            int r = 0;
            while (r < required.Count)
            {
                int last = r;
                while (last + 1 < required.Count &&
                       required[last + 1].Index ==
                           required[last].Index + 1)
                    last++;
                for (int chunk = r; chunk <= last; chunk += 12)
                {
                    int chunkLast = Math.Min(last, chunk + 11);
                    bool merged = chunkLast > chunk;
                    string firstColumn = ColumnLetter(
                        required[chunk].Index + 1);
                    string lastColumn = ColumnLetter(
                        required[chunkLast].Index + 1);
                    string address = firstColumn + DataStartRow +
                        ":" + lastColumn + dataEnd;
                    var anchors = merged
                        ? typed.Select(x =>
                              ColumnLetter(x.Index + 1)).ToList()
                        : typed.Where(x =>
                              x.Index != required[chunk].Index)
                          .Select(x => ColumnLetter(x.Index + 1))
                          .ToList();
                    var checks = new JArray();
                    for (int k = chunk; k <= chunkLast; k++)
                    {
                        string column = ColumnLetter(
                            required[k].Index + 1);
                        checks.Add(new JObject
                        {
                            ["kind"] = "no_errors",
                            ["sheet"] = entity.Sheet,
                            ["address"] = column + DataStartRow +
                                ":" + column +
                                Math.Min(dataEnd, DataStartRow + 1)
                        });
                    }
                    string labels = string.Join(", ",
                        required.Skip(chunk)
                            .Take(chunkLast - chunk + 1)
                            .Select(x => x.Field.Label).ToArray());
                    yield return new CompiledStage
                    {
                        Id = "db-req-" + entity.Key + "-" +
                             required[chunk].Field.Key,
                        Cosmetic = true,
                        Description = (spec.IsPersian
                            ? "برجسته‌کردن «" + labels +
                              "» خالی در ردیف‌های ناقص «" +
                              entity.Sheet + "»"
                            : "Highlight blank required \"" + labels +
                              "\" in started rows of \"" +
                              entity.Sheet + "\""),
                        Tool = "execute_office_capability",
                        Args = new JObject
                        {
                            ["capability"] = "conditional.formula",
                            ["args"] = new JObject
                            {
                                ["sheet"] = entity.Sheet,
                                ["address"] = address,
                                ["formula"] =
                                    FormulaCatalog.RequiredMissingRule(
                                        firstColumn, anchors,
                                        DataStartRow, merged),
                                ["fillColor"] = DesignSystem.DangerFill
                            }
                        },
                        Checks = checks,
                        RevealSheet = entity.Sheet,
                        RevealAddress = address
                    };
                }
                r = last + 1;
            }
        }

        private static IEnumerable<CompiledStage> FillDownStages(DatabaseSpec spec, DbEntity entity, int dataEnd)
        {
            // Every computed run of the sheet fills in ONE
            // range.fill_down items stage per chunk (Excel fills
            // each column from its own top cell): per-run fill
            // stages were 18 of fuel_station's stages. Seed
            // formulas batch per run (below); checks stay per
            // column, chunked to the 12-check bound and the
            // executor's 10,000-cell batch cap.
            var computed = entity.Fields
                .Select((f, i) => new { Field = f, Index = i })
                .Where(x => x.Field.IsComputed &&
                            !x.Field.IsAggregate).ToList();
            if (computed.Count == 0) yield break;
            if (entity.Rows.Count == 0)
            {
                // No sample row means the create stage wrote no
                // formula cell for FillDown to copy: sampleData=
                // false left id/formula/autoFrom columns blank
                // forever. Seed row 5 first, exactly as
                // AggregateStages does for derived stock. Seeds
                // batch into insert_formula cells stages (each
                // formula differs, checks stay per column).
                for (int chunk = 0; chunk < computed.Count;
                     chunk += 12)
                {
                    int chunkLast = Math.Min(computed.Count - 1,
                        chunk + 11);
                    var cells = new JArray();
                    var seedChecks = new JArray();
                    for (int k = chunk; k <= chunkLast; k++)
                    {
                        var seedField = computed[k].Field;
                        string cell = ColumnLetter(
                            computed[k].Index + 1) + DataStartRow;
                        cells.Add(new JObject
                        {
                            ["address"] = cell,
                            ["field"] = seedField.Key,
                            ["formula"] = FormulaFor(spec, entity,
                                seedField, DataStartRow, dataEnd)
                        });
                        seedChecks.Add(new JObject
                        {
                            ["kind"] = "no_errors",
                            ["sheet"] = entity.Sheet,
                            ["address"] = cell
                        });
                    }
                    string seedLabels = string.Join(", ",
                        computed.Skip(chunk)
                            .Take(chunkLast - chunk + 1)
                            .Select(x => x.Field.Label).ToArray());
                    yield return new CompiledStage
                    {
                        Id = "db-seed-" + entity.Key + "-" +
                            computed[chunk].Field.Key,
                        Description = (spec.IsPersian
                            ? "فرمول آغازین ستون «" + seedLabels +
                              "» در «" + entity.Sheet + "»"
                            : "Seed formula for \"" + seedLabels +
                              "\" in \"" + entity.Sheet + "\""),
                        Tool = "insert_formula",
                        Args = new JObject
                        {
                            ["sheet"] = entity.Sheet,
                            ["address"] = ColumnLetter(
                                computed[chunk].Index + 1) +
                                DataStartRow,
                            ["cells"] = cells
                        },
                        Checks = seedChecks,
                        RevealSheet = entity.Sheet,
                        RevealAddress = ColumnLetter(
                            computed[chunk].Index + 1) + DataStartRow
                    };
                }
            }
            int rows = Math.Max(1, dataEnd - DataStartRow + 1);
            int chunkCols = Math.Max(1,
                Math.Min(12, 10000 / rows));
            for (int chunk = 0; chunk < computed.Count;
                 chunk += chunkCols)
            {
                int chunkLast = Math.Min(computed.Count - 1,
                    chunk + chunkCols - 1);
                var items = new JArray();
                var checks = new JArray();
                for (int k = chunk; k <= chunkLast;)
                {
                    int runLast = k;
                    while (runLast + 1 <= chunkLast &&
                           computed[runLast + 1].Index ==
                               computed[runLast].Index + 1)
                        runLast++;
                    items.Add(new JObject
                    {
                        ["address"] = ColumnLetter(
                                computed[k].Index + 1) + DataStartRow +
                            ":" + ColumnLetter(
                                computed[runLast].Index + 1) + dataEnd
                    });
                    k = runLast + 1;
                }
                for (int k = chunk; k <= chunkLast; k++)
                {
                    string column = ColumnLetter(
                        computed[k].Index + 1);
                    checks.Add(new JObject
                    {
                        ["kind"] = "no_errors",
                        ["sheet"] = entity.Sheet,
                        ["address"] = column + DataStartRow + ":" +
                            column +
                            Math.Min(dataEnd, DataStartRow +
                                Math.Max(1, entity.Rows.Count) - 1)
                    });
                }
                string labels = string.Join(", ",
                    computed.Skip(chunk)
                        .Take(chunkLast - chunk + 1)
                        .Select(x => x.Field.Label).ToArray());
                string firstAddress = (string)items[0]["address"];
                yield return new CompiledStage
                {
                    Id = "db-fill-" + entity.Key + "-" +
                        computed[chunk].Field.Key,
                    Description = (spec.IsPersian
                        ? "فرمول خودکار ستون «" + labels + "» در «" +
                          entity.Sheet + "»"
                        : "Auto formula for \"" + labels +
                          "\" in \"" + entity.Sheet + "\""),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] = "range.fill_down",
                        ["args"] = new JObject
                        {
                            ["sheet"] = entity.Sheet,
                            ["address"] = firstAddress,
                            ["items"] = items
                        }
                    },
                    Checks = checks,
                    RevealSheet = entity.Sheet,
                    RevealAddress = firstAddress
                };
            }
        }

        // One sheet's slice of a batched cosmetic finisher
        // stage (cycle9 speed): tab colour, freeze, print
        // setup and banding were one stage PER SHEET — 39 of
        // fuel_station's 128 stages, each paying reveal +
        // pace yield + journal + deferred-verify round trips
        // for a single-sheet paint. They batch across sheets
        // in items=[{sheet,...}] chunks of the 12-check bound
        // (fuel 128 -> ~93, shop 65 -> ~46); every item keeps
        // its exact args and its own check, Apply re-enters
        // the standalone path per item, and a failed sheet
        // warns without stranding the rest. Top-level
        // sheet/address mirror the first item so reveal and
        // the monitor journal name the exact start target.
        private sealed class SheetBatchItem
        {
            public string Sheet;
            public JObject Args;
            public JObject Check;
            public string Reveal;
        }

        private static List<CompiledStage> SheetBatchStages(
            DatabaseSpec spec, string idPrefix,
            string capability, List<SheetBatchItem> items,
            string descriptionFa, string descriptionEn)
        {
            var stages = new List<CompiledStage>();
            if (items == null) return stages;
            for (int start = 0; start < items.Count; start += 12)
            {
                var chunk = items.Skip(start).Take(12).ToList();
                var checks = new JArray();
                var itemArgs = new JArray();
                foreach (var item in chunk)
                {
                    itemArgs.Add(item.Args);
                    checks.Add(item.Check);
                }
                stages.Add(new CompiledStage
                {
                    Id = idPrefix + "-" + start,
                    Cosmetic = true,
                    Description = string.Format(
                        CultureInfo.InvariantCulture,
                        spec.IsPersian ? descriptionFa
                                       : descriptionEn,
                        chunk.Count),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] = capability,
                        ["args"] = new JObject
                        {
                            ["sheet"] = chunk[0].Sheet,
                            ["address"] = chunk[0].Reveal,
                            ["items"] = itemArgs
                        }
                    },
                    Checks = checks,
                    RevealSheet = chunk[0].Sheet,
                    RevealAddress = chunk[0].Reveal
                });
            }
            return stages;
        }

        // Pack per-entity validation.batch stages across
        // sheets (cycle12 speed). Items already carry their
        // own sheet/address/capability and one no_errors
        // check each, so packing is a pure flatten under
        // the 12-check stage bound (items cap is 32);
        // authored order is preserved, every item and check
        // is kept byte-for-byte, and a single original stage
        // (single-entity spec) compiles exactly as before.
        // Ids keep the db-validate- prefix, so deferred
        // verify-once and every id-keyed policy are
        // unchanged. Apply is per-item best effort with an
        // aggregate failure naming sheet!address, so one
        // sheet's COM failure cannot strand the rest
        // unattempted or hide which target failed.
        private static List<CompiledStage>
            BatchValidationStages(DatabaseSpec spec,
                List<CompiledStage> perEntity)
        {
            var stages = new List<CompiledStage>();
            if (perEntity == null || perEntity.Count == 0)
                return stages;
            if (perEntity.Count == 1)
            {
                stages.Add(perEntity[0]);
                return stages;
            }
            var items = new List<JObject>();
            var checks = new List<JToken>();
            foreach (var stage in perEntity)
            {
                var batch = stage.Args["args"]["items"]
                    as JArray;
                if (batch == null) continue;
                for (int i = 0; i < batch.Count; i++)
                {
                    items.Add((JObject)batch[i].DeepClone());
                    if (stage.Checks != null &&
                        i < stage.Checks.Count)
                        checks.Add(
                            stage.Checks[i].DeepClone());
                }
            }
            for (int start = 0; start < items.Count;
                 start += 12)
            {
                int count = Math.Min(12,
                    items.Count - start);
                var chunkItems = new JArray();
                var chunkChecks = new JArray();
                var sheets = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                for (int i = start; i < start + count; i++)
                {
                    chunkItems.Add(items[i]);
                    if (i < checks.Count)
                        chunkChecks.Add(checks[i]);
                    string sheet =
                        (string)items[i]["sheet"];
                    if (!string.IsNullOrEmpty(sheet))
                        sheets.Add(sheet);
                }
                string firstSheet =
                    (string)items[start]["sheet"];
                string firstAddress =
                    (string)items[start]["address"];
                stages.Add(new CompiledStage
                {
                    Id = "db-validate-batch-" + start,
                    Description = string.Format(
                        CultureInfo.InvariantCulture,
                        spec.IsPersian
                            ? "اعتبارسنجی {0} برگ"
                            : "Validation for {0} sheets",
                        sheets.Count),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] = "validation.batch",
                        ["args"] = new JObject
                        {
                            ["sheet"] = firstSheet,
                            ["address"] = firstAddress,
                            ["items"] = chunkItems
                        }
                    },
                    Checks = chunkChecks,
                    RevealSheet = firstSheet,
                    RevealAddress = firstAddress
                });
            }
            return stages;
        }

        // Batch same-kind guard CF stages across sheets
        // (cycle10 speed). Unlike the cycle9 finishers, a
        // guard stage carries up to 12 checks (one per
        // column) and one sheet can own several runs of the
        // same kind, so packing is greedy in authored order
        // under BOTH bounds the apply path enforces: total
        // checks <= 12 (stage bound) and no sheet twice in
        // one items batch (sheet-batch validation refuses a
        // repeated sheet instead of guessing). A chunk of
        // one keeps the original stage byte-for-byte (id,
        // args, checks), so single-entity specs compile
        // exactly as before. Every item keeps its exact
        // args and checks; Apply re-enters the standalone
        // capability path per item and a failed sheet warns
        // without stranding the rest, exactly like the
        // finishers. Ids keep the kind prefix, so the
        // stage-cap drop order (typeval, req, uniq, jalali,
        // leave) is unchanged — it now sheds a whole chunk
        // at once, which the far lower stage count makes
        // correspondingly rarer.
        private static List<CompiledStage> BatchGuardStages(
            DatabaseSpec spec, List<CompiledStage> guards,
            string idPrefix, string descriptionFa,
            string descriptionEn)
        {
            var stages = new List<CompiledStage>();
            if (guards == null || guards.Count == 0)
                return stages;
            // First-fit bin packing in authored order:
            // sequential chunking flushed a nearly-empty
            // chunk whenever one sheet owned two runs of the
            // same kind (fuel req: 9 rules/9 checks landed
            // in 3 stages instead of 2).
            var chunks = new List<List<CompiledStage>>();
            var chunkSheets = new List<HashSet<string>>();
            var chunkChecks = new List<int>();
            foreach (var guard in guards)
            {
                int guardChecks = guard.Checks == null
                    ? 0 : guard.Checks.Count;
                int placed = -1;
                for (int c = 0; c < chunks.Count; c++)
                {
                    if (chunkChecks[c] + guardChecks <= 12 &&
                        !chunkSheets[c].Contains(
                            guard.RevealSheet ?? ""))
                    { placed = c; break; }
                }
                if (placed < 0)
                {
                    placed = chunks.Count;
                    chunks.Add(new List<CompiledStage>());
                    chunkSheets.Add(new HashSet<string>(
                        StringComparer.OrdinalIgnoreCase));
                    chunkChecks.Add(0);
                }
                chunks[placed].Add(guard);
                chunkSheets[placed].Add(
                    guard.RevealSheet ?? "");
                chunkChecks[placed] += guardChecks;
            }
            for (int chunkIndex = 0;
                 chunkIndex < chunks.Count; chunkIndex++)
            {
                var chunk = chunks[chunkIndex];
                if (chunk.Count == 1)
                {
                    stages.Add(chunk[0]);
                    continue;
                }
                var items = new JArray();
                var checks = new JArray();
                foreach (var guard in chunk)
                {
                    items.Add(((JObject)guard.Args["args"])
                        .DeepClone());
                    foreach (var check in guard.Checks)
                        checks.Add(check.DeepClone());
                }
                stages.Add(new CompiledStage
                {
                    Id = idPrefix + "-batch-" + chunkIndex,
                    Cosmetic = true,
                    Description = string.Format(
                        CultureInfo.InvariantCulture,
                        spec.IsPersian ? descriptionFa
                                       : descriptionEn,
                        chunk.Count),
                    Tool = "execute_office_capability",
                    Args = new JObject
                    {
                        ["capability"] =
                            (string)chunk[0].Args["capability"],
                        ["args"] = new JObject
                        {
                            ["sheet"] = chunk[0].RevealSheet,
                            ["address"] =
                                chunk[0].RevealAddress,
                            ["items"] = items
                        }
                    },
                    Checks = checks,
                    RevealSheet = chunk[0].RevealSheet,
                    RevealAddress = chunk[0].RevealAddress
                });
            }
            return stages;
        }

        private static SheetBatchItem FreezeBatchItem(
            DatabaseSpec spec, DbEntity entity)
        {
            string sheet = entity != null ? entity.Sheet
                : spec.Summary.Sheet;
            string title = entity != null ? entity.Title
                : spec.Summary.Title;
            int fields = entity != null ? entity.Fields.Count : 2;
            string address = DesignSystem.FreezeAddress(fields);
            return new SheetBatchItem
            {
                Sheet = sheet,
                Args = new JObject
                {
                    ["sheet"] = sheet, ["address"] = address
                },
                Check = new JObject
                {
                    ["kind"] = "heading", ["sheet"] = sheet,
                    ["address"] = "A1:" +
                        ColumnLetter(fields) + "1",
                    ["text"] = title
                },
                Reveal = address
            };
        }

        // ---------- summary ----------

        /// <summary>SUMIFS criteria excluding cancelled/returned rows.</summary>
        private static List<KeyValuePair<string, string>> ExclusionCriteria(DbEntity entity)
        {
            var criteria = new List<KeyValuePair<string, string>>();
            foreach (var pair in AccountingSemantics.ExcludedStatusFields(entity))
            {
                string column = ColumnLetter(entity.FieldIndex(pair.Key.Key) + 1);
                foreach (string value in pair.Value)
                    criteria.Add(new KeyValuePair<string, string>(
                        column, FormulaCatalog.Exclude(value)));
            }
            return criteria;
        }

        /// <summary>Exclusions for a metric that already pins one field to a
        /// criteria value: an explicit "مجموع لغو" sumif must not also carry
        /// status&lt;&gt;لغو (that sums to zero), while other status fields
        /// (soft-delete) still exclude.</summary>
        private static List<KeyValuePair<string, string>> ExclusionCriteriaExcept(
            DbEntity entity, string pinnedFieldKey, string pinnedValue)
        {
            var criteria = new List<KeyValuePair<string, string>>();
            foreach (var pair in AccountingSemantics.ExcludedStatusFields(entity))
            {
                string column = ColumnLetter(entity.FieldIndex(pair.Key.Key) + 1);
                foreach (string value in pair.Value)
                {
                    if (pair.Key.Key == pinnedFieldKey &&
                        DatabaseSpecParser.FoldKey(value) ==
                        DatabaseSpecParser.FoldKey(pinnedValue ?? ""))
                        continue;
                    criteria.Add(new KeyValuePair<string, string>(
                        column, FormulaCatalog.Exclude(value)));
                }
            }
            return criteria;
        }


        /// <summary>Expected summary-metric value over the sample rows,
        /// mirroring the generated formula: cancelled/returned rows
        /// excluded (except a metric pinning that exact value), blank
        /// criteria matches blank cells, computed fields evaluated,
        /// average of nothing is blank. False when a needed value
        /// cannot be evaluated — then no check is emitted rather than
        /// an invalid one.</summary>
        private static bool TryExpectedMetric(DatabaseSpec spec,
            DbMetric metric, out JToken expected)
        {
            expected = null;
            var entity = spec.Entity(metric.Entity);
            if (entity == null) return false;
            Func<JObject, bool> excluded = row =>
            {
                foreach (var pair in AccountingSemantics.ExcludedStatusFields(entity))
                {
                    if ((metric.Aggregate == "countif" ||
                         metric.Aggregate == "sumif") &&
                        pair.Key.Key == metric.Field &&
                        pair.Value.Any(v => string.Equals(v,
                            (metric.Criteria ?? "").Trim(),
                            StringComparison.OrdinalIgnoreCase)))
                        continue;
                    var token = row[pair.Key.Key];
                    // Raw: "<>لغو" criteria are space-significant.
                    if (token != null && token.Type != JTokenType.Null &&
                        pair.Value.Any(v => string.Equals(
                            token.ToString(), v,
                            StringComparison.OrdinalIgnoreCase)))
                        return true;
                }
                return false;
            };
            Func<JObject, DbField, double?> numeric = (row, field) =>
            {
                if (field == null) return null;
                if (field.IsComputed || field.IsSnapshot)
                {
                    double v;
                    return TryEvaluateFormula(spec, entity, field, row, out v)
                        ? (double?)v : null;
                }
                var token = row[field.Key];
                if (token == null || token.Type == JTokenType.Null) return null;
                if (token.Type != JTokenType.Integer &&
                    token.Type != JTokenType.Float) return null;
                return Convert.ToDouble(token,
                    System.Globalization.CultureInfo.InvariantCulture);
            };
            // Criteria on a computed field (autoFrom province, formula
            // balance, id): sample rows carry no stored token, so the
            // old read saw "" for every row and emitted an expected 0
            // check Excel then failed. Evaluate the computed value;
            // null = unevaluable, which voids the check entirely.
            Func<JObject, int, bool?> criteriaMatch = (row, rowIndex) =>
            {
                var criteriaField = metric.Field == null
                    ? null : entity.Field(metric.Field);
                var token = metric.Field == null ? null : row[metric.Field];
                string text;
                bool isNumeric = false;
                double numericValue = 0;
                if (criteriaField != null && criteriaField.IsComputed)
                {
                    if (criteriaField.Type == "id")
                    {
                        isNumeric = true;
                        numericValue = rowIndex + 1;
                        text = numericValue.ToString(
                            System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else if (criteriaField.AutoFromEntity != null)
                    {
                        var target = spec.Entity(
                            criteriaField.AutoFromEntity);
                        var lookupField = target == null ? null
                            : entity.Fields.FirstOrDefault(f =>
                                f.Type == "lookup" &&
                                f.LookupEntity == target.Key &&
                                f.LookupField ==
                                    criteriaField.AutoFromMatchField);
                        var keyToken = lookupField == null
                            ? null : row[lookupField.Key];
                        if (target == null || keyToken == null)
                            return null;
                        var targetRow = target.Rows.FirstOrDefault(tr =>
                            KeyEquals(tr[criteriaField.AutoFromMatchField],
                                      keyToken) &&
                            (criteriaField.AutoFromAlsoMatchField == null ||
                             KeyEquals(
                                 tr[criteriaField.AutoFromAlsoMatchField],
                                 row[criteriaField.AutoFromAlsoSelfField])) &&
                            (criteriaField.AutoFromAlso2MatchField == null ||
                             KeyEquals(
                                 tr[criteriaField.AutoFromAlso2MatchField],
                                 row[criteriaField.AutoFromAlso2SelfField])));
                        var pulled = targetRow == null ? null
                            : targetRow[criteriaField.AutoFromValueField];
                        if (pulled == null ||
                            pulled.Type == JTokenType.Null)
                            return null;
                        // Raw: *IF(S) text criteria are
                        // space-significant; trimming here
                        // counted padded cells Excel skips.
                        text = pulled.ToString();
                        isNumeric = pulled.Type == JTokenType.Integer ||
                                    pulled.Type == JTokenType.Float;
                        if (isNumeric)
                            numericValue = Convert.ToDouble(pulled,
                                System.Globalization.CultureInfo
                                    .InvariantCulture);
                    }
                    else
                    {
                        double evaluated;
                        if (!TryEvaluateFormula(spec, entity,
                                criteriaField, row, out evaluated))
                            return null;
                        isNumeric = true;
                        numericValue = evaluated;
                        text = evaluated.ToString("R",
                            System.Globalization.CultureInfo
                                .InvariantCulture);
                    }
                }
                else
                {
                    text = token == null || token.Type == JTokenType.Null
                        ? "" : token.ToString();
                    isNumeric = token != null &&
                        (token.Type == JTokenType.Integer ||
                         token.Type == JTokenType.Float);
                    if (isNumeric)
                        numericValue = Convert.ToDouble(token,
                            System.Globalization.CultureInfo
                                .InvariantCulture);
                }
                if (metric.CriteriaBlank) return text.Length == 0;
                string want = (metric.Criteria ?? "").Trim();
                // Jalali-valued criteria (direct or pulled/offered
                // through autoFrom/lookup): compare canonical forms,
                // as the exact summary formula canonicalises digits.
                if (criteriaField != null &&
                    spec.EffectiveType(criteriaField) == "jalali-date")
                {
                    int jy, jm, jd;
                    if (JalaliCalendar.TryParse(text, out jy, out jm, out jd))
                        text = JalaliCalendar.Format(jy, jm, jd);
                    if (JalaliCalendar.TryParse(want, out jy, out jm, out jd))
                        want = JalaliCalendar.Format(jy, jm, jd);
                }
                double wantNum;
                if (isNumeric &&
                    double.TryParse(want,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out wantNum))
                    return numericValue == wantNum;
                return string.Equals(text, want,
                    StringComparison.OrdinalIgnoreCase);
            };
            double total = 0;
            double mean = 0;
            int count = 0;
            for (int rowIndex = 0; rowIndex < entity.Rows.Count; rowIndex++)
            {
                var row = entity.Rows[rowIndex];
                if (excluded(row)) continue;
                if (metric.Aggregate == "count")
                {
                    // Match the CountAnyField formula: a row counts
                    // when ANY typed (non-computed) field is filled,
                    // not only when one chosen column is.
                    bool anyTyped = entity.Fields
                        .Where(f => !f.IsComputed)
                        .Any(f =>
                        {
                            var token = row[f.Key];
                            return token != null &&
                                token.Type != JTokenType.Null &&
                                token.ToString().Length > 0;
                        });
                    if (anyTyped) count++;
                }
                else if (metric.Aggregate == "countif")
                {
                    bool? matched = criteriaMatch(row, rowIndex);
                    if (matched == null) return false;
                    if (matched.Value) count++;
                }
                else if (metric.Aggregate == "sumif")
                {
                    bool? matched = criteriaMatch(row, rowIndex);
                    if (matched == null) return false;
                    if (!matched.Value) continue;
                    var v = numeric(row, entity.Field(metric.SumField ?? ""));
                    if (v == null)
                    {
                        // Blank sum cell contributes 0 in SUMIFS; a
                        // present-but-unevaluable one voids the check.
                        var token = row[metric.SumField ?? ""];
                        if (token != null && token.Type != JTokenType.Null &&
                            token.ToString().Trim().Length > 0) return false;
                        continue;
                    }
                    if (double.IsNaN(v.Value) ||
                        double.IsInfinity(v.Value)) return false;
                    total += v.Value; count++;
                    mean += (v.Value - mean) / count;
                }
                else // sum | average
                {
                    var v = numeric(row, entity.Field(metric.Field ?? ""));
                    if (v == null)
                    {
                        var token = row[metric.Field ?? ""];
                        if (token != null && token.Type != JTokenType.Null &&
                            token.ToString().Trim().Length > 0) return false;
                        continue;
                    }
                    if (double.IsNaN(v.Value) ||
                        double.IsInfinity(v.Value)) return false;
                    total += v.Value; count++;
                    // Incremental mean: total/count overflowed
                    // to Infinity for two 1e239 formula rows
                    // while Excel AVERAGE is finite.
                    mean += (v.Value - mean) / count;
                }
            }
            if (metric.Aggregate == "count" || metric.Aggregate == "countif")
                expected = count;
            else if (metric.Aggregate == "average")
            {
                if (count > 0 && (double.IsNaN(mean) ||
                        double.IsInfinity(mean))) return false;
                expected = count == 0 ? (JToken)"" : mean;
            }
            else
            {
                // Overflowing sum reads #NUM! in Excel; an
                // Infinity expected value is not a check.
                if (double.IsNaN(total) ||
                    double.IsInfinity(total)) return false;
                expected = total;
            }
            return true;
        }

        /// <summary>True when Excel *IF(S) would parse this literal
        /// criteria as a number/date/bool instead of text, so
        /// "=001" would also match "1"/1 (type-loose).</summary>
        private static bool CriteriaLooksTyped(string criteria)
        {
            string value = (criteria ?? "").Trim();
            if (value.Length == 0) return false;
            // Error-shaped text counts error cells in *IF(S).
            if (FormulaCatalog.IsErrorLiteral(value)) return true;
            if (string.Equals(value, "TRUE",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "FALSE",
                    StringComparison.OrdinalIgnoreCase))
                return true;
            if (value.EndsWith("%") &&
                Util.LocalizedNumber.Normalize(
                    value.Substring(0, value.Length - 1)) != null)
                return true;
            if (Util.LocalizedNumber.Normalize(value) != null)
                return true;
            // Date-shaped literals (2026-01-01, 1/2/2026) parse as
            // serials in criteria even when quoted with "=".
            return System.Text.RegularExpressions.Regex.IsMatch(value,
                @"^\d{1,4}[-/]\d{1,2}([-/]\d{1,4})?$");
        }

        /// <summary>SUMPRODUCT exact form of a countif/sumif metric
        /// whose text criteria Excel would type-parse: "=" equality
        /// is literal and type-sensitive, exclusions stay "<>".
        /// Factors are IFERROR-wrapped (one error cell must not
        /// poison the summary, as COUNTIFS would not match it) and
        /// literals use TextLiteral (255-char formula cap).</summary>
        /// <summary>Criteria the plain *IF(S) form would misread:
        /// typed-looking text, numeric zero (matches blanks), and
        /// Gregorian dates (serial cells vs text criteria).</summary>
        private static bool NeedsExactSummary(DatabaseSpec spec,
            DbField field, string criteria)
        {
            if (field == null) return false;
            string value = (criteria ?? "").Trim();
            // Jalali-valued (direct, autoFrom pull or lookup): the
            // range may carry any digit script, so only the exact
            // digit-canonicalising form counts every row.
            if (spec != null &&
                spec.EffectiveType(field) == "jalali-date")
                return true;
            if (field.Type == "date")
            {
                DateTime parsed;
                return DateTime.TryParseExact(value,
                    new[] { "yyyy-MM-dd", "yyyy/MM/dd",
                        "yyyy.MM.dd" },
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out parsed);
            }
            if (field.IsNumeric)
            {
                // Any numeric criteria: *IF(S) text criteria is
                // type-loose (also matches text "100"/"0100" in
                // the numeric column, and "0" matches blanks);
                // the exact form is ISNUMBER + value. Routing
                // here also keeps FormulaCatalog's literal-text
                // twin from turning it into text equality.
                double number;
                return double.TryParse(value,
                           System.Globalization.NumberStyles.Float,
                           System.Globalization.CultureInfo
                               .InvariantCulture, out number);
            }
            return CriteriaLooksTyped(value);
        }

        /// <summary>Excel expression mapping Dari (۰-۹), Arabic-Indic
        /// (٠-٩) and fullwidth (０-９) digits in a range to ASCII, so
        /// text equality sees the canonical stored form.</summary>
        private static string CanonicalDigitsExpr(string rangeExpr)
        {
            string expr = rangeExpr;
            string[] alphabets =
            {
                "۰۱۲۳۴۵۶۷۸۹", "٠١٢٣٤٥٦٧٨٩", "０１２３４５６７８９"
            };
            foreach (string alphabet in alphabets)
                for (int d = 0; d < 10; d++)
                    expr = "SUBSTITUTE(" + expr + ",\"" +
                           alphabet[d] + "\",\"" + d + "\")";
            return expr;
        }

        private static string ExactSummaryFormula(DatabaseSpec spec,
            DbEntity entity, DbMetric metric, int dataEnd,
            List<KeyValuePair<string, string>> exclusions)
        {
            var factors = new List<string>();
            string criteriaRange = FormulaCatalog.Range(entity.Sheet,
                ColumnLetter(entity.FieldIndex(metric.Field) + 1),
                DataStartRow, dataEnd);
            string criteria = (metric.Criteria ?? "").Trim();
            var criteriaField = entity.Field(metric.Field);
            DateTime criteriaDate;
            double criteriaNumber;
            if (criteriaField != null &&
                criteriaField.Type == "date" &&
                DateTime.TryParseExact(criteria,
                    new[] { "yyyy-MM-dd", "yyyy/MM/dd",
                        "yyyy.MM.dd" },
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out criteriaDate))
                factors.Add("(IFERROR((" + criteriaRange + "=DATE(" +
                    criteriaDate.Year + "," + criteriaDate.Month +
                    "," + criteriaDate.Day + ")),0))");
            else if (criteriaField != null &&
                     criteriaField.IsNumeric &&
                     double.TryParse(criteria,
                         System.Globalization.NumberStyles.Float,
                         System.Globalization.CultureInfo
                             .InvariantCulture, out criteriaNumber))
            {
                factors.Add("(IFERROR(--ISNUMBER(" + criteriaRange +
                    "),0))");
                factors.Add("(IFERROR((" + criteriaRange + "=" +
                    criteriaNumber.ToString("R",
                        System.Globalization.CultureInfo
                            .InvariantCulture) + "),0))");
            }
            else if (criteriaField != null &&
                     spec.EffectiveType(criteriaField) == "jalali-date")
                factors.Add("(IFERROR((" +
                    CanonicalDigitsExpr(criteriaRange) + "=" +
                    FormulaCatalog.TextLiteral(criteria) + "),0))");
            else
                factors.Add("(IFERROR((" + criteriaRange + "=" +
                    FormulaCatalog.TextLiteral(criteria) + "),0))");
            foreach (var pair in exclusions)
            {
                string value;
                FormulaCatalog.IsExclude(pair.Value, out value);
                factors.Add("(IFERROR((" + FormulaCatalog.Range(
                    entity.Sheet, pair.Key, DataStartRow, dataEnd) +
                    "<>" + FormulaCatalog.TextLiteral(value) +
                    "),0))");
            }
            string product = string.Join("*", factors);
            if (metric.Aggregate == "sumif")
                return "=SUMPRODUCT(IF(--" + product + "," +
                    FormulaCatalog.Range(entity.Sheet,
                        ColumnLetter(
                            entity.FieldIndex(metric.SumField) + 1),
                        DataStartRow, dataEnd) + ",0))";
            return "=SUMPRODUCT(--" + product + ")";
        }

        /// <summary>Summary metrics actually shown on the dashboard.
        /// A metric whose expected value over the sample rows is
        /// zero is filler and is dropped — including a UNIQUE label:
        /// per-currency/per-unit variants carry unique labels
        /// ("مبلغ [دالر] (فروش)"), so the old duplicate-label-only
        /// rule kept every empty variant as a 0.00 row in Ali's
        /// v0.3 photo. Two safeguards keep real dashboards: a
        /// metric whose entity has NO sample rows stays (zero is
        /// just the empty start of a system the user is about to
        /// fill, not filler), and an unevaluable metric stays
        /// (no evidence it is zero). Incomplete-row counters are
        /// not dashboard rows at all.</summary>
        internal static List<DbMetric> KeptSummaryMetrics(DatabaseSpec spec)
        {
            var kept = new List<DbMetric>();
            if (spec == null || spec.Summary == null ||
                spec.Summary.Metrics == null) return kept;
            foreach (var metric in spec.Summary.Metrics)
            {
                if (metric == null) continue;
                var entity = spec.Entity(metric.Entity);
                bool hasSamples = entity != null &&
                    entity.Rows != null && entity.Rows.Count > 0;
                JToken expected;
                bool zero = hasSamples &&
                    TryExpectedMetric(spec, metric, out expected) &&
                    (expected.Type == JTokenType.Integer ||
                     expected.Type == JTokenType.Float) &&
                    Math.Abs(Convert.ToDouble(expected,
                        CultureInfo.InvariantCulture)) == 0;
                if (zero) continue;
                kept.Add(metric);
            }
            return kept;
        }

        private static CompiledStage SummaryStage(DatabaseSpec spec, int dataEnd, List<string> navSheets)
        {
            var headers = new JArray(
                spec.IsPersian ? "شاخص" : "Metric",
                spec.IsPersian ? "مقدار" : "Value");
            var rows = new JArray();
            var keptMetrics = KeptSummaryMetrics(spec);
            foreach (var metric in keptMetrics)
            {
                var entity = spec.Entity(metric.Entity);
                string formula;
                string format = AfghanReference.NumberFormat;
                if (metric.Aggregate == "count")
                {
                    // Count ROWS, not one column: counting the first
                    // text field made the record count depend on
                    // that field being filled on every row (a sale
                    // with no customer name vanished from the count
                    // while its amount stayed in every sum). A row
                    // counts when ANY typed (non-computed) field is
                    // non-blank; computed id/formula columns are
                    // filled down the capacity and would count blank
                    // rows. Cancelled/deleted rows leave the count
                    // too, exactly as they leave the sums.
                    var typedFields = entity.Fields
                        .Where(f => !f.IsComputed).ToList();
                    if (typedFields.Count == 0)
                        typedFields = new List<DbField> { entity.Fields[0] };
                    formula = FormulaCatalog.CountAnyField(
                        entity.Sheet,
                        typedFields.Select(f => ColumnLetter(
                            entity.FieldIndex(f.Key) + 1)).ToList(),
                        DataStartRow, dataEnd,
                        ExclusionCriteria(entity));
                }
                else if (metric.Aggregate == "countif")
                {
                    // Cancelled/returned rows leave counts too (a count of
                    // افغانی payments included لغو rows while the matching
                    // sum excluded them) — unless the metric explicitly
                    // counts the excluded value itself.
                    string column = ColumnLetter(entity.FieldIndex(metric.Field) + 1);
                    var criteria = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>(column, metric.Criteria)
                    };
                    var countExclusions = ExclusionCriteriaExcept(entity,
                        metric.Field, metric.Criteria);
                    criteria.AddRange(countExclusions);
                    var criteriaField = entity.Field(metric.Field);
                    formula = NeedsExactSummary(spec, criteriaField,
                                  metric.Criteria)
                        ? ExactSummaryFormula(spec, entity, metric, dataEnd,
                              countExclusions)
                        : criteria.Count == 1
                        ? FormulaCatalog.CountIf(entity.Sheet, column, DataStartRow, dataEnd, metric.Criteria)
                        : FormulaCatalog.CountIfs(entity.Sheet, DataStartRow, dataEnd, criteria);
                }
                else if (metric.Aggregate == "sumif")
                {
                    var sumField = entity.Field(metric.SumField);
                    string criteriaColumn =
                        ColumnLetter(entity.FieldIndex(metric.Field) + 1);
                    var criteria = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>(
                            criteriaColumn,
                            metric.CriteriaBlank ? "" : metric.Criteria)
                    };
                    var sumExclusions = ExclusionCriteriaExcept(entity,
                        metric.Field, metric.Criteria);
                    criteria.AddRange(sumExclusions);
                    var sumCriteriaField = entity.Field(metric.Field);
                    formula = !metric.CriteriaBlank &&
                              NeedsExactSummary(spec, sumCriteriaField,
                                  metric.Criteria)
                        ? ExactSummaryFormula(spec, entity, metric, dataEnd,
                              sumExclusions)
                        : FormulaCatalog.SumIfs(entity.Sheet,
                        ColumnLetter(entity.FieldIndex(metric.SumField) + 1),
                        DataStartRow, dataEnd, criteria);
                    // Summary values inherit the source column's format
                    // (AFN label, grams decimals), not plain integers.
                    format = NumberFormatFor(spec, entity, sumField) ?? format;
                    // A per-currency sumif row knows its currency: wear it.
                    string currencyFormat = DesignSystem.MoneyFormatForCurrency(
                        spec, metric.Criteria);
                    if (currencyFormat != null &&
                        AccountingSemantics.CurrencyField(entity) != null &&
                        metric.Field == AccountingSemantics.CurrencyField(entity).Key)
                        format = currencyFormat;
                }
                else
                {
                    var field = entity.Field(metric.Field);
                    string column = ColumnLetter(entity.FieldIndex(field.Key) + 1);
                    var exclusions = ExclusionCriteria(entity);
                    formula = exclusions.Count == 0
                        ? (metric.Aggregate == "average"
                            ? FormulaCatalogue.AverageGuarded(entity.Sheet, column, DataStartRow, dataEnd)
                            : FormulaCatalog.Sum(entity.Sheet, column, DataStartRow, dataEnd))
                        : (metric.Aggregate == "average"
                            ? FormulaCatalog.AverageIfs(entity.Sheet, column, DataStartRow, dataEnd, exclusions)
                            : FormulaCatalog.SumIfs(entity.Sheet, column, DataStartRow, dataEnd, exclusions));
                    format = NumberFormatFor(spec, entity, field) ?? format;
                    // An average is rarely whole: display two decimals
                    // instead of rounding 100.50 to 101 (see
                    // DesignSystem.AverageFormat). Sums keep the
                    // column's exact format.
                    if (metric.Aggregate == "average")
                        format = DesignSystem.AverageFormat(format);
                }
                rows.Add(new JArray(metric.Label,
                    new JObject { ["formula"] = formula, ["numberFormat"] = format }));
            }
            if (spec.SampleData)
                rows.Add(new JArray(
                    spec.IsPersian ? "یادداشت" : "Note",
                    spec.IsPersian
                        ? "ردیف‌های نمونه را حذف کنید؛ فرمول‌ها و مجموع‌ها خودکار محاسبه می‌شوند."
                        : "Delete the sample rows; formulas and totals recalculate automatically."));

            int tableRows = Math.Max(1, rows.Count);
            // Metric formulas carry exact postconditions (first 9, so
            // the stage stays inside the 12-check bound):
            // heading/table/no-errors alone verified a wrong گزارش
            // formula clean.
            var checks = new JArray(
                HeadingCheck(spec.Summary.Sheet, spec.Summary.Title, "B", tableRows),
                TableCheck(spec.Summary.Sheet, headers, tableRows, "B"),
                new JObject
                {
                    ["kind"] = "no_errors", ["sheet"] = spec.Summary.Sheet,
                    ["address"] = "A" + HeaderRow + ":B" + (HeaderRow + tableRows)
                });
            for (int i = 0; i < keptMetrics.Count && i < 9; i++)
            {
                var cell = rows[i][1] as JObject;
                if (cell == null || cell["formula"] == null) continue;
                // A formula check without "value" is rejected by
                // ExecutionPlan.ValidateCheck at SubmitCompiled: every
                // summary build died after confirmation (db0107
                // regression). Carry the exact expected value computed
                // from the sample rows, or no check at all.
                JToken expected;
                if (!TryExpectedMetric(spec, keptMetrics[i], out expected))
                    continue;
                checks.Add(new JObject
                {
                    ["kind"] = "formula", ["sheet"] = spec.Summary.Sheet,
                    ["address"] = "B" + (DataStartRow + i),
                    ["formula"] = (string)cell["formula"],
                    ["value"] = expected
                });
            }
            return new CompiledStage
            {
                Id = "db-summary",
                Description = spec.IsPersian ? "ساخت شیت گزارش کلی" : "Create summary sheet",
                Tool = "create_data_table",
                Args = TableArgs(spec.Summary.Sheet, spec.Summary.Title, headers, rows,
                    DesignSystem.SheetDesign(spec, "summary", spec.Summary.Title,
                        new List<DbField>
                        {
                            new DbField { Key = "metric", Type = "text", Label = (string)headers[0] },
                            new DbField { Key = "value", Type = "formula", Label = (string)headers[1] }
                        }, HeaderRow + tableRows, navSheets,
                        spec.Summary.Sheet)),
                Checks = checks,
                RevealSheet = spec.Summary.Sheet,
                RevealAddress = "A1:B" + (HeaderRow + tableRows)
            };
        }


        // ---------- design finishing stages (DesignSystem) ----------

        private sealed class DesignSheet
        {
            public string Sheet;
            public string Title;
            public string Role; // data | summary | reference
            public List<DbField> Fields;
            public int DataEnd;
            public DbEntity Entity; // null for summary/reference
            public string LastCol { get { return ColumnLetter(Math.Max(1, Fields.Count)); } }
        }

        /// <summary>
        /// Applies the design system with existing whitelisted tools, in
        /// priority tiers. A tier is appended only if the whole tier fits the
        /// MaxCompiledStages plan bound — the old 80 cap silently
        /// dropped every design tier for templates whose base build alone
        /// exceeds 80 stages (fuel_station: 113) — so a huge spec degrades
        /// to header/tab/
        /// print design instead of failing; the full contract always travels
        /// in args["design"]. Tier order: header style, summary values, tab
        /// colours, print orientation, totals rows, title banner, banding,
        /// negative-balance highlighting, summary note.
        /// </summary>
        private static void AppendDesignStages(DatabaseSpec spec, CompiledDatabasePlan plan,
            List<DesignSheet> sheets)
        {
            // Correctness before cosmetics: totals and guard CF land
            // before header/summary styling, or the stage cap drops
            // guards while paint lands (Jalali helper stages pushed
            // gold-shop guards out entirely).
            var tiers = new List<List<CompiledStage>>();
            // Totals rows outrank tab/print/banding and split per
            // totals ROW (label+formulas): one per-sheet tier that
            // missed the cap by a few stages dropped every totals
            // row of that sheet (fuel/grocery/pharmacy) while
            // cosmetic tiers landed. Totals-row styling is paint,
            // so it rides after the header tier.
            var totalsStyleStages = new List<CompiledStage>();
            var totalsTiers = new List<List<CompiledStage>>();
            for (int i = 0; i < sheets.Count; i++)
                foreach (var totalsRow in TotalsStages(
                             spec, sheets[i], i, totalsStyleStages))
                    totalsTiers.Add(totalsRow);
            // Per-unit/per-currency totals rows for values absent
            // from the samples must not starve the row that carries
            // the sample total at the stage cap (sale qty دانه lost
            // to nine empty unit rows). Nonzero-expected rows first;
            // LINQ ordering is stable for the rest.
            foreach (var totalsRow in totalsTiers.OrderByDescending(
                         tier => tier.Any(st => st.Checks != null &&
                             st.Checks.OfType<JObject>().Any(c =>
                                 c["value"] != null &&
                                 (c["value"].Type == JTokenType.Integer ||
                                  c["value"].Type == JTokenType.Float) &&
                                 Math.Abs(Convert.ToDouble(c["value"],
                                     CultureInfo.InvariantCulture)) > 0))))
                tiers.Add(totalsRow);
            // Totals rows are correctness, not cosmetics: a base
            // build near the cap used to land مجموع افغانی and
            // silently drop a مجموع دالر row carrying real money
            // while reporting success. Empty-expected rows may
            // still yield at the cap (above), but if a totals row
            // with a nonzero expected value cannot fit, fail here
            // with the repair hint instead of a partial گزارش.
            int totalsFit = MaxCompiledStages - plan.Stages.Count;
            foreach (var totalsRow in tiers)
            {
                if (totalsRow.Count <= totalsFit)
                {
                    totalsFit -= totalsRow.Count;
                    continue;
                }
                bool carriesValue = totalsRow.Any(st =>
                    st.Checks != null &&
                    st.Checks.OfType<JObject>().Any(c =>
                        c["value"] != null &&
                        (c["value"].Type == JTokenType.Integer ||
                         c["value"].Type == JTokenType.Float) &&
                        Math.Abs(Convert.ToDouble(c["value"],
                            CultureInfo.InvariantCulture)) > 0));
                if (carriesValue)
                    throw new ArgumentException(
                        "spec totals rows do not fit the " +
                        MaxCompiledStages + "-stage cap beside the " +
                        "base build; a totals row carrying values " +
                        "would be dropped. Fix: fewer " +
                        "entities/fields, or split the system.");
            }
            // Merged design-format stage per sheet (header +
            // title + totals style + summary styling; see
            // HeaderDesignStage). Extras past the check bound
            // keep their own single-stage tiers below.
            var designLeftover = new List<CompiledStage>();
            var headerStages = new List<CompiledStage>();
            for (int i = 0; i < sheets.Count; i++)
            {
                var sh = sheets[i];
                var extras = totalsStyleStages.Where(st =>
                    string.Equals(st.RevealSheet, sh.Sheet,
                        StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (sh.Role == "summary")
                {
                    extras.AddRange(
                        SummaryValueStages(spec, sheets));
                    extras.AddRange(
                        SummaryNoteStages(spec, sheets));
                }
                headerStages.Add(HeaderDesignStage(
                    spec, sh, i, extras, designLeftover));
            }
            // Guard CF (duplicate IMEI, blank required, low/negative
            // stock, status mismatch) outranks cosmetic tiers: at the
            // stage cap the old order silently dropped the whole guard
            // tier while tab/print/banding landed.
            // Split per stage like tab/print: a whole-sheet guard tier
            // that misses the cap by one stage dropped every guard
            // for that sheet (fuel: totals landed, guards vanished).
            // Cycle10: same-kind guards batch across sheets
            // (unique/negative-stock/status-mismatch/low-stock
            // were one stage per sheet); each batched chunk is
            // still its own tier, unique guards first within
            // the guard band (blank-required lives in the base
            // db-req stages).
            {
                var guardKinds = new[]
                {
                    new { Prefix = "ds-unique-",
                          Fa = "برجسته‌کردن مقدار تکراری در {0} برگ",
                          En = "Highlight duplicate values in {0} sheets" },
                    new { Prefix = "ds-negative-",
                          Fa = "برجسته‌کردن موجودی منفی در {0} برگ",
                          En = "Highlight negative stock in {0} sheets" },
                    new { Prefix = "ds-status-mismatch-",
                          Fa = "برجسته‌کردن ناسازگاری وضعیت در {0} برگ",
                          En = "Highlight status mismatches in {0} sheets" },
                    new { Prefix = "ds-low-stock-",
                          Fa = "برجسته‌کردن کمبود موجودی در {0} برگ",
                          En = "Highlight low stock in {0} sheets" }
                };
                var allGuards = new List<CompiledStage>();
                for (int i = 0; i < sheets.Count; i++)
                    allGuards.AddRange(
                        GuardCfStages(spec, sheets[i], i));
                foreach (var kind in guardKinds)
                {
                    var kindStages = allGuards.Where(st =>
                        st.Id.StartsWith(kind.Prefix,
                            StringComparison.Ordinal)).ToList();
                    foreach (var stage in BatchGuardStages(spec,
                                 kindStages,
                                 kind.Prefix.TrimEnd('-'),
                                 kind.Fa, kind.En))
                        tiers.Add(new List<CompiledStage>
                            { stage });
                }
                // Any future guard kind not named above keeps
                // its own per-stage tier instead of vanishing.
                foreach (var guardStage in allGuards.Where(st =>
                             !guardKinds.Any(kind =>
                                 st.Id.StartsWith(kind.Prefix,
                                     StringComparison.Ordinal))))
                    tiers.Add(new List<CompiledStage>
                        { guardStage });
            }
            // Header design batches ACROSS sheets (cycle13):
            // the per-sheet ds-hdr stage was the last
            // one-stage-per-sheet cosmetic band (fuel 10,
            // shop 6), each paying reveal + pace yield +
            // journal + deferred-verify for two one-row
            // paints. Ranges items now name their sheet and
            // pack greedily under the 12-check / 32-item /
            // 10,000-cell bounds the apply path enforces;
            // design leftovers (extras past a sheet's check
            // bound) pack into the same chunks instead of
            // their own stages. Each chunk is its own tier,
            // so at the cap a later chunk can drop without
            // losing the earlier sheets — and one stage fits
            // where several per-sheet stages could not.
            var headerBatchStages = BatchHeaderStages(spec,
                headerStages, designLeftover);
            int precedingTierStages = tiers.Sum(t => t.Count);
            foreach (var headerStage in headerBatchStages)
                tiers.Add(new List<CompiledStage> { headerStage });
            // Tab/print/banding batch ACROSS sheets (cycle9):
            // one items stage per 12-sheet chunk instead of
            // one stage per sheet (fuel: tab+print+band
            // 30 stages -> 3). Each chunk is its own tier, so
            // at the cap a later chunk can drop without losing
            // the earlier sheets — and one stage fits where
            // ten per-sheet stages could not. Print setup
            // still runs once per sheet at the END of the
            // build (create stages carry deferPrint), so
            // PageSetup COM (printer driver) is paid once per
            // finished sheet, never per create and never for
            // a build that stops early.
            foreach (var stage in SheetBatchStages(spec,
                         "ds-tab", "worksheet.tab_color",
                         sheets.Select(sh => new SheetBatchItem
                         {
                             Sheet = sh.Sheet,
                             Args = new JObject
                             {
                                 ["sheet"] = sh.Sheet,
                                 ["color"] = DesignSystem
                                     .TabColorFor(sh.Role)
                             },
                             Check = HeadingCheckFor(sh),
                             Reveal = "A1:" + sh.LastCol + "2"
                         }).ToList(),
                         "رنگ زبانهٔ {0} برگ",
                         "Tab colours for {0} sheets"))
                tiers.Add(new List<CompiledStage> { stage });
            foreach (var stage in SheetBatchStages(spec,
                         "ds-print", "page.setup",
                         sheets.Select(sh => new SheetBatchItem
                         {
                             Sheet = sh.Sheet,
                             Args = new JObject
                             {
                                 ["sheet"] = sh.Sheet,
                                 ["orientation"] = DesignSystem
                                     .OrientationFor(sh.Fields),
                                 ["fitWide"] = 1,
                                 ["fitTall"] = 0,
                                 ["repeatRows"] = "$" + HeaderRow +
                                     ":$" + HeaderRow,
                                 ["footer"] = spec.IsPersian
                                     ? "&A — صفحه &P از &N"
                                     : "&A — Page &P of &N",
                                 ["gridlines"] = false
                             },
                             Check = HeadingCheckFor(sh),
                             Reveal = "A1:" + sh.LastCol + "2"
                         }).ToList(),
                         "تنظیم چاپ {0} برگ",
                         "Print setup for {0} sheets"))
                tiers.Add(new List<CompiledStage> { stage });
            foreach (var stage in SheetBatchStages(spec,
                         "ds-band", "conditional.formula",
                         sheets.Select(sh =>
                             BandingBatchItem(sh)).ToList(),
                         "ردیف‌های یکی‌درمیان {0} برگ",
                         "Banded rows of {0} sheets"))
                tiers.Add(new List<CompiledStage> { stage });
            // Negative-balance highlights batch across sheets
            // too (cycle10): ds-neg was 9 of fuel's stages and
            // one all-or-nothing tier at the cap; each
            // conditional.cell_value items chunk is now its
            // own tier, so a later chunk can drop without
            // losing the earlier sheets.
            foreach (var stage in BatchGuardStages(spec,
                         sheets.SelectMany((sh, i) =>
                             NegativeStages(spec, sh, i)).ToList(),
                         "ds-neg",
                         "برجسته‌کردن باقی منفی در {0} برگ",
                         "Highlight negative balances in {0} sheets"))
                tiers.Add(new List<CompiledStage> { stage });
            // Header design is the visible face of the build; typed
            // validation stages are droppable additions. On a large
            // template (fuel: 28 typeval stages) they starved the
            // whole header tier while 1-stage tab tiers landed.
            // Yield typeval/req/uniq from the end until headers fit.
            while (headerBatchStages.Count > 0 &&
                   plan.Stages.Count + precedingTierStages +
                       headerBatchStages.Count + 1 > MaxCompiledStages)
            {
                int drop = plan.Stages.FindLastIndex(st =>
                    st.Id.StartsWith("db-typeval-", StringComparison.Ordinal));
                if (drop < 0)
                    drop = plan.Stages.FindLastIndex(st =>
                        st.Id.StartsWith("db-req-", StringComparison.Ordinal));
                if (drop < 0)
                    drop = plan.Stages.FindLastIndex(st =>
                        st.Id.StartsWith("db-uniq-", StringComparison.Ordinal));
                if (drop < 0)
                    drop = plan.Stages.FindLastIndex(st =>
                        st.Id.StartsWith("db-jalali-", StringComparison.Ordinal));
                if (drop < 0)
                    drop = plan.Stages.FindLastIndex(st =>
                        st.Id.StartsWith("db-leave-", StringComparison.Ordinal));
                if (drop < 0) break;
                plan.Stages.RemoveAt(drop);
            }
            var dropped = new List<string>();
            foreach (var tier in tiers)
            {
                if (tier.Count == 0) continue;
                if (plan.Stages.Count + tier.Count <= MaxCompiledStages)
                    plan.Stages.AddRange(tier);
                else
                    dropped.AddRange(tier.Select(s => s.Id));
            }
            if (dropped.Count > 0)
                plan.Warnings.Add(spec.IsPersian
                    ? dropped.Count + " مرحلهٔ طراحی به‌علت سقف " +
                      MaxCompiledStages + " مرحله حذف شد: " +
                      string.Join("، ", dropped.Take(8).ToArray()) +
                      (dropped.Count > 8 ? "…" : "")
                    : dropped.Count + " design stage(s) omitted at the " +
                      MaxCompiledStages + "-stage cap: " +
                      string.Join(", ", dropped.Take(8).ToArray()) +
                      (dropped.Count > 8 ? "…" : ""));
        }

        /// <summary>
        /// v0.3 build order: row formulas and totals land WITH each
        /// sheet, not in a late design band. Ali's real-Excel log:
        /// shop stopped at stage 133 and fuel_station at 240 with
        /// formulas/totals still pending, so the sheets that did
        /// exist had no working sums. Reorder (stable, same stage
        /// set, cap logic above unchanged):
        /// - per entity sheet: create, then its seed/fill-down row
        ///   formulas, then its totals label+SUM rows;
        /// - aggregate (stock) formulas need every movement sheet,
        ///   so they move to right after the last entity create,
        ///   followed by totals rows that sum an aggregate column
        ///   (their expected-value check would read 0 before the
        ///   aggregate fill) and then the summary create (metrics
        ///   may sum aggregate columns);
        /// - everything else keeps its relative order.
        /// Dependency safety: lookup/autoFrom targets precede their
        /// dependents (DependencyOrder), totals SUM only their own
        /// sheet, and format/validation/CF stages that follow a
        /// fill apply to the same ranges as before.
        /// </summary>
        private static void ReorderStagesForEarlyFormulas(
            DatabaseSpec spec, CompiledDatabasePlan plan)
        {
            if (plan == null || plan.Stages.Count < 2) return;
            // Totals groups (label + per-field SUMs of one row)
            // that sum an aggregate column must wait for the
            // aggregate fill; all other totals go early.
            var aggregateTotalsGroups = new HashSet<string>(
                StringComparer.Ordinal);
            foreach (var stage in plan.Stages)
            {
                string group, fieldKey;
                int sheetIndex;
                if (!TryParseTotalsStage(stage.Id, out sheetIndex,
                        out group, out fieldKey) ||
                    fieldKey == null ||
                    sheetIndex < 0 || sheetIndex >= plan.Sheets.Count)
                    continue;
                var entity = spec.Entities.FirstOrDefault(e =>
                    string.Equals(e.Sheet, plan.Sheets[sheetIndex],
                        StringComparison.OrdinalIgnoreCase));
                if (entity == null) continue;
                // Batched totals stage: the id names only the
                // first cell's field, so scan every cell's field
                // key — a row summing an aggregate in any cell
                // must wait for the aggregate fill.
                var keys = new List<string> { fieldKey };
                var cells = stage.Args == null ? null
                    : stage.Args["cells"] as JArray;
                if (cells != null)
                    foreach (var cell in cells.OfType<JObject>())
                    {
                        string key = (string)cell["field"];
                        if (!string.IsNullOrEmpty(key)) keys.Add(key);
                    }
                if (keys.Any(key => entity.Fields.Any(f =>
                        f.Key == key && f.IsAggregate)))
                    aggregateTotalsGroups.Add(group);
            }

            var earlyBySheet = new Dictionary<string,
                List<CompiledStage>>(StringComparer.OrdinalIgnoreCase);
            var afterLastCreate = new List<CompiledStage>();
            var summaryCreate = new List<CompiledStage>();
            var moved = new HashSet<CompiledStage>();
            foreach (var stage in plan.Stages)
            {
                string id = stage.Id ?? "";
                if (id == "db-summary")
                {
                    summaryCreate.Add(stage); moved.Add(stage);
                    continue;
                }
                if (id.StartsWith("db-aggregate-",
                        StringComparison.Ordinal))
                {
                    afterLastCreate.Add(stage); moved.Add(stage);
                    continue;
                }
                string group, fieldKey;
                int sheetIndex;
                bool isTotals = TryParseTotalsStage(id,
                    out sheetIndex, out group, out fieldKey);
                bool isRowFormula =
                    id.StartsWith("db-seed-", StringComparison.Ordinal) ||
                    id.StartsWith("db-fill-", StringComparison.Ordinal);
                if (!isTotals && !isRowFormula) continue;
                if (isTotals && aggregateTotalsGroups.Contains(group))
                {
                    afterLastCreate.Add(stage); moved.Add(stage);
                    continue;
                }
                string sheet = stage.RevealSheet;
                if (string.IsNullOrEmpty(sheet)) continue;
                List<CompiledStage> list;
                if (!earlyBySheet.TryGetValue(sheet, out list))
                    earlyBySheet[sheet] = list =
                        new List<CompiledStage>();
                list.Add(stage); moved.Add(stage);
            }
            if (moved.Count == 0) return;

            CompiledStage lastEntityCreate = null;
            foreach (var stage in plan.Stages)
                if ((stage.Id ?? "").StartsWith("db-create-",
                        StringComparison.Ordinal))
                    lastEntityCreate = stage;

            var result = new List<CompiledStage>(plan.Stages.Count);
            foreach (var stage in plan.Stages)
            {
                if (moved.Contains(stage)) continue;
                result.Add(stage);
                string id = stage.Id ?? "";
                if (stage.Tool == "create_data_table" &&
                    !string.IsNullOrEmpty(stage.RevealSheet))
                {
                    List<CompiledStage> early;
                    if (earlyBySheet.TryGetValue(stage.RevealSheet,
                            out early))
                        result.AddRange(early);
                }
                if (object.ReferenceEquals(stage, lastEntityCreate))
                {
                    result.AddRange(afterLastCreate);
                    result.AddRange(summaryCreate);
                }
            }
            if (lastEntityCreate == null)
            {
                result.AddRange(afterLastCreate);
                result.AddRange(summaryCreate);
            }
            // Defensive: a reorder bug must never drop or duplicate
            // a stage — fall back to the authored order.
            if (result.Count != plan.Stages.Count ||
                result.Distinct().Count() != plan.Stages.Count)
                return;
            plan.Stages = result;
        }

        /// <summary>Parse ds-totals-label-{i}[-{r}] /
        /// ds-totals-{i}-{fieldKey}[-{r}] (never ds-totals-style-*).
        /// Group = "{i}:{r}" so a label and its SUMs move together.</summary>
        private static bool TryParseTotalsStage(string id,
            out int sheetIndex, out string group, out string fieldKey)
        {
            sheetIndex = -1; group = null; fieldKey = null;
            if (string.IsNullOrEmpty(id) ||
                !id.StartsWith("ds-totals-", StringComparison.Ordinal) ||
                id.StartsWith("ds-totals-style-",
                    StringComparison.Ordinal))
                return false;
            string rest = id.Substring("ds-totals-".Length);
            bool label = rest.StartsWith("label-",
                StringComparison.Ordinal);
            if (label) rest = rest.Substring("label-".Length);
            int dash = rest.IndexOf('-');
            string indexText = dash < 0 ? rest
                : rest.Substring(0, dash);
            if (!int.TryParse(indexText,
                    NumberStyles.None, CultureInfo.InvariantCulture,
                    out sheetIndex))
                return false;
            string tail = dash < 0 ? "" : rest.Substring(dash + 1);
            if (label)
            {
                group = sheetIndex + ":" + tail;
                return true;
            }
            // Field keys are lowercase ASCII with underscores; a
            // trailing -{digits} is the totals-row suffix.
            fieldKey = tail;
            string rowSuffix = "";
            int lastDash = tail.LastIndexOf('-');
            if (lastDash > 0)
            {
                string maybeRow = tail.Substring(lastDash + 1);
                int row;
                if (int.TryParse(maybeRow, NumberStyles.None,
                        CultureInfo.InvariantCulture, out row))
                {
                    fieldKey = tail.Substring(0, lastDash);
                    rowSuffix = maybeRow;
                }
            }
            group = sheetIndex + ":" + rowSuffix;
            return fieldKey.Length > 0;
        }

        private static JObject HeadingCheckFor(DesignSheet sh)
        {
            return new JObject
            {
                ["kind"] = "heading", ["sheet"] = sh.Sheet,
                ["address"] = "A1:" + sh.LastCol + "1", ["text"] = sh.Title
            };
        }

        private static CompiledStage CapabilityStage(DatabaseSpec spec, DesignSheet sh, string id,
            string capability, JObject args, string description, string reveal)
        {
            return new CompiledStage
            {
                Id = id, Description = description, Tool = "execute_office_capability", Cosmetic = true,
                Args = new JObject { ["capability"] = capability, ["args"] = args },
                Checks = new JArray(HeadingCheckFor(sh)),
                RevealSheet = sh.Sheet, RevealAddress = reveal
            };
        }

        private static CompiledStage FormatStage(DesignSheet sh, string id, string description,
            string address, JObject style, JObject check)
        {
            style["sheet"] = sh.Sheet;
            style["address"] = address;
            return new CompiledStage
            {
                Id = id, Description = description, Tool = "format_range", Args = style, Cosmetic = true,
                Checks = new JArray(check), RevealSheet = sh.Sheet, RevealAddress = address
            };
        }

        // One design-format stage per sheet (cycle8 speed):
        // header, title banner, totals-row style and (on the
        // summary sheet) value/label/note styling were five
        // separate format_range stages per sheet — half the
        // design band of a fuel build (10 sheets x hdr/title/
        // totals-style) paid a full stage round trip (reveal,
        // pace yield, apply, journal, deferred verify) each
        // for a one-row paint. They ride ONE ranges stage now,
        // exactly like db-format: executor validates every
        // item before the first write, checks stay exact per
        // item, and the merged items land at header priority
        // instead of dropping at the cap while paint landed.
        // Extras that would break the 12-check stage bound
        // stay separate stages (leftover), never dropped here.
        private static CompiledStage HeaderDesignStage(
            DatabaseSpec spec, DesignSheet sh, int i,
            List<CompiledStage> extras,
            List<CompiledStage> leftover)
        {
            string headerAddress = "A" + HeaderRow + ":" +
                sh.LastCol + HeaderRow;
            var ranges = new JArray(
                new JObject
                {
                    ["address"] = headerAddress,
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.HeaderFontSize, ["bold"] = true,
                    ["fillColor"] = DesignSystem.Accent, ["fontColor"] = DesignSystem.AccentInk,
                    ["horizontalAlignment"] = "center", ["verticalAlignment"] = "center",
                    ["wrapText"] = true, ["border"] = "thin"
                },
                new JObject
                {
                    ["address"] = "A1:" + sh.LastCol + "1",
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.TitleFontSize, ["bold"] = true,
                    ["fillColor"] = DesignSystem.AccentTint, ["fontColor"] = DesignSystem.Accent,
                    ["horizontalAlignment"] = "center", ["verticalAlignment"] = "center",
                    ["border"] = "thin"
                });
            var checks = new JArray(
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "A" + HeaderRow,
                    ["bold"] = true, ["fontSize"] = DesignSystem.HeaderFontSize,
                    ["horizontalAlignment"] = "center", ["wrapText"] = true
                },
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "A1",
                    ["bold"] = true, ["fontSize"] = DesignSystem.TitleFontSize,
                    ["horizontalAlignment"] = "center"
                });
            if (extras != null)
                foreach (var extra in extras)
                {
                    int extraChecks = extra.Checks == null
                        ? 0 : extra.Checks.Count;
                    if (checks.Count + extraChecks > 12 ||
                        ranges.Count >= 32)
                    {
                        leftover.Add(extra);
                        continue;
                    }
                    var item = (JObject)extra.Args.DeepClone();
                    item.Remove("sheet");
                    ranges.Add(item);
                    foreach (var check in extra.Checks)
                        checks.Add(check.DeepClone());
                }
            return new CompiledStage
            {
                Id = "ds-hdr-" + i,
                Description = spec.IsPersian
                    ? "طراحی عنوان و سرستون‌های «" + sh.Sheet + "»"
                    : "Design title and headers of \"" +
                      sh.Sheet + "\"",
                Tool = "format_range",
                Cosmetic = true,
                Args = new JObject
                {
                    ["sheet"] = sh.Sheet,
                    ["address"] = headerAddress,
                    ["ranges"] = ranges
                },
                Checks = checks,
                RevealSheet = sh.Sheet,
                RevealAddress = headerAddress
            };
        }

        // Pack per-sheet header-design stages (and design
        // leftovers) across sheets (cycle13 speed). A unit
        // is one original stage: its ranges items (sheet
        // injected per item) and its checks move together,
        // authored order is preserved, and first-fit bin
        // packing under checks<=12, items<=32 and an
        // estimated 10,000-cell ceiling (the apply cap)
        // keeps every chunk applicable exactly as the
        // per-sheet stages were. A single-unit chunk keeps
        // the original stage byte-for-byte, so a
        // single-sheet spec compiles exactly as before.
        // Ids keep the ds-hdr- prefix.
        private static List<CompiledStage> BatchHeaderStages(
            DatabaseSpec spec,
            List<CompiledStage> headerStages,
            List<CompiledStage> leftover)
        {
            var units = new List<CompiledStage>();
            if (headerStages != null) units.AddRange(headerStages);
            if (leftover != null) units.AddRange(leftover);
            var stages = new List<CompiledStage>();
            if (units.Count == 0) return stages;
            var unitItems = new List<List<JObject>>();
            var unitCells = new List<long>();
            foreach (var unit in units)
            {
                var items = new List<JObject>();
                long cells = 0;
                var ranges = unit.Args == null ? null
                    : unit.Args["ranges"] as JArray;
                if (ranges != null)
                    foreach (var token in ranges)
                    {
                        var item = token as JObject;
                        if (item == null) continue;
                        var clone = (JObject)item.DeepClone();
                        if (clone["sheet"] == null)
                            clone["sheet"] =
                                (string)unit.Args["sheet"];
                        items.Add(clone);
                        cells += RangeCellEstimate(
                            (string)clone["address"]);
                    }
                else if (unit.Args != null)
                {
                    // Leftover FormatStage: args ARE the item.
                    items.Add((JObject)unit.Args.DeepClone());
                    cells += RangeCellEstimate(
                        (string)unit.Args["address"]);
                }
                unitItems.Add(items);
                unitCells.Add(cells);
            }
            var chunks = new List<List<int>>();
            var chunkChecks = new List<int>();
            var chunkItems = new List<int>();
            var chunkCells = new List<long>();
            for (int u = 0; u < units.Count; u++)
            {
                int checks = units[u].Checks == null
                    ? 0 : units[u].Checks.Count;
                int placed = -1;
                for (int c = 0; c < chunks.Count; c++)
                    if (chunkChecks[c] + checks <= 12 &&
                        chunkItems[c] + unitItems[u].Count <= 32 &&
                        chunkCells[c] + unitCells[u] <= 10000)
                    { placed = c; break; }
                if (placed < 0)
                {
                    placed = chunks.Count;
                    chunks.Add(new List<int>());
                    chunkChecks.Add(0);
                    chunkItems.Add(0);
                    chunkCells.Add(0);
                }
                chunks[placed].Add(u);
                chunkChecks[placed] += checks;
                chunkItems[placed] += unitItems[u].Count;
                chunkCells[placed] += unitCells[u];
            }
            for (int c = 0; c < chunks.Count; c++)
            {
                var chunk = chunks[c];
                if (chunk.Count == 1)
                {
                    stages.Add(units[chunk[0]]);
                    continue;
                }
                var ranges = new JArray();
                var checks = new JArray();
                var sheets = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (int u in chunk)
                {
                    foreach (var item in unitItems[u])
                    {
                        ranges.Add(item);
                        string sheet = (string)item["sheet"];
                        if (!string.IsNullOrEmpty(sheet))
                            sheets.Add(sheet);
                    }
                    if (units[u].Checks != null)
                        foreach (var check in units[u].Checks)
                            checks.Add(check.DeepClone());
                }
                string firstSheet =
                    (string)ranges[0]["sheet"];
                string firstAddress =
                    (string)ranges[0]["address"];
                stages.Add(new CompiledStage
                {
                    Id = "ds-hdr-batch-" + c,
                    Description = string.Format(
                        CultureInfo.InvariantCulture,
                        spec.IsPersian
                            ? "طراحی عنوان و سرستون‌های {0} برگ"
                            : "Design title and headers of {0} sheets",
                        sheets.Count),
                    Tool = "format_range",
                    Cosmetic = true,
                    Args = new JObject
                    {
                        ["sheet"] = firstSheet,
                        ["address"] = firstAddress,
                        ["ranges"] = ranges
                    },
                    Checks = checks,
                    RevealSheet = firstSheet,
                    RevealAddress = firstAddress
                });
            }
            return stages;
        }

        // Cells in an A1 range estimate for batch packing;
        // an unparseable address estimates at the whole
        // apply cap so it never packs beside anything.
        private static long RangeCellEstimate(string address)
        {
            if (string.IsNullOrEmpty(address)) return 10000;
            string[] parts = address.Trim().Trim('$')
                .Split(':');
            long total = 1;
            int firstCol = -1, firstRow = -1;
            for (int p = 0; p < parts.Length && p < 2; p++)
            {
                string part = parts[p].Replace("$", "");
                int i = 0, col = 0;
                while (i < part.Length &&
                       part[i] >= 'A' && part[i] <= 'Z')
                { col = col * 26 + (part[i] - 'A' + 1); i++; }
                int row;
                if (col == 0 || i >= part.Length ||
                    !int.TryParse(part.Substring(i), out row))
                    return 10000;
                if (p == 0) { firstCol = col; firstRow = row; }
                else
                    total = (long)(Math.Abs(col - firstCol) + 1) *
                            (Math.Abs(row - firstRow) + 1);
            }
            return total;
        }

        private static List<CompiledStage> SummaryValueStages(DatabaseSpec spec,
            List<DesignSheet> sheets)
        {
            var stages = new List<CompiledStage>();
            var sh = sheets.FirstOrDefault(x => x.Role == "summary");
            if (sh == null || spec.Summary == null) return stages;
            int kept = KeptSummaryMetrics(spec).Count;
            if (kept == 0) return stages;
            // Kept rows only: formatting to Metrics.Count painted
            // the note row (and rows past the table) as values
            // whenever zero-filler metrics were dropped.
            int lastMetric = HeaderRow + kept;
            string address = "B" + DataStartRow + ":B" + lastMetric;
            stages.Add(FormatStage(sh, "ds-summary-value",
                spec.IsPersian ? "برجسته‌کردن مقدارهای گزارش" : "Highlight summary values",
                address,
                new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.BodyFontSize, ["bold"] = true,
                    ["fillColor"] = DesignSystem.AccentTint, ["fontColor"] = DesignSystem.Ink,
                    ["horizontalAlignment"] = "right", ["verticalAlignment"] = "center",
                    ["border"] = "thin"
                },
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "B" + DataStartRow,
                    ["bold"] = true, ["horizontalAlignment"] = "right"
                }));
            // Metric labels follow reading direction.
            string labels = "A" + DataStartRow + ":A" + lastMetric;
            stages.Add(FormatStage(sh, "ds-summary-label",
                spec.IsPersian ? "تراز عنوان‌های گزارش" : "Align summary labels",
                labels,
                new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.BodyFontSize, ["fontColor"] = DesignSystem.Ink,
                    ["horizontalAlignment"] = DesignSystem.StartAlignment(spec.IsPersian),
                    ["verticalAlignment"] = "center", ["border"] = "thin"
                },
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "A" + DataStartRow,
                    ["horizontalAlignment"] = DesignSystem.StartAlignment(spec.IsPersian)
                }));
            return stages;
        }

        private static List<CompiledStage> SummaryNoteStages(DatabaseSpec spec,
            List<DesignSheet> sheets)
        {
            var stages = new List<CompiledStage>();
            var sh = sheets.FirstOrDefault(x => x.Role == "summary");
            if (sh == null || spec.Summary == null || !spec.SampleData) return stages;
            int noteRow = HeaderRow + KeptSummaryMetrics(spec).Count + 1;
            string address = "A" + noteRow + ":B" + noteRow;
            stages.Add(FormatStage(sh, "ds-summary-note",
                spec.IsPersian ? "طراحی یادداشت گزارش" : "Design summary note",
                address,
                new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.SmallFontSize, ["italic"] = true,
                    ["fontColor"] = DesignSystem.Muted,
                    ["horizontalAlignment"] = DesignSystem.StartAlignment(spec.IsPersian),
                    ["verticalAlignment"] = "center", ["wrapText"] = true,
                    // Long Persian note in a narrow value column:
                    // AutoFit the row to its wrapped height instead
                    // of clipping at the default row height.
                    ["autofitRows"] = true
                },
                new JObject
                {
                    ["kind"] = "format", ["sheet"] = sh.Sheet, ["address"] = "A" + noteRow,
                    ["italic"] = true, ["fontSize"] = DesignSystem.SmallFontSize,
                    ["wrapText"] = true
                }));
            return stages;
        }

        /// <summary>
        /// Totals row below the capacity area (separator row, then totals):
        /// label + live SUM per total field + bold tinted style. Skipped when
        /// the expected sample total cannot be computed in code (the design
        /// object still carries the row for the builder hook).
        /// </summary>
        /// <summary>Sample-row value of a field, resolving a computed
        /// autoFrom helper (unit) through its lookup key into the
        /// catalogue rows. Null when unresolvable.</summary>
        private static JToken ResolveFieldToken(DatabaseSpec spec,
            DbEntity entity, JObject row, string key)
        {
            if (entity == null || row == null || key == null) return null;
            var field = entity.Field(key);
            return field == null ? row[key]
                : ResolveRowToken(spec, entity, row, field);
        }

        private static JToken ResolveRowToken(DatabaseSpec spec,
            DbEntity entity, JObject row, DbField field)
        {
            var token = row[field.Key];
            if (token != null && token.Type != JTokenType.Null)
                return token;
            if (field.AutoFromEntity == null) return token;
            var target = spec.Entity(field.AutoFromEntity);
            if (target == null) return token;
            var lookup = entity.Fields.FirstOrDefault(f =>
                f.Type == "lookup" && f.LookupEntity == target.Key &&
                f.LookupField == field.AutoFromMatchField);
            if (lookup == null) return token;
            var key = row[lookup.Key];
            if (key == null) return token;
            foreach (var targetRow in target.Rows)
            {
                var match = targetRow[field.AutoFromMatchField];
                if (match != null && string.Equals(match.ToString(),
                        key.ToString(), StringComparison.OrdinalIgnoreCase))
                    return targetRow[field.AutoFromValueField];
            }
            return token;
        }

        private static List<List<CompiledStage>> TotalsStages(
            DatabaseSpec spec, DesignSheet sh, int i,
            List<CompiledStage> styleStages)
        {
            var rows = new List<List<CompiledStage>>();
            if (sh.Entity == null) return rows;
            var entity = sh.Entity;
            // id is a filled-down sequence (1..capacity): summing it
            // totals the capacity, and its expected value is 0, so a
            // correct build failed its own totals postcondition.
            var totalFields = entity.Fields.Where(
                f => f.Total && f.IsNumeric && f.Type != "id" && f.Key != "id" &&
                     !AccountingSemantics.IsCumulative(entity, f)).ToList();
            if (totalFields.Count == 0) return rows;

            // Accounting semantics: cancelled/returned rows never enter a
            // total; mixed-currency money gets one totals row per currency
            // (never افغانی+دالر in one SUM) and mixed-unit quantity one
            // row per unit (never دانه+کیلو+لیتر in one SUM). Other
            // totals ride the first row only. Row spec: label, kind
            // (plain|currency|unit), criteria value.
            var currency = AccountingSemantics.CurrencyField(entity);
            bool splitCurrency = currency != null &&
                                 totalFields.Any(f => AccountingSemantics.IsMoneyLike(entity, f));
            var unit = AccountingSemantics.UnitField(entity);
            bool splitUnit = unit != null &&
                             totalFields.Any(f =>
                                 AccountingSemantics.IsQuantityLike(entity, f));
            var rowSpecs = new List<string[]>();
            if (!splitCurrency && !splitUnit)
                rowSpecs.Add(new[] { spec.IsPersian ? "مجموع" : "Total",
                                     "plain", null });
            else
            {
                if (splitUnit && !splitCurrency &&
                    totalFields.Any(f =>
                        !AccountingSemantics.IsQuantityLike(entity, f)))
                    rowSpecs.Add(new[] { spec.IsPersian ? "مجموع" : "Total",
                                         "plain", null });
                if (splitCurrency)
                {
                    foreach (string choice in currency.Choices)
                        rowSpecs.Add(new[] {
                            (spec.IsPersian ? "مجموع " : "Total ") + choice,
                            "currency", choice });
                    // Blank واحد پول rows belong to no per-currency
                    // total; without this row their money vanished
                    // from every total. A required currency can
                    // never be blank: that row is zero filler.
                    if (!currency.Required)
                        rowSpecs.Add(new[] {
                            (spec.IsPersian ? "مجموع واحد پول خالی"
                                            : "Total currency blank"),
                            "currency", "" });
                }
                if (splitUnit)
                {
                    foreach (string choice in unit.Choices)
                        rowSpecs.Add(new[] {
                            (spec.IsPersian ? "مجموع " : "Total ") + choice,
                            "unit", choice });
                    if (!unit.Required)
                        rowSpecs.Add(new[] {
                            (spec.IsPersian ? "مجموع واحد خالی"
                                            : "Total unit blank"),
                            "unit", "" });
                }
            }

            // Expected sample values per (row, field); null = skip totals
            // entirely (uncomputable typed sample, previous behaviour).
            var expected = new Dictionary<string, double>();
            for (int r = 0; r < rowSpecs.Count; r++)
                foreach (var field in totalFields)
                {
                    bool money = AccountingSemantics.IsMoneyLike(entity, field);
                    bool quantity =
                        AccountingSemantics.IsQuantityLike(entity, field);
                    string kind = rowSpecs[r][1];
                    bool eligible = kind == "currency" ? money
                        : kind == "unit" ? quantity
                        : !(splitCurrency && money) &&
                          !(splitUnit && quantity);
                    // Unit-free/money-free totals ride the first row
                    // when there is no plain row for them.
                    if (!eligible && r == 0 && kind != "plain" &&
                        !(splitCurrency && money) &&
                        !(splitUnit && quantity))
                        eligible = true;
                    if (!eligible) continue;
                    double sum = 0;
                    foreach (var row in entity.Rows)
                    {
                        if (AccountingSemantics.IsExcludedRow(entity, row)) continue;
                        if ((kind == "currency" && money) ||
                            (kind == "unit" && quantity))
                        {
                            // The unit helper is computed (autoFrom):
                            // sample rows carry no token, so resolve
                            // it through the item lookup or every
                            // per-unit expected total is 0 and the
                            // totals postcondition fails a correct
                            // build.
                            var token = ResolveRowToken(spec, entity, row,
                                kind == "currency" ? currency : unit);
                            string dimensionText = token == null ||
                                token.Type == JTokenType.Null
                                ? "" : token.ToString().Trim();
                            if (!string.Equals(dimensionText,
                                    rowSpecs[r][2],
                                    StringComparison.OrdinalIgnoreCase))
                                continue;
                        }
                        if (field.IsComputed)
                        {
                            double v;
                            if (TryEvaluateFormula(spec, entity, field, row, out v)) sum += v;
                        }
                        else
                        {
                            var token = row[field.Key];
                            if (token == null || token.Type == JTokenType.Null) continue;
                            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                                return rows;
                            sum += Convert.ToDouble(token, CultureInfo.InvariantCulture);
                        }
                    }
                    // Overflowing totals read #NUM! in Excel;
                    // never carry an Infinity expected value.
                    if (!double.IsNaN(sum) &&
                        !double.IsInfinity(sum))
                        expected[r + ":" + field.Key] = sum;
                }

            var labelField = entity.Fields.FirstOrDefault(f => !totalFields.Contains(f));
            for (int r = 0; r < rowSpecs.Count; r++)
            {
                var stages = new List<CompiledStage>();
                int totalsRow = sh.DataEnd + 2 + r;
                string suffix = rowSpecs.Count > 1 ? "-" + r : "";
                // Label + every SUM of the row batch into ONE
                // insert_formula cells stage (per-field totals
                // stages were 41 of fuel_station's 240): checks
                // stay exact per cell (label value, formula +
                // expected value), chunked to the 12-check bound.
                // Each cell carries its field key so the
                // early-formulas reorder can still tell a row
                // summing an aggregate column (must wait for the
                // aggregate fill) from a plain row.
                var rowCells = new List<Tuple<JObject, JObject, string>>();
                if (labelField != null)
                {
                    string cell = ColumnLetter(entity.FieldIndex(labelField.Key) + 1) + totalsRow;
                    rowCells.Add(Tuple.Create(
                        new JObject
                        {
                            ["address"] = cell,
                            ["field"] = labelField.Key,
                            ["value"] = rowSpecs[r][0]
                        },
                        new JObject
                        {
                            ["kind"] = "cell_value", ["sheet"] = sh.Sheet,
                            ["address"] = cell, ["value"] = rowSpecs[r][0]
                        },
                        labelField.Label));
                }
                foreach (var field in totalFields)
                {
                    double want;
                    if (!expected.TryGetValue(r + ":" + field.Key, out want)) continue;
                    string col = ColumnLetter(entity.FieldIndex(field.Key) + 1);
                    string cell = col + totalsRow;
                    var criteria = ExclusionCriteria(entity);
                    if (rowSpecs[r][1] == "currency" &&
                        AccountingSemantics.IsMoneyLike(entity, field))
                        criteria.Add(new KeyValuePair<string, string>(
                            ColumnLetter(entity.FieldIndex(currency.Key) + 1),
                            rowSpecs[r][2]));
                    if (rowSpecs[r][1] == "unit" &&
                        AccountingSemantics.IsQuantityLike(entity, field))
                        criteria.Add(new KeyValuePair<string, string>(
                            ColumnLetter(entity.FieldIndex(unit.Key) + 1),
                            rowSpecs[r][2]));
                    string formula = criteria.Count == 0
                        ? "=SUM(" + col + DataStartRow + ":" + col + sh.DataEnd + ")"
                        // Own-sheet totals must not carry a sheet qualifier:
                        // Excel normalizes it away in Range.Formula read-back,
                        // so the exact-formula postcondition could never pass.
                        : FormulaCatalog.SumIfsLocal(col, DataStartRow, sh.DataEnd, criteria);
                    rowCells.Add(Tuple.Create(
                        new JObject
                        {
                            ["address"] = cell,
                            ["field"] = field.Key,
                            ["formula"] = formula
                        },
                        new JObject
                        {
                            ["kind"] = "formula", ["sheet"] = sh.Sheet, ["address"] = cell,
                            ["formula"] = formula, ["value"] = want
                        },
                        field.Label));
                }
                for (int chunk = 0; chunk < rowCells.Count; chunk += 12)
                {
                    int chunkLast = Math.Min(rowCells.Count - 1,
                        chunk + 11);
                    var cells = new JArray();
                    var checks = new JArray();
                    for (int k = chunk; k <= chunkLast; k++)
                    {
                        cells.Add(rowCells[k].Item1);
                        checks.Add(rowCells[k].Item2);
                    }
                    string firstField = (string)rowCells[chunk]
                        .Item1["field"];
                    string labels = string.Join(", ",
                        rowCells.Skip(chunk)
                            .Take(chunkLast - chunk + 1)
                            .Select(x => x.Item3).ToArray());
                    stages.Add(new CompiledStage
                    {
                        Id = "ds-totals-" + i + "-" + firstField +
                             suffix +
                             (chunk == 0 ? "" : "-" + chunk),
                        Description = spec.IsPersian
                            ? "ردیف مجموع «" + sh.Sheet + "»: " + labels
                            : "Totals row of \"" + sh.Sheet +
                              "\": " + labels,
                        Tool = "insert_formula",
                        Args = new JObject
                        {
                            ["sheet"] = sh.Sheet,
                            ["address"] = (string)rowCells[chunk]
                                .Item1["address"],
                            ["cells"] = cells
                        },
                        Checks = checks,
                        RevealSheet = sh.Sheet,
                        RevealAddress = (string)rowCells[chunk]
                            .Item1["address"]
                    });
                }
                // One style stage for all totals rows (per-unit
                // splits make 9 rows; a style stage each starved
                // the 160-stage plan). Currency-split rows keep
                // their own stage: each wears its currency format.
                // Only the style stage is deferred to the last row;
                // the totals row itself must still be emitted.
                if (!splitCurrency && r < rowSpecs.Count - 1)
                {
                    if (stages.Count > 0) rows.Add(stages);
                    continue;
                }
                string address = splitCurrency
                    ? "A" + totalsRow + ":" + sh.LastCol + totalsRow
                    : "A" + (sh.DataEnd + 2) + ":" + sh.LastCol + totalsRow;
                var style = new JObject
                {
                    ["fontName"] = DesignSystem.FontFor(spec.IsPersian),
                    ["fontSize"] = DesignSystem.BodyFontSize, ["bold"] = true,
                    ["fillColor"] = DesignSystem.AccentTint, ["fontColor"] = DesignSystem.Ink,
                    ["horizontalAlignment"] = "right", ["verticalAlignment"] = "center",
                    ["border"] = "thin"
                };
                var formats = totalFields.Select(f => NumberFormatFor(spec, entity, f)).Distinct().ToList();
                // Split-currency totals row: its money cells wear that
                // row's currency, not the generic mixed format.
                if (rowSpecs[r][1] == "currency" &&
                    totalFields.All(f => AccountingSemantics.IsMoneyLike(entity, f)))
                {
                    string rowFormat = DesignSystem.MoneyFormatForCurrency(
                        spec, rowSpecs[r][2]);
                    if (rowFormat != null) formats = new List<string> { rowFormat };
                }
                if (formats.Count == 1 && formats[0] != null) style["numberFormat"] = formats[0];
                styleStages.Add(FormatStage(sh, "ds-totals-style-" + i + suffix,
                    spec.IsPersian ? "طراحی ردیف مجموع «" + sh.Sheet + "»"
                                   : "Design totals row of \"" + sh.Sheet + "\"",
                    address, style,
                    new JObject
                    {
                        ["kind"] = "format", ["sheet"] = sh.Sheet,
                        ["address"] = ColumnLetter(entity.FieldIndex(totalFields[0].Key) + 1) +
                            (splitCurrency ? totalsRow : sh.DataEnd + 2),
                        ["bold"] = true, ["horizontalAlignment"] = "right"
                    }));
                if (stages.Count > 0) rows.Add(stages);
            }
            return rows;
        }

        private static SheetBatchItem BandingBatchItem(
            DesignSheet sh)
        {
            // Conditional banding extends past the native table (capacity rows)
            // and follows rows when the user inserts/deletes.
            string address = "A" + DataStartRow + ":" +
                sh.LastCol + sh.DataEnd;
            return new SheetBatchItem
            {
                Sheet = sh.Sheet,
                Args = new JObject
                {
                    ["sheet"] = sh.Sheet,
                    ["address"] = address,
                    ["formula"] = "=ROW()/2=ROUND(ROW()/2,0)",
                    ["fillColor"] = DesignSystem.BandFill
                },
                Check = new JObject
                {
                    ["kind"] = "no_errors",
                    ["sheet"] = sh.Sheet,
                    ["address"] = "A" + HeaderRow + ":" +
                        sh.LastCol + Math.Min(sh.DataEnd,
                            DataStartRow + 1)
                },
                Reveal = address
            };
        }

        private static List<CompiledStage> NegativeStages(DatabaseSpec spec, DesignSheet sh, int i)
        {
            // Negative computed balances (overpaid / owing) get the danger tint;
            // the red-parentheses number format carries the same signal in print.
            // stock/remaining/book_stock are excluded: the guard
            // tier's ds-negative-* rule already highlights exactly
            // those columns (ISNUMBER-guarded), so a second
            // cell_value rule on the same range was a duplicate
            // stage. Contiguous formula columns share one
            // cell_value rule over the run (identical operator).
            var stages = new List<CompiledStage>();
            if (sh.Entity == null) return stages;
            int c = 0;
            while (c < sh.Fields.Count)
            {
                var field = sh.Fields[c];
                if (field.Type != "formula" ||
                    field.Key == "stock" || field.Key == "remaining" ||
                    field.Key == "book_stock")
                {
                    c++;
                    continue;
                }
                int last = c;
                while (last + 1 < sh.Fields.Count &&
                       sh.Fields[last + 1].Type == "formula" &&
                       sh.Fields[last + 1].Key != "stock" &&
                       sh.Fields[last + 1].Key != "remaining" &&
                       sh.Fields[last + 1].Key != "book_stock")
                    last++;
                for (int chunk = c; chunk <= last; chunk += 12)
                {
                    int chunkLast = Math.Min(last, chunk + 11);
                    string firstCol = ColumnLetter(chunk + 1);
                    string lastCol = ColumnLetter(chunkLast + 1);
                    string address = firstCol + DataStartRow + ":" +
                                     lastCol + sh.DataEnd;
                    string labels = string.Join(", ",
                        sh.Fields.Skip(chunk)
                            .Take(chunkLast - chunk + 1)
                            .Select(f => f.Label).ToArray());
                    var stage = CapabilityStage(spec, sh,
                        "ds-neg-" + i + "-" + sh.Fields[chunk].Key,
                        "conditional.cell_value",
                        new JObject
                        {
                            ["sheet"] = sh.Sheet,
                            ["address"] = address,
                            ["operator"] = "lessThan",
                            ["minOrValue"] = "0",
                            ["fillColor"] = DesignSystem.DangerFill
                        },
                        (spec.IsPersian
                            ? "برجسته‌کردن باقی منفی «"
                            : "Highlight negative \"") +
                            labels + (spec.IsPersian ? "»" : "\""),
                        address);
                    var checks = new JArray();
                    for (int k = chunk; k <= chunkLast; k++)
                    {
                        string col = ColumnLetter(k + 1);
                        checks.Add(new JObject
                        {
                            ["kind"] = "no_errors",
                            ["sheet"] = sh.Sheet,
                            ["address"] = col + DataStartRow + ":" +
                                col +
                                Math.Min(sh.DataEnd, DataStartRow + 1)
                        });
                    }
                    stage.Checks = checks;
                    stages.Add(stage);
                }
                c = last + 1;
            }
            return stages;
        }

        /// <summary>Guard conditional formats the data itself asks
        /// for: duplicate unique values (IMEI sold/registered twice),
        /// blank required cells in a started row, and stock at/below
        /// its حد کمبود موجودی. Previously Required/Unique/low_stock
        /// were dead flags — nothing in Excel ever reacted to them.</summary>
        private static List<CompiledStage> GuardCfStages(
            DatabaseSpec spec, DesignSheet sh, int i)
        {
            var stages = new List<CompiledStage>();
            if (sh.Entity == null) return stages;
            var entity = sh.Entity;
            // Duplicate-unique highlight. IMEI columns are
            // excluded: UniqueImeiStages already emits the
            // status-aware duplicate rule for them, so a composed
            // spec marking imei unique got two rules on one range.
            // Blank-required highlight lives in
            // RequiredMissingStages (db-req-*, TRIM-exact); this
            // tier used to emit a second weaker copy per required
            // column. Contiguous unique columns of the same
            // jalali-ness share one rule with a column-relative
            // own-cell/range reference.
            var unique = sh.Fields
                .Select((f, idx) => new { Field = f, Index = idx })
                .Where(x => x.Field.Unique && !x.Field.IsComputed &&
                    !((x.Field.Type == "text" ||
                       x.Field.Type == "lookup") &&
                      x.Field.Key.IndexOf("imei",
                          StringComparison.OrdinalIgnoreCase) >= 0))
                .ToList();
            int u = 0;
            while (u < unique.Count)
            {
                int last = u;
                while (last + 1 < unique.Count &&
                       unique[last + 1].Index ==
                           unique[last].Index + 1 &&
                       IsJalaliField(spec, unique[last + 1].Field) ==
                           IsJalaliField(spec, unique[u].Field))
                    last++;
                for (int chunk = u; chunk <= last; chunk += 12)
                {
                    int chunkLast = Math.Min(last, chunk + 11);
                    bool merged = chunkLast > chunk;
                    var field = unique[chunk].Field;
                    string col = ColumnLetter(unique[chunk].Index + 1);
                    string lastCol = ColumnLetter(
                        unique[chunkLast].Index + 1);
                    string address = col + DataStartRow + ":" +
                                     lastCol + sh.DataEnd;
                    // SUMPRODUCT exact equality, not COUNTIF: COUNTIF
                    // reads the cell as a pattern/comparison, so code
                    // "10*40" matched "10x40" and ">5" counted every
                    // larger code — false duplicate highlighting on a
                    // clean column. "=" is literal and type-sensitive.
                    string cell = (merged ? "" : "$") + col +
                        DataStartRow;
                    string range = (merged ? "" : "$") + col +
                        "$" + DataStartRow + ":" +
                        (merged ? "" : "$") + col + "$" + sh.DataEnd;
                    string formula = IsJalaliField(spec, field)
                        ? "=AND(" + cell + "<>\"\",SUMPRODUCT(--((" +
                          range + "<>\"\")*(" +
                          CanonicalDigitsExpr(range) + "=" +
                          CanonicalDigitsExpr(cell) + ")))>1)"
                        : "=AND(" + cell + "<>\"\",SUMPRODUCT(--((" +
                          range + "<>\"\")*(" + range + "=" + cell +
                          ")))>1)";
                    string labels = string.Join(", ",
                        unique.Skip(chunk)
                            .Take(chunkLast - chunk + 1)
                            .Select(x => x.Field.Label).ToArray());
                    var stage = CfStage(spec, sh,
                        "ds-unique-" + i + "-" + field.Key, address,
                        formula,
                        spec.IsPersian
                            ? "برجسته‌کردن مقدار تکراری «" + labels + "»"
                            : "Highlight duplicate \"" + labels +
                              "\"");
                    var checks = new JArray();
                    for (int k = chunk; k <= chunkLast; k++)
                    {
                        string checkCol = ColumnLetter(
                            unique[k].Index + 1);
                        checks.Add(new JObject
                        {
                            ["kind"] = "no_errors",
                            ["sheet"] = sh.Sheet,
                            ["address"] = checkCol + DataStartRow +
                                ":" + checkCol +
                                Math.Min(sh.DataEnd, DataStartRow + 1)
                        });
                    }
                    stage.Checks = checks;
                    stages.Add(stage);
                }
                u = last + 1;
            }
            // Negative derived stock/remaining/book stock is an error
            // state (oversold, over-leaved, tank below zero): highlight
            // it even without a low_stock threshold.
            foreach (string stockKey in new[] { "stock", "remaining", "book_stock" })
            {
                var neg = entity.Field(stockKey);
                if (neg == null || !neg.IsComputed) continue;
                string negCol = ColumnLetter(entity.FieldIndex(neg.Key) + 1);
                string negAddress = negCol + DataStartRow + ":" + negCol + sh.DataEnd;
                stages.Add(CfStage(spec, sh, "ds-negative-" + i + "-" + neg.Key,
                    negAddress,
                    "=AND(ISNUMBER($" + negCol + DataStartRow + "),$" +
                    negCol + DataStartRow + "<0)",
                    spec.IsPersian
                        ? "برجسته‌کردن موجودی منفی «" + neg.Label + "»"
                        : "Highlight negative \"" + neg.Label + "\""));
            }
            // Gold item marked موجود while a live sale already counts
            // against it (or فروخته‌شده with no sale): status is typed,
            // sale_count derived — mismatch visible, since موجودی
            // weight sums by the typed status.
            var saleCount = entity.Field("sale_count");
            var statusField = entity.Field("status");
            if (saleCount != null && saleCount.IsAggregate &&
                statusField != null && statusField.Type == "choice" &&
                statusField.Choices != null &&
                statusField.Choices.Contains("موجود") &&
                statusField.Choices.Contains("فروخته‌شده"))
            {
                string scCol = ColumnLetter(entity.FieldIndex(saleCount.Key) + 1);
                string stCol = ColumnLetter(entity.FieldIndex(statusField.Key) + 1);
                string stAddress = stCol + DataStartRow + ":" + stCol + sh.DataEnd;
                stages.Add(CfStage(spec, sh, "ds-status-mismatch-" + i,
                    stAddress,
                    "=OR(AND($" + stCol + DataStartRow + "=\"موجود\",ISNUMBER($" +
                    scCol + DataStartRow + "),$" + scCol + DataStartRow + ">0)," +
                    "AND($" + stCol + DataStartRow + "=\"فروخته‌شده\",ISNUMBER($" +
                    scCol + DataStartRow + "),$" + scCol + DataStartRow + "=0))",
                    spec.IsPersian
                        ? "برجسته‌کردن ناسازگاری وضعیت جنس با فروش ثبت‌شده"
                        : "Highlight item status that disagrees with recorded sales"));
            }
            var stock = entity.Field("stock") ?? entity.Field("remaining");
            var low = entity.Field("low_stock");
            if (stock != null && low != null)
            {
                string stockCol = ColumnLetter(entity.FieldIndex(stock.Key) + 1);
                string lowCol = ColumnLetter(entity.FieldIndex(low.Key) + 1);
                string address = stockCol + DataStartRow + ":" +
                                 stockCol + sh.DataEnd;
                string formula = "=AND(ISNUMBER($" + stockCol + DataStartRow +
                    "),ISNUMBER($" + lowCol + DataStartRow + "),$" +
                    stockCol + DataStartRow + "<=$" + lowCol + DataStartRow + ")";
                stages.Add(CfStage(spec, sh, "ds-low-stock-" + i, address,
                    formula, spec.IsPersian
                        ? "برجسته‌کردن کمبود موجودی «" + sh.Sheet + "»"
                        : "Highlight low stock in \"" + sh.Sheet + "\""));
            }
            return stages;
        }

        private static CompiledStage CfStage(DatabaseSpec spec, DesignSheet sh,
            string id, string address, string formula, string description)
        {
            var stage = CapabilityStage(spec, sh, id, "conditional.formula",
                new JObject
                {
                    ["sheet"] = sh.Sheet, ["address"] = address,
                    ["formula"] = formula,
                    ["fillColor"] = DesignSystem.DangerFill
                },
                description, address);
            stage.Checks = new JArray(new JObject
            {
                ["kind"] = "no_errors", ["sheet"] = sh.Sheet,
                ["address"] = address.Split(':')[0] + ":" +
                              address.Split(':')[0]
            });
            return stage;
        }

        // ---------- helpers ----------

        private static JObject TableArgs(string sheet, string title, JArray headers, JArray rows,
            JObject design)
        {
            // Print setup is NOT applied inside create: the
            // batched ds-print stage at the END of the build
            // applies it once (PageSetup touches the printer
            // driver; doing it per sheet at create, then again
            // in design stages, was pure COM cost, and a stopped
            // build had paid it for half-built sheets).
            if (design != null) design["deferPrint"] = true;
            return new JObject
            {
                ["sheet"] = sheet,
                ["uniqueName"] = false,
                ["title"] = title,
                ["startRow"] = HeaderRow,
                ["headers"] = headers,
                ["rows"] = rows,
                // Deterministic design contract (DesignSystem): palette,
                // alignment, widths, RTL, print, action map. The table
                // builder consumes it; finishing stages apply the rest.
                ["design"] = design
            };
        }

        // allowExpansion: fill-down stages write the capacity rows
        // below the sample table and Excel expands the ListObject
        // over them (real-Excel 2026-12-29: heading/table checks
        // passed at creation, then failed every cumulative VerifyAll
        // after the first fill). The planned range is the minimum:
        // top-left, width and headers stay exact, rows may grow.
        private static JObject HeadingCheck(string sheet, string title, string lastCol, int tableRows)
        {
            return new JObject
            {
                ["kind"] = "heading", ["sheet"] = sheet,
                ["address"] = "A1:" + lastCol + "1",
                ["text"] = title,
                ["aboveTable"] = "A" + HeaderRow + ":" + lastCol + (HeaderRow + tableRows),
                ["allowExpansion"] = true
            };
        }

        private static JObject TableCheck(string sheet, JArray headers, int tableRows, string lastCol)
        {
            return new JObject
            {
                ["kind"] = "table", ["sheet"] = sheet,
                ["address"] = "A" + HeaderRow + ":" + lastCol + (HeaderRow + tableRows),
                ["headers"] = headers.DeepClone(),
                ["rows"] = tableRows,
                ["allowExpansion"] = true
            };
        }

        public static string NumberFormatFor(DatabaseSpec spec, DbField field)
        {
            return DesignSystem.NumberFormatFor(spec, field);
        }

        public static string NumberFormatFor(DatabaseSpec spec, DbEntity entity, DbField field)
        {
            return DesignSystem.NumberFormatFor(spec,
                entity != null ? entity.Fields : null, field);
        }

        public static string ColumnLetter(int column)
        {
            // FieldIndex+1 of an unknown field is 0: returning ""
            // silently emitted "$5"-style invalid formulas from
            // every aggregate/lookup/summary site.
            if (column < 1)
                throw new ArgumentException(
                    "column must be >= 1, got " + column + ".");
            var sb = new StringBuilder();
            while (column > 0)
            {
                int remainder = (column - 1) % 26;
                sb.Insert(0, (char)('A' + remainder));
                column = (column - 1) / 26;
            }
            return sb.ToString();
        }

        public static string SheetRef(string sheet)
        {
            return "'" + sheet.Replace("'", "''") + "'";
        }

        /// <summary>Human preview shown once before the whole build is confirmed.</summary>
        public static string PreviewText(DatabaseSpec spec, CompiledDatabasePlan plan)
        {
            var sb = new StringBuilder();
            sb.AppendLine(spec.Title);
            foreach (var entity in DatabaseSpecParser.DependencyOrder(spec))
            {
                sb.AppendLine("• " + entity.Sheet + ": " +
                              string.Join("، ", entity.Fields.Select(f => f.Label)));
            }
            var keptMetrics = KeptSummaryMetrics(spec);
            if (spec.Summary != null && keptMetrics.Count > 0)
                sb.AppendLine("• " + spec.Summary.Sheet + ": " +
                              string.Join("، ", keptMetrics.Select(m => m.Label)));
            sb.AppendLine(spec.IsPersian
                ? "شیت‌های جدید ساخته می‌شوند؛ داده‌های موجود دست‌نخورده می‌مانند. ردیف‌های نمونه مشخص‌اند و فرمول‌ها خودکارند."
                : "New sheets only; existing data is untouched. Sample rows are marked and formulas are automatic.");
            // Omissions at caps are part of what the user approves:
            // name them before confirmation, never drop silently.
            foreach (string warning in spec.Warnings.Concat(plan.Warnings))
                sb.AppendLine((spec.IsPersian ? "هشدار: " : "Warning: ") +
                              warning);
            // Exact preview-diff: every sheet/range/formula that will change,
            // computed from the compiled plan before the user confirms.
            sb.Append(BuildPreviewDiff.Build(spec, plan).ToText(spec.IsPersian));
            return sb.ToString();
        }

        /// <summary>Tiny arithmetic evaluator for expected sample values (no eval of model text beyond + - * / ()).</summary>
        private sealed class ArithmeticParser
        {
            private readonly string _text;
            private int _pos;
            private int _depth;
            public ArithmeticParser(string text) { _text = text; }

            public double Parse()
            {
                double value = Expression();
                Skip();
                if (_pos != _text.Length) throw new FormatException("trailing characters");
                return value;
            }

            private void Skip() { while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++; }
            private bool Eat(char c) { Skip(); if (_pos < _text.Length && _text[_pos] == c) { _pos++; return true; } return false; }

            private double Expression()
            {
                double value = Term();
                while (true)
                {
                    if (Eat('+')) value += Term();
                    else if (Eat('-')) value -= Term();
                    else return value;
                }
            }

            private double Term()
            {
                double value = Factor();
                while (true)
                {
                    if (Eat('*')) value *= Factor();
                    else if (Eat('/')) value /= Factor();
                    else return value;
                }
            }

            private double Factor()
            {
                // Spec validation caps nesting, but never let a programmatic
                // spec overflow the stack inside Office: depth is bounded
                // and excess is a FormatException the caller already handles.
                if (++_depth > 64) throw new FormatException("expression nested too deep");
                try
                {
                    if (Eat('-')) return -Factor();
                    if (Eat('+')) return Factor();
                    if (Eat('('))
                    {
                        double value = Expression();
                        if (!Eat(')')) throw new FormatException("missing )");
                        return value;
                    }
                    return Number();
                }
                finally { _depth--; }
            }

            private double Number()
            {
                Skip();
                int start = _pos;
                while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.')) _pos++;
                if (start == _pos) throw new FormatException("number expected");
                // Resolved dependency values are formatted "R", which uses
                // exponent form outside ~1e-4..1e15 ("1E+15"): without this
                // a chained formula's expected value silently failed to
                // evaluate and its totals check compared against 0.
                if (_pos < _text.Length && (_text[_pos] == 'E' || _text[_pos] == 'e'))
                {
                    int exp = _pos + 1;
                    if (exp < _text.Length && (_text[exp] == '+' || _text[exp] == '-')) exp++;
                    int expStart = exp;
                    while (exp < _text.Length && char.IsDigit(_text[exp])) exp++;
                    if (exp > expStart) _pos = exp;
                }
                return double.Parse(_text.Substring(start, _pos - start), CultureInfo.InvariantCulture);
            }
        }
    }
}
