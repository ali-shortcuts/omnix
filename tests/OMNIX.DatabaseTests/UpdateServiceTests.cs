using System;
using System.Collections.Generic;
using System.Text;
using OMNIX.Core.Updates;

// Update service (v0.2): strict two-number versions, GitHub latest-release
// parsing, injected fetch/download (no real network), SHA256SUMS parsing and
// checksum-verified download that never returns unverified bytes.
public static class UpdateServiceTests
{
    private const string LiteName = "OMNIX-Setup-0.3-Lite.exe";
    private const string LiteUrl =
        "https://github.com/ali-shortcuts/omnix/releases/download/v0.3/" + LiteName;
    private const string OfflineUrl =
        "https://github.com/ali-shortcuts/omnix/releases/download/v0.3/OMNIX-Setup-0.3-Offline.exe";
    private const string SumsUrl =
        "https://github.com/ali-shortcuts/omnix/releases/download/v0.3/SHA256SUMS.txt";
    private const string HtmlUrl =
        "https://github.com/ali-shortcuts/omnix/releases/tag/v0.3";

    // SHA-256 of "abc" (published test vector, independent of the code).
    private const string AbcSha256 =
        "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    private static string Asset(string name, string url)
    {
        return "{\"name\":\"" + name + "\",\"state\":\"uploaded\",\"browser_download_url\":\"" +
               url + "\"}";
    }

    private static string ReleaseJson(string tag, params string[] assets)
    {
        return "{\"tag_name\":\"" + tag + "\",\"draft\":false,\"prerelease\":false,\"html_url\":\"" + HtmlUrl +
               "\",\"assets\":[" + string.Join(",", assets) + "]}";
    }

    private static string HappyJson()
    {
        // Offline first: the Lite pick must not just take asset[0].
        return ReleaseJson("v0.3",
            Asset("OMNIX-Setup-0.3-Offline.exe", OfflineUrl),
            Asset(LiteName, LiteUrl),
            Asset("SHA256SUMS.txt", SumsUrl));
    }

    private static UpdateReleaseInfo HappyRelease()
    {
        return UpdateService.ParseLatestReleaseJson(HappyJson()).Release;
    }

