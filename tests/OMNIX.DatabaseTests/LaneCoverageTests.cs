using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using OMNIX.Core.Tools;

// Capability-coverage guard tests (v0.2): the registry in
// OfficeCapabilityEngine/Extensions/Media is the advertised catalog
// (list_office_capabilities) and the Apply switches are the implemented
// surface. These source-contract checks pin registry == dispatch per host
// (no advertised-unimplemented, no implemented-unregistered, no duplicate
// descriptor or dispatch case), fail-closed Prepare/Apply, the
// preview/confirm/read-back classification, and the coverage docs' counts
// and per-capability mentions. COM behaviour itself is not proven here;
// that still needs real Windows/Office.
internal static class LaneCoverageTests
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

    private sealed class Cap
    {
        public string Host, Id, Category, Description, Args;
    }

    private static List<Cap> Registry(params string[] sources)
    {
        var caps = new List<Cap>();
        var rx = new Regex(
            @"(?:C|Add)\(\s*(?:x,\s*)?HostType\.(\w+)\s*,\s*""([^""]+)""\s*,\s*""([^""]*)""\s*,\s*""((?:[^""\\]|\\.)*)""\s*,\s*""((?:[^""\\]|\\.)*)""");
        foreach (string src in sources)
            foreach (Match m in rx.Matches(src))
                caps.Add(new Cap
                {
                    Host = m.Groups[1].Value,
                    Id = m.Groups[2].Value,
                    Category = m.Groups[3].Value,
                    Description = m.Groups[4].Value,
                    Args = m.Groups[5].Value
                });
        return caps;
    }

    // Host-implicit descriptors: WordLane/PowerPoint Add(x, "id", ...)
    // and the Excel catalog E("id", ...) in ExcelCapabilityPlan.
    private static List<Cap> RegistryImplicit(string src, string host, bool excelCatalog)
    {
        var caps = new List<Cap>();
        var rx = excelCatalog
            ? new Regex(@"\bE\(""([^""]+)"",\s*""([^""]*)""")
            : new Regex(@"Add\(x,\s*""([^""]+)"",\s*""([^""]*)""");
        foreach (Match m in rx.Matches(src))
            caps.Add(new Cap
            {
                Host = host, Id = m.Groups[1].Value,
                Category = m.Groups[2].Value,
                Description = "catalog", Args = ""
            });
        return caps;
    }

    // Dispatch case ids per host from one source file. Segments are cut at
    // the given markers (in file order); only capability-shaped case labels
    // count (dotted ids, plus the one historical non-dotted id goal_seek),
    // so nested enum switches (paper size, transition type, ...) are ignored.
    private static Dictionary<string, List<string>> Dispatch(
        string src, string[] hosts, string[] markers)
    {
        var result = new Dictionary<string, List<string>>();
        var starts = markers.Select(mk => src.IndexOf(mk, StringComparison.Ordinal)).ToArray();
        for (int i = 0; i < hosts.Length; i++)
        {
            int start = starts[i];
            int end = src.Length;
            for (int j = 0; j < starts.Length; j++)
                if (starts[j] > start && starts[j] < end) end = starts[j];
            var ids = new List<string>();
            if (start >= 0)
                foreach (Match m in Regex.Matches(src.Substring(start, end - start),
                             @"case ""([^""]+)"":"))
                    if (m.Groups[1].Value.Contains(".") || m.Groups[1].Value == "goal_seek")
                        ids.Add(m.Groups[1].Value);
            result[hosts[i]] = ids;
        }
        return result;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        string root = RepoRoot();
        check(root != null, "coverage: repo root located for contract tests");
        if (root == null) return;

        string engine = Read(root, "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string ext = Read(root, "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        string media = Read(root, "src/OMNIX.Core/Context/OfficeCapabilityMedia.cs");
        string tools = Read(root, "src/OMNIX.Core/Tools/Tools.cs");
        string excelPlan = Read(root, "src/OMNIX.Core/Context/ExcelCapabilityPlan.cs");
        string excelCaps = Read(root, "src/OMNIX.Core/Context/OfficeCapabilityExcel.cs");
        string wordLane = Read(root, "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");
        string pptCaps = Read(root, "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        string coverageDoc = Read(root, "docs/CAPABILITY-COVERAGE.md");
        check(engine.Length > 0 && ext.Length > 0 && media.Length > 0,
            "coverage: registry sources readable");

        var caps = Registry(engine, ext, media);
        caps.AddRange(RegistryImplicit(excelPlan, "Excel", true));
        caps.AddRange(RegistryImplicit(wordLane, "Word", false));
        caps.AddRange(RegistryImplicit(pptCaps, "PowerPoint", false));
        string[] hosts = { "Excel", "Word", "PowerPoint" };
        var expected = new Dictionary<string, int>
            { { "Excel", 161 }, { "Word", 83 }, { "PowerPoint", 79 } };
        check(caps.Count == 323, "coverage: 323 registry descriptors (got " + caps.Count + ")");
        foreach (string host in hosts)
            check(caps.Count(c => c.Host == host) == expected[host],
                "coverage: " + host + " has " + expected[host] + " capabilities");
        check(caps.Select(c => c.Host + ":" + c.Id).Distinct().Count() == caps.Count,
            "coverage: no duplicate (host,id) descriptor");
        check(caps.All(c => c.Category.Length > 0 && c.Description.Length > 0),
            "coverage: every descriptor has category and description");
        check(caps.All(c => Regex.IsMatch(c.Id, @"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)*$")),
            "coverage: every capability id is lowercase dotted (goal_seek excepted by shape)");

        // Registry == dispatch, per host, across engine + extensions + media.
        var dispatch = hosts.ToDictionary(h => h, h => new List<string>());
        foreach (var part in new[]
        {
            Dispatch(engine, hosts, new[]
            {
                "public static void Apply(Excel.Application",
                "public static void Apply(Word.Application",
                "public static void Apply(Ppt.Application"
            }),
            Dispatch(ext, hosts, new[] { "TryApplyExcel", "TryApplyWord", "TryApplyPowerPoint" }),
            Dispatch(media, hosts, new[] { "TryApplyExcel", "TryApplyWord", "TryApplyPowerPoint" }),
            Dispatch(excelCaps, new[] { "Excel" },
                new[] { "public static bool TryApply(Excel.Application" }),
            Dispatch(wordLane, new[] { "Word" },
                new[] { "public static bool TryApplyWord" }),
            Dispatch(pptCaps, new[] { "PowerPoint" },
                new[] { "public static bool TryApplyPowerPoint" })
        })
            foreach (string host in hosts)
                if (part.ContainsKey(host)) dispatch[host].AddRange(part[host]);

        foreach (string host in hosts)
        {
            var registered = caps.Where(c => c.Host == host).Select(c => c.Id).ToList();
            var implemented = dispatch[host];
            check(implemented.Distinct().Count() == implemented.Count,
                "coverage: " + host + " has no duplicate/shadowed dispatch case");
            var unimplemented = registered.Except(implemented).ToList();
            var unregistered = implemented.Except(registered).ToList();
            check(unimplemented.Count == 0,
                "coverage: " + host + " no advertised-unimplemented capability" +
                (unimplemented.Count > 0 ? " :: " + string.Join(",", unimplemented) : ""));
            check(unregistered.Count == 0,
                "coverage: " + host + " no implemented-unregistered capability" +
                (unregistered.Count > 0 ? " :: " + string.Join(",", unregistered) : ""));
        }

        // Fail-closed: Prepare and Apply in every host engine reject ids the
        // registry does not list, and the switch default throws.
        foreach (string host in hosts)
        {
            int existsChecks = Regex.Matches(engine,
                @"OfficeCapabilityRegistry\.Exists\(HostType\." + host + @",id\)").Count;
            check(existsChecks >= 2,
                "coverage: " + host + " Prepare+Apply both fail closed on unregistered id");
            check(engine.Contains("throw new ArgumentException(\"Unsupported " + host +
                    " capability: \"+id)"),
                "coverage: " + host + " dispatch default throws (no silent no-op)");
        }

        // Host adapters advertise/route only their own host's catalog.
        foreach (var pair in new[]
        {
            new[] { "Excel", "ExcelHostAdapter.cs", "ExcelCapabilityEngine" },
            new[] { "Word", "WordHostAdapter.cs", "WordCapabilityEngine" },
            new[] { "PowerPoint", "PowerPointHostAdapter.cs", "PowerPointCapabilityEngine" }
        })
        {
            string adapter = Read(root, "src/OMNIX.Core/Context/" + pair[1]);
            check(adapter.Contains("OfficeCapabilityRegistry.Search(HostType." + pair[0] + ","),
                "coverage: " + pair[0] + " adapter lists only its own catalog");
            check(adapter.Contains(pair[2] + ".Prepare(") && adapter.Contains(pair[2] + ".Apply("),
                "coverage: " + pair[0] + " adapter routes preview/apply to its engine");
        }

        // Tool surface: execute is a write tool, list is read-only, both have
        // provider schemas (catalog == whitelist is pinned elsewhere).
        check(ToolNames.IsWriteTool(ToolNames.ExecuteOfficeCapability),
            "coverage: execute_office_capability is a write tool (preview/confirm applies)");
        check(!ToolNames.IsWriteTool(ToolNames.ListOfficeCapabilities) &&
              ToolSchemas.Names.Contains(ToolNames.ExecuteOfficeCapability) &&
              ToolSchemas.Names.Contains(ToolNames.ListOfficeCapabilities),
            "coverage: list_office_capabilities is read-only and both tools have schemas");

        // Confirm class: every destructive-shaped capability confirms even
        // in Edit mode; the high-risk id list names only registered ids.
        var allIds = new HashSet<string>(caps.Select(c => c.Id));
        string hrSegment = tools.Substring(
            tools.IndexOf("private static readonly HashSet<string> HighRiskCapabilities",
                StringComparison.Ordinal));
        hrSegment = hrSegment.Substring(0,
            hrSegment.IndexOf("public static bool IsHighRisk", StringComparison.Ordinal));
        var hrIds = Regex.Matches(hrSegment, @"""([a-z][a-z0-9_.]+)""")
            .Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        check(hrIds.Count > 0 && hrIds.All(allIds.Contains),
            "coverage: high-risk list contains no dead capability id");
        var destructive = caps.Where(c =>
            Regex.IsMatch(c.Id, @"delete|protect|clear|remove|reject")).ToList();
        check(destructive.All(c => AgentModePolicy.IsHighRisk(
                ToolNames.ExecuteOfficeCapability,
                "{\"capability\":\"" + c.Id + "\",\"args\":{}}")),
            "coverage: every delete/protect/clear/remove/reject capability confirms in Edit");
        int highRiskEntries = caps.Count(c => AgentModePolicy.IsHighRisk(
            ToolNames.ExecuteOfficeCapability,
            "{\"capability\":\"" + c.Id + "\",\"args\":{}}"));
        check(highRiskEntries == 107,
            "coverage: 107 of 323 host entries are high-risk/confirm-in-Edit (got " +
            highRiskEntries + ")");

        // Preview class: bespoke pre-confirmation validation/detail ids must
        // be registered; everything else falls back to the exact-arguments
        // PreviewDetail in each host Prepare.
        var bespoke = new HashSet<string>();
        foreach (string segment in new[] { engine, media })
            foreach (Match m in Regex.Matches(segment, @"case ""([a-z][a-z0-9_.]+\.[a-z0-9_]+)"":"))
                bespoke.Add(m.Groups[1].Value);
        // (dispatch ids are all registered by the checks above; the bespoke
        // preview switches share the same case-label shape)
        check(bespoke.All(allIds.Contains),
            "coverage: no bespoke-preview case names an unregistered capability");
        check(Regex.Matches(engine, @"CapabilityArgs\.PreviewDetail\(id").Count >= 3,
            "coverage: every host Prepare falls back to exact-arguments preview");
        check(engine.Contains("SafetyPreviewDetail(id") &&
              engine.Contains("OfficeCapabilityMedia.DescribePreview(HostType.Excel") &&
              engine.Contains("OfficeCapabilityMedia.DescribePreview(HostType.Word") &&
              engine.Contains("OfficeCapabilityMedia.DescribePreview(HostType.PowerPoint"),
            "coverage: safety + media pre-confirmation validation wired in all hosts");

        // Read-back class: pinned set of capabilities whose Apply verifies
        // its own result and fails loudly instead of claiming success.
        // Everything not listed is honestly no-read-back (see coverage doc).
        var readBack = new HashSet<string>
        {
            // 14 media capabilities (OfficeCapabilityMedia)
            "Excel:picture.insert", "Excel:shape.delete", "Excel:pivot.create",
            "Excel:pivot.refresh", "Excel:sparkline.add", "Excel:page.paper",
            "Word:picture.insert", "Word:chart.insert", "Word:style.create",
            "Word:table.style",
            "PowerPoint:picture.insert", "PowerPoint:chart.insert",
            "PowerPoint:section.add", "PowerPoint:transition.set",
            // text/heading writes with explicit read-back comparison
            "Excel:sheet.heading", "Word:paragraph.write", "Word:table.cell_text",
            "PowerPoint:shape.text", "PowerPoint:table.cell_text",
            "PowerPoint:notes.set"
        };
        check(readBack.Count == 20 &&
              readBack.All(k => caps.Any(c => c.Host + ":" + c.Id == k)),
            "coverage: read-back class is 20 registered host entries");
        check(media.Contains("read-back verification failed") &&
              engine.Contains("Heading read-back verification failed") &&
              engine.Contains("Shape text read-back verification failed") &&
              ext.Contains("Table cell text read-back verification failed"),
            "coverage: read-back verification code present for pinned classes");

        // Docs: counts agree everywhere they are stated, and the coverage
        // doc mentions every registered capability (shorthand expanded).
        foreach (string docPath in new[]
        {
            "docs/CAPABILITY-COVERAGE.md", "docs/OFFICE-CAPABILITIES.md",
            "docs/OFFICE-EXECUTION-UPDATE.md"
        })
        {
            string doc = Read(root, docPath);
            check(doc.Contains("323") && doc.Contains("161") &&
                  doc.Contains("83") && doc.Contains("79") &&
                  !doc.Contains("200 implemented operations"),
                "coverage: " + docPath + " states 323 (161/83/79), not stale counts");
        }
        var mentioned = new HashSet<string>();
        foreach (Match g in Regex.Matches(coverageDoc, @"`([^`]+)`"))
            foreach (string tok in Regex.Split(g.Groups[1].Value, @"[\s,;()]+"))
            {
                if (tok.Contains("/") && tok.Split('/')[0].Contains("."))
                {
                    string prefix = tok.Substring(0, tok.IndexOf('.'));
                    foreach (string part in tok.Substring(tok.IndexOf('.') + 1).Split('/'))
                        mentioned.Add(part.Contains(".") ? part : prefix + "." + part);
                }
                else if (Regex.IsMatch(tok, @"^[a-z][a-z0-9_.]+$"))
                    mentioned.Add(tok);
            }
        var undocumented = caps.Where(c => !mentioned.Contains(c.Id))
            .Select(c => c.Host + ":" + c.Id).ToList();
        check(undocumented.Count == 0,
            "coverage: CAPABILITY-COVERAGE.md mentions every capability" +
            (undocumented.Count > 0 ? " :: " + string.Join(",", undocumented) : ""));
        var advertisedDead = mentioned.Where(id => id.Contains(".") &&
                !allIds.Contains(id) &&
                !id.StartsWith("docs/", StringComparison.Ordinal))
            .Where(id => caps.Any(c => c.Id.Split('.')[0] == id.Split('.')[0]))
            .ToList();
        check(advertisedDead.Count == 0,
            "coverage: CAPABILITY-COVERAGE.md advertises no unregistered capability" +
            (advertisedDead.Count > 0 ? " :: " + string.Join(",", advertisedDead) : ""));
    }
}
