using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent.Database;

// Docs/version guard (v0.2): product version numbers are always exactly
// two numbers everywhere user-visible. This scans every Markdown file for
// three-or-more-segment version-looking literals (Latin or Persian digits)
// and fails on any that is not an explicitly allowlisted third-party or
// internal-schema version. It also pins the current-count claims that
// drifted before (test total fa vs en vs README, localization keys,
// 13 templates, skill content version) so they cannot silently go stale
// in one place only.
internal static class DocsVersionTests
{
    // file -> literals that are NOT the OMNIX product version.
    private static readonly Dictionary<string, string[]> Allowlist =
        new Dictionary<string, string[]>
    {
        // Excel minimum build number + a book edition in a source URL.
        { "docs/COMPETITOR-RESEARCH.md", new[] { "16.0.13127.20296", "2.54.1.27" } },
        // Microsoft VSTO runtime download version.
        { "docs/ISOLATED-OFFICE-LAB.md", new[] { "10.0.60910" } },
        // Internal knowledge-pack schema version; users see only the
        // two-number display form (explained next to the example).
        { "docs/LEARNING.md", new[] { "1.2.0" } },
        // Third-party npm package version.
        { "docs/OPENCODE-FEASIBILITY.md", new[] { "v2.6.4" } },
        // IP addresses / ranges in the SSRF block list, not versions.
        { "docs/SECURITY.md", new[]
            { "100.100.100.200", "0251.0376.0251.0376", "255.255.255.255", "192.0.0.0",
              "169.254.169.254" } },
        // Third-party DLL version.
        { "docs/SIZE-AUDIT.md", new[] { "13.0.3" } },
        // Third-party tool (DSH) version in research notes.
        { "docs/SKILLS-RESEARCH.md", new[] { "0.3.0" } },
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                File.Exists(Path.Combine(dir.FullName, "README.md")))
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

