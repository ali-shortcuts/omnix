using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Batched compiled stages (stage lane): per-column format /
// validation / totals / seed writes ride one stage per sheet as
// ranges/items/cells. Tests that assert one column's exact
// behaviour look the item up here instead of by stage id.
internal static class StageLookup
{
    /// <summary>Validation item for entity.field, or null. The
    /// item carries capability/address/source/formula/ignoreBlank
    /// exactly as the old per-column stage's args did.</summary>
    public static JObject ValidationItem(CompiledDatabasePlan plan,
        DatabaseSpec spec, string entityKey, string fieldKey)
    {
        var entity = spec.Entity(entityKey);
        if (entity == null || entity.Field(fieldKey) == null)
            return null;
        string column = DatabaseCompiler.ColumnLetter(
            entity.FieldIndex(fieldKey) + 1);
        foreach (var stage in plan.Stages.Where(s =>
                     s.Id.StartsWith("db-validate-",
                         StringComparison.Ordinal)))
        {
            var items = stage.Args["args"]["items"] as JArray;
            if (items == null) continue;
            foreach (var item in items.OfType<JObject>())
            {
                if ((string)item["sheet"] != entity.Sheet) continue;
                string address = (string)item["address"] ?? "";
                string first = address.Split(':')[0];
                string last = address.Contains(":")
                    ? address.Split(':')[1] : first;
                int firstCol = ColumnIndex(first);
                int lastCol = ColumnIndex(last);
                int col = ColumnIndex(column + "5");
                if (col >= firstCol && col <= lastCol) return item;
            }
        }
        return null;
    }

    private static int ColumnIndex(string cell)
    {
        int index = 0;
        foreach (char ch in cell ?? "")
        {
            if (ch < 'A' || ch > 'Z') break;
            index = index * 26 + (ch - 'A' + 1);
        }
        return index;
    }

    /// <summary>Format range item covering entity.field's column
    /// (the slim per-column item, not the body item).</summary>
    public static JObject FormatItem(CompiledDatabasePlan plan,
        DatabaseSpec spec, string entityKey, string fieldKey)
    {
        var entity = spec.Entity(entityKey);
        if (entity == null || entity.Field(fieldKey) == null)
            return null;
        int col = entity.FieldIndex(fieldKey) + 1;
        foreach (var stage in plan.Stages.Where(s =>
                     s.Id.StartsWith("db-format-",
                         StringComparison.Ordinal) &&
                     s.RevealSheet == entity.Sheet))
        {
            var ranges = stage.Args["ranges"] as JArray;
            if (ranges == null) continue;
            foreach (var item in ranges.OfType<JObject>().Skip(1))
            {
                string address = (string)item["address"] ?? "";
                string first = address.Split(':')[0];
                string last = address.Contains(":")
                    ? address.Split(':')[1] : first;
                if (col >= ColumnIndex(first) &&
                    col <= ColumnIndex(last)) return item;
            }
        }
        return null;
    }

    /// <summary>Body format item (font/border) of an entity.</summary>
    public static JObject FormatBodyItem(CompiledDatabasePlan plan,
        DatabaseSpec spec, string entityKey)
    {
        var entity = spec.Entity(entityKey);
        if (entity == null) return null;
        var stage = plan.Stages.FirstOrDefault(s =>
            s.Id.StartsWith("db-format-", StringComparison.Ordinal) &&
            s.RevealSheet == entity.Sheet);
        var ranges = stage == null ? null
            : stage.Args["ranges"] as JArray;
        return ranges == null || ranges.Count == 0 ? null
            : ranges[0] as JObject;
    }

    /// <summary>True when a db-req blank-required rule covers
    /// entity.field's column (contiguous required columns share
    /// one rule, so the stage id names only the run's first).</summary>
    public static bool RequiredHighlightCovers(
        CompiledDatabasePlan plan, DatabaseSpec spec,
        string entityKey, string fieldKey)
    {
        var entity = spec.Entity(entityKey);
        if (entity == null || entity.Field(fieldKey) == null)
            return false;
        int col = entity.FieldIndex(fieldKey) + 1;
        foreach (var stage in plan.Stages.Where(s =>
                     s.Id.StartsWith("db-req-",
                         StringComparison.Ordinal)))
        {
            // Cycle10: guard rules batch across sheets in
            // items; the stage reveal names only the first.
            var args = (JObject)stage.Args["args"];
            var targets = new List<JObject>();
            if (args["items"] is JArray items)
                targets.AddRange(items.OfType<JObject>());
            else
                targets.Add(args);
            foreach (var target in targets)
            {
                if ((string)target["sheet"] != entity.Sheet)
                    continue;
                string address =
                    (string)target["address"] ?? "";
                string first = address.Split(':')[0];
                string last = address.Contains(":")
                    ? address.Split(':')[1] : first;
                if (col >= ColumnIndex(first) &&
                    col <= ColumnIndex(last)) return true;
            }
        }
        return false;
    }

    /// <summary>Formula of a batched cells stage cell by field
    /// key (aggregate/seed/totals), searching every cells stage.</summary>
    public static string CellFormula(CompiledDatabasePlan plan,
        string fieldKey, string idPrefix = null)
    {
        foreach (var stage in plan.Stages.Where(s =>
                     idPrefix == null ||
                     s.Id.StartsWith(idPrefix,
                         StringComparison.Ordinal)))
        {
            var cells = stage.Args == null ? null
                : stage.Args["cells"] as JArray;
            if (cells == null) continue;
            foreach (var cell in cells.OfType<JObject>())
                if ((string)cell["field"] == fieldKey &&
                    cell["formula"] != null)
                    return (string)cell["formula"];
        }
        return null;
    }
}
