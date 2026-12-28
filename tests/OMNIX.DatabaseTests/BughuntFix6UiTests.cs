using System;
using System.IO;
using System.Threading;
using OMNIX.Core.Localization;
using OMNIX.Core.Updates;

// Fix6 UI/Tools/update/installer lane: 1907 (28 + suspected) and
// remaining 1837 update/tools/preview/installer groups. Pure-logic
// tests where the logic is pure (update parsing/redirects/cancel,
// bidi digits), source contracts for WPF/Inno/PowerShell paths that
// cannot run on Linux. Ali spec: NO visible Stop button, Ctrl+C only.
public static class BughuntFix6UiTests
{
    private const string Lite = "OMNIX-Setup-0.3-Lite.exe";
    private const string Base =
        "https://github.com/ali-shortcuts/omnix/releases/download/";

    private static string Asset(string name, string url, string state)
    {
        return "{\"name\":\"" + name + "\",\"state\":\"" + state +
            "\",\"browser_download_url\":\"" + url + "\"}";
    }

    private static string Json(string tag, string extra, string liteState)
    {
        string b = Base + tag + "/";
        return "{\"tag_name\":\"" + tag + "\"," + extra +
            "\"html_url\":\"https://github.com/ali-shortcuts/omnix" +
            "/releases/tag/" + tag + "\",\"assets\":[" +
            Asset(Lite, b + Lite, liteState) + "," +
            Asset("SHA256SUMS.txt", b + "SHA256SUMS.txt", "uploaded") +
            "]}";
    }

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

    private static bool Has(string text, params string[] needles)
    {
        foreach (string n in needles)
            if (!text.Contains(n)) return false;
        return true;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        const string ok = "\"draft\":false,\"prerelease\":false,";

        // Fail-closed release shape (1837 draft/prerelease/state).
        check(UpdateService.ParseLatestReleaseJson(
                Json("v0.3", ok, "uploaded")).Status == UpdateStatus.None,
            "fix6: well-formed release parses");
        check(UpdateService.ParseLatestReleaseJson(
                Json("v0.3", "", "uploaded")).Status != UpdateStatus.None,
            "fix6: missing draft/prerelease fails closed");
        check(UpdateService.ParseLatestReleaseJson(Json("v0.3",
                "\"draft\":\"true\",\"prerelease\":false,", "uploaded"))
                .Status != UpdateStatus.None,
            "fix6: wrong-typed draft fails closed");
        check(UpdateService.ParseLatestReleaseJson(
                Json("v0.3", ok, "starter")).Status != UpdateStatus.None,
            "fix6: non-uploaded asset state fails closed");
        check(UpdateService.ParseLatestReleaseJson(
                Json("v0.3", ok, "")).Status != UpdateStatus.None,
            "fix6: empty asset state fails closed");

        // V0.3 tag: badge shows AND download identity accepts it.
        var vtag = UpdateService.ParseLatestReleaseJson(
            Json("V0.3", ok, "uploaded"));
        check(vtag.Status == UpdateStatus.None && vtag.Release != null,
            "fix6: V-tag release parses");
        if (vtag.Release != null)
        {
            bool fetched = false;
            var dl = UpdateService.DownloadAndVerify(vtag.Release,
                url => { fetched = true; return new byte[0]; });
            check(fetched && dl.Status != UpdateStatus.MissingAsset,
                "fix6: V-tag download not rejected on identity");
        }

        // Redirects: every hop allowlisted https.
        string next;
        check(UpdateService.TryResolveRedirect(
                "https://github.com/a/b",
                "https://release-assets.githubusercontent.com/x",
                out next),
            "fix6: redirect to release-assets allowed");
        check(!UpdateService.TryResolveRedirect(
                "https://github.com/a/b", "http://github.com/x", out next),
            "fix6: http redirect hop refused");
        check(!UpdateService.TryResolveRedirect(
                "https://github.com/a/b",
                "https://169.254.169.254/latest", out next),
            "fix6: internal redirect hop refused");
        check(UpdateService.TryResolveRedirect(
                "https://github.com/a/b", "/c/d", out next) &&
            next.StartsWith("https://github.com/"),
            "fix6: relative redirect resolves on same host");
        check(UpdateService.IsRedirectStatus(302) &&
            !UpdateService.IsRedirectStatus(200),
            "fix6: redirect status set");

        // Cancellation is its own status, no bytes.
        var rel = UpdateService.ParseLatestReleaseJson(
            Json("v0.3", ok, "uploaded")).Release;
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            // Injected download honouring the token via throw.
            // Integrated semantics: cancellation surfaces as the
            // Cancelled status (never bytes, never success), not a
            // throw escaping to the UI thread.
            var injected = UpdateService.DownloadAndVerify(rel,
                url => { throw new OperationCanceledException(); },
                1024 * 1024, 65536, cts.Token);
            check(injected.Status == UpdateStatus.Cancelled &&
                injected.InstallerBytes == null,
                "fix6: injected cancel propagates");
            var cancelled = UpdateService.DownloadAndVerify(rel, cts.Token);
            check(cancelled.Status == UpdateStatus.Cancelled &&
                cancelled.InstallerBytes == null,
                "fix6: cancelled download status, no bytes");
        }

        // Bidi digits: Arabic-Indic -> Persian; unicode minus isolated.
        check(BidiText.LocalizeDigits("١٢٣", true) == "۱۲۳",
            "fix6: Arabic-Indic digits localize to Persian");
        check(BidiText.IsolateLtr("قیمت −5 است").Contains("−5"),
            "fix6: unicode-minus number stays one isolate");

