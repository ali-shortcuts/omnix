using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;

// Database/Word/PPT bug-hunt regressions (base 8732749, cycle
// 2026-12-24 13:37 Kabul). COM-bound fixes are source contracts,
// as in previous shards.
internal static class BughuntDb1337Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        CompositeArgStringify();
        SeriesStopDirection();
        SheetSuffixValidation();
    }

    private static void CompositeArgStringify()
    {
        // {"password":{"x":1}} stringified to the JSON text and was
        // used as the literal sheet-protection password (likewise
        // criteria/source/header text): a composite arg is a model
        // shape error, never text. Scalars keep coercing (weak
        // models send 5 / true for text-ish args).
        Check(Throws(() => ExcelCapabilityPlan.S(
                  JObject.Parse("{\"password\":{\"x\":1}}"), "password")),
            "bughunt-db1337: object arg is not text");
        Check(Throws(() => ExcelCapabilityPlan.S(
                  JObject.Parse("{\"criteria\":[\">5\"]}"), "criteria")),
            "bughunt-db1337: array arg is not text");
        Check(Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                  "worksheet.protect",
                  JObject.Parse("{\"password\":{\"x\":1}}"))),
            "bughunt-db1337: protect rejects object password pre-preview");
        Check(ExcelCapabilityPlan.S(
                  JObject.Parse("{\"name\":123}"), "name") == "123" &&
              ExcelCapabilityPlan.S(
                  JObject.Parse("{\"name\":null}"), "name", "Sheet") ==
                  "Sheet",
            "bughunt-db1337: scalar/null args still coerce as before");
        // CapabilityArgs.S (Word/PPT/Excel apply) and the PPT
        // expected-after mirror share the reader shape; COM-bound
        // files, source contract.
        string engine = File.ReadAllText(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string fidelity = File.ReadAllText(
            "src/OMNIX.Core/Context/PowerPointFidelity.cs");
        Check(engine.Contains("JTokenType.Object") &&
              engine.Contains("must be a string"),
            "bughunt-db1337: CapabilityArgs.S rejects composites");
        Check(fidelity.Contains("JTokenType.Object"),
            "bughunt-db1337: PPT ArgString ignores composites");
    }

    private static void SeriesStopDirection()
    {
        // Growth toward zero from a negative seed rises
        // (-100,-50,-25,-12.5): the old rising test (Abs(step)>1
        // and seed>0) called it falling and stopped at the seed,
        // so the expected-value mirror disagreed with DataSeries.
        var rising = ExcelCapabilityPlan.SeriesValues(
            -100, "growth", 0.5, -10, 10);
        Check(rising.Length == 4 && rising[3] == -12.5,
            "bughunt-db1337: negative growth series stops past stop",
            "len=" + rising.Length);
        // Constant series never passes stop: fill the count.
        var constant = ExcelCapabilityPlan.SeriesValues(
            5, "linear", 0, 10, 4);
        Check(constant.Length == 4 && constant[3] == 5,
            "bughunt-db1337: zero-step series fills count",
            "len=" + constant.Length);
        // Ordinary directions unchanged.
        var up = ExcelCapabilityPlan.SeriesValues(0, "linear", 10, 25, 10);
        var down = ExcelCapabilityPlan.SeriesValues(100, "growth", 0.5, 10, 10);
        Check(up.Length == 3 && down.Length == 4 && down[3] == 12.5,
            "bughunt-db1337: ordinary series stop unchanged");
    }

    private static void SheetSuffixValidation()
    {
        // sheetSuffix was checked only for length/control chars:
        // " [x]", "/2026", " '" or a bidi override produced invalid
        // Excel sheet names discovered mid-build, and a suffix
        // could rename a sheet to the reserved "History".
        // COM-bound file: source contract.
        string executor = File.ReadAllText(
            "src/OMNIX.Core/Tools/ToolExecutor.cs");
        Check(executor.Contains("IsValidSheetName") &&
              executor.Contains("\"History\"") &&
              executor.Contains("sheetSuffix"),
            "bughunt-db1337: sheetSuffix result names validated");
        Check(executor.Contains("IsHighSurrogate"),
            "bughunt-db1337: sheet truncation keeps surrogate pairs");
        // {"template":{"name":"school"}} threw InvalidCastException
        // from the (string) cast instead of a repair hint.
        Check(executor.Contains("template must be a") &&
              executor.Contains("sheetSuffix must be a JSON string"),
            "bughunt-db1337: template/suffix non-string is repair error");
    }
}
