using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

// Lane 6 (installer/settings/bug monitor) regression tests, v0.2.
// Structural checks pin installer/PowerShell shapes that cannot execute on
// Linux; behavioural checks run the exact production C# logic.
internal static class LaneInstallerTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "installer", "installer.iss")))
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

    private sealed class FailingProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain) { return plain; }
        public byte[] Unprotect(byte[] protectedBytes)
        { throw new InvalidOperationException("fake DPAPI failure"); }
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        string root = RepoRoot();
        check(root != null, "lane-installer: repo root located");
        if (root == null) return;

        string installer = Read(root, "installer/installer.iss");
        string policy = Read(root, "installer/runtime-policy.iss");
        string task = Read(root, "build/install-maintenance-task.ps1");
        string maintenance = Read(root, "build/office-registration-maintenance.ps1");
        string package = Read(root, "build/package.ps1");
        string verify = Read(root, "build/post-install-verify.ps1");

        // Default Windows client execution policy is Restricted: the rescan
        // shortcut and logon task were dead without process-only RemoteSigned
        // (the installer helpers already had it).
        check(installer.Contains("-ExecutionPolicy RemoteSigned -File \"\"{app}\\office-registration-maintenance.ps1\"\""),
            "lane-installer: rescan shortcut runs under Restricted policy");
        check(task.Contains("-ExecutionPolicy RemoteSigned -File"),
            "lane-installer: maintenance task runs under Restricted policy");

        // Uninstall clean removal: installer-owned setup state and the
        // Uri-encoded manifest form maintenance writes.
        check(installer.Contains("DeleteRegKeyVerified('Software\\OMNIX')"),
            "lane-installer: uninstall removes stale RuntimeRecoveryRequested state");
        check(installer.Contains("ManifestUriEncoded") &&
              installer.Contains("CompareText(Actual, EncodedExpected)"),
            "lane-installer: uninstall recognises Uri-encoded manifest form");

        // Uninstall must not report false-complete success: warnings are
        // counted, final read-back verification reports residue outside
        // the swept log folder, registry deletes are verified, the
        // schtasks fallback exit is checked, the Office-running probe
        // fails closed, and both TEMP/TMP screenshot trees are swept.
        check(installer.Contains("procedure UninstallWarn") &&
              installer.Contains("procedure VerifyUninstallComplete") &&
              installer.Contains("OMNIX-uninstall-residue.txt") &&
              installer.Contains("VerifyUninstallComplete();"),
            "lane-installer: uninstall verification reports residue, never silent success");
        check(installer.Contains("procedure DeleteRegKeyVerified") &&
              installer.Contains("REGISTRY_WARNING: key could not be removed"),
            "lane-installer: registry deletes read back, no false removed log");
        check(installer.Contains("schtasks delete exit=") &&
              installer.Contains("Fail closed: if the probe itself cannot run"),
            "lane-installer: schtasks fallback checked, Office probe fails closed");
        check(installer.Contains("{%%TMP}\\OMNIX") || installer.Contains("{%TMP}"),
            "lane-installer: TMP screenshot tree swept as well as TEMP");
        check(installer.Contains("FriendlyReadBack") &&
              installer.Contains("DescriptionReadBack"),
            "lane-installer: RegisterHost read-backs FriendlyName/Description");
        check(installer.Contains("manifest referencing this host's OMNIX deployment"),
            "lane-installer: pair+OMNIX-manifest canonical key owned on uninstall");
        check(installer.Contains("function IsSafeAppDir") &&
              installer.Contains("APP_DIR_BLOCK"),
            "lane-installer: /DIR into existing non-OMNIX folder refused");
        check(installer.Contains("ResultCode = 10") &&
              installer.Contains("identity check failed (exit 10)"),
            "lane-installer: cert identity refusal never falls back to certutil");

        // README-first must state the real fresh-install privacy default.
        check(package.Contains("Privacy Mode default on a fresh install is \"Cloud Allowed\"") &&
              !package.Contains("Privacy Mode default is \"Ask before sending\""),
            "lane-installer: README-first privacy default matches code");

        // OfficeMajorFromPath: only the exe's own folder is evidence.
        check(CompatibilityGate.OfficeMajorFromPath(
                @"C:\Users\Office16\Apps\EXCEL.EXE") == 0,
            "lane-installer: ancestor Office16 folder is not version evidence");
        check(CompatibilityGate.OfficeMajorFromPath(
                @"C:\Office14\Microsoft Office\root\Office16\EXCEL.EXE") == 16,
            "lane-installer: real Office16 under Office14 ancestor still supported");
        check(CompatibilityGate.OfficeMajorFromPath(
                @"C:\Program Files\Microsoft Office\Office99\EXCEL.EXE") == 0,
            "lane-installer: implausible Office99 segment rejected");
        check(CompatibilityGate.OfficeMajorFromPath(
                @"C:\Program Files\Microsoft Office\root\Office16") == 16,
            "lane-installer: trailing Office16 folder is evidence");
        check(policy.Contains("OfficeSegmentMajor") &&
              maintenance.Contains("Get-OfficeSegmentMajor"),
            "lane-installer: iss/ps OfficeMajorFromPath mirrors parent-segment rule");

        // VisionOverride merge: a stale host must not loosen "never send image".
        JObject merged = SettingsMerge.MergeSettings(
            JObject.Parse("{\"VisionOverride\":0}"),
            JObject.Parse("{\"VisionOverride\":1}"),
            JObject.Parse("{\"VisionOverride\":2}"));
        check((int)merged["VisionOverride"] == 2,
            "lane-settings: VisionOverride No wins over stale Yes");
        merged = SettingsMerge.MergeSettings(
            JObject.Parse("{\"VisionOverride\":2}"),
            JObject.Parse("{\"VisionOverride\":1}"),
            JObject.Parse("{\"VisionOverride\":0}"));
        check((int)merged["VisionOverride"] == 0,
            "lane-settings: VisionOverride Auto wins over stale Yes");

        // Redaction: prefixed secret names and email addresses.
        string clean = LogRedactor.Redact(
            "client_secret=hunter2secret auth_token=tokvalue123 " +
            "private_key=keyvalue123 {\"client_secret\": \"quoted secret value\"} " +
            "user ali.example@gmail.com failed");
        check(!clean.Contains("hunter2secret") && !clean.Contains("tokvalue123") &&
              !clean.Contains("keyvalue123") && !clean.Contains("quoted secret value") &&
              !clean.Contains("ali.example@gmail.com"),
            "lane-bug: prefixed secrets + email redacted");
        check(LogRedactor.Redact("normal log line 123") == "normal log line 123",
            "lane-bug: plain text untouched by new redaction");

        // Doctor: private-LAN HTTP endpoint is supported, public HTTP is not.
        var lanSettings = new OmnixSettings
        {
            UiLanguage = "en", SelectedProviderId = "custom",
            CustomProvider = new CustomProviderConfig
                { BaseUrl = "http://192.168.1.20:11434/v1", Model = "m" }
        };
        var lanFindings = new List<JObject>();
        BugMonitorAudit.AuditSettings(lanSettings, lanFindings);
        bool lanError = false;
        foreach (JObject f in lanFindings)
            if ((string)f["checkId"] == "settings.endpoint_not_https") lanError = true;
        check(!lanError, "lane-doctor: private-LAN http endpoint not an error");
        check(BugMonitorAudit.IsPrivateHost("10.0.0.5") &&
              BugMonitorAudit.IsPrivateHost("172.16.0.9") &&
              BugMonitorAudit.IsPrivateHost("nas.local") &&
              !BugMonitorAudit.IsPrivateHost("8.8.8.8") &&
              !BugMonitorAudit.IsPrivateHost("172.32.0.9") &&
              !BugMonitorAudit.IsPrivateHost("example.com"),
            "lane-doctor: private host classification boundaries");

        // Preserved undecryptable ciphertext is bounded (400), not carried
        // through every save without limit from a crafted settings.dat.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-lane-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var keys = new JObject();
            for (int i = 0; i < 600; i++) keys["provider" + i] =
                    "dpapi1:" + Convert.ToBase64String(new byte[64]);
            var dto = new JObject
            {
                ["settings"] = new JObject(),
                ["protectedKeys"] = keys
            };
            string path = Path.Combine(dir, "settings.dat");
            File.WriteAllText(path, "OMNIXS01" + dto.ToString());
            using (var manager = new SettingsManager(path, false, new FailingProtector()))
            {
                manager.SaveExplicit();
            }
            string saved = File.ReadAllText(path);
            JObject savedDto = JObject.Parse(saved.Substring("OMNIXS01".Length));
            int preservedCount = ((JObject)savedDto["protectedKeys"]).Count;
            check(preservedCount == 400,
                "lane-settings: preserved ciphertext capped at 400 (got " +
                preservedCount + ")");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // Doctor: no missing-registration noise for hosts not installed.
        var excelOnly = new EnvironmentInfo
        {
            CurrentHost = "Excel", OfficeVersionRaw = "16.0", OfficePlatform = "x64",
            WindowsBuild = 22631, ExcelInstalled = true,
            DotNet48OrLater = true, VstoRuntimePresent = true
        };
        excelOnly.AddinLoadBehavior["Excel"] = 3;
        var envFindings = new List<JObject>();
        BugMonitorAudit.AuditEnvironment(excelOnly, envFindings);
        bool missingNoise = false;
        foreach (JObject f in envFindings)
            if ((string)f["checkId"] == "registry.loadbehavior_missing") missingNoise = true;
        check(!missingNoise,
            "lane-doctor: no loadbehavior_missing for non-installed hosts");

        // --- Retry lane: installer manifest URI encoding -----------------
        // RegisterHost must write the fully percent-encoded URI: the
        // partial form left non-ASCII (e.g. Persian Windows username) and
        // []{}^` literal, maintenance's unescaped comparison then saw a
        // match and never repaired it, so VSTO got a malformed file URI.
        check(installer.Contains("Manifest := ManifestUriEncoded(Host);"),
            "lane-installer: registration writes fully encoded manifest URI");

        // --- Retry lane: redaction suffix/camel secret names -------------
        string suffix = LogRedactor.Redact(
            "secret_key=djangoSecretValue1 aws_secret_access_key=awsSecretValue2 " +
            "token_value=tokenSecretValue3 session_id=sessionSecretValue4 " +
            "csrftoken=csrfSecretValue5 secretKey=camelSecretValue6 " +
            "sessionId=camelSessionValue7 \"secret_key\": \"quoted secret value 8\"");
        check(!suffix.Contains("djangoSecretValue1") &&
              !suffix.Contains("awsSecretValue2") &&
              !suffix.Contains("tokenSecretValue3") &&
              !suffix.Contains("sessionSecretValue4") &&
              !suffix.Contains("csrfSecretValue5") &&
              !suffix.Contains("camelSecretValue6") &&
              !suffix.Contains("camelSessionValue7") &&
              !suffix.Contains("quoted secret value 8"),
            "lane-bug: suffixed/camel secret names redacted");

        // --- Retry lane: structured redaction of token-shaped fields ----
        string bugDir = Path.Combine(Path.GetTempPath(),
            "omnix-lane-bug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(bugDir);
        try
        {
            BugMonitor.OverrideLogsDir = bugDir;
            File.WriteAllText(BugMonitor.PreManagedEvidencePath,
                "{\"kind\":\"omnix-pre-managed-evidence\",\"outcome\":\"ok\"," +
                "\"csrfToken\":\"csrfEvidenceSecret\",\"sessionId\":\"sessionEvidenceSecret\"," +
                "\"signingKey\":\"signingEvidenceSecret\",\"tokenCount\":1234," +
                "\"key\":\"UiLanguage\"}");
            JObject evidence = BugMonitor.ReadPreManagedEvidence();
            string evidenceText = evidence == null ? "" : evidence.ToString();
            check(evidence != null &&
                  !evidenceText.Contains("csrfEvidenceSecret") &&
                  !evidenceText.Contains("sessionEvidenceSecret") &&
                  !evidenceText.Contains("signingEvidenceSecret"),
                "lane-bug: token/session/key evidence fields redacted");
            check(evidence != null && (int)evidence["tokenCount"] == 1234 &&
                  (string)evidence["key"] == "UiLanguage",
                "lane-bug: numeric counts and plain key labels survive redaction");

            // Huge provider error text must be bounded before the regex
            // redaction passes, and stored truncated (never hang Office).
            string huge = "provider failed api_key=hugeSecretValue9 " +
                new string('x', 2000000);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool recorded = BugMonitor.RecordError("provider_call", huge,
                new InvalidOperationException(huge), "Excel", "16.0");
            clock.Stop();
            string bugText = File.ReadAllText(BugMonitor.BugFilePath);
            check(recorded && clock.ElapsedMilliseconds < 10000 &&
                  !bugText.Contains("hugeSecretValue9") &&
                  bugText.Length < 200000,
                "lane-bug: huge error bounded, redacted, stored truncated (" +
                clock.ElapsedMilliseconds + "ms)");

            // Long audit checkIds must not truncate/collide in summary.
            var finding = new JObject
            {
                ["checkId"] = "settings.endpoint_embedded_credentials",
                ["severity"] = "error", ["category"] = "settings",
                ["titleEn"] = "Embedded credentials", ["titleFa"] = "x",
                ["fixHintEn"] = "fix", ["fixHintFa"] = "x",
                ["evidence"] = new JObject { ["key"] = "CustomProvider.BaseUrl" }
            };
            check(BugMonitor.RecordAuditFinding(finding, "Excel", "16.0"),
                "lane-bug: long-checkId audit finding recorded");
            JObject doc = JObject.Parse(File.ReadAllText(BugMonitor.BugFilePath));
            check(doc["summary"]["byCheck"][
                    "settings.endpoint_embedded_credentials"] != null,
                "lane-bug: summary keeps full long checkId");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(bugDir, true); } catch { }
        }

        // --- Retry lane: never throw into Office -------------------------
        foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
        {
            string ribbon = Read(root, "src/OMNIX." + host + "/OmnixRibbon.cs");
            string addin = Read(root, "src/OMNIX." + host + "/ThisAddIn.cs");
            check(ribbon.Contains("tab auto-select retry") &&
                  ribbon.Contains("DispatcherTimer"),
                "lane-ribbon: " + host + " tab auto-select retries once deferred");
            check(ribbon.Contains("Ribbon label lookup failed") &&
                  ribbon.Contains("Ribbon image lookup failed"),
                "lane-ribbon: " + host + " label/image callbacks guarded");
            check(addin.Contains("static ctor log failed"),
                "lane-startup: " + host + " static ctor cannot fault the type");
        }
        string logger = Read(root, "src/OMNIX.Core/Logging/Logger.cs");
        check(logger.Contains("MaxLogLineChars"),
            "lane-bug: log lines capped before redaction");

        // --- Installer lane 04:07: uninstall/upgrade/detection particles --
        // Undefined TEMP/TMP expands to empty in Inno constants, turning an
        // UninstallDelete entry into a root-relative recursive delete.
        check(!installer.Contains("Name: \"{%TEMP}\\OMNIX\"") &&
              !installer.Contains("Name: \"{%TMP}\\OMNIX\"") &&
              installer.Contains("root-relative"),
            "lane-installer: no unguarded TEMP/TMP UninstallDelete entry");
        // Upgrade must not keep payload files newer builds no longer ship.
        check(installer.Contains("[InstallDelete]") &&
              installer.Contains("Type: files; Name: \"{app}\\classify-dev-cert.ps1\""),
            "lane-installer: stale staged classify script removed on upgrade");
        // Office-running probe fails closed on probe error, not only on
        // launch failure (tasklist error used to look like "not running").
        check(installer.Contains("ProcessProbeOutput") &&
              installer.Contains("ProbeFound or ProbeSawError or") &&
              installer.Contains("((ResultCode <> 0) and not ProbeNoMatch)"),
            "lane-installer: Office probe error fails closed");
        // Installer detection parity with the maintenance scan: per-host
        // and HKCU InstallRoot, ClientVersionToReport.
        check(installer.Contains("Leaf := Host") &&
              installer.Contains("'Software\\Microsoft\\Office\\' + Ver + '\\' + Leaf + '\\InstallRoot'") &&
              installer.Contains("ClientVersionToReport"),
            "lane-installer: detection parity per-host/HKCU InstallRoot + ClientVersionToReport");
        // schtasks fallback: absent task is clean, present-after-delete warns.
        check(installer.Contains("Maintenance task absent; nothing to remove.") &&
              installer.Contains("MaintenanceTaskKeptForOtherInstall then\n  begin\n    if not RunBoundedTool") &&
              installer.Contains("still present after schtasks delete"),
            "lane-installer: schtasks fallback query-verified, no false residue");
        // Upgrade stops a running maintenance instance, keeps registration.
        check(installer.Contains("'/End /TN \"' + MaintenanceTaskName") &&
              installer.Contains("task registration preserved"),
            "lane-installer: running maintenance instance stopped before upgrade");
        // Final uninstall verification covers TEMP/TMP trees and owned
        // duplicate keys, not only canonical/legacy registration.
        check(installer.Contains("TEMP OMNIX folder remains") &&
              installer.Contains("duplicate OMNIX add-in registration remains"),
            "lane-installer: uninstall verification covers TEMP/TMP + duplicates");
        // LOCALAPPDATA-unset defaults must never become root-relative paths.
        check(!maintenance.Contains("[string]$InstallDir = \"$env:LOCALAPPDATA") &&
              !maintenance.Contains("[string]$OutputPath = \"$env:LOCALAPPDATA") &&
              maintenance.Contains("refusing to guess a root-relative install folder"),
            "lane-installer: maintenance defaults fail closed without LOCALAPPDATA");
        check(!task.Contains("[string]$ReportPath = \"$env:LOCALAPPDATA") &&
              task.Contains("skipping the file report"),
            "lane-installer: task report default never root-relative");
        // Install guide states the hard .NET Framework 4.8 gate.
        string installDoc = Read(root, "docs/INSTALL.md");
        check(installer.Contains(
              "schtasks could not run; maintenance task presence unknown"),
            "lane-installer: schtasks launch failure warns, never claims absent");
        check(installDoc.Contains(".NET Framework 4.8 or later"),
            "lane-installer: INSTALL.md states .NET Framework 4.8 requirement");

        // --- Bughunt 19:37 installer/startup lane (ported v0.2) ---------
        // LoadBehavior=3 armed before Manifest existed: an Office start
        // in between flips 3 -> 2 on the load error (Microsoft Learn,
        // Registry entries for VSTO Add-ins) and the finished
        // registration stays disabled. Manifest first, LoadBehavior last,
        // in both writers.
        int issManifest = installer.IndexOf(
            "if not RegWriteStringValue(HKCU, Key, 'Manifest', Manifest)",
            StringComparison.Ordinal);
        int issLoad = installer.IndexOf(
            "if not RegWriteDWordValue(HKCU, Key, 'LoadBehavior', 3)",
            StringComparison.Ordinal);
        int issOldManifest = installer.IndexOf(
            "'Manifest', OldManifest);", StringComparison.Ordinal);
        int issOldLoad = installer.IndexOf(
            "'LoadBehavior', OldLoad);", StringComparison.Ordinal);
        check(issManifest >= 0 && issLoad > issManifest &&
              issOldManifest >= 0 && issOldLoad > issOldManifest,
            "bughunt-install: installer writes Manifest before LoadBehavior=3");
        int psManifest = maintenance.IndexOf(
            "-Name 'Manifest' -Value $Manifest", StringComparison.Ordinal);
        int psLoad = maintenance.IndexOf(
            "-Name 'LoadBehavior' -Value 3", StringComparison.Ordinal);
        check(psManifest >= 0 && psLoad > psManifest,
            "bughunt-install: maintenance writes Manifest before LoadBehavior=3");

        // Repair task must survive a failed install: gating re-install
        // on registration/scan success left broken installs with no
        // logon repair mechanism installed or refreshed.
        check(installer.Contains(
                "MaintenanceTaskInstalled := InstallMaintenanceTask();") &&
              !installer.Contains("MAINTENANCE_SKIPPED"),
            "bughunt-install: maintenance task installed even when registration/scan failed");

        // Office opened during the VSTO prerequisite phase (after the
        // first running check) must still abort before file copy: the
        // recheck sits inside PrepareToInstall, before its completion
        // stage marker (the third probe is InitializeUninstall).
        int recheck = installer.IndexOf(
            "Office may have been opened while the VSTO prerequisite",
            StringComparison.Ordinal);
        int prepareDone = installer.IndexOf(
            "InstallStage('PrepareToInstallComplete')",
            StringComparison.Ordinal);
        check(recheck >= 0 && prepareDone > recheck,
            "bughunt-install: Office-running rechecked after prerequisite phase");

        // REG_EXPAND_SZ registry evidence: installer expands %VAR% like
        // maintenance, or the two detectors disagree on custom folders.
        // Four sites: App Paths loop (all hives, ui1107) +
        // InstallRoot (3 hives).
        check(installer.Contains("function ExpandEnvVars") &&
              installer.Split(new[] { "ExpandEnvVars(RemoveQuotes(P))" },
                  StringSplitOptions.None).Length - 1 == 4,
            "bughunt-install: installer expands env vars in Office registry evidence");

        // Uninstall ownership: trimmed/plain/file:// /suffix-less forms
        // of THIS install's manifest are removed, not stranded.
        check(installer.Contains("Actual := Trim(Actual);") &&
              installer.Contains("PlainExpected + '|vstolocal'") &&
              installer.Contains("ShortExpected"),
            "bughunt-install: uninstall recognises own-manifest shape variants");

        // Upgrade-over-old dead payload: a vstor_redist.exe left inside
        // the app folder by an older install is removed on upgrade.
        // (The stale dev-cert-marker deletion from the source lane was
        // NOT ported: remove-dev-cert.ps1 identity-checks the marker
        // against the bundled OMNIX.cer, and deleting the marker would
        // strand the previous install's certificate in the store.)
        check(installer.Contains("[InstallDelete]") &&
              installer.Contains("{app}\\vstor_redist.exe"),
            "bughunt-install: upgrade removes dead vstor payload from app folder");

        // Evidence honesty when the add-in never loads: missing
        // LoadBehavior is null (0 is a real do-not-load value),
        // manifestFile is the actual basename, and a cancelled Setup
        // does not leave a previous installed_verified as latest.
        check(installer.Contains("LoadJson := 'null'") &&
              installer.Contains("BugJsonEscape(ManifestBase)") &&
              installer.Contains("'setup_started'") &&
              installer.Contains("'setup_incomplete_or_cancelled'") &&
              installer.Contains("procedure DeinitializeSetup();"),
            "bughunt-install: pre-managed evidence honest + latest-attempt");

        // install-debug.log bounded like install-events.jsonl.
        check(installer.Contains("install-debug.log") &&
              installer.Contains("RenameFile(Full, Full + '.1')"),
            "bughunt-install: install-debug.log rotates at 1 MB");

        // Verify must never hide/quit the user's running Office
        // (PowerPoint is single-instance; COM attaches to theirs).
        check(verify.Contains("$preExisting") &&
              verify.Contains("if ($null -ne $app -and -not $preExisting) { $app.Quit() }") &&
              verify.Contains("skipping Connect=true diagnostic"),
            "bughunt-install: verify leaves pre-existing Office instance untouched");

        // Empty special-folder must never yield a relative OMNIX tree
        // under Office's cwd (split settings, survives uninstall).
        check(OmnixDataPaths.ResolveAppData("", "", @"C:\Users\Ali",
                "Local", null) == @"C:\Users\Ali\AppData\Local",
            "bughunt-install: empty LocalAppData falls back to user profile");
        check(OmnixDataPaths.ResolveAppData(null, @"D:\Profiles\Ali\AppData\Local",
                null, "Local", null) == @"D:\Profiles\Ali\AppData\Local" &&
              // That env-fallback tree must also be swept/probed
              // by uninstall, or DPAPI settings survive there.
              installer.Contains("EnvDir := ExpandConstant('{%LOCALAPPDATA}');") &&
              installer.Contains("EnvDir := ExpandConstant('{%APPDATA}');") &&
              installer.Contains("LOCALAPPDATA-environment OMNIX remains") &&
              installer.Contains("APPDATA-environment OMNIX remains"),
            "bughunt-install: env LocalAppData used when special folder empty + swept on uninstall");
        check(OmnixDataPaths.ResolveAppData("relative\\path", "",
                @"C:\Users\Ali", "Roaming", null) ==
                @"C:\Users\Ali\AppData\Roaming",
            "bughunt-install: relative special folder rejected as evidence");
        check(OmnixDataPaths.ResolveAppData("", "", "",
                "Roaming", @"C:\Users\Ali\AppData\Local\OMNIX") ==
                @"C:\Users\Ali\AppData\Local",
            "bughunt-install: roaming falls back inside swept local OMNIX tree");
        check(OmnixDataPaths.IsRooted(@"C:\Users\Ali") &&
              OmnixDataPaths.IsRooted(@"\\server\share\Ali") &&
              !OmnixDataPaths.IsRooted("OMNIX\\logs") &&
              !OmnixDataPaths.IsRooted(""),
            "bughunt-install: rooted-path predicate (drive/UNC vs relative)");
        // Lane office: apostrophe-safe helper interpolation,
        // shortcut-sweep failure is residue, update stamp never
        // relative, Word/PowerPoint follow-along lands on the
        // actual target (parsed index, shape selection).
        string updateView = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.Update.cs");
        string wordAdapter = Read(root,
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        string pptAdapter = Read(root,
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        check(Path.IsPathRooted(Logger.BaseDir) &&
              Path.IsPathRooted(BugMonitor.LogsDir) &&
              installer.Contains("function PsSingleQuoted") &&
              installer.Contains("PsSingleQuoted(ExpandConstant('{userdesktop}'))") &&
              installer.Contains("Desktop/Start Menu shortcut sweep exit=") &&
              updateView.Contains("OmnixDataPaths.LocalOmnixDir") &&
              !updateView.Contains("SpecialFolder.LocalApplicationData") &&
              wordAdapter.Contains("review.accept_one") &&
              wordAdapter.Contains("comment.delete_one") &&
              !wordAdapter.Contains("(int)target[\"paragraph\"]") &&
              pptAdapter.Contains("SelectRevealShape") &&
              pptAdapter.Contains("capability == \"slide.add\""),
            "bughunt-install: logger/bug-monitor dirs are absolute + lane-office residue/follow-along pins");
    }
}
