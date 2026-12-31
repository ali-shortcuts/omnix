using System;
using System.IO;
using OMNIX.Core.Updates;

// Bughunt ui2107 (2026-12-23 21:07 Kabul): clears the 20:37 UI backlog
// (pane hide mid-download silently installed, progress % needed
// Content-Length, silent VSTO download logging) + PrepareToInstall /
// AcquireVstoRedist return-string messages bypassed CustomMessages
// (the channel ui2037's SuppressibleMsgBox sweep missed) + pane hide never
// reached View.OnPaneClosing (Settings edits / CancelPending).
// Behavioural checks for progress math; source contracts for
// WPF/installer paths that cannot run on Linux.
public static class BughuntUi2107Tests
{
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

        // --- Progress math: no Content-Length = indeterminate ---
        UpdateDownloadProgress noLen =
            UpdateService.CreateProgress(1572864, -1);
        check(noLen.IsIndeterminate && !noLen.Percent.HasValue &&
              !noLen.TotalBytes.HasValue &&
              noLen.BytesReceived == 1572864,
            "ui2107 progress: missing length is indeterminate bytes");
        check(UpdateService.CreateProgress(100, 0).IsIndeterminate,
            "ui2107 progress: zero length is indeterminate");
        UpdateDownloadProgress half =
            UpdateService.CreateProgress(1500000, 3000000);
        check(half.Percent == 50 && half.TotalBytes == 3000000 &&
              !half.IsIndeterminate,
            "ui2107 progress: known length gives percent");
        check(UpdateService.CreateProgress(4000000, 3000000)
                  .Percent == 100,
            "ui2107 progress: over-length clamps to 100");
        check(UpdateService.CreateProgress(-5, 3000000)
                  .BytesReceived == 0 &&
              UpdateService.CreateProgress(0, 3000000).Percent == 0,
            "ui2107 progress: negative/zero bytes are safe");

