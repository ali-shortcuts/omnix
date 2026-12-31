using System;
using System.IO;

// Old-code audit lane D (build/installer/tools/scripts, v0.2): structural
// regressions for defects that only bite on Windows (PowerShell 5.1 ANSI
// decoding, cmd.exe, Inno Pascal brace comments, stale packaging handoff)
// and therefore cannot execute on Linux. Real Windows CI remains the proof.
internal static class OldBuildAuditTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "installer", "installer.iss")) &&
                File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "installer", "installer.iss")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    // Pascal [Code] scanner: brace comments end at the first '}' and do not
    // nest, so a '{' (e.g. an Inno {app} constant) inside one aborts the
    // compile or silently comments out code. Strings and // comments are
    // tracked so apostrophes/braces inside them do not desync the scan.
    private static bool BraceCommentsSafe(string iss, out string problem)
    {
        problem = string.Empty;
        int codeAt = iss.IndexOf("\n[Code]", StringComparison.OrdinalIgnoreCase);
        string code = codeAt >= 0 ? iss.Substring(codeAt) : iss;
        int state = 0; // 0 normal, 1 brace comment, 2 string, 3 line comment, 4 paren comment
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            char next = i + 1 < code.Length ? code[i + 1] : '\0';
            switch (state)
            {
                case 0:
                    if (c == '{') state = 1;
                    else if (c == '(' && next == '*') { state = 4; i++; }
                    else if (c == '\'') state = 2;
                    else if (c == '/' && next == '/') state = 3;
                    break;
                case 1:
                    if (c == '{') { problem = "nested '{' inside brace comment at offset " + i; return false; }
                    if (c == '}') state = 0;
                    break;
                case 2:
                    if (c == '\'' && next == '\'') i++;
                    else if (c == '\'') state = 0;
                    else if (c == '\n') { problem = "unterminated Pascal string"; return false; }
                    break;
                case 3:
                    if (c == '\n') state = 0;
                    break;
                case 4:
                    if (c == '*' && next == ')') { state = 0; i++; }
                    break;
            }
        }
        if (state == 1 || state == 4) { problem = "unterminated comment"; return false; }
        if (state == 2) { problem = "unterminated string at EOF"; return false; }
        return true;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        string root = RepoRoot();
        check(root != null, "old-build: repo root located");
        if (root == null) return;

        // 1. Encoding: BOM-less .ps1/.bat pure ASCII; .bat never BOM;
        //    non-ASCII .ps1 (Persian fixtures) must carry a UTF-8 BOM.
        int scanned = 0, bomScripts = 0;
        bool encodingOk = true;
        foreach (string dirName in new[] { "build", "tools" })
        {
            foreach (string file in Directory.GetFiles(Path.Combine(root, dirName)))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext != ".ps1" && ext != ".bat") continue;
                scanned++;
                byte[] bytes = File.ReadAllBytes(file);
                bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                bool nonAscii = false;
                foreach (byte b in bytes) if (b > 127) { nonAscii = true; break; }
                if (bom) bomScripts++;
                if (ext == ".bat" && bom) encodingOk = false;
                if (!bom && nonAscii) encodingOk = false;
            }
        }
        check(scanned >= 65, "old-build: encoding scan covers all build/tools scripts (" + scanned + ")");
        check(encodingOk, "old-build: BOM-less ps1/bat are ASCII, bat has no BOM (PS 5.1/cmd safe)");
        check(bomScripts >= 2, "old-build: Persian-fixture ps1 scripts keep UTF-8 BOM (" + bomScripts + ")");
        string encodingGate = Read(root, "build/windows-powershell-evidence-contract.ps1");
        check(encodingGate.Contains("Get-ChildItem") && encodingGate.Contains("'.bat'"),
            "old-build: encoding gate scans every script, not a 12-file allowlist");
        string contract = Read(root, "build/contract-gates.ps1");
        check(contract.Contains("[char]0x2014") && contract.Contains("-Encoding UTF8"),
            "old-build: contract needle matches UTF-8 source under PS 5.1 and pwsh");

        // 2. Inno brace-comment safety for both .iss files.
        string problem;
        check(BraceCommentsSafe(Read(root, "installer/installer.iss"), out problem),
            "old-build: installer.iss brace comments balanced/non-nested " + problem);
        check(BraceCommentsSafe(Read(root, "installer/runtime-policy.iss"), out problem),
            "old-build: runtime-policy.iss brace comments balanced/non-nested " + problem);
        check(!BraceCommentsSafe("[Code]\n{ removes {app} folder }\nbegin end.", out problem),
            "old-build: brace scanner rejects Inno constant inside brace comment");
        check(BraceCommentsSafe("[Code]\n{ it's fine } X := '{app}'; // {ignored}\n", out problem),
            "old-build: brace scanner ignores apostrophes/braces in strings and // comments");

        // 3. Local build path: handoff-producing build, correct v0.3 name.
        string buildBat = Read(root, "build/build.bat");
        check(buildBat.Contains("build-with-fallbacks.ps1") && buildBat.Contains("OMNIX-Setup-0.3-Lite.exe"),
            "old-build: build.bat builds via fallbacks handoff and names v0.3 Lite output");
        check(!buildBat.Contains("1.0.0"), "old-build: build.bat has no three-number version");
        check(buildBat.Contains("Get-AuthenticodeSignature") && buildBat.Contains("thumbprint.txt is empty"),
            "old-build: build.bat verifies nuget signature and non-empty thumbprint");
        string fallbacks = Read(root, "build/build-with-fallbacks.ps1");
        check(fallbacks.Contains("'OMNIX.sln'") && fallbacks.Contains("'Release'") &&
              fallbacks.Contains("40-hex manifest-signing"),
            "old-build: build-with-fallbacks defaults solution/config and validates thumbprint");
        check(fallbacks.Contains("OMNIX-COMPILED-HANDOFF-001") && fallbacks.Contains("handoff.json"),
            "old-build: build stamps compiled-payload handoff with source commit");
        string package = Read(root, "build/package.ps1");
        check(package.Contains("COMPILED_HANDOFF_GUARD") && package.Contains("SourceDirty"),
            "old-build: package refuses stale handoff and stamps dirty identity");
        check(package.Contains("OMNIX-Diagnose.bat") && package.Contains("-Recurse -File"),
            "old-build: package ships Diagnose.bat and inventories payload recursively");
        check(package.Contains("PAYLOAD_PATH_GUARD"),
            "old-build: package guards recursive payload delete path");

        // 4. Workflows: bounded jobs, size gates, preview database gate.
        foreach (string wf in new[]
        {
            "build.yml", "contract.yml", "database-tests.yml", "development-preview-release.yml",
            "real-office-interactive.yml", "release-provenance.yml", "request-budget.yml",
            "source-package.yml", "windows-smoke.yml"
        })
        {
            string text = Read(root, ".github/workflows/" + wf);
            check(text.Contains("timeout-minutes:"), "old-build: " + wf + " job is time-bounded");
            check(!text.Contains("issues: write") && !text.Contains("write-all") &&
                  !text.Contains("gh issue create"),
                "old-build: " + wf + " cannot auto-file issues");
        }
        string smoke = Read(root, ".github/workflows/windows-smoke.yml");
        check(smoke.Contains("SMOKE_VERSION: 0.3-smoke") && smoke.Contains("SIZE_GUARD: Lite installer") &&
              // Round 16: payload identity must be stamped with the
              // installer version or verify exits 22 (Phase B 10
              // instead of trust-pending 11).
              smoke.Contains("package.ps1 -Version $env:SMOKE_VERSION"),
            "old-build: smoke uses two-number version and enforces Lite size gate");
        string buildYml = Read(root, ".github/workflows/build.yml");
        check(buildYml.Contains("10MB") && buildYml.Contains("48MB") &&
              buildYml.Contains("OMNIX-Diagnose.bat"),
            "old-build: build.yml keeps Lite/Offline size gates and Diagnose payload check");
        string preview = Read(root, ".github/workflows/development-preview-release.yml");
        check(preview.Contains("database-tests") && preview.Contains("DatabaseTests") &&
              preview.Contains("length) == 5"),
            "old-build: preview release waits for exact-head database-tests (5 workflows)");
        string noAuto = Read(root, "build/check-no-auto-issues.py");
        check(noAuto.Contains("*.yaml") && noAuto.Contains("write-all") && noAuto.Contains("actions"),
            "old-build: no-auto-issues gate covers yaml, write-all and composite actions");

        // 5. No dead scripts: every build/tools script is referenced by name
        //    somewhere else in the repo (omni-256.png is the icon source).
        var corpusFiles = new System.Collections.Generic.List<string>();
        var corpusTexts = new System.Collections.Generic.List<string>();
        foreach (string pattern in new[] { "*.yml", "*.yaml", "*.ps1", "*.bat", "*.iss", "*.md", "*.cs", "*.sh", "*.py" })
        {
            foreach (string file in Directory.GetFiles(root, pattern, SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar)) continue;
                try
                {
                    corpusFiles.Add(Path.GetFullPath(file));
                    corpusTexts.Add(File.ReadAllText(file));
                }
                catch { }
            }
        }
        int dead = 0;
        foreach (string dirName in new[] { "build", "tools" })
        {
            foreach (string file in Directory.GetFiles(Path.Combine(root, dirName)))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext != ".ps1" && ext != ".bat" && ext != ".sh" && ext != ".py") continue;
                string name = Path.GetFileName(file);
                string self = Path.GetFullPath(file);
                bool referenced = false;
                for (int i = 0; i < corpusFiles.Count && !referenced; i++)
                {
                    if (string.Equals(corpusFiles[i], self, StringComparison.OrdinalIgnoreCase)) continue;
                    if (corpusTexts[i].IndexOf(name, StringComparison.Ordinal) >= 0) referenced = true;
                }
                if (!referenced) dead++;
            }
        }
        check(dead == 0, "old-build: no unreferenced build/tools scripts (dead=" + dead + ")");
    }
}
