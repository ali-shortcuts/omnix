using System;
using System.IO;
using System.Text;
using OMNIX.Core.Agent;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;

// Security/privacy/uninstall bug-hunt lane (2026-12-22): picture content
// sniffing, user-skills reparse-point refusal, and installer contract
// pins for the Offline VSTO signature check, certificate-fallback
// identity bypass, TMP sweep, residue warning and maintenance-task stop.
// Windows-only behaviour (Inno, cert stores, scheduled tasks) stays a
// real-machine gate; these pin the shapes so a silent revert fails here.
internal static class SecurityBughuntTests
{
    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;

        // --- Picture content must match its extension ---
        byte[] png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };
        byte[] exe = { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00 };
        check(PictureContentPolicy.Validate("C:\\pics\\a.png", png) == null,
            "picture: real PNG head accepted");
        check(PictureContentPolicy.Validate("C:\\pics\\a.png", exe) != null,
            "picture: renamed executable as .png refused");
        check(PictureContentPolicy.Validate("C:\\pics\\a.jpg",
                new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0 }) == null,
            "picture: real JPEG head accepted");
        check(PictureContentPolicy.Validate("C:\\pics\\a.gif",
                Encoding.ASCII.GetBytes("GIF89a....")) == null,
            "picture: real GIF head accepted");
        check(PictureContentPolicy.Validate("C:\\pics\\a.bmp",
                Encoding.ASCII.GetBytes("BM....")) == null,
            "picture: real BMP head accepted");
        check(PictureContentPolicy.Validate("C:\\pics\\a.tiff",
                new byte[] { 0x49, 0x49, 0x2A, 0x00, 8, 0 }) == null,
            "picture: real TIFF head accepted");
        check(PictureContentPolicy.Validate("C:\\pics\\a.png", new byte[] { 1, 2 }) != null,
            "picture: too-small file refused");
        check(PictureContentPolicy.Validate("C:\\pics\\a.exe", png) != null,
            "picture: unsupported extension refused by content policy");

        // --- SVG: plain local ok, active/external refused ---
        check(PictureContentPolicy.Validate("C:\\pics\\a.svg",
                Encoding.UTF8.GetBytes(
                    "<svg xmlns='http://www.w3.org/2000/svg'><rect width='1'/></svg>")) == null,
            "picture: plain local SVG accepted");
        check(PictureContentPolicy.Validate("C:\\pics\\a.svg",
                Encoding.UTF8.GetBytes(
                    "<svg><script>alert(1)</script></svg>")) != null,
            "picture: SVG with script refused");
        check(PictureContentPolicy.Validate("C:\\pics\\a.svg",
                Encoding.UTF8.GetBytes(
                    "<svg><image href=\"https://example.invalid/x.png\"/></svg>")) != null,
            "picture: SVG with external href refused");
        check(PictureContentPolicy.Validate("C:\\pics\\a.svg",
                Encoding.UTF8.GetBytes(
                    "<svg onload=\"alert(1)\"><rect/></svg>")) != null,
            "picture: SVG with event handler refused");
        check(PictureContentPolicy.Validate("C:\\pics\\a.svg",
                Encoding.UTF8.GetBytes(
                    "<!DOCTYPE svg [<!ENTITY x 'y'>]><svg/>")) != null,
            "picture: SVG with entity refused");
        check(PictureContentPolicy.Validate("C:\\pics\\a.svg", exe) != null,
            "picture: renamed executable as .svg refused");

        // --- User skills: reparse points never followed ---
        string root = Path.Combine(Path.GetTempPath(),
            "omnix-sec-bughunt-" + Guid.NewGuid().ToString("N"));
        try
        {
            string skills = Path.Combine(root, "skills");
            string outside = Path.Combine(root, "outside");
            Directory.CreateDirectory(skills);
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "evil.md"),
                "---\nid: evil\n---\noutside pack");
            File.WriteAllText(Path.Combine(skills, "good.md"),
                "---\nid: good\n---\ninside pack");
            bool linkMade = false;
            try
            {
                // net8 test host: symlink creation; on Windows this needs
                // privilege, so the check is conditional there.
                File.CreateSymbolicLink(
                    Path.Combine(skills, "evil.md"),
                    Path.Combine(outside, "evil.md"));
                linkMade = true;
            }
            catch { /* platform/privilege: contract pin below still runs */ }
            var texts = SkillLoader.UserTexts(skills);
            bool sawGood = false, sawEvil = false;
            foreach (var kv in texts)
            {
                if (kv.Value.Contains("inside pack")) sawGood = true;
                if (kv.Value.Contains("outside pack")) sawEvil = true;
            }
            check(sawGood, "skills: plain user pack still loads");
            check(!linkMade || !sawEvil,
                "skills: symlinked pack outside skills folder not loaded");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }

        // --- Known-secret redaction (bare unprefixed keys) ---
        string canary = "AbCdEfGh12345678IjKlMnOp87654321";
        LogRedactor.RegisterKnownSecret(canary);
        check(!LogRedactor.Redact("my key is " + canary + " please")
                .Contains(canary),
            "redact: registered bare key removed from chat text");
        check(!LogRedactor.RedactForExport("value " + canary)
                .Contains(canary),
            "redact: registered bare key removed from export text");
        string unknown = "ZxYwVuTs98765432RqPoNmLk12345678";
        check(!LogRedactor.Redact("api key " + unknown).Contains(unknown),
            "redact: keyword+space api key value removed");
        check(!LogRedactor.Redact("password is hunter2hunter2")
                .Contains("hunter2hunter2"),
            "redact: password-is value removed");
        check(!LogRedactor.Redact("\u06a9\u0644\u06cc\u062f \u0645\u0646 " + unknown + " \u0627\u0633\u062a")
                .Contains(unknown),
            "redact: Persian key phrasing value removed");
        check(LogRedactor.Redact("the token count is 42")
                .Contains("42"),
            "redact: short numeric token mention survives");
        check(LogRedactor.Redact("token generation finished")
                .Contains("generation"),
            "redact: prose after keyword not mangled");
        string split = canary.Substring(0, 16) + "\n" +
            canary.Substring(16);
        check(!LogRedactor.Redact("wrapped " + split + " end")
                .Contains(canary.Substring(0, 16)),
            "redact: whitespace-split registered key removed");
        check(PictureContentPolicy.Validate("C:\\pics\\a.svg",
                Encoding.UTF8.GetBytes(
                    "<svg><image href = 'https://example.invalid/x.png'/></svg>")) != null,
            "picture: SVG external href with spaces refused");
        check(PictureContentPolicy.Validate("C:\\pics\\a.svg",
                Encoding.UTF8.GetBytes(
                    "<svg><rect style=\"fill:url( //example.invalid/x)\"/></svg>")) != null,
            "picture: SVG external url() refused");

        // --- Endpoint URL embedded secret never persists ---
        var settings = OmnixSettings.CreateDefaults();
        settings.CustomProvider = new CustomProviderConfig
        {
            BaseUrl = "https://user:" + "pass@gw.example.invalid/v1?key=canary#frag"
        };
        settings.ClampLimits();
        check(!settings.CustomProvider.BaseUrl.Contains("pass") &&
              !settings.CustomProvider.BaseUrl.Contains("canary") &&
              !settings.CustomProvider.BaseUrl.Contains("user"),
            "settings: endpoint userinfo/query/fragment stripped");
        check(settings.CustomProvider.BaseUrl
                .StartsWith("https://gw.example.invalid/v1"),
            "settings: clean endpoint host/path kept");

        // --- Installer / script contract pins ---
        string repo = RepoRoot();
        check(repo != null, "sec-bughunt: repo root located");
        if (repo == null) return;
        string installer = Read(repo, "installer/installer.iss");
        string task = Read(repo, "build/install-maintenance-task.ps1");
        string learning = Read(repo,
            "src/OMNIX.Core/Agent/Database/LearningService.cs");
        string media = Read(repo,
            "src/OMNIX.Core/Context/OfficeCapabilityMedia.cs");

        int offlineVerify = installer.IndexOf(
            "The bundled Microsoft VSTO Runtime failed signature verification",
            StringComparison.Ordinal);
        check(offlineVerify > 0 &&
              installer.Contains("if not VerifyMicrosoftSignature(VstoExe) then"),
            "installer: Offline bundled VSTO Authenticode-verified before run");
        check(installer.Contains("(^|,\\s*)O=Microsoft Corporation(,|$)"),
            "installer: Microsoft signer subject anchored (no lookalike O=)");
        check(installer.Contains(
                "No fallback deletion: a failed identity check must not be bypassed"),
            "installer: cert helper failure never falls through to certutil deletion");
        check(installer.Contains("{%TMP}") &&
              installer.Contains("UninstallResidueFolders"),
            "installer: TMP sweep + locked-residue warning on uninstall");
        check(task.Contains("Stop-ScheduledTask"),
            "installer: running maintenance task stopped before unregister");
        check(learning.Contains("HttpClientFactory.EnsureTls()"),
            "learning: knowledge fetch applies TLS 1.2 floor");
        check(media.Contains("PictureContentPolicy.Validate") &&
              media.Contains("FileAttributes.ReparsePoint"),
            "picture: content sniff + reparse refusal wired at insert");
    }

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
        return File.Exists(Path.Combine(cwd, "installer", "installer.iss"))
            ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }
}
