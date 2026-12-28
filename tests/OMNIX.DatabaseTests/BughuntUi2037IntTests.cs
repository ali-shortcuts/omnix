using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using OMNIX.Core.Updates;

// Bughunt ui2037 (2026-12-23 20:37 Kabul): clears the 20:07 UI backlog
// (banner cancel stops the network transfer, Chat/Settings AutomationId,
// About LinkCard disabled state, installer residue/error messages
// English-only, final uninstall verify maintenance task) + update
// download progress percent. Behavioural checks for the cancellable
// download; source contracts for WPF/installer paths that cannot run
// on Linux.
public static class BughuntUi2037IntTests
{
    private const string LiteName = "OMNIX-Setup-0.3-Lite.exe";
    private const string LiteUrl =
        "https://github.com/ali-shortcuts/omnix/releases/download/v0.3/" +
        LiteName;
    private const string SumsUrl =
        "https://github.com/ali-shortcuts/omnix/releases/download/v0.3/" +
        "SHA256SUMS.txt";
    // SHA-256 of "abc" (published test vector).
    private const string AbcSha256 =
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

    private static UpdateReleaseInfo Release()
    {
        string json = "{\"tag_name\":\"v0.3\",\"draft\":false," +
            "\"prerelease\":false,\"html_url\":" +
            "\"https://github.com/ali-shortcuts/omnix/releases/tag/v0.3\"," +
            "\"assets\":[{\"name\":\"" + LiteName +
            "\",\"state\":\"uploaded\",\"browser_download_url\":\"" + LiteUrl + "\"}," +
            "{\"name\":\"SHA256SUMS.txt\",\"state\":\"uploaded\",\"browser_download_url\":\"" +
            SumsUrl + "\"}]}";
        return UpdateService.ParseLatestReleaseJson(json).Release;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        UpdateReleaseInfo release = Release();
        check(release != null, "ui2037 cancel: fixture release parses");
        if (release == null) return;
        byte[] abc = Encoding.UTF8.GetBytes("abc");
        byte[] sums = Encoding.UTF8.GetBytes(
            AbcSha256 + "  " + LiteName + "\n");

        // Pre-cancelled: nothing is fetched at all.
        var fetched = new List<string>();
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            UpdateDownloadResult r = UpdateService.DownloadAndVerify(
                release, url => { fetched.Add(url); return sums; },
                UpdateService.DefaultMaxInstallerBytes,
                UpdateService.DefaultMaxChecksumBytes, cts.Token);
            check(r.Status == UpdateStatus.Cancelled &&
                  r.InstallerBytes == null && fetched.Count == 0,
                "ui2037 cancel: pre-cancelled fetches nothing");
        }

        // Cancel during SHA256SUMS: installer transfer never starts.
        fetched.Clear();
        using (var cts = new CancellationTokenSource())
        {
            UpdateDownloadResult r = UpdateService.DownloadAndVerify(
                release, url =>
                {
                    fetched.Add(url);
                    cts.Cancel();
                    return sums;
                },
                UpdateService.DefaultMaxInstallerBytes,
                UpdateService.DefaultMaxChecksumBytes, cts.Token);
            check(r.Status == UpdateStatus.Cancelled &&
                  fetched.Count == 1 && fetched[0] == SumsUrl,
                "ui2037 cancel: cancel in sums stops installer fetch");
        }

        // Downloader aborting on the token = Cancelled, not DownloadError.
        using (var cts = new CancellationTokenSource())
        {
            UpdateDownloadResult r = UpdateService.DownloadAndVerify(
                release, url =>
                {
                    if (url == SumsUrl) return sums;
                    cts.Cancel();
                    throw new OperationCanceledException(cts.Token);
                },
                UpdateService.DefaultMaxInstallerBytes,
                UpdateService.DefaultMaxChecksumBytes, cts.Token);
            check(r.Status == UpdateStatus.Cancelled &&
                  r.InstallerBytes == null,
                "ui2037 cancel: aborted transfer is Cancelled");
        }

        // Cancel landing after installer bytes arrive: bytes discarded.
        using (var cts = new CancellationTokenSource())
        {
            UpdateDownloadResult r = UpdateService.DownloadAndVerify(
                release, url =>
                {
                    if (url == SumsUrl) return sums;
                    cts.Cancel();
                    return abc;
                },
                UpdateService.DefaultMaxInstallerBytes,
                UpdateService.DefaultMaxChecksumBytes, cts.Token);
            check(r.Status == UpdateStatus.Cancelled &&
                  r.InstallerBytes == null && !r.Verified,
                "ui2037 cancel: late cancel discards verified bytes");
        }