    private static bool ThrowsFormat(string text)
    {
        try
        {
            UpdateVersion.Parse(text);
            return false;
        }
        catch (FormatException)
        {
            return true;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;

        // ---- UpdateVersion parsing ----
        UpdateVersion v;
        check(UpdateVersion.TryParse("v0.2", out v) && v.Major == 0 && v.Minor == 2,
            "update: parses v0.2");
        check(UpdateVersion.TryParse("0.2", out v) && v.ToString() == "v0.2",
            "update: parses bare 0.2, ToString is v0.2");
        check(UpdateVersion.TryParse("  V1.10  ", out v) &&
              v.Major == 1 && v.Minor == 10 && v.ToPlainString() == "1.10",
            "update: tolerates whitespace and capital V, parses 1.10");
        check(!UpdateVersion.TryParse("0.2.1", out v),
            "update: rejects three-number version 0.2.1");
        check(!UpdateVersion.TryParse("v0.2-beta", out v),
            "update: rejects suffixed version");
        check(!UpdateVersion.TryParse("", out v) &&
              !UpdateVersion.TryParse(null, out v) &&
              !UpdateVersion.TryParse("v", out v) &&
              !UpdateVersion.TryParse("latest", out v) &&
              !UpdateVersion.TryParse("0", out v) &&
              !UpdateVersion.TryParse("0.", out v) &&
              !UpdateVersion.TryParse(".2", out v) &&
              !UpdateVersion.TryParse("-1.2", out v) &&
              !UpdateVersion.TryParse("0 .2", out v),
            "update: rejects garbage versions");
        check(ThrowsFormat("0.2.0") && !ThrowsFormat("v0.2"),
            "update: Parse throws FormatException only on garbage");

        // ---- UpdateVersion comparison ----
        check(UpdateVersion.Parse("0.2") < UpdateVersion.Parse("0.3"),
            "update: 0.2 < 0.3");
        check(UpdateVersion.Parse("0.10") > UpdateVersion.Parse("0.9"),
            "update: 0.10 > 0.9 (numeric, not lexicographic)");
        check(UpdateVersion.Parse("v1.0") > UpdateVersion.Parse("0.99"),
            "update: 1.0 > 0.99");
        check(UpdateVersion.Parse("v0.2") == UpdateVersion.Parse("0.2") &&
              UpdateVersion.Parse("v0.2") <= UpdateVersion.Parse("0.2") &&
              UpdateVersion.Parse("v0.2") >= UpdateVersion.Parse("0.2") &&
              UpdateVersion.Parse("v0.2") != UpdateVersion.Parse("0.3"),
            "update: equality and <=/>=/!= operators");
        check(UpdateVersion.Parse("0.2").CompareTo(UpdateVersion.Parse("0.2")) == 0 &&
              UpdateVersion.Parse("0.2").GetHashCode() ==
                  UpdateVersion.Parse("v0.2").GetHashCode(),
            "update: CompareTo 0 and equal hash codes for equal versions");

        // ---- Release JSON parsing ----
        UpdateCheckResult parsed = UpdateService.ParseLatestReleaseJson(HappyJson());
        check(parsed.Status == UpdateStatus.None && parsed.Release != null,
            "update: happy release JSON parses");
        check(parsed.Release != null &&
              parsed.Release.Version == UpdateVersion.Parse("0.3") &&
              parsed.Release.Tag == "v0.3" &&
              parsed.Release.LiteAssetName == LiteName &&
              parsed.Release.LiteAssetUrl == LiteUrl &&
              parsed.Release.ChecksumAssetUrl == SumsUrl &&
              parsed.Release.HtmlUrl == HtmlUrl,
            "update: parsed release carries version/tag/lite/sums/html");

        UpdateCheckResult fallback = UpdateService.ParseLatestReleaseJson(
            ReleaseJson("v0.3",
                Asset("OMNIX-Setup-Lite.exe", LiteUrl),
                Asset("SHA256SUMS.txt", SumsUrl)));
        check(fallback.Status == UpdateStatus.MissingAsset &&
              fallback.Release == null,
            "update: no fallback to a non-exact *-Lite.exe asset (upd1737)");

        check(UpdateService.ParseLatestReleaseJson(ReleaseJson("v0.3",
                  Asset("OMNIX-Setup-0.3-Offline.exe", OfflineUrl),
                  Asset("SHA256SUMS.txt", SumsUrl))).Status ==
              UpdateStatus.MissingAsset,
            "update: missing Lite asset is MissingAsset");
        check(UpdateService.ParseLatestReleaseJson(ReleaseJson("v0.3",
                  Asset(LiteName, LiteUrl))).Status == UpdateStatus.MissingAsset,
            "update: missing SHA256SUMS.txt asset is MissingAsset");
        check(UpdateService.ParseLatestReleaseJson(ReleaseJson("v0.3",
                  Asset(LiteName,
                      "https://evil.example.com/" + LiteName),
                  Asset("SHA256SUMS.txt", SumsUrl))).Status ==
              UpdateStatus.MissingAsset,
            "update: Lite asset on a non-GitHub host counts as missing");
        check(UpdateService.ParseLatestReleaseJson("not json").Status ==
                  UpdateStatus.MalformedResponse &&
              UpdateService.ParseLatestReleaseJson("").Status ==
                  UpdateStatus.MalformedResponse &&
              UpdateService.ParseLatestReleaseJson(null).Status ==
                  UpdateStatus.MalformedResponse &&
              UpdateService.ParseLatestReleaseJson("[1,2]").Status ==
                  UpdateStatus.MalformedResponse &&
              UpdateService.ParseLatestReleaseJson(
                  "{\"assets\":[]}").Status == UpdateStatus.MalformedResponse &&
              UpdateService.ParseLatestReleaseJson(
                  ReleaseJson("v0.3.1",
                      Asset(LiteName, LiteUrl),
                      Asset("SHA256SUMS.txt", SumsUrl))).Status ==
                  UpdateStatus.MalformedResponse,
            "update: malformed JSON/tag/assets is MalformedResponse");

        // ---- CheckForUpdate with injected fetch ----
        string fetchedUrl = null;
        UpdateCheckResult available = UpdateService.CheckForUpdate(
            UpdateVersion.Parse("0.2"),
            url => { fetchedUrl = url; return HappyJson(); });
        check(available.Status == UpdateStatus.UpdateAvailable &&
              available.IsUpdateAvailable &&
              available.Release != null &&
              available.Release.Version == UpdateVersion.Parse("0.3"),
            "update: newer release is UpdateAvailable");
        check(fetchedUrl == UpdateService.LatestReleaseApiUrl &&
              fetchedUrl ==
                  "https://api.github.com/repos/ali-shortcuts/omnix/releases/latest",
            "update: check fetches the ali-shortcuts/omnix latest-release URL");

        check(UpdateService.CheckForUpdate("0.3", url => HappyJson()).Status ==
                  UpdateStatus.NoUpdate &&
              UpdateService.CheckForUpdate("v0.4", url => HappyJson()).Status ==
                  UpdateStatus.NoUpdate,
            "update: same/newer running version is NoUpdate");
        check(UpdateService.CheckForUpdate("0.2",
                  url => { throw new InvalidOperationException("offline"); })
                  .Status == UpdateStatus.NetworkError,
            "update: fetcher exception is NetworkError, never thrown");
        check(UpdateService.CheckForUpdate("0.2", url => null).Status ==
                  UpdateStatus.MalformedResponse &&
              UpdateService.CheckForUpdate("0.2", null).Status ==
                  UpdateStatus.NetworkError &&
              UpdateService.CheckForUpdate("banana", url => HappyJson()).Status ==
                  UpdateStatus.MalformedResponse,
            "update: empty body / no fetcher / bad running version fail honestly");

        // ---- SHA256SUMS parsing ----
        string sums = AbcSha256 + "  " + LiteName + "\r\n" +
                      AbcSha256 + " *OMNIX-Setup-0.3-Offline.exe\r\n";
        check(UpdateService.ParseSha256Sums(sums, LiteName) == AbcSha256,
            "update: sums 'hash  name' with CRLF parses");
        check(UpdateService.ParseSha256Sums(
                  AbcSha256.ToUpperInvariant() + "\t*./" + LiteName, LiteName) ==
              AbcSha256,
            "update: sums uppercase hash, tab, *./ prefix parses lowercase");
        check(UpdateService.ParseSha256Sums(
                  "# comment\n\n" + AbcSha256 + "  " + LiteName + "\n",
                  LiteName.ToLowerInvariant()) == AbcSha256 &&
              UpdateService.ParseSha256Sums(
                  AbcSha256 + "  dist/" + LiteName + "\n", LiteName) == null,
            "update: sums exact name only, directory entry refused (upd1737)");
        check(UpdateService.ParseSha256Sums(sums, "OMNIX-Setup-9.9-Lite.exe") == null &&
              UpdateService.ParseSha256Sums("", LiteName) == null &&
              UpdateService.ParseSha256Sums(null, LiteName) == null &&
              UpdateService.ParseSha256Sums("xyz  " + LiteName, LiteName) == null &&
              UpdateService.ParseSha256Sums(sums, null) == null,
            "update: sums missing/garbage entry is null");
        string conflicting = AbcSha256 + "  " + LiteName + "\n" +
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  " +
            LiteName + "\n";
        check(UpdateService.ParseSha256Sums(conflicting, LiteName) == null,
            "update: conflicting sums entries are ambiguous, return null");

        // ---- Hash compute / verify ----
        byte[] abc = Encoding.ASCII.GetBytes("abc");
        check(UpdateService.ComputeSha256Hex(abc) == AbcSha256,
            "update: ComputeSha256Hex matches the published abc vector");
        check(UpdateService.VerifySha256(abc, AbcSha256) &&
              UpdateService.VerifySha256(abc, "  " + AbcSha256.ToUpperInvariant() + " "),
            "update: VerifySha256 accepts matching hash any case");
        check(!UpdateService.VerifySha256(Encoding.ASCII.GetBytes("abd"), AbcSha256) &&
              !UpdateService.VerifySha256(abc, "00" + AbcSha256.Substring(2)) &&
              !UpdateService.VerifySha256(null, AbcSha256) &&
              !UpdateService.VerifySha256(abc, null) &&
              !UpdateService.VerifySha256(abc, "not-a-hash"),
            "update: VerifySha256 rejects mismatch/null/malformed");

        // ---- DownloadAndVerify with injected download ----
        UpdateReleaseInfo release = HappyRelease();
        check(release != null, "update: fixture release available for download tests");
        if (release == null) return;

        var requested = new List<string>();
        Func<string, byte[]> goodDownload = url =>
        {
            requested.Add(url);
            return url == SumsUrl
                ? Encoding.UTF8.GetBytes(AbcSha256 + "  " + LiteName + "\n")
                : abc;
        };
        UpdateDownloadResult ok =
            UpdateService.DownloadAndVerify(release, goodDownload);
        check(ok.Verified && ok.Status == UpdateStatus.None &&
              ok.InstallerBytes != null && ok.InstallerBytes.Length == 3 &&
              ok.ExpectedSha256 == AbcSha256 && ok.ActualSha256 == AbcSha256,
            "update: download-verify success returns verified bytes");
        check(requested.Count == 2 && requested[0] == SumsUrl &&
              requested[1] == LiteUrl,
            "update: checksum file is downloaded before the installer");

        UpdateDownloadResult mismatch = UpdateService.DownloadAndVerify(release,
            url => url == SumsUrl
                ? Encoding.UTF8.GetBytes(
                    "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  " +
                    LiteName + "\n")
                : abc);
        check(mismatch.Status == UpdateStatus.ChecksumMismatch &&
              !mismatch.Verified && mismatch.InstallerBytes == null &&
              mismatch.ActualSha256 == AbcSha256,
            "update: checksum mismatch never returns installer bytes");

        int installerRequests = 0;
        UpdateDownloadResult noEntry = UpdateService.DownloadAndVerify(release,
            url =>
            {
                if (url == LiteUrl) installerRequests++;
                return Encoding.UTF8.GetBytes(
                    AbcSha256 + "  OMNIX-Setup-0.3-Offline.exe\n");
            });
        check(noEntry.Status == UpdateStatus.MissingAsset &&
              noEntry.InstallerBytes == null && installerRequests == 0,
            "update: sums without Lite entry is MissingAsset, installer not fetched");

        var noChecksumRelease = new UpdateReleaseInfo(
            UpdateVersion.Parse("0.3"), "v0.3", LiteName, LiteUrl,
            "SHA256SUMS.txt", "", HtmlUrl);
        int anyRequests = 0;
        UpdateDownloadResult noChecksum = UpdateService.DownloadAndVerify(
            noChecksumRelease, url => { anyRequests++; return abc; });
        check(noChecksum.Status == UpdateStatus.MissingAsset &&
              noChecksum.InstallerBytes == null && anyRequests == 0,
            "update: missing checksum asset URL downloads nothing");

        check(UpdateService.DownloadAndVerify(release,
                  url => { throw new InvalidOperationException("boom"); }).Status ==
                  UpdateStatus.DownloadError &&
              UpdateService.DownloadAndVerify(release, url => null).Status ==
                  UpdateStatus.DownloadError &&
              UpdateService.DownloadAndVerify(release,
                  url => url == SumsUrl
                      ? Encoding.UTF8.GetBytes(AbcSha256 + "  " + LiteName)
                      : new byte[0]).Status == UpdateStatus.DownloadError &&
              UpdateService.DownloadAndVerify(null, goodDownload).Status ==
                  UpdateStatus.MissingAsset &&
              UpdateService.DownloadAndVerify(release, null).Status ==
                  UpdateStatus.DownloadError,
            "update: download throw/empty/null inputs are honest failures");

        UpdateDownloadResult oversizeInstaller = UpdateService.DownloadAndVerify(
            release, goodDownload, 2, UpdateService.DefaultMaxChecksumBytes);
        check(oversizeInstaller.Status == UpdateStatus.DownloadError &&
              oversizeInstaller.InstallerBytes == null,
            "update: installer over the size cap is rejected, bytes withheld");
        UpdateDownloadResult oversizeSums = UpdateService.DownloadAndVerify(
            release, goodDownload, UpdateService.DefaultMaxInstallerBytes, 8);
        check(oversizeSums.Status == UpdateStatus.DownloadError &&
              oversizeSums.InstallerBytes == null,
            "update: checksum file over the size cap is rejected");

        // ---- URL allowlist (pure part of the real-network helper) ----
        check(UpdateService.IsAllowedDownloadUrl(LiteUrl) &&
              UpdateService.IsAllowedDownloadUrl(
                  "https://release-assets.githubusercontent.com/x?y=1") &&
              UpdateService.IsAllowedDownloadUrl(
                  "https://objects.githubusercontent.com/x") &&
              UpdateService.IsAllowedDownloadUrl(
                  UpdateService.LatestReleaseApiUrl),
            "update: GitHub https URLs are allowlisted");
        check(!UpdateService.IsAllowedDownloadUrl(
                  "http://github.com/ali-shortcuts/omnix") &&
              !UpdateService.IsAllowedDownloadUrl(
                  "https://github.com.evil.example.com/x") &&
              !UpdateService.IsAllowedDownloadUrl(
                  "https://user@github.com/x") &&
              !UpdateService.IsAllowedDownloadUrl(
                  "https://github.com:8443/x") &&
              !UpdateService.IsAllowedDownloadUrl("not a url") &&
              !UpdateService.IsAllowedDownloadUrl(null),
            "update: http/lookalike/userinfo/port/garbage URLs are refused");
    }
}
