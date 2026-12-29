using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;
using OMNIX.Core.Theming;
using OMNIX.Core.Ui;

// Lane UI/installer/trainer bug hunt 2026-12-25 13:37 Kabul
// (base bb58430). Backlog first, then fresh:
//  1. 8.3 short names: a payload-manifest line "OMNIXC~1.DLL"
//     (NTFS alias of OMNIX.Core.dll) or "DEV-CE~1.TXT" passed
//     SafePayloadRelativePath and IsProtectedInstallFile, was
//     absent from the current manifest by name, and the orphan
//     sweep DeleteFile resolved the alias onto the current /
//     protected file. Reject ~digit segments code-level.
//  2. Orphan payload manifest identity: SweepSafe was only
//     "current manifest non-empty" -- a truncated 1-line new
//     manifest made every previous name look dropped and the
//     sweep deleted the just-installed payload; a planted
//     previous manifest listing user files deleted them.
//     Both manifests must carry OMNIX identity entries and
//     orphans must be payload-extension files.
//  3. Identity-less partial install: uninstall withheld the
//     recursive sweep and left every OMNIX file for manual
//     deletion. Capture the payload manifest in usUninstall
//     and targeted-sweep exactly the listed files, keeping
//     user files (folder removed only when empty).
//  4. Update-check UI absent: no way to check for a newer
//     OMNIX. Pure release-tag parsing (two-number display,
//     fixed GitHub origin, draft/prerelease refused) plus a
//     Check-for-updates button at the top of About (top row
//     Chat|Templates|Settings|menu unchanged).
//  5. Trainer: Centroid/Logistic/Knn Train accumulated into
//     stale state and _predCache/_neighCache survived retrain
//     and Prior changes; Logistic NegCache keyed by Id only
//     reused negatives across label sets (phantom labels);
//     mode 16 refit a bit-identical centroid for balanced.
//  6. Settings: UUID-shaped API key recorded verbatim by
//     SafeMonitorToken; scientific past e30 reset instead of
//     saturating; fullwidth comma/full-stop reset the limit.
//  7. Theme huge-mantissa scientific + tab/dot word forms;
//     activity boundary-less replaces corrupted free text;
//     FormatDuration overflowed on huge spans; deceptive
//     localhost/IPv6 link labels disclosed nothing.
//  8. Chat image decode bounded width only: an 800x20000
//     image retained ~64 MB for a 160px display cap.
internal static class BughuntUi1337Dec25Tests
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

    private static string Read(string root, params string[] parts)
    {
        var all = new List<string> { root };
        all.AddRange(parts);
        return File.ReadAllText(Path.Combine(all.ToArray()));
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui1337dec25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");

        // 1-3. Installer (Pascal: source assert; Inno unproven).
        check(iss.Contains("SegmentIsShortName") &&
              iss.Contains("SegmentIsShortName(Seg)"),
            "ui1337dec25: 8.3 short-name segment rejected");
        check(iss.Contains("ManifestHasOmnixIdentity") &&
              iss.Contains("ManifestHasOmnixIdentity(CurrentPayloadFiles)") &&
              iss.Contains("ManifestHasOmnixIdentity(PreviousPayloadFiles)"),
            "ui1337dec25: orphan sweep needs manifest identity");
        check(iss.Contains("PayloadNameAllowed") &&
              iss.Contains("not PayloadNameAllowed(OrphanName)"),
            "ui1337dec25: orphan sweep payload names only");
        check(iss.Contains("CaptureUninstallPayloadManifest") &&
              iss.Contains("SweepCapturedPayloadFiles") &&
              iss.Contains("targeted sweep"),
            "ui1337dec25: identity-less targeted uninstall sweep");

        // 4. Update check logic.
        var newer = UpdateCheck.ParseRelease(
            "{\"tag_name\":\"v0.3\",\"html_url\":" +
            "\"https://github.com/ali-shortcuts/omnix/releases/tag/v0.3\"}",
            "0.2");
        check(newer.Status == UpdateCheckStatus.UpdateAvailable &&
              newer.LatestVersion == "0.3" &&
              newer.ReleaseUrl ==
                  "https://github.com/ali-shortcuts/omnix/releases/tag/v0.3",
            "ui1337dec25: update available two-number");
        check(UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.2\"}", "0.2").Status ==
                  UpdateCheckStatus.UpToDate &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"0.10\"}", "0.2").Status ==
                  UpdateCheckStatus.UpdateAvailable &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v0.2.1\"}", "0.2").LatestVersion ==
                  "0.2",
            "ui1337dec25: update compare numeric two-number display");
        check(UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v9.9\",\"draft\":true}", "0.2").Status ==
                  UpdateCheckStatus.Failed &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"v9.9\",\"prerelease\":true}", "0.2")
                  .Status == UpdateCheckStatus.Failed &&
              UpdateCheck.ParseRelease("not json", "0.2").Status ==
                  UpdateCheckStatus.Failed &&
              UpdateCheck.ParseRelease(
                  "{\"tag_name\":\"release-x\"}", "0.2").Status ==
                  UpdateCheckStatus.Failed &&
              UpdateCheck.ParseRelease(null, "0.2").Status ==
                  UpdateCheckStatus.Failed,
            "ui1337dec25: update draft/prerelease/garbage refused");
        var evil = UpdateCheck.ParseRelease(
            "{\"tag_name\":\"v0.3\",\"html_url\":" +
            "\"https://evil.example/omnix\"}", "0.2");
        check(evil.Status == UpdateCheckStatus.UpdateAvailable &&
              evil.ReleaseUrl == UpdateCheck.ReleasesUrl,
            "ui1337dec25: update url pinned to github origin");
        string aboutXaml = Read(root, "src", "OMNIX.Core", "Ui",
            "Views", "AboutView.xaml");
        string aboutCs = Read(root, "src", "OMNIX.Core", "Ui",
            "Views", "AboutView.xaml.cs");
        check(aboutXaml.Contains("CheckForUpdatesButton") &&
              aboutXaml.Contains("S.Update.Check") &&
              aboutCs.Contains("CheckForUpdates") &&
              aboutCs.Contains("UpdateCheck.ParseRelease") &&
              aboutCs.Contains("FetchHttps"),
            "ui1337dec25: check-for-updates at top of about");
        string en = Read(root, "src", "OMNIX.Core", "Localization",
            "Strings-en.xml");
        string fa = Read(root, "src", "OMNIX.Core", "Localization",
            "Strings-fa.xml");
        Func<string, int> countKeys = s =>
            s.Split(new[] { "x:Key=\"" }, StringSplitOptions.None)
             .Length - 1;
        check(countKeys(en) == 410 && countKeys(fa) == 410 &&
              en.Contains("S.Update.Available") &&
              fa.Contains("S.Update.Available"),
            "ui1337dec25: fa/en key parity 410=410");

        // 5. Trainer stale state / caches / balanced clone.
        var centroid = new TrainingModesMax.Centroid();
        var dataA = new List<TrainingModesMax.Ex>
        {
            new TrainingModesMax.Ex { Id = "a1", Text = "alpha beta", Skill = "skill-a" },
            new TrainingModesMax.Ex { Id = "a2", Text = "gamma delta", Skill = "skill-b" },
        };
        centroid.Train(dataA, new TrainingModesMax.Vectorizer(dataA, false));
        check(centroid.Predict("alpha beta") == "skill-a",
            "ui1337dec25: centroid baseline predict");
        var dataB = new List<TrainingModesMax.Ex>
        {
            new TrainingModesMax.Ex { Id = "b1", Text = "alpha beta", Skill = "skill-c" },
            new TrainingModesMax.Ex { Id = "b2", Text = "gamma delta", Skill = "skill-d" },
        };
        centroid.Train(dataB, new TrainingModesMax.Vectorizer(dataB, false));
        check(centroid.Predict("alpha beta") == "skill-c" &&
              !centroid.Scores("alpha beta").ContainsKey("skill-a"),
            "ui1337dec25: centroid retrain resets state/cache");
        centroid.Prior = new Dictionary<string, double>
        {
            { "skill-d", 100.0 }
        };
        check(centroid.Predict("alpha beta") == "skill-d",
            "ui1337dec25: centroid prior change invalidates cache");
        var clone = centroid.CloneShared();
        clone.Prior = null;
        check(clone.Predict("alpha beta") == "skill-c" &&
              centroid.Predict("alpha beta") == "skill-d",
            "ui1337dec25: balanced clone shares proto own prior");
        clone.Train(dataA, new TrainingModesMax.Vectorizer(dataA, false));
        check(clone.Predict("alpha beta") == "skill-a" &&
              centroid.Predict("alpha beta") == "skill-d",
            "ui1337dec25: clone retrain never hurts original");

        var logistic = new TrainingModesMax.Logistic();
        logistic.Train(dataA, 2, 0.5, 0.0, false);
        string firstPredict = logistic.Predict("alpha beta");
        logistic.Train(dataB, 2, 0.5, 0.0, false);
        check(firstPredict != null &&
              logistic.Scores("alpha beta").Keys.All(
                  k => k == "skill-c" || k == "skill-d") &&
              logistic.Predict("alpha beta") != "skill-a",
            "ui1337dec25: logistic retrain resets negcache labels");
        string max = Read(root, "src", "OMNIX.Core", "Agent",
            "TrainingModesMax.cs");
        check(max.Contains("_neighCache.Clear()") &&
              max.Contains("_classFreq = null") &&
              max.Contains("centroid.CloneShared()"),
            "ui1337dec25: knn retrain clears caches balanced clone");

        // 6. Settings input.
        int parsed;
        check(SettingsInput.SafeMonitorToken(
                  "550e8400-e29b-41d4-a716-446655440000") == "<invalid>" &&
              SettingsInput.SafeMonitorToken("gpt-4o-mini") == "gpt-4o-mini",
            "ui1337dec25: uuid key never recorded verbatim");
        check(SettingsInput.TryParseLocalizedInt("1e100", out parsed) &&
                  parsed == int.MaxValue &&
              SettingsInput.TryParseLocalizedInt("-1e100", out parsed) &&
                  parsed == int.MinValue &&
              SettingsInput.TryParseLocalizedInt("0e999", out parsed) &&
                  parsed == 0 &&
              !SettingsInput.TryParseLocalizedInt("5e-100", out parsed),
            "ui1337dec25: scientific past e30 saturates");
        check(SettingsInput.TryParseLocalizedInt(
                  "\uFF11\uFF0C\uFF10\uFF10\uFF10", out parsed) &&
                  parsed == 1000 &&
              SettingsInput.TryParseLocalizedInt(
                  "\uFF15\uFF10\uFF10\uFF0E\uFF10", out parsed) &&
                  parsed == 500,
            "ui1337dec25: fullwidth comma/full-stop parse");

        // 7. Theme / activity / duration / bidi.
        bool dark;
        check(ThemeRegistryValue.TryReadLightTheme(
                  new string('1', 400) + "e1", out dark) && !dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "dark\tmode", out dark) && dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "dark.mode", out dark) && dark &&
              !ThemeRegistryValue.TryReadLightTheme("5e-1", out dark),
            "ui1337dec25: theme huge mantissa word separators");
        string activity = ActivityLabels.Localize(
            "1/9 \u00B7 Create tables \u00B7 building databases" +
            " \u00B7 tool=create_data_table \u00B7 action=applying",
            "fa");
        check(activity.Contains("building databases") &&
              activity.Contains("action=applying"),
            "ui1337dec25: activity free text never rewritten");
        string duration = ActivityLabels.FormatDuration(
            TimeSpan.FromDays(36500), "en");
        check(!duration.Contains("-") && duration.EndsWith("h"),
            "ui1337dec25: format duration huge span saturates");
        check(BidiText.DeceptiveLinkHost(
                  "localhost", "https://evil.example/") ==
                  "evil.example" &&
              BidiText.DeceptiveLinkHost(
                  "[::1]", "https://evil.example/") == "evil.example" &&
              BidiText.DeceptiveLinkHost(
                  "localhost", "http://localhost:8080/x") == null,
            "ui1337dec25: deceptive localhost/ipv6 disclosed");

        // 8. Chat image decode bound (WPF: source assert).
        string bubble = Read(root, "src", "OMNIX.Core", "Ui",
            "ChatBubble.cs");
        check(bubble.Contains("DecodePixelHeight") &&
              bubble.Contains("PixelHeight"),
            "ui1337dec25: chat image decode bounded both axes");
    }
}
