using System;
using System.IO;
using OMNIX.Core.Updates;

// Bughunt ui1937: UI/Update/Tools/Preview/installer lane. Behavioural
// checks for UpdateService particles + source contracts for the
// WPF/installer paths that cannot run on Linux.
public static class BughuntUi1937IntTests
{
    private const string Lite = "OMNIX-Setup-0.3-Lite.exe";
    private const string Abc =
        "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    private static string ReadSource(string relative)
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        return string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;

        // 1. Installer Office detection: Program Files, never Common Files.
        string iss = ReadSource("installer/installer.iss");
        check(iss.Contains("'{pf32}'") && iss.Contains("'{pf64}'") &&
              !iss.Contains("commonpf"),
            "ui1937 installer: Office folders under pf32/pf64, no commonpf");
        // 2. VSTO identity beyond any Microsoft signer + consent prompt.
        check(iss.Contains("OriginalFilename") &&
              iss.Contains("Visual Studio|VSTO|Office") &&
              iss.Contains("VstoDownloadPrompt"),
            "ui1937 installer: VSTO signer+identity check, download consent");
        // 3. Single Setup instance + OMNIX-Update uninstall sweep/residue.
        check(iss.Contains("SetupMutex=OMNIX-Setup-SingleInstance") &&
              iss.Contains("RemoveTreeWithRetry(TempDir + '\\OMNIX-Update')") &&
              iss.Contains("RemoveTreeWithRetry(TmpDir + '\\OMNIX-Update')") &&
              iss.Contains("OMNIX-Update folder remains"),
            "ui1937 installer: SetupMutex + TEMP/TMP OMNIX-Update sweep");
        // 4. Close-Office wait/retry with fa text via CustomMessages.
        check(iss.Contains("WaitForOfficeClose") &&
              iss.Contains("CustomMessage('CloseOfficeToUpdate')") &&
              iss.Contains("english.CloseOfficeToUpdate="),
            "ui1937 installer: close-Office Retry/Cancel, en+fa message");

        // 6a. Tag "V0.3" displays as v0.3 and must download, not reject.
        string baseUrl =
            "https://github.com/ali-shortcuts/omnix/releases/download/V0.3/";
        string json = "{\"tag_name\":\"V0.3\",\"draft\":false," +
            "\"prerelease\":false,\"assets\":[" +
            "{\"name\":\"" + Lite + "\",\"state\":\"uploaded\",\"browser_download_url\":\"" +
            baseUrl + Lite + "\"}," +
            "{\"name\":\"SHA256SUMS.txt\",\"state\":\"uploaded\",\"browser_download_url\":\"" +
            baseUrl + "SHA256SUMS.txt\"}]}";
        UpdateCheckResult parsed = UpdateService.ParseLatestReleaseJson(json);
        check(parsed.Status == UpdateStatus.None && parsed.Release != null &&
              parsed.Release.Version.ToString() == "v0.3",
            "ui1937 update: V0.3 tag parses and displays v0.3");
        int downloads = 0;
        UpdateDownloadResult dl = parsed.Release == null ? null :
            UpdateService.DownloadAndVerify(parsed.Release, url =>
            {
                downloads++;
                return url.EndsWith("SHA256SUMS.txt")
                    ? System.Text.Encoding.UTF8.GetBytes(
                        Abc + "  " + Lite + "\n")
                    : System.Text.Encoding.UTF8.GetBytes("abc");
            });
        check(dl != null && dl.Verified && downloads == 2,
            "ui1937 update: V0.3 release downloads+verifies (not rejected)");

        // 6b. Every redirect hop validated; deadline bounds slow-drip.
        check(UpdateService.ResolveRedirectUrl(
                  "https://github.com/ali-shortcuts/omnix/releases/" +
                  "download/v0.3/" + Lite,
                  "https://release-assets.githubusercontent.com/x?sig=1")
              != null &&
              UpdateService.ResolveRedirectUrl(
                  "https://github.com/x", "https://evil.example/x")
              == null &&
              UpdateService.ResolveRedirectUrl(
                  "https://github.com/x", "http://github.com/x") == null &&
              UpdateService.ResolveRedirectUrl(
                  "https://github.com/x", null) == null,
            "ui1937 update: redirect hops allowlist-validated");
        DateTime t0 = new DateTime(2026, 12, 23, 0, 0, 0,
            DateTimeKind.Utc);
        check(!UpdateService.IsDownloadDeadlineExceeded(
                  t0, t0.AddMinutes(4), TimeSpan.FromMinutes(5)) &&
              UpdateService.IsDownloadDeadlineExceeded(
                  t0, t0.AddMinutes(6), TimeSpan.FromMinutes(5)),
            "ui1937 update: whole-download deadline");
        string svc = ReadSource("src/OMNIX.Core/Updates/UpdateService.cs");
        check(svc.Contains("AllowAutoRedirect = false") &&
              svc.Contains("DownloadDeadline") &&
              svc.Contains("exception = null") &&
              svc.Contains("ex);"),
            "ui1937 update: manual redirects, deadline, exception recorded");

        // 3/4/6 UI contracts (WPF cannot run here).
        string ui = ReadSource(
            "src/OMNIX.Core/Ui/Views/WorkspaceView.Update.cs");
        check(ui.Contains("OMNIX-Update-Installer") &&
              ui.Contains("WaitOne(0)"),
            "ui1937 ui: cross-pane/host update mutex");
        check(ui.Contains("_updateGeneration++") &&
              ui.Contains("generation != _updateGeneration") &&
              ui.Contains("Cancelled"),
            "ui1937 ui: closing banner cancels pending installer launch");
        check(ui.Contains("S.Update.StartedWithPath") &&
              ui.Contains("Directory.GetDirectories(updateRoot)"),
            "ui1937 ui: installer path shown, stale update dirs cleaned");
        check(ui.Contains("UpdateVersion? CurrentVersion()") &&
              !ui.Contains("return new UpdateVersion(0, 2)") &&
              ui.Contains("UnknownVersion"),
            "ui1937 ui: unknown current version never guessed as v0.2");
        check(ui.Contains("update-last-check.txt") &&
              ui.Contains("_sharedLastUpdateCheckUtc"),
            "ui1937 ui: auto-check throttle shared+persisted");
        string en = ReadSource(
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = ReadSource(
            "src/OMNIX.Core/Localization/Strings-fa.xml");
        check(en.Contains("S.Update.StartedWithPath") &&
              fa.Contains("S.Update.StartedWithPath"),
            "ui1937 ui: StartedWithPath string in en+fa");
    }
}
