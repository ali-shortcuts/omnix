using System;
using System.IO;

// Lane B 0037 source contracts (COM files are not compiled on Linux):
// Jan/Feb-1900 dates, null optional plan fields, design sub-object
// types, stale text format, cosmetic activation masking.
internal static class BughuntExcel0037Tests
{
    private static string Source(string rel)
    {
        string root = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && root != null; i++)
        {
            string path = Path.Combine(root, rel);
            if (File.Exists(path)) return File.ReadAllText(path);
            root = Path.GetDirectoryName(root);
        }
        return "";
    }

    public static void Run(Action<bool, string> check)
    {
        string builder = Source("src/OMNIX.Core/Tools/ExcelPureLogic.cs");
        string comBuilder = Source("src/OMNIX.Core/Tools/ExcelTableBuilder.cs");
        string adapter = Source("src/OMNIX.Core/Context/ExcelHostAdapter.cs");
        check(builder.Contains("parsed < new DateTime(1900, 1, 1)"), "bughunt-excel0037: Jan/Feb 1900 dates accepted, earlier rejected");
        check(builder.Contains("plan[\"title\"].Type != JTokenType.Null"), "bughunt-excel0037: null title accepted");
        check(builder.Contains("plan[\"design\"].Type != JTokenType.Null"), "bughunt-excel0037: null design accepted");
        check(builder.Contains("design.\" + key + \" must be an object"), "bughunt-excel0037: design sub-object types validated");
        check(comBuilder.Contains("LogCosmeticFailure(\"sheet_activation\""), "bughunt-excel0037: activation failure cannot mask build outcome");
        check(adapter.Contains("ResetStaleTextFormat(target)"), "bughunt-excel0037: typed writes reset stale text format");
    }
}
