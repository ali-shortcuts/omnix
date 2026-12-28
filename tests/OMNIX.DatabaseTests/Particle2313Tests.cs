using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

// Particle bug-hunt 2313: numeric lookup keys, R1C1 defined names,
// conditional/trendline duplicate rules, validation.Add rollback,
// installer maintenance-task ownership / AllOk / cancel rollback.
// COM/Windows behaviour itself remains unproven without real Office;
// these pin the pure logic and the source contracts that wire it.
internal static class Particle2313Tests
{
    private static Action<bool, string> _check;
    private static void Check(bool ok, string name) { _check(ok, name); }

    private static string RepoRoot()
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "installer", "installer.iss")))
                return cwd;
            cwd = Path.GetDirectoryName(cwd);
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Source(params string[] parts)
    {
        string path = RepoRoot();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static bool Valid(string id, string argsJson)
    {
        try { ExcelCapabilityPlan.Validate(id, JObject.Parse(argsJson)); return true; }
        catch (ArgumentException) { return false; }
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;

        // --- numeric lookup keys keep their type ---
        string criteria = FormulaCatalog.ExactTextCriteria("$C5");
        Check(criteria.StartsWith("IF(ISTEXT($C5),SUBSTITUTE("),
            "particle2313: lookup criteria escapes only text keys");
        Check(criteria.EndsWith(",$C5)"),
            "particle2313: numeric lookup key passes through uncoerced");
        string lookup = FormulaCatalog.LookupValue("$C5", "Items", "B", "E", 5, 204);
        Check(lookup.Contains("MATCH(IF(ISTEXT($C5),"),
            "particle2313: INDEX/MATCH lookup uses type-preserving criteria");

        // --- R1C1 defined/table names rejected at preview ---
        foreach (string bad in new[] { "R", "C", "RC", "R1C", "RC1", "R1C1", "r12c3", "A1", "Print_Area" })
            Check(!ExcelCapabilityPlan.IsDefinedName(bad),
                "particle2313: defined name rejected: " + bad);
        foreach (string good in new[] { "Sales_2026", "R1x", "C1x", "Rate", "ColumnA", "_x.y" })
            Check(ExcelCapabilityPlan.IsDefinedName(good),
                "particle2313: defined name accepted: " + good);
        Check(!Valid("name.define_sheet",
                "{\"sheet\":\"Data\",\"address\":\"A1:B2\",\"name\":\"R1C1\"}"),
            "particle2313: name.define_sheet preview rejects R1C1");
        Check(!Valid("table.rename",
                "{\"sheet\":\"Data\",\"name\":\"T\",\"newName\":\"RC\"}"),
            "particle2313: table.rename preview rejects RC");
        Check(Valid("table.rename",
                "{\"sheet\":\"Data\",\"name\":\"T\",\"newName\":\"Sales\"}"),
            "particle2313: table.rename preview accepts normal name");

        // --- duplicate rules / validation rollback wiring ---
        string excel = Source("src", "OMNIX.Core", "Context", "OfficeCapabilityExcel.cs");
        string ext = Source("src", "OMNIX.Core", "Context", "OfficeCapabilityExtensions.cs");
        string engine = Source("src", "OMNIX.Core", "Context", "OfficeCapabilityEngine.cs");
        Check(excel.Contains("ConditionalAlreadyApplied(id, a, r)"),
            "particle2313: conditional appliers dedupe identical rules");
        Check(excel.Contains("Idempotent re-apply: same type/period/display flags"),
            "particle2313: trendline applier dedupes identical trendlines");
        Check(ext.Contains("PromoteIdenticalRule(r,\"cell_value\"") &&
              ext.Contains("PromoteIdenticalRule(r,\"formula\""),
            "particle2313: extension conditional rules dedupe");
        Check(excel.Contains("public static void ReplaceValidation") &&
              excel.Contains("ReplaceValidation(r, () =>"),
            "particle2313: validation applier snapshots and rolls back");
        Check(ext.Contains("OfficeCapabilityExcel.ReplaceValidation") &&
              engine.Contains("OfficeCapabilityExcel.ReplaceValidation"),
            "particle2313: all validation.Add sites use rollback");
        Check(!engine.Contains("r.Validation.Delete(); r.Validation.Add"),
            "particle2313: no bare Delete-then-Add validation left in engine");
        Check(engine.Contains("ExcelCapabilityPlan.IsDefinedName(n)") && Source("src", "OMNIX.Core", "Context", "ExcelCapabilityPlan.cs").Contains("return HostGuards.IsValidDefinedName(name);"),
            "particle2313: name.define/table.create share R1C1 validation");

        // --- installer particles ---
        string iss = Source("installer", "installer.iss");
        Check(iss.Contains("AllOk := RegistrationOk and MaintenanceOk and MaintenanceTaskInstalled;"),
            "particle2313: AllOk requires the maintenance task");
        int ssInstall = iss.IndexOf("CurStep = ssInstall", StringComparison.Ordinal);
        int ssPost = iss.IndexOf("CurStep = ssPostInstall", StringComparison.Ordinal);
        string installBlock = ssInstall >= 0 && ssPost > ssInstall
            ? iss.Substring(ssInstall, ssPost - ssInstall) : "";
        Check(installBlock.Length > 0 && !installBlock.Contains("RemoveMaintenanceTask();"),
            "particle2313: ssInstall no longer removes task (cancel rollback)");
        string task = Source("build", "install-maintenance-task.ps1");
        Check(task.Contains("[regex]::Escape($scriptPath)"),
            "particle2313: task ownership is exact-token, not substring");
        Check(task.Contains("belongs to another OMNIX installation") &&
              task.Contains("Get-TaskScannerPath"),
            "particle2313: install does not steal another installation's task");
    }
}
