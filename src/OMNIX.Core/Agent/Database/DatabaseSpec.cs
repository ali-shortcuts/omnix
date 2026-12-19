using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Compact database specification the model fills in instead of hand-emitting
    /// huge create_data_table JSON with self-computed formula references.
    /// Deterministic code validates it (with repair hints the model can act on)
    /// and DatabaseCompiler turns it into an ordered, verified execution plan.
    /// Pure logic: no Office dependency, unit-testable on any platform.
    /// </summary>
    public sealed class DatabaseSpec
    {
        public string Kind = "custom";
        public string Title = "";
        public string Language = "fa";          // "fa" | "en" (English + Persian only)
        public bool Rtl = true;
        public int Capacity = 200;              // formatted/validated blank rows per sheet
        public bool SampleData = true;
        public List<DbEntity> Entities = new List<DbEntity>();
        public DbSummary Summary;

        public bool IsPersian { get { return Language != "en"; } }
        public DbEntity Entity(string key)
        {
            return Entities.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.Ordinal));
        }
    }

    public sealed class DbEntity
    {
        public string Key = "";
        public string Sheet = "";
        public string Title = "";
        public List<DbField> Fields = new List<DbField>();
        public List<JObject> Rows = new List<JObject>();

        public DbField Field(string key)
        {
            return Fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));
        }
        public int FieldIndex(string key)
        {
            for (int i = 0; i < Fields.Count; i++)
                if (string.Equals(Fields[i].Key, key, StringComparison.Ordinal)) return i;
            return -1;
        }
    }

    public sealed class DbField
    {
        public string Key = "";
        public string Label = "";
        public string Type = "text";   // id|text|number|money|date|jalali-date|phone|choice|lookup|formula
        public bool Required;
        public bool Total;
        public List<string> Choices;   // null unless choice; "provinces" resolved at parse time
        public bool ChoicesAreProvinces;
        public string LookupEntity;    // lookup: target entity key
        public string LookupField;     // lookup: target field key whose values are offered
        public string Formula;         // formula: arithmetic over {fieldKey} placeholders
        public string AutoFromEntity;  // autoFrom: INDEX/MATCH pull from another entity
        public string AutoFromMatchField;
        public string AutoFromValueField;

        public bool IsNumeric
        {
            get { return Type == "number" || Type == "money" || Type == "formula" || Type == "id"; }
        }
        public bool IsComputed
        {
            get { return Type == "id" || Type == "formula" || AutoFromEntity != null; }
        }
    }

    public sealed class DbSummary
    {
        public string Sheet;
        public string Title;
        public List<DbMetric> Metrics = new List<DbMetric>();
    }

    public sealed class DbMetric
    {
        public string Label = "";
        public string Entity = "";
        public string Field;           // null for count; criteria field for countif/sumif
        public string SumField;        // sumif only: field to sum
        public string Criteria;        // countif/sumif literal, e.g. حاضر
        public string Aggregate = "count"; // count|sum|average|countif|sumif
    }

    public static class DatabaseSpecParser
    {
        public const int MaxEntities = 8;
        public const int MaxFields = 16;
        public const int MaxSampleRows = 20;
        public const int MaxSpecChars = 60000;

        private static readonly string[] Types =
            { "id", "text", "number", "money", "date", "jalali-date", "phone", "choice", "lookup", "formula" };
        private static readonly Regex KeyRegex = new Regex(@"^[a-z][a-z0-9_]{0,39}$", RegexOptions.Compiled);
        private static readonly Regex PlaceholderRegex = new Regex(@"\{([a-z][a-z0-9_]*)\}", RegexOptions.Compiled);

        /// <summary>
        /// Parses and validates. Returns null spec when errors exist; every error is a
        /// precise repair hint ("entities[1].fields[2]: ... fix: ...") so a weak model
        /// can correct the spec in one retry instead of guessing.
        /// </summary>
        public static DatabaseSpec Parse(string json, out List<string> errors)
        {
            errors = new List<string>();
            if (string.IsNullOrWhiteSpace(json)) { errors.Add("spec is empty. Fix: send {\"spec\":{...}} or {\"template\":\"school\"}."); return null; }
            if (json.Length > MaxSpecChars) { errors.Add("spec exceeds " + MaxSpecChars + " characters. Fix: fewer sample rows."); return null; }

            JObject root;
            try
            {
                using (var reader = new JsonTextReader(new System.IO.StringReader(json)))
                {
                    reader.DateParseHandling = DateParseHandling.None;
                    root = JObject.Load(reader);
                }
            }
            catch (Exception ex)
            {
                errors.Add("spec is not valid JSON (" + ex.Message + "). Fix: return one JSON object only.");
                return null;
            }
            return Parse(root, errors);
        }

        public static DatabaseSpec Parse(JObject root, List<string> errors)
        {
            var spec = new DatabaseSpec();
            spec.Kind = Str(root, "kind", "custom");
            spec.Title = Str(root, "title", "");
            spec.Language = Str(root, "language", "fa").ToLowerInvariant();
            if (spec.Language != "fa" && spec.Language != "en")
            {
                errors.Add("language must be \"fa\" or \"en\" (got \"" + spec.Language + "\"). Fix: use \"fa\" for Persian.");
                spec.Language = "fa";
            }
            spec.Rtl = root["rtl"] == null ? spec.IsPersian : Bool(root, "rtl", spec.IsPersian, errors, "rtl");
            spec.Capacity = Int(root, "capacity", 200, errors, "capacity");
            if (spec.Capacity < 20 || spec.Capacity > 500)
                errors.Add("capacity must be 20..500 (got " + spec.Capacity + "). Fix: use 200.");
            spec.SampleData = Bool(root, "sampleData", true, errors, "sampleData");
            if (string.IsNullOrWhiteSpace(spec.Title) || spec.Title.Length > 120)
                errors.Add("title is required, at most 120 characters. Fix: e.g. \"title\":\"دیتابیس مکتب\".");

            var entities = root["entities"] as JArray;
            if (entities == null || entities.Count < 1 || entities.Count > MaxEntities)
            {
                errors.Add("entities must be an array of 1.." + MaxEntities + " tables. Fix: one object per sheet.");
                return null;
            }

            for (int i = 0; i < entities.Count; i++)
                spec.Entities.Add(ParseEntity(entities[i] as JObject, i, errors, spec.IsPersian));

            var summary = root["summary"] as JObject;
            if (summary != null)
            {
                spec.Summary = new DbSummary
                {
                    Sheet = Str(summary, "sheet", null),
                    Title = Str(summary, "title", null)
                };
                var metrics = summary["metrics"] as JArray;
                if (metrics != null)
                    foreach (var token in metrics)
                    {
                        var m = token as JObject;
                        if (m == null) { errors.Add("summary.metrics entries must be objects."); continue; }
                        spec.Summary.Metrics.Add(new DbMetric
                        {
                            Label = Str(m, "label", ""),
                            Entity = Str(m, "entity", ""),
                            Field = Str(m, "field", null),
                            SumField = Str(m, "sumField", null),
                            Criteria = Str(m, "criteria", null),
                            Aggregate = Str(m, "aggregate", "count").ToLowerInvariant()
                        });
                    }
            }

            Normalize(spec);
            Validate(spec, errors);
            return errors.Count == 0 ? spec : null;
        }

        private static DbEntity ParseEntity(JObject obj, int index, List<string> errors, bool persian)
        {
            string at = "entities[" + index + "]";
            var entity = new DbEntity();
            if (obj == null) { errors.Add(at + " must be an object."); return entity; }
            entity.Key = Str(obj, "key", "");
            entity.Sheet = Str(obj, "sheet", "");
            entity.Title = Str(obj, "title", entity.Sheet);

            var fields = obj["fields"] as JArray;
            if (fields == null || fields.Count < 1 || fields.Count > MaxFields)
                errors.Add(at + ".fields must be an array of 1.." + MaxFields + " fields.");
            else
                for (int i = 0; i < fields.Count; i++)
                    entity.Fields.Add(ParseField(fields[i] as JObject, at + ".fields[" + i + "]", errors, persian));

            var rows = obj["rows"] as JArray;
            if (rows != null)
            {
                if (rows.Count > MaxSampleRows)
                    errors.Add(at + ".rows has " + rows.Count + " sample rows; at most " + MaxSampleRows + ". Fix: keep 3-5 examples.");
                foreach (var token in rows.Take(MaxSampleRows))
                {
                    var row = token as JObject;
                    if (row == null) errors.Add(at + ".rows entries must be objects keyed by field key.");
                    else entity.Rows.Add(row);
                }
            }
            return entity;
        }

        private static DbField ParseField(JObject obj, string at, List<string> errors, bool persian)
        {
            var field = new DbField();
            if (obj == null) { errors.Add(at + " must be an object."); return field; }
            field.Key = Str(obj, "key", "");
            field.Label = Str(obj, "label", "");
            field.Type = Str(obj, "type", "text").ToLowerInvariant();
            field.Required = Bool(obj, "required", false, errors, at + ".required");
            field.Total = Bool(obj, "total", false, errors, at + ".total");
            field.Formula = Str(obj, "formula", null);

            var choices = obj["choices"];
            if (choices != null && choices.Type == JTokenType.String && (string)choices == "provinces")
            {
                field.ChoicesAreProvinces = true;
                // Province names follow the spec language: an English spec
                // must not get a Persian drop-down (and vice versa).
                field.Choices = new List<string>(persian
                    ? AfghanReference.ProvinceNamesFa
                    : AfghanReference.ProvinceNamesEn);
            }
            else if (choices is JArray)
            {
                field.Choices = ((JArray)choices).Select(t => t.ToString()).ToList();
            }

            var lookup = obj["lookup"] as JObject;
            if (lookup != null)
            {
                field.LookupEntity = Str(lookup, "entity", null);
                field.LookupField = Str(lookup, "field", null);
            }
            var autoFrom = obj["autoFrom"] as JObject;
            if (autoFrom != null)
            {
                field.AutoFromEntity = Str(autoFrom, "entity", null);
                field.AutoFromMatchField = Str(autoFrom, "matchField", null);
                field.AutoFromValueField = Str(autoFrom, "valueField", null);
            }
            return field;
        }

        /// <summary>Deterministic defaults so the model may omit boilerplate.</summary>
        private static void Normalize(DatabaseSpec spec)
        {
            foreach (var entity in spec.Entities)
            {
                if (!entity.Fields.Any(f => f.Type == "id"))
                {
                    entity.Fields.Insert(0, new DbField
                    {
                        Key = "id",
                        Label = spec.IsPersian ? "کد" : "ID",
                        Type = "id"
                    });
                }
                if (!spec.SampleData) entity.Rows.Clear();
                // Computed values in sample rows are dropped, not an error:
                // code generates them, and weak models often include them.
                foreach (var row in entity.Rows)
                    foreach (var field in entity.Fields.Where(f => f.IsComputed))
                        row.Remove(field.Key);
            }
            if (spec.Summary == null)
            {
                spec.Summary = new DbSummary();
                foreach (var entity in spec.Entities)
                {
                    spec.Summary.Metrics.Add(new DbMetric
                    {
                        Label = (spec.IsPersian ? "تعداد " : "Count: ") + entity.Sheet,
                        Entity = entity.Key,
                        Aggregate = "count"
                    });
                    foreach (var field in entity.Fields.Where(f => f.Total && f.IsNumeric))
                        spec.Summary.Metrics.Add(new DbMetric
                        {
                            Label = field.Label + " (" + entity.Sheet + ")",
                            Entity = entity.Key,
                            Field = field.Key,
                            Aggregate = "sum"
                        });
                }
            }
            if (string.IsNullOrWhiteSpace(spec.Summary.Sheet))
                spec.Summary.Sheet = spec.IsPersian ? "گزارش" : "Summary";
            if (string.IsNullOrWhiteSpace(spec.Summary.Title))
                spec.Summary.Title = spec.IsPersian ? "گزارش کلی" : "Summary";
        }

        private static void Validate(DatabaseSpec spec, List<string> errors)
        {
            string titleReplacement;
            string titleForbidden = AfghanIntent.ForbiddenTermIn(spec.Title, out titleReplacement);
            if (titleForbidden != null)
                errors.Add("title: \"" + titleForbidden + "\" is not the Afghan Dari term. Fix: use \"" +
                           titleReplacement + "\" (afghan-business skill rule).");
            var entityKeys = new HashSet<string>(StringComparer.Ordinal);
            var sheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entity in spec.Entities)
            {
                string at = "entity '" + entity.Key + "'";
                if (!KeyRegex.IsMatch(entity.Key ?? ""))
                    errors.Add(at + ": key must be lowercase ASCII snake_case. Fix: e.g. \"students\".");
                else if (!entityKeys.Add(entity.Key))
                    errors.Add(at + ": duplicate entity key. Fix: rename one entity.");
                if (!IsValidSheetName(entity.Sheet))
                    errors.Add(at + ": sheet name \"" + entity.Sheet + "\" is invalid (1-31 chars, none of : \\ / ? * [ ]).");
                else if (!sheetNames.Add(entity.Sheet))
                    errors.Add(at + ": duplicate sheet name \"" + entity.Sheet + "\". Fix: give each table its own sheet.");
                if (string.IsNullOrWhiteSpace(entity.Title) || entity.Title.Length > 120)
                    errors.Add(at + ": title is required, at most 120 characters.");
                // Afghan skill rules as repair hints (docs/AFGHAN-SKILL.md):
                // wrong local terms never reach a sheet; code names the fix.
                foreach (string text in new[] { entity.Sheet, entity.Title })
                {
                    string replacement;
                    string forbidden = AfghanIntent.ForbiddenTermIn(text, out replacement);
                    if (forbidden != null)
                        errors.Add(at + ": \"" + forbidden + "\" is not the Afghan Dari term. Fix: use \"" +
                                   replacement + "\" (afghan-business skill rule).");
                }

                var fieldKeys = new HashSet<string>(StringComparer.Ordinal);
                var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int idCount = 0;
                foreach (var field in entity.Fields)
                {
                    string fat = at + " field '" + field.Key + "'";
                    if (!KeyRegex.IsMatch(field.Key ?? ""))
                        errors.Add(fat + ": key must be lowercase ASCII snake_case.");
                    else if (!fieldKeys.Add(field.Key))
                        errors.Add(fat + ": duplicate field key in this entity.");
                    if (string.IsNullOrWhiteSpace(field.Label) || field.Label.Length > 60)
                        errors.Add(fat + ": label is required, at most 60 characters.");
                    else if (!labels.Add(field.Label.Trim()))
                        errors.Add(fat + ": duplicate label \"" + field.Label + "\" in this entity (Excel table headers must be unique).");
                    if (!Types.Contains(field.Type))
                        errors.Add(fat + ": unknown type \"" + field.Type + "\". Fix: use one of " + string.Join(", ", Types) + ".");
                    if (field.Type == "id" && ++idCount > 1)
                        errors.Add(fat + ": only one id field per entity.");
                    if (field.Type == "choice" && (field.Choices == null || field.Choices.Count < 2 || field.Choices.Count > 60))
                        errors.Add(fat + ": choice needs \"choices\":[\"...\",\"...\"] or \"choices\":\"provinces\".");
                    if (field.Choices != null)
                    {
                        if (field.Choices.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 80))
                            errors.Add(fat + ": every choice must be 1-80 characters, none blank.");
                        if (field.Choices.Select(c => (c ?? "").Trim())
                                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != field.Choices.Count)
                            errors.Add(fat + ": duplicate choice values. Fix: list each choice once.");
                        foreach (string choice in field.Choices)
                        {
                            string choiceReplacement;
                            string choiceForbidden = AfghanIntent.ForbiddenTermIn(choice, out choiceReplacement);
                            if (choiceForbidden != null)
                                errors.Add(fat + ": choice \"" + choice + "\" uses \"" + choiceForbidden +
                                           "\", not the Afghan Dari term. Fix: use \"" + choiceReplacement + "\".");
                        }
                    }
                    if (field.Type == "lookup" && (string.IsNullOrEmpty(field.LookupEntity) || string.IsNullOrEmpty(field.LookupField)))
                        errors.Add(fat + ": lookup needs {\"lookup\":{\"entity\":\"<entity key>\",\"field\":\"<field key>\"}}.");
                    if (field.Type == "formula" && string.IsNullOrWhiteSpace(field.Formula))
                        errors.Add(fat + ": formula needs e.g. \"formula\":\"{fee}-{paid}\".");
                    if (field.AutoFromEntity != null && field.Type != "number" && field.Type != "money" && field.Type != "text")
                        errors.Add(fat + ": autoFrom is only for number/money/text fields.");
                    string labelReplacement;
                    string labelForbidden = AfghanIntent.ForbiddenTermIn(field.Label, out labelReplacement);
                    if (labelForbidden != null)
                        errors.Add(fat + ": label uses \"" + labelForbidden + "\", not the Afghan Dari term. Fix: use \"" +
                                   labelReplacement + "\" (afghan-business skill rule).");
                    if (spec.IsPersian && field.Type == "date" &&
                        !(field.Label ?? "").Contains("میلادی"))
                        errors.Add(fat + ": Persian specs use Jalali dates. Fix: type \"jalali-date\" " +
                                   "(1403/07/15), or label the field میلادی if it is a printed Gregorian date.");
                    if (field.Type == "formula" && !string.IsNullOrWhiteSpace(field.Formula) &&
                        Regex.IsMatch(field.Formula, @"\{(purity|karat|ayar)[a-z0-9_]*\}"))
                        errors.Add(fat + ": formula multiplies by purity/karat. Fix: rate is already per gram " +
                                   "for that عیار; use {net_weight}*{rate_per_gram}+{making_total} and keep عیار a choice field.");
                }
            }

            // Cross-entity references, formulas, sample values.
            foreach (var entity in spec.Entities)
            {
                foreach (var field in entity.Fields)
                {
                    string fat = "entity '" + entity.Key + "' field '" + field.Key + "'";
                    if (field.Type == "lookup")
                    {
                        var target = spec.Entity(field.LookupEntity ?? "");
                        if (target == null)
                            errors.Add(fat + ": lookup entity \"" + field.LookupEntity + "\" does not exist. Known entities: " +
                                       string.Join(", ", spec.Entities.Select(e => e.Key)) + ".");
                        else if (target.Key == entity.Key)
                            errors.Add(fat + ": lookup cannot target its own entity.");
                        else if (target.Field(field.LookupField ?? "") == null)
                            errors.Add(fat + ": lookup field \"" + field.LookupField + "\" does not exist in entity '" + target.Key +
                                       "'. Its fields: " + string.Join(", ", target.Fields.Select(f => f.Key)) + ".");
                    }
                    if (field.AutoFromEntity != null)
                    {
                        var target = spec.Entity(field.AutoFromEntity);
                        if (target == null)
                            errors.Add(fat + ": autoFrom entity \"" + field.AutoFromEntity + "\" does not exist.");
                        else
                        {
                            if (target.Field(field.AutoFromMatchField ?? "") == null)
                                errors.Add(fat + ": autoFrom matchField \"" + field.AutoFromMatchField + "\" does not exist in '" + target.Key + "'.");
                            if (target.Field(field.AutoFromValueField ?? "") == null)
                                errors.Add(fat + ": autoFrom valueField \"" + field.AutoFromValueField + "\" does not exist in '" + target.Key + "'.");
                            if (!entity.Fields.Any(f => f.Type == "lookup" && f.LookupEntity == target.Key))
                                errors.Add(fat + ": autoFrom needs a lookup field in this entity pointing to '" + target.Key + "' first.");
                        }
                    }
                    if (field.Type == "formula" && !string.IsNullOrWhiteSpace(field.Formula))
                        ValidateFormula(entity, field, fat, errors);
                }
                // Formula chains are fine ({total} inside {balance}); cycles
                // are not: a={b}+1, b={a}+1 compiles to circular Excel
                // references and every postcondition fails on Windows.
                foreach (var field in entity.Fields.Where(f => f.Type == "formula"))
                {
                    var visiting = new HashSet<string>(StringComparer.Ordinal);
                    if (FormulaCycle(entity, field.Key, visiting))
                        errors.Add("entity '" + entity.Key + "' field '" + field.Key +
                                   "': formula references form a cycle (" +
                                   string.Join(" -> ", visiting) + "). Fix: compute one of them from typed inputs.");
                }
                ValidateRows(spec, entity, errors);
            }

            if (spec.Summary != null)
            {
                if (!IsValidSheetName(spec.Summary.Sheet))
                    errors.Add("summary.sheet \"" + spec.Summary.Sheet + "\" is invalid.");
                else if (sheetNames.Contains(spec.Summary.Sheet))
                    errors.Add("summary.sheet \"" + spec.Summary.Sheet + "\" collides with an entity sheet. Fix: rename one.");
                foreach (var metric in spec.Summary.Metrics)
                {
                    foreach (string text in new[] { metric.Label, metric.Criteria })
                    {
                        string metricReplacement;
                        string metricForbidden = AfghanIntent.ForbiddenTermIn(text, out metricReplacement);
                        if (metricForbidden != null)
                            errors.Add("summary metric \"" + metric.Label + "\": \"" + metricForbidden +
                                       "\" is not the Afghan Dari term. Fix: use \"" + metricReplacement + "\".");
                    }
                    var entity = spec.Entity(metric.Entity ?? "");
                    if (entity == null) { errors.Add("summary metric \"" + metric.Label + "\": unknown entity \"" + metric.Entity + "\"."); continue; }
                    if (!new[] { "count", "sum", "average", "countif", "sumif" }.Contains(metric.Aggregate))
                        errors.Add("summary metric \"" + metric.Label + "\": aggregate must be count|sum|average|countif|sumif.");
                    if ((metric.Aggregate == "countif" || metric.Aggregate == "sumif") &&
                        (string.IsNullOrWhiteSpace(metric.Criteria) || entity.Field(metric.Field ?? "") == null))
                        errors.Add("summary metric \"" + metric.Label + "\": countif/sumif need field (criteria column) and criteria text.");
                    if (metric.Aggregate == "sumif" &&
                        (entity.Field(metric.SumField ?? "") == null || !entity.Field(metric.SumField).IsNumeric))
                        errors.Add("summary metric \"" + metric.Label + "\": sumif needs a numeric sumField.");
                    if (metric.Aggregate == "sum" || metric.Aggregate == "average")
                    {
                        var field = entity.Field(metric.Field ?? "");
                        if (field == null)
                            errors.Add("summary metric \"" + metric.Label + "\": field \"" + metric.Field + "\" does not exist in '" + entity.Key + "'.");
                        else if (!field.IsNumeric)
                            errors.Add("summary metric \"" + metric.Label + "\": field '" + field.Key + "' is not numeric, cannot " + metric.Aggregate + ".");
                    }
                }
            }

            // Dependency cycles would make sheet creation order impossible.
            var order = DependencyOrder(spec);
            if (order == null)
                errors.Add("lookup/autoFrom references form a cycle. Fix: make one direction a plain text/choice field.");
        }

        private static void ValidateFormula(DbEntity entity, DbField field, string fat, List<string> errors)
        {
            string formula = field.Formula.Trim();
            var placeholders = PlaceholderRegex.Matches(formula).Cast<Match>()
                .Select(m => m.Groups[1].Value).Distinct().ToList();
            if (placeholders.Count == 0)
                errors.Add(fat + ": formula must reference fields like {fee}-{paid}; code computes cell addresses.");
            foreach (string key in placeholders)
            {
                var target = entity.Field(key);
                if (target == null)
                    errors.Add(fat + ": formula references unknown field {" + key + "}. Fields here: " +
                               string.Join(", ", entity.Fields.Select(f => f.Key)) + ".");
                else if (!target.IsNumeric)
                    errors.Add(fat + ": formula field {" + key + "} is type " + target.Type + ", not numeric.");
                else if (key == field.Key)
                    errors.Add(fat + ": formula cannot reference itself.");
            }
            string stripped = PlaceholderRegex.Replace(formula, "0");
            if (!Regex.IsMatch(stripped, @"^[0-9\.\+\-\*/\(\)\s]+$"))
                errors.Add(fat + ": formula may only use {field} placeholders, numbers and + - * / ( ). " +
                           "Do not write Excel functions or cell addresses; code generates them.");
        }

        private static bool FormulaCycle(DbEntity entity, string key, HashSet<string> visiting)
        {
            if (!visiting.Add(key)) return true;
            var field = entity.Field(key);
            if (field != null && field.Type == "formula" && !string.IsNullOrWhiteSpace(field.Formula))
                foreach (Match match in PlaceholderRegex.Matches(field.Formula))
                    if (FormulaCycle(entity, match.Groups[1].Value, visiting)) return true;
            visiting.Remove(key);
            return false;
        }

        private static void ValidateRows(DatabaseSpec spec, DbEntity entity, List<string> errors)
        {
            for (int r = 0; r < entity.Rows.Count; r++)
            {
                var row = entity.Rows[r];
                foreach (var property in row.Properties())
                {
                    var field = entity.Field(property.Name);
                    string at = "entity '" + entity.Key + "' rows[" + r + "]." + property.Name;
                    if (field == null)
                    {
                        errors.Add(at + ": unknown field key. Fields here: " +
                                   string.Join(", ", entity.Fields.Select(f => f.Key)) + ".");
                        continue;
                    }
                    if (field.IsComputed)
                    {
                        errors.Add(at + ": computed field (" + field.Type + ") must not appear in sample rows; code generates it.");
                        continue;
                    }
                    var value = property.Value;
                    if (value.Type == JTokenType.Null) continue;
                    switch (field.Type)
                    {
                        case "number":
                        case "money":
                            if (value.Type != JTokenType.Integer && value.Type != JTokenType.Float)
                                errors.Add(at + ": must be a JSON number, not text.");
                            break;
                        case "jalali-date":
                            int y, m, d;
                            if (value.Type != JTokenType.String || !JalaliCalendar.TryParse((string)value, out y, out m, out d))
                                errors.Add(at + ": must be a Jalali date string like \"1403/07/15\".");
                            break;
                        case "date":
                            DateTime parsed;
                            if (value.Type != JTokenType.String ||
                                !DateTime.TryParseExact((string)value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                                errors.Add(at + ": must be an ISO date string \"yyyy-MM-dd\".");
                            break;
                        case "choice":
                            if (field.Choices != null && !field.Choices.Contains(value.ToString()))
                                errors.Add(at + ": \"" + value + "\" is not one of the choices for this field.");
                            break;
                        case "phone":
                            // Afghan mobile shape only (07xx / +93 7xx); the
                            // reference validator existed but was never wired
                            // into spec validation, so bad sample phones
                            // reached sheets unchecked.
                            if (value.Type != JTokenType.String || !AfghanReference.IsPhone((string)value))
                                errors.Add(at + ": must be an Afghan mobile like \"0700 123 456\" or \"+93 700 123 456\".");
                            break;
                        case "lookup":
                            var target = spec.Entity(field.LookupEntity ?? "");
                            if (target != null && target.Rows.Count > 0)
                            {
                                var known = target.Rows
                                    .Select(tr => tr[field.LookupField] == null ? null : tr[field.LookupField].ToString())
                                    .Where(v => v != null).ToList();
                                if (known.Count > 0 && !known.Contains(value.ToString()))
                                    errors.Add(at + ": lookup value \"" + value + "\" does not match any sample " +
                                               field.LookupField + " in entity '" + target.Key + "' (" + string.Join(", ", known.Take(5)) + ").");
                            }
                            break;
                    }
                }
            }
        }

        /// <summary>Entities ordered so lookup/autoFrom targets are created first; null on cycle.</summary>
        public static List<DbEntity> DependencyOrder(DatabaseSpec spec)
        {
            var result = new List<DbEntity>();
            var state = new Dictionary<string, int>(StringComparer.Ordinal); // 1=visiting 2=done
            foreach (var entity in spec.Entities)
                if (!Visit(spec, entity, state, result)) return null;
            return result;
        }

        private static bool Visit(DatabaseSpec spec, DbEntity entity, Dictionary<string, int> state, List<DbEntity> result)
        {
            int mark;
            if (state.TryGetValue(entity.Key, out mark)) return mark == 2;
            state[entity.Key] = 1;
            foreach (var field in entity.Fields)
            {
                string dep = field.Type == "lookup" ? field.LookupEntity : field.AutoFromEntity;
                if (string.IsNullOrEmpty(dep) || dep == entity.Key) continue;
                var target = spec.Entity(dep);
                if (target != null && !Visit(spec, target, state, result)) return false;
            }
            state[entity.Key] = 2;
            result.Add(entity);
            return true;
        }

        public static bool IsValidSheetName(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && name.Length <= 31 &&
                   name.IndexOfAny(new[] { ':', '\\', '/', '?', '*', '[', ']' }) < 0 &&
                   !name.StartsWith("'") && !name.EndsWith("'") && !name.Any(char.IsControl);
        }

        private static string Str(JObject obj, string key, string fallback)
        {
            var token = obj == null ? null : obj[key];
            return token == null || token.Type == JTokenType.Null ? fallback : token.ToString();
        }

        private static bool Bool(JObject obj, string key, bool fallback, List<string> errors, string at)
        {
            var token = obj[key];
            if (token == null) return fallback;
            if (token.Type != JTokenType.Boolean) { errors.Add(at + " must be true or false."); return fallback; }
            return (bool)token;
        }

        private static int Int(JObject obj, string key, int fallback, List<string> errors, string at)
        {
            var token = obj[key];
            if (token == null) return fallback;
            if (token.Type != JTokenType.Integer) { errors.Add(at + " must be an integer."); return fallback; }
            return (int)token;
        }
    }

    /// <summary>
    /// Bounded spec-repair budget, enforced in code (not only in the prompt):
    /// a weak model gets at most MaxAttempts build_database spec submissions
    /// per request. Each SPEC ERRORS reply names the attempt left; when the
    /// budget is exhausted the tool tells the model to stop and report
    /// instead of looping. Reset per request by the tool executor.
    /// </summary>
    public sealed class SpecRetryBudget
    {
        public const int MaxAttempts = 3;
        private int _used;

        public int Used { get { return _used; } }
        public int Remaining { get { return Math.Max(0, MaxAttempts - _used); } }
        public bool Exhausted { get { return _used >= MaxAttempts; } }

        /// <summary>Records one spec submission; false when over budget.</summary>
        public bool TryConsume()
        {
            if (Exhausted) return false;
            _used++;
            return true;
        }

        public void Reset() { _used = 0; }

        public string ExhaustedText()
        {
            return "SPEC RETRY BUDGET EXHAUSTED (" + MaxAttempts +
                   " build_database attempts this request). Stop: do not call build_database again. " +
                   "Tell the user the database was not built, quote the last spec errors, and ask them to " +
                   "simplify the request or pick a template (school, clinic, attendance_payroll, shop, " +
                   "fuel_station, gold_shop, grocery, pharmacy, mobile_shop, restaurant).";
        }
    }
}