        string updateSvc = ReadSource(
            "src/OMNIX.Core/Updates/UpdateService.cs");
        string workspaceCs = ReadSource(
            "src/OMNIX.Core/Ui/Views/WorkspaceView.Update.cs");
        string workspaceXamlCs = ReadSource(
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string controller = ReadSource(
            "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string iss = ReadSource("installer/installer.iss");
        string checker = ReadSource("build/check-installer-iss.py");
        string en = ReadSource(
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = ReadSource(
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // Indeterminate samples actually flow: core reports
        // bytes-so-far (throttled), banner renders MB fa/en.
        check(updateSvc.Contains("ReportProgress") &&
              updateSvc.Contains("65536") &&
              updateSvc.Contains("CreateProgress(buffer.Length") &&
              workspaceCs.Contains("S.Update.DownloadingBytes") &&
              workspaceCs.Contains("progress.Percent.HasValue") &&
              en.Contains("S.Update.DownloadingBytes") &&
              fa.Contains("S.Update.DownloadingBytes"),
            "ui2107 progress: indeterminate bytes-so-far wired fa/en");

        // Pane hide cancels like banner-close, never installs hidden;
        // explicit Update now on return is the only restart.
        check(workspaceCs.Contains("internal void CancelUpdateDownload") &&
              workspaceCs.Contains("_updateCancelRequested") &&
              workspaceCs.Contains("CancelUpdateDownload(\"banner_close\")") &&
              workspaceCs.Contains("CancelUpdateDownload(\"pane_unloaded\")") &&
              workspaceXamlCs.Contains(
                  "CancelUpdateDownload(\"pane_hidden\")") &&
              workspaceCs.Contains("S.Update.Cancelled") &&
              en.Contains("S.Update.Cancelled") &&
              fa.Contains("S.Update.Cancelled"),
            "ui2107 hide: pane hide/unload cancels download, retry explicit");

        // Host pane-hide reaches View.OnPaneClosing (Settings save +
        // CancelPending + update cancel), not just the controller.
        int ctrlAt = controller.IndexOf("public void OnPaneClosing()");
        string ctrlBody = ctrlAt >= 0
            ? controller.Substring(ctrlAt, Math.Min(900,
                  controller.Length - ctrlAt)) : string.Empty;
        check(ctrlBody.Contains("CancelActiveRequest()") &&
              ctrlBody.Contains("View.OnPaneClosing()"),
            "ui2107 hide: controller forwards pane-close to the view");

        // Silent VSTO download: intentional, and the log/monitor
        // record says so (consent + declined paths logged too).
        check(iss.Contains("VSTO_DOWNLOAD_SILENT") &&
              iss.Contains("no consent prompt shown (intentional)") &&
              iss.Contains("VSTO_DOWNLOAD_CONSENT") &&
              iss.Contains("VSTO_DOWNLOAD_DECLINED") &&
              iss.IndexOf("VSTO_DOWNLOAD_SILENT") <
                  iss.IndexOf("DownloadTemporaryFile('"),
            "ui2107 vsto: silent download intentional + logged");

        // Every PrepareToInstall/Acquire return message is an
        // English-only CustomMessage (Ali v0.3: installer lost Persian).
        string[] names =
        {
            "VstoBundledMissing", "VstoBundledSignatureFailed",
            "VstoBundledSizeFailed",
            "VstoDownloadDeclined", "VstoDownloadFailed",
            "VstoDownloadUnusable", "VstoDownloadSignatureFailed",
            "PrepareAppDirBlocked", "PrepareOfficeOpenCancelled",
            "PrepareDotNetRequired", "PrepareRestartForVsto",
            "PrepareVstoStartFailed", "PrepareVstoUnverifiedRestart",
            "PrepareVstoUnverifiedAfterRestart",
            "PrepareVstoFailedExit", "PrepareOfficeDetectFailed"
        };
        bool allEnglish = true;
        foreach (string name in names)
            if (!iss.Contains("english." + name + "=") ||
                !iss.Contains("CustomMessage('" + name + "')"))
                allEnglish = false;
        foreach (char c in iss)
            if (c >= '\u0600' && c <= '\u06FF') allEnglish = false;
        check(allEnglish && checker.Contains("check_english_only_installer"),
            "ui2107 installer: Prepare/Acquire English only, no Persian (16)");
        check(!iss.Contains("ErrorMessage := 'The ") &&
              !iss.Contains("ErrorMessage := 'Microsoft ") &&
              !iss.Contains("Result := 'OMNIX cannot") &&
              !iss.Contains("Result := 'Restart Windows") &&
              !iss.Contains("Result := 'Installation cancelled"),
            "ui2107 installer: no hard-coded return message left");
        // Banner/badge follow fa/en switches (code-set text).
        check(workspaceCs.Contains("RefreshUpdateLanguage") &&
              workspaceCs.Contains("_updateBannerKey") &&
              controller.Contains("View.RefreshUpdateLanguage()"),
            "ui2107 banner: language switch re-renders banner+badge");

        string markdown = ReadSource(
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string dialogs = ReadSource(
            "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");
        string chatCs = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string bubble = ReadSource("src/OMNIX.Core/Ui/ChatBubble.cs");

        // Persian-label markdown links: isolate controls stripped
        // from URL/label before the scheme check.
        check(markdown.Contains("lm.Groups[2].Value.Trim()") &&
              markdown.Contains(
                  "StripSpoofingControls(lm.Groups[1].Value)"),
            "ui2107 markdown: fa-label link URL de-isolated");
        // Handoff/destructive/cloud dialogs strip spoofing controls
        // like ConfirmWritePreview already did.
        check(dialogs.Contains("StripSpoofingControls(\n                            providerDisplayName)") ||
              dialogs.Contains("providerDisplayName), fa)") &&
              CountOccurrences(dialogs, "StripSpoofingControls") >= 9,
            "ui2107 dialogs: handoff/destructive/cloud strip spoofing");
        // Inline confirm focus return + journal SR names/focus.
        check(chatCs.Contains("InlineConfirmBorder.IsKeyboardFocusWithin") &&
              chatCs.Contains("MessagesScroll.Focus()"),
            "ui2107 focus: inline confirm returns focus");
        check(bubble.Contains("OMNIX.JournalAccept\", target") &&
              bubble.Contains("_body.Focus()"),
            "ui2107 journal: SR name has target, focus kept");

        // Silent is silent: wrapper returns safe default, helpers
        // hide + NonInteractive, no direct SuppressibleMsgBox.
        check(iss.Contains("function OmnixMsgBox") &&
              iss.Contains("UninstallSilent") &&
              CountOccurrences(iss, "SuppressibleMsgBox(") == 1 &&
              !iss.Contains("'-NoProfile -File") &&
              iss.Contains("-NonInteractive") && iss.Contains("SW_HIDE"),
            "ui2107 silent: msgbox wrapper + hidden helpers");
        // /DIR identity conjunction, never unins000.exe alone.
        check(iss.Contains("OMNIX.Word.dll") &&
              iss.Contains("OMNIX.PowerPoint.dll") &&
              iss.Contains("OMNIX.Core.dll") &&
              !iss.Contains("or FileExists(App + '\\unins000.exe')"),
            "ui2107 appdir: OMNIX identity conjunction required");
        // Username redaction in URI forms + ReadyMemo {app} English
        // + cert fallback read-back + uninstall admin-mode block.
        check(iss.Contains("RedactProfilePaths") &&
              iss.Contains("'%USERPROFILE%'") &&
              iss.Contains("ReadyMemoFolder") &&
              iss.Contains("[ExpandConstant('{app}')])") &&
              iss.Contains("development certificate remains in") &&
              CountOccurrences(iss, "if IsAdminInstallMode then") >= 2,
            "ui2107 installer: redaction/memo/cert-readback/admin");

        // FmtMessage is a real Inno support function; the local
        // checker whitelist must know it or CI rejects the script.
        check(checker.Contains("\"fmtmessage\": (2, {})"),
            "ui2107 installer: checker knows Inno FmtMessage");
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
