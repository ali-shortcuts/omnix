using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

// Lane 6 (installer/settings/bug monitor) regression tests, v0.1.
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

        // Default Windows client execution policy is Restricted: the rescan
        // shortcut and logon task were dead without process-only RemoteSigned
        // (the installer helpers already had it).
        check(installer.Contains("-ExecutionPolicy RemoteSigned -File \"\"{app}\\office-registration-maintenance.ps1\"\""),
            "lane-installer: rescan shortcut runs under Restricted policy");
        check(task.Contains("-ExecutionPolicy RemoteSigned -File"),
            "lane-installer: maintenance task runs under Restricted policy");

        // Uninstall clean removal: installer-owned setup state and the
        // Uri-encoded manifest form maintenance writes.
        check(installer.Contains("RegDeleteKeyIncludingSubkeys(HKCU, 'Software\\OMNIX\\Setup')"),
            "lane-installer: uninstall removes stale RuntimeRecoveryRequested state");
        check(installer.Contains("ManifestUriEncoded") &&
              installer.Contains("CompareText(Actual, EncodedExpected)"),
            "lane-installer: uninstall recognises Uri-encoded manifest form");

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
            for (int i = 0; i < 600; i++) keys["provider" + i] = "AAAA";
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
    }
}
