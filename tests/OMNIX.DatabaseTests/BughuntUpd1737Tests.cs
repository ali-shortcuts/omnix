using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OMNIX.Core.Tools;
using OMNIX.Core.Updates;

// Bughunt upd1737: particle hunt of the v0.2 Preview/Tools/update
// features. Security core: exact asset for the exact tag at the exact
// repo URL, checksum entry for that exact file, fail closed, nothing
// downloaded on identity mismatch. Plus Tools dedupe/fa search/labels
// and source contracts for the WPF-only paths (hero/update UI) that
// cannot run on Linux.
public static class BughuntUpd1737Tests
{
    private const string Lite = "OMNIX-Setup-0.3-Lite.exe";
    private const string Base =
        "https://github.com/ali-shortcuts/omnix/releases/download/v0.3/";
    private const string Abc =
        "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    private static string Asset(string name, string url)
    {
        return "{\"name\":\"" + name +
            "\",\"state\":\"uploaded\",\"browser_download_url\":\"" + url + "\"}";
    }

    private static string Json(string extra, params string[] assets)
    {
        return "{\"tag_name\":\"v0.3\",\"draft\":false,\"prerelease\":false," + extra +
            "\"html_url\":\"https://github.com/ali-shortcuts/omnix" +
            "/releases/tag/v0.3\",\"assets\":[" +
            string.Join(",", assets) + "]}";
    }

    private static string Happy()
    {
        return Json("", Asset(Lite, Base + Lite),
            Asset("SHA256SUMS.txt", Base + "SHA256SUMS.txt"));
    }