    private static string PersianToLatinDigits(string text)
    {
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] >= '۰' && chars[i] <= '۹') chars[i] = (char)('0' + chars[i] - '۰');
            else if (chars[i] >= '٠' && chars[i] <= '٩') chars[i] = (char)('0' + chars[i] - '٠');
            else if (chars[i] == '٬') chars[i] = ',';
        }
        return new string(chars);
    }

    private static string FirstGroup(string text, string pattern)
    {
        Match m = Regex.Match(text, pattern);
        return m.Success ? m.Groups[1].Value : null;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        string root = RepoRoot();
        check(root != null, "docs-version: repo root located for guard tests");
        if (root == null) return;

        // \d matches Persian/Arabic digits too, so a three-segment version
        // written in Persian digits is caught as well.
        var versionLike = new Regex(@"(?<![\w.])v?\d+\.\d+\.\d+(?:\.\d+)?");
        var offenders = new List<string>();
        var allowlistSeen = new HashSet<string>();
        foreach (string file in Directory.GetFiles(root, "*.md", SearchOption.AllDirectories))
        {
            string relative = file.Substring(root.Length).TrimStart(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Replace(Path.DirectorySeparatorChar, '/');
            if (relative.StartsWith(".git/") || relative.Contains("/bin/") ||
                relative.Contains("/obj/"))
                continue;
            string[] allowed;
            Allowlist.TryGetValue(relative, out allowed);
            foreach (Match m in versionLike.Matches(File.ReadAllText(file)))
            {
                if (allowed != null && Array.IndexOf(allowed, m.Value) >= 0)
                    allowlistSeen.Add(relative + "|" + m.Value);
                else
                    offenders.Add(relative + ": " + m.Value);
            }
        }
        check(offenders.Count == 0,
            "docs-version: no three-number version in any doc" +
            (offenders.Count == 0 ? "" : " — offenders: " + string.Join("; ", offenders)));

        int allowlistTotal = 0;
        foreach (var pair in Allowlist) allowlistTotal += pair.Value.Length;
        check(allowlistSeen.Count == allowlistTotal,
            "docs-version: allowlist has no stale entries (" +
            allowlistSeen.Count + "/" + allowlistTotal + " still present)");

        string readme = Read(root, "README.md");
        string contributing = Read(root, "CONTRIBUTING.md");
        string release = Read(root, "docs/RELEASE-NOTES.md");
        string competitor = Read(root, "docs/COMPETITOR-RESEARCH.md");
        string trace = Read(root, "docs/REQUIREMENTS-TRACEABILITY.md");

        check(readme.Contains("Release status: v0.2") &&
              readme.Contains("exactly two numbers"),
            "docs-version: README states v0.2 and the two-number rule");
        check(contributing.Contains("Version numbers are always two numbers") &&
              contributing.Contains("Never\n  add a third number segment"),
            "docs-version: CONTRIBUTING states the two-number rule without an example violation");

        // EVERY current test-total mention must agree, not just the
        // first in each file: a Latin-digit search-and-replace once
        // updated en and missed the Persian-digit fa mention, and a
        // second mention in README/competitor was unchecked entirely.
        // build/check-docs-counts.py additionally verifies the agreed
        // value against the suite's own summary line in CI.
        var releaseValues = new HashSet<string>();
        foreach (Match m in Regex.Matches(release, @"automated tests \(([\d,]+)\)"))
            releaseValues.Add(m.Groups[1].Value);
        int releaseFaCount = 0;
        foreach (Match m in Regex.Matches(release, @"\(([\d٬,]+) تست\)"))
        {
            releaseValues.Add(PersianToLatinDigits(m.Groups[1].Value));
            releaseFaCount++;
        }
        string releaseTests = releaseValues.Count == 1
            ? new List<string>(releaseValues)[0] : null;
        check(releaseTests != null && releaseFaCount > 0,
            "docs-version: release notes fa/en test counts agree (" +
            string.Join("/", new List<string>(releaseValues)) + ")");

        var readmeValues = new HashSet<string>();
        foreach (Match m in Regex.Matches(readme, @"([\d,]+) tests\b"))
            readmeValues.Add(m.Groups[1].Value);
        string readmeTests = readmeValues.Count == 1
            ? new List<string>(readmeValues)[0] : null;
        check(readmeTests != null && readmeTests == releaseTests,
            "docs-version: README test counts match release notes (" +
            string.Join("/", new List<string>(readmeValues)) + ")");

        var competitorValues = new HashSet<string>();
        foreach (Match m in Regex.Matches(competitor, @"([\d,]+) tests\b"))
            competitorValues.Add(m.Groups[1].Value);
        check(competitorValues.Count == 1 && competitorValues.Contains(readmeTests),
            "docs-version: competitor-research test counts match README (" +
            string.Join("/", new List<string>(competitorValues)) + ")");

        string traceTests = null;
        foreach (Match m in Regex.Matches(trace, @"suite \*\*([\d,]+) passed"))
            traceTests = m.Groups[1].Value;
        check(traceTests != null && traceTests == readmeTests,
            "docs-version: traceability latest suite count matches README (" +
            traceTests + ")");

        // Derived from the dictionary itself, never a hardcoded total:
        // a hardcoded 348 here would pass forever after the dictionary
        // grew, as long as the docs kept repeating the stale number.
        string dictionary = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        int actualKeys = Regex.Matches(dictionary, @"x:Key=""").Count;
        bool keysOk = actualKeys > 0;
        string keysDetail = actualKeys > 0 ? "" : "dictionary unreadable";
        foreach (string relative in new[]
            { "README.md", "docs/ARCHITECTURE.md", "docs/DIAGNOSTICS.md",
              "docs/COMPETITOR-RESEARCH.md", "docs/CAPABILITY-COVERAGE.md" })
        {
            string text = Read(root, relative);
            bool found = false;
            foreach (Match m in Regex.Matches(text,
                @"(?<![≤+\d])(\d+) (?:localization keys|fa/en keys|keys\))|keys\s+(\d+) fa\+en"))
            {
                string value = m.Groups[1].Success
                    ? m.Groups[1].Value : m.Groups[2].Value;
                if (value == actualKeys.ToString()) found = true;
                else { keysOk = false; keysDetail = relative + ": " + m.Value; }
            }
            if (!found) { keysOk = false; keysDetail = relative + ": no current key claim"; }
        }
        check(keysOk,
            "docs-version: current docs agree on " + actualKeys +
            " localization keys" + (keysOk ? "" : " — " + keysDetail));

        string afghanSkill = Read(root, "docs/AFGHAN-SKILL.md");
        check(DatabaseTemplates.Names.Length == 13 &&
              afghanSkill.Contains("lists all 13 templates") &&
              afghanSkill.Contains("carries 13 recipes"),
            "docs-version: template/recipe counts match code (13)");

        string skillPack = Read(root, "skills/afghan-business/SKILL.md");
        string skillVersion = FirstGroup(skillPack, @"(?m)^version: (\d+\.\d+)");
        check(skillVersion != null &&
              afghanSkill.Contains("(content version " + skillVersion + ")"),
            "docs-version: Afghan skill doc version matches SKILL.md (" +
            skillVersion + ")");
    }
}
