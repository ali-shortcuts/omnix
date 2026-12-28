using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Office-map guard tests (v0.2): the Ribbon map is the model's governed
// exact-tab access surface. Pins: every mapped wiring id is a registered
// capability for that host, every registered capability is wired to a
// mapped control (323 = 161/83/79, no dead and no missing), status/wiring
// agree (implemented/partial always wired, not-implemented/excluded never),
// exact tab+control resolution activates only map-whitelisted tab ids, and
// show_office_tool is a whitelisted read/navigation tool blocked in Ask.
// COM tab activation itself is unproven here; that needs real Office.
internal static class OfficeMapTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static HashSet<string> RegistryIds(string root, string host)
    {
        var ids = new HashSet<string>();
        foreach (string f in new[]
        {
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs",
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs",
            "src/OMNIX.Core/Context/OfficeCapabilityMedia.cs"
        })
            foreach (Match m in Regex.Matches(Read(root, f),
                @"(?:C|Add)\(\s*(?:x,\s*)?HostType\.(\w+)\s*,\s*""([^""]+)"""))
                if (m.Groups[1].Value == host) ids.Add(m.Groups[2].Value);
        if (host == "Excel")
            foreach (Match m in Regex.Matches(
                Read(root, "src/OMNIX.Core/Context/ExcelCapabilityPlan.cs"),
                @"\bE\(""([^""]+)"","))
                ids.Add(m.Groups[1].Value);
        if (host == "Word")
            foreach (Match m in Regex.Matches(
                Read(root, "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs"),
                @"Add\(x,\s*""([^""]+)"","))
                ids.Add(m.Groups[1].Value);
        if (host == "PowerPoint")
            foreach (Match m in Regex.Matches(
                Read(root, "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs"),
                @"Add\(x,\s*""([^""]+)"","))
                ids.Add(m.Groups[1].Value);
        return ids;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        string root = RepoRoot();
        check(root != null, "officemap: repo root located");
        if (root == null) return;

        var expected = new Dictionary<HostType, int>
        {
            { HostType.Excel, 161 }, { HostType.Word, 83 },
            { HostType.PowerPoint, 79 }
        };
        var expectedEntries = new Dictionary<HostType, int>
        {
            { HostType.Excel, 59 }, { HostType.Word, 55 },
            { HostType.PowerPoint, 51 }
        };
        foreach (var host in expected.Keys)
        {
            var entries = OfficeRibbonMap.ForHost(host);
            check(entries.Count == expectedEntries[host],
                "officemap: " + host + " has " + expectedEntries[host] +
                " mapped controls (got " + entries.Count + ")");
            check(entries.All(e => e.Tab.Length > 0 && e.Group.Length > 0 &&
                    e.Control.Length > 0 && e.Properties.Length > 0),
                "officemap: " + host + " every entry names tab/group/control/properties");
            check(entries.All(e =>
                    (e.Status == "implemented" || e.Status == "partial")
                        ? e.Wiring.Length > 0
                        : (e.Status == "not-implemented" || e.Status == "excluded") &&
                          e.Wiring.Length == 0),
                "officemap: " + host + " status and wiring agree (no implied powers)");

            var wired = new HashSet<string>();
            foreach (var e in entries)
            {
                if (e.Wiring.Length == 0 ||
                    e.Wiring.StartsWith("tool:", StringComparison.Ordinal))
                    continue;
                foreach (string id in e.Wiring.Split(','))
                    wired.Add(id.Trim());
            }
            var registered = RegistryIds(root, host.ToString());
            check(registered.Count == expected[host],
                "officemap: " + host + " registry is " + expected[host] +
                " (got " + registered.Count + ")");
            check(wired.SetEquals(registered),
                "officemap: " + host + " map wires exactly the registered " +
                "capabilities (dead=" +
                string.Join(",", wired.Except(registered)) + "; missing=" +
                string.Join(",", registered.Except(wired)) + ")");
            check(entries.Where(e => e.Wiring.StartsWith("tool:",
                    StringComparison.Ordinal))
                .All(e => ToolNames.IsWhitelisted(e.Wiring.Substring(5))),
                "officemap: " + host + " tool wiring names whitelisted tools only");
        }

        // Exact resolution: tab+control, unique control, capability id, tab.
        var sort = OfficeRibbonMap.Resolve(HostType.Excel, "Data",
            "Sort / Filter / Clear / Reapply / Advanced", "");
        check(sort != null && sort.TabIdMso == "TabData" &&
              sort.Wiring.Contains("sort.range"),
            "officemap: Excel Data>Sort resolves to TabData + sort.range");
        var byCap = OfficeRibbonMap.Resolve(HostType.Word, "", "",
            "review.accept_one");
        check(byCap != null && byCap.Tab == "Review" &&
              byCap.TabIdMso == "TabReview",
            "officemap: Word review.accept_one resolves to the Review tab");
        var byTab = OfficeRibbonMap.Resolve(HostType.PowerPoint, "",
            "", "Transitions");
        check(byTab != null && byTab.TabIdMso == "TabTransitions",
            "officemap: PowerPoint Transitions tab resolves exactly");
        check(OfficeRibbonMap.Resolve(HostType.Excel, "Nope", "Nope", "") == null,
            "officemap: unknown tab/control resolves to nothing (no guess)");
        check(OfficeRibbonMap.TabIdMsoForCapability(HostType.Excel,
                "pivot.create") == "TabInsert" &&
              OfficeRibbonMap.TabIdMsoForCapability(HostType.PowerPoint,
                "transition.set") == "TabTransitions" &&
              OfficeRibbonMap.TabIdMsoForCapability(HostType.Word,
                "toc.insert") == "TabReferences",
            "officemap: capability reveal tab comes from the wired control");
        check(!OfficeRibbonMap.IsActivatableTabId(HostType.Excel, "TabTrustCenter") &&
              !OfficeRibbonMap.IsActivatableTabId(HostType.Excel, "") &&
              OfficeRibbonMap.IsActivatableTabId(HostType.Excel, "TabData"),
            "officemap: only map-whitelisted tab ids are activatable");
        check(OfficeRibbonMap.LocationFor(HostType.Excel, "sort.range")
                .StartsWith("Data > Sort & Filter >"),
            "officemap: capability location names exact tab/group/control");

        // Tool governance: whitelisted, read/navigation, schema present,
        // blocked in Ask, aliases land only on the same tool.
        check(ToolNames.IsWhitelisted(ToolNames.ShowOfficeTool) &&
              !ToolNames.IsWriteTool(ToolNames.ShowOfficeTool) &&
              ToolSchemas.Names.Contains(ToolNames.ShowOfficeTool),
            "officemap: show_office_tool is whitelisted read/navigation with schema");
        check(AgentModePolicy.IsToolBlocked(AgentMode.Ask,
                ToolNames.ShowOfficeTool) &&
              !AgentModePolicy.RequiresConfirmation(AgentMode.Plan,
                ToolNames.ShowOfficeTool),
            "officemap: Ask blocks show_office_tool; navigation needs no write confirmation");
        check(ToolNames.Normalize("office_map") == ToolNames.ShowOfficeTool &&
              ToolNames.Normalize("showOfficeTool") == ToolNames.ShowOfficeTool,
            "officemap: aliases normalize only onto show_office_tool");

        // Docs agree and claim nothing beyond the registry.
        string mapDoc = Read(root, "docs/OFFICE-MAP.md");
        check(mapDoc.Contains("323") && mapDoc.Contains("161") &&
              mapDoc.Contains("83") && mapDoc.Contains("79") &&
              mapDoc.Contains("show_office_tool") &&
              !mapDoc.Contains("billion"),
            "officemap: OFFICE-MAP.md states 323 (161/83/79), no inflated claims");
        string executor = Read(root, "src/OMNIX.Core/Tools/ToolExecutor.cs");
        check(executor.Contains("case ToolNames.ShowOfficeTool:") &&
              executor.Contains("controlClicked=false"),
            "officemap: executor serves show_office_tool and never claims a click");
    }
}