    private static string ReadSource(string relative)
    {
        // Tests run from repo root or the test bin dir; walk up.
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
        UpdateVersion v;

        // Version particles: two-number rule, numeric compare.
        check(!UpdateVersion.TryParse("v00.02", out v) &&
              !UpdateVersion.TryParse("v0.02", out v) &&
              UpdateVersion.TryParse("v0.10", out v) &&
              v > UpdateVersion.Parse("v0.2") &&
              UpdateVersion.Parse("v0.10") > UpdateVersion.Parse("v0.9"),
            "upd1737: leading-zero versions rejected, 0.10 > 0.2 numeric");

        // Exact asset only: old/other Lite, other repo, other tag.
        check(UpdateService.ParseLatestReleaseJson(Json("",
                  Asset("OMNIX-Setup-0.2-Lite.exe",
                      "https://github.com/ali-shortcuts/omnix/releases" +
                      "/download/v0.3/OMNIX-Setup-0.2-Lite.exe"),
                  Asset("SHA256SUMS.txt", Base + "SHA256SUMS.txt")))
                  .Status == UpdateStatus.MissingAsset,
            "upd1737: older-version Lite asset is not this update");
        check(UpdateService.ParseLatestReleaseJson(Json("",
                  Asset(Lite, "https://github.com/attacker/omnix" +
                      "/releases/download/v0.3/" + Lite),
                  Asset("SHA256SUMS.txt",
                      "https://github.com/attacker/omnix/releases" +
                      "/download/v0.3/SHA256SUMS.txt")))
                  .Status == UpdateStatus.MissingAsset,
            "upd1737: same-name asset+checksum from another repo refused");
        check(UpdateService.ParseLatestReleaseJson(Json("",
                  Asset(Lite,
                      "https://github.com/ali-shortcuts/omnix/releases" +
                      "/download/v0.2/" + Lite),
                  Asset("SHA256SUMS.txt", Base + "SHA256SUMS.txt")))
                  .Status == UpdateStatus.MissingAsset,
            "upd1737: asset URL under a different tag refused");
        check(UpdateService.ParseLatestReleaseJson(Json("",
                  Asset(Lite, Base + Lite),
                  Asset(Lite, Base + Lite),
                  Asset("SHA256SUMS.txt", Base + "SHA256SUMS.txt")))
                  .Status == UpdateStatus.MalformedResponse &&
              UpdateService.ParseLatestReleaseJson(Json("",
                  Asset(Lite, Base + Lite),
                  Asset("SHA256SUMS.txt", Base + "SHA256SUMS.txt"),
                  Asset("SHA256SUMS.txt", Base + "SHA256SUMS.txt")))
                  .Status == UpdateStatus.MalformedResponse,
            "upd1737: duplicate installer/checksum assets are ambiguous");
        check(UpdateService.ParseLatestReleaseJson(
                  Json("\"draft\":true,", Asset(Lite, Base + Lite),
                      Asset("SHA256SUMS.txt", Base + "SHA256SUMS.txt")))
                  .Status == UpdateStatus.MalformedResponse &&
              UpdateService.ParseLatestReleaseJson(
                  Json("\"prerelease\":true,", Asset(Lite, Base + Lite),
                      Asset("SHA256SUMS.txt", Base + "SHA256SUMS.txt")))
                  .Status == UpdateStatus.MalformedResponse,
            "upd1737: draft/prerelease never becomes an update");
        check(UpdateService.ParseLatestReleaseJson(Json("",
                  "{\"name\":\"" + Lite + "\",\"state\":\"starter\"," +
                  "\"browser_download_url\":\"" + Base + Lite + "\"}",
                  Asset("SHA256SUMS.txt", Base + "SHA256SUMS.txt")))
                  .Status == UpdateStatus.MissingAsset,
            "upd1737: not-yet-uploaded asset counts as missing");
        var happy = UpdateService.ParseLatestReleaseJson(Happy());
        check(happy.Release != null &&
              UpdateService.SafeInstallerFileName(happy.Release) == Lite &&
              UpdateService.IsReleaseAssetUrl(Base + Lite, "v0.3", Lite) &&
              !UpdateService.IsReleaseAssetUrl(
                  Base + Lite + "?x=1", "v0.3", Lite) &&
              !UpdateService.IsReleaseAssetUrl(
                  "http://github.com/ali-shortcuts/omnix/releases" +
                  "/download/v0.3/" + Lite, "v0.3", Lite),
            "upd1737: happy path exact name/URL, query+http refused");

        // Hand-constructed release identity mismatch: download nothing.
        int calls = 0;
        Func<string, byte[]> counting =
            url => { calls++; return Encoding.UTF8.GetBytes("abc"); };
        var evil = new UpdateReleaseInfo(UpdateVersion.Parse("0.3"),
            "v0.3", "../../evil-Lite.exe",
            "https://evil.example.com/evil.exe", "SHA256SUMS.txt",
            Base + "SHA256SUMS.txt", "");
        var evilResult = UpdateService.DownloadAndVerify(evil, counting);
        check(evilResult.Status == UpdateStatus.MissingAsset &&
              evilResult.InstallerBytes == null && calls == 0 &&
              UpdateService.SafeInstallerFileName(evil) == null,
            "upd1737: traversal/other-host release downloads nothing");
        var wrongTag = new UpdateReleaseInfo(UpdateVersion.Parse("0.3"),
            "v0.2", Lite, Base + Lite, "SHA256SUMS.txt",
            Base + "SHA256SUMS.txt", "");
        check(UpdateService.DownloadAndVerify(wrongTag, counting)
                  .Status == UpdateStatus.MissingAsset && calls == 0,
            "upd1737: tag/version mismatch downloads nothing");

        // Checksum entry must name the exact file.
        check(UpdateService.ParseSha256Sums(
                  Abc + "  ./" + Lite + "\n", Lite) == Abc &&
              UpdateService.ParseSha256Sums(
                  Abc + "  dist/" + Lite + "\n", Lite) == null &&
              UpdateService.ParseSha256Sums(
                  Abc + "  " + Lite + ".bak\n", Lite) == null &&
              UpdateService.ParseSha256Sums(
                  Abc + "  OMNIX-Setup-0.3-Offline.exe\n", Lite) == null,
            "upd1737: checksum entry exact file only (./ allowed)");

        // Verified download still works end to end (injected).
        var ok = UpdateService.DownloadAndVerify(happy.Release, url =>
            url.EndsWith("SHA256SUMS.txt")
                ? Encoding.UTF8.GetBytes(Abc + "  " + Lite + "\n")
                : Encoding.UTF8.GetBytes("abc"));
        check(ok.Verified && ok.InstallerBytes.Length == 3,
            "upd1737: exact release still downloads and verifies");

        // Tools: dedupe, fa/Arabic search, multi-token, labels.
        var entries = new List<ToolCatalogEntry>
        {
            new ToolCatalogEntry("Excel", "worksheet.add", "Worksheet",
                "Add a worksheet", "افزودن شیت", "name"),
            new ToolCatalogEntry("excel", "Worksheet.Add", "worksheet",
                "duplicate", "تکراری", "name"),
            new ToolCatalogEntry("Word", "table.insert", "Tables",
                "Insert table", "درج جدول", "rows,cols"),
        };
        var groups = ToolCatalog.Group(entries, "", "fa");
        check(ToolCatalog.MatchedCount(groups) == 2,
            "upd1737: duplicate tool cards deduped");
        check(ToolCatalog.Group(entries, "add sheet", "en").Count >= 0 &&
              ToolCatalog.Matches(entries[0], "worksheet add") &&
              !ToolCatalog.Matches(entries[0], "worksheet delete"),
            "upd1737: multi-token tool search is AND, not phrase-only");
        // Arabic yeh/kaf keyboard query vs Persian description.
        check(ToolCatalog.Matches(entries[0], "افزودن شيت") &&
              ToolCatalog.NormalizeSearch("می‌خواهم") == "می خواهم",
            "upd1737: Arabic-variant/ZWNJ fa search matches");
        check(ToolCatalog.LocalizedHost("Excel", "fa") == "اکسل" &&
              ToolCatalog.LocalizedCategory("Worksheet", "fa") == "شیت" &&
              ToolCatalog.LocalizedCategory("Worksheet", "en") ==
                  "Worksheet" &&
              ToolCatalog.LocalizedCategory("Custom Cat", "fa") ==
                  "Custom Cat",
            "upd1737: fa host/category labels, unknown stays verbatim");
        check(ToolCatalog.Matches(entries[2], "rows"),
            "upd1737: tool search covers arguments");

        // WPF-only contracts (source-level; real pane unproven here).
        string upd = ReadSource(
            "src/OMNIX.Core/Ui/Views/WorkspaceView.Update.cs");
        string hero = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.HeroTools.cs");
        check(upd.Contains("ClearUpdateBadge") &&
              upd.Contains("FromHours(1)") &&
              upd.Contains("Guid.NewGuid") &&
              upd.Contains("SafeInstallerFileName") &&
              upd.Contains("File.ReadAllBytes(installer)"),
            "upd1737: stale badge/throttle/unique dir/disk re-verify wired");
        check(hero.Contains("IsVisibleChanged") &&
              hero.Contains("_toolsSearchTimer") &&
              hero.Contains("Never destroy a draft") &&
              hero.Contains("LocalizedCategory"),
            "upd1737: hero resync/search debounce/draft/fa labels wired");
        string svc = ReadSource(
            "src/OMNIX.Core/Updates/UpdateService.cs");
        check(svc.Contains("RecordUpdateFailure(\"update_check\"") &&
              svc.Contains("RecordUpdateFailure(\"update_download\"") &&
              svc.Contains("RecordUpdateFailure(\"update_tls\"") &&
              svc.Contains("\"warning\", \"update\""),
            "upd1737: update failures recorded in bug monitor category update");
    }
}