        // --- Source contracts ---
        string hero = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.HeroTools.cs");
        check(Has(hero, "new Button", "ToolCardStyle",
                "AutomationProperties.SetName(card",
                "OnToolsPreviewKeyDown", "Key.Escape",
                "ToolsScroll.ScrollToTop()",
                "SystemParameters.ClientAreaAnimation") &&
            !hero.Contains("!TranscriptVisible"),
            "fix6: Tools cards keyboard/SR, Esc, scroll reset, " +
            "reduced motion, Preview in transcript");
        string chatXaml = ReadSource("src/OMNIX.Core/Ui/Views/ChatView.xaml");
        check(Has(chatXaml, "S.A11y.CloseTools", "S.A11y.CloseReview",
                "B.Accent", "ToolsScroll") &&
            !chatXaml.Contains("#007AFF"),
            "fix6: close SR names + themed selection in ChatView");
        // ModeSegment dual ring inside its own style block.
        int ms = chatXaml.IndexOf("ModeSegmentStyle");
        string msBlock = ms >= 0
            ? chatXaml.Substring(ms, Math.Min(2600, chatXaml.Length - ms))
            : string.Empty;
        check(msBlock.Contains("B.Foreground") &&
            msBlock.Contains("focusRing"),
            "fix6: ModeSegment dual-ring focus");
        check(!chatXaml.Contains("StopButton") &&
            !ReadSource("src/OMNIX.Core/Ui/Views/ChatView.xaml.cs")
                .Contains("StopButton"),
            "fix6: no visible Stop button (Ali spec, Ctrl+C only)");

        string upd = ReadSource(
            "src/OMNIX.Core/Ui/Views/WorkspaceView.Update.cs");
        check(Has(upd, "OMNIX-Update-Installer", "_updateCts.Cancel()",
                "TryClaimAutoCheckSlot", "update-last-check.txt",
                "CleanupStaleUpdateDownloads", "S.Update.DownloadFailed",
                "S.Update.StartFailed", "S.Update.VersionUnknown",
                "RefreshUpdateLanguage") &&
            !upd.Contains("new UpdateVersion(0, 2)"),
            "fix6: single installer, banner cancel, shared throttle, " +
            "temp cleanup, stage errors, unknown version");
        string svc = ReadSource("src/OMNIX.Core/Updates/UpdateService.cs");
        check(Has(svc, "AllowAutoRedirect = false",
                "InstallerTotalTimeoutMilliseconds",
                "TryResolveRedirect", "IsExplicitFalse"),
            "fix6: manual redirects + total timeout + fail-closed shape");

        string iss = ReadSource("installer/installer.iss");
        check(Has(iss, "'{pf32}'", "'{pf64}'",
                "OMNIXALLOWVSTODOWNLOAD", "vstor_redist.exe'' -and",
                "OriginalFilename", "SW_HIDE",
                "HELPER_TIMEOUT", "InstalledVersionIsNewer",
                "SnapshotRegistrations", "RestoreRegistrations",
                "VerifyResultCode <> 21",
                "STALE_PAYLOAD_SWEEP_WITHHELD",
                "RaiseException('pending manifest write failed')",
                "payload-manifest.txt", "OMNIX-Update",
                "blocked_downgrade", "CustomMessage('CloseOfficeToUpdate')") &&
            !iss.Contains("commonpf"),
            "fix6: installer pf constants/VSTO identity/silent " +
            "consent/PS timeout/downgrade/rollback/stale sweep");
        check(iss.Contains("FmtMessage(CustomMessage('ReadyMemoFolder')"),
            "fix6: Ready memo shows actual install folder");

        string verify = ReadSource("build/post-install-verify.ps1");
        check(Has(verify, "ExpectedVersion", "SourceDirty",
                "Wait-Job $job -Timeout 120", "expectedHosts"),
            "fix6: verify hosts/version/SourceDirty/COM timeout");
        string maint = ReadSource(
            "build/office-registration-maintenance.ps1");
        check(Has(maint, "DisabledByUser", "LoadBehavior -eq 2",
                "another OMNIX installation", "OMNIX-Registration-Maintenance"),
            "fix6: maintenance respects disabled/other install, mutex");
        string task = ReadSource("build/install-maintenance-task.ps1");
        check(Has(task, "OMNIX-Maintenance-Task", "settingsOk",
                "triggerUserOk",
                "(& $testUser ([string]$_.UserId))") &&
            !task.Contains("-eq $bareCurrent"),
            "fix6: task mutex + settings/trigger readback");
        string pkg = ReadSource("build/package.ps1");
        check(Has(pkg, "AllowDirtyTree", "AllowMissingCertificate",
                "ExcelSha256", "payload-manifest.txt"),
            "fix6: package dirty/cert/host-hash/manifest gates");
        string theme = ReadSource("src/OMNIX.Core/Theming/ThemeManager.cs");
        check(theme.Contains("UserPreferenceChanged") &&
            !theme.Contains("DispatcherTimer"),
            "fix6: theme event-driven, no forever poll");
        string ws = ReadSource("src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        check(Has(ws, "_referenceDebounce") &&
            !ws.Contains("Contains(\"\\u067E\\u0627\\u06CC\\u0627\\u0646\")"),
            "fix6: Reference debounce + exact end marker");
    }
}