        // Uncancelled token path still verifies end to end.
        using (var cts = new CancellationTokenSource())
        {
            UpdateDownloadResult r = UpdateService.DownloadAndVerify(
                release, url => url == SumsUrl ? sums : abc,
                UpdateService.DefaultMaxInstallerBytes,
                UpdateService.DefaultMaxChecksumBytes, cts.Token);
            check(r.Verified && r.Status == UpdateStatus.None,
                "ui2037 cancel: uncancelled download still verifies");
        }

        string updateSvc = ReadSource(
            "src/OMNIX.Core/Updates/UpdateService.cs");
        string workspaceCs = ReadSource(
            "src/OMNIX.Core/Ui/Views/WorkspaceView.Update.cs");
        string workspaceXaml = ReadSource(
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string aboutXaml = ReadSource(
            "src/OMNIX.Core/Ui/Views/AboutView.xaml");
        string iss = ReadSource("installer/installer.iss");
        string en = ReadSource(
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = ReadSource(
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // Real transfer abort + progress wiring (cannot run on Linux).
        check(updateSvc.Contains("request.Abort()") &&
              updateSvc.Contains("cancellationToken.Register") &&
              updateSvc.Contains("ReadOrCancelled") &&
              updateSvc.Contains("GetResponseOrCancelled"),
            "ui2037 cancel: live request/read abort on token");
        check(workspaceCs.Contains("_updateCts.Cancel()") &&
              workspaceCs.Contains("cts.Token") &&
              workspaceCs.Contains("S.Update.DownloadingProgress") &&
              en.Contains("S.Update.DownloadingProgress") &&
              fa.Contains("S.Update.DownloadingProgress"),
            "ui2037 update: banner close cancels, progress fa/en");

        // Top tabs are addressable/nameable by UIA like every other
        // header control (Chat|Templates|Settings|menu unchanged).
        check(workspaceXaml.Contains(
                  "AutomationProperties.AutomationId=\"OMNIX.ChatTab\"") &&
              workspaceXaml.Contains(
                  "AutomationProperties.AutomationId=\"OMNIX.SettingsTab\"") &&
              workspaceXaml.Contains(
                  "AutomationProperties.Name=\"{DynamicResource S.Tab.Chat}\"") &&
              workspaceXaml.Contains(
                  "AutomationProperties.Name=\"{DynamicResource S.Tab.Settings}\""),
            "ui2037 tabs: Chat/Settings AutomationId + name");

        // Disabled controls must not look clickable.
        check(aboutXaml.Contains("x:Key=\"LinkCard\"") &&
              CountOccurrences(aboutXaml,
                  "Trigger Property=\"IsEnabled\" Value=\"False\"") >= 2,
            "ui2037 about: LinkCard disabled state");
        check(CountOccurrences(workspaceXaml,
                  "Trigger Property=\"IsEnabled\" Value=\"False\"") >= 2,
            "ui2037 workspace: button/tab disabled states");

        // Every user-facing installer box is en+fa via CustomMessages:
        // no SuppressibleMsgBox literal English sentence remains.
        string[] names =
        {
            "AdminBlock", "InstallVerifyFailed", "InstalledFor",
            "InstallTrustPending", "InstallRestartNeeded",
            "InstallFirstOpen", "InstallReady", "CertResidue",
            "UninstallResidueSaved", "UninstallResidueUnsaved",
            "UninstallLockedFolders", "ResidueReportHeader"
        };
        bool allBilingual = true;
        foreach (string name in names)
            if (!iss.Contains("english." + name + "=") ||
                !iss.Contains("CustomMessage('" + name + "')"))
                allBilingual = false;
        check(allBilingual,
            "ui2037 installer: all result/residue messages en+fa");
        check(!iss.Contains("SuppressibleMsgBox('OMNIX") &&
              !iss.Contains("SuppressibleMsgBox('Close"),
            "ui2037 installer: no English-only message box left");

        // Final uninstall verify reads the maintenance task back itself.
        int verifyAt = iss.IndexOf("procedure VerifyUninstallComplete");
        string verify = verifyAt >= 0
            ? iss.Substring(verifyAt) : string.Empty;
        check(verify.Contains("schtasks.exe") &&
              verify.Contains("maintenance task remains") &&
              verify.Contains("maintenance task presence unknown"),
            "ui2037 uninstall: final verify checks maintenance task");
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0, at = 0;
        while ((at = text.IndexOf(needle, at,
                   StringComparison.Ordinal)) >= 0)
        {
            count++;
            at += needle.Length;
        }
        return count;
    }
}
