using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Updates
{
    /// <summary>
    /// Outcome of an update check / download. <see cref="None"/> means "no
    /// error": for <see cref="UpdateService.ParseLatestReleaseJson"/> the
    /// release parsed (not yet compared with the running version), and for
    /// <see cref="UpdateService.DownloadAndVerify(UpdateReleaseInfo, Func{string, byte[]})"/>
    /// the installer bytes are present and checksum-verified. Every other
    /// value is an honest, specific failure (or, for
    /// <see cref="NoUpdate"/>/<see cref="UpdateAvailable"/>, the comparison
    /// result). The UI localizes by this kind; Message is diagnostics only.
    /// </summary>
    public enum UpdateStatus
    {
        None = 0,
        NoUpdate,
        UpdateAvailable,
        NetworkError,
        MalformedResponse,
        MissingAsset,
        ChecksumMismatch,
        DownloadError,
        // The user cancelled (banner close): the transfer itself was
        // aborted, not merely ignored after it finished.
        Cancelled
    }

    /// <summary>
    /// An OMNIX product version: exactly two numbers (v0.2, v1.10). Parsing
    /// tolerates surrounding whitespace and one leading "v"/"V", and nothing
    /// else: three-number forms (0.2.1), suffixes (0.2-beta), signs and any
    /// other garbage are rejected, never silently normalized, so a wrongly
    /// tagged release fails closed instead of looking like an update.
    /// </summary>
    public struct UpdateVersion : IComparable<UpdateVersion>, IEquatable<UpdateVersion>
    {
        public readonly int Major;
        public readonly int Minor;

        public UpdateVersion(int major, int minor)
        {
            if (major < 0) throw new ArgumentOutOfRangeException("major");
            if (minor < 0) throw new ArgumentOutOfRangeException("minor");
            Major = major;
            Minor = minor;
        }

        public static bool TryParse(string text, out UpdateVersion version)
        {
            version = default(UpdateVersion);
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V')) s = s.Substring(1);
            string[] parts = s.Split('.');
            if (parts.Length != 2) return false;
            int major, minor;
            if (!TryParsePart(parts[0], out major)) return false;
            if (!TryParsePart(parts[1], out minor)) return false;
            version = new UpdateVersion(major, minor);
            return true;
        }

        private static bool TryParsePart(string part, out int value)
        {
            value = 0;
            // Digits only (no sign, no spaces inside), bounded length so a
            // hostile tag cannot overflow or look like a build number.
            if (string.IsNullOrEmpty(part) || part.Length > 5) return false;
            // Canonical form only: "v00.02" is not the published "v0.2"
            // tag/asset pair and must fail closed, not alias it.
            if (part.Length > 1 && part[0] == '0') return false;
            for (int i = 0; i < part.Length; i++)
            {
                if (part[i] < '0' || part[i] > '9') return false;
                value = value * 10 + (part[i] - '0');
            }
            return true;
        }

        /// <summary>Parses or throws <see cref="FormatException"/>.</summary>
        public static UpdateVersion Parse(string text)
        {
            UpdateVersion version;
            if (!TryParse(text, out version))
                throw new FormatException(
                    "Not a two-number OMNIX version: " + (text ?? "(null)"));
            return version;
        }

        public int CompareTo(UpdateVersion other)
        {
            int byMajor = Major.CompareTo(other.Major);
            return byMajor != 0 ? byMajor : Minor.CompareTo(other.Minor);
        }

        public bool Equals(UpdateVersion other)
        {
            return Major == other.Major && Minor == other.Minor;
        }

        public override bool Equals(object obj)
        {
            return obj is UpdateVersion && Equals((UpdateVersion)obj);
        }

        public override int GetHashCode()
        {
            return Major * 397 ^ Minor;
        }

        public static bool operator ==(UpdateVersion left, UpdateVersion right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(UpdateVersion left, UpdateVersion right)
        {
            return !left.Equals(right);
        }

        public static bool operator <(UpdateVersion left, UpdateVersion right)
        {
            return left.CompareTo(right) < 0;
        }

        public static bool operator >(UpdateVersion left, UpdateVersion right)
        {
            return left.CompareTo(right) > 0;
        }

        public static bool operator <=(UpdateVersion left, UpdateVersion right)
        {
            return left.CompareTo(right) <= 0;
        }

        public static bool operator >=(UpdateVersion left, UpdateVersion right)
        {
            return left.CompareTo(right) >= 0;
        }

        /// <summary>"0.2" (asset names, comparisons).</summary>
        public string ToPlainString()
        {
            return Major + "." + Minor;
        }

        /// <summary>"v0.2" (user-visible form).</summary>
        public override string ToString()
        {
            return "v" + ToPlainString();
        }
    }

    /// <summary>One published GitHub release, reduced to what updating needs.</summary>
    public sealed class UpdateReleaseInfo
    {
        public UpdateReleaseInfo(UpdateVersion version, string tag,
            string liteAssetName, string liteAssetUrl,
            string checksumAssetName, string checksumAssetUrl, string htmlUrl)
        {
            Version = version;
            Tag = tag ?? string.Empty;
            LiteAssetName = liteAssetName ?? string.Empty;
            LiteAssetUrl = liteAssetUrl ?? string.Empty;
            ChecksumAssetName = checksumAssetName ?? string.Empty;
            ChecksumAssetUrl = checksumAssetUrl ?? string.Empty;
            HtmlUrl = htmlUrl ?? string.Empty;
        }

        public UpdateVersion Version { get; private set; }
        /// <summary>The release tag exactly as published, e.g. "v0.2".</summary>
        public string Tag { get; private set; }
        /// <summary>e.g. "OMNIX-Setup-0.2-Lite.exe".</summary>
        public string LiteAssetName { get; private set; }
        public string LiteAssetUrl { get; private set; }
        /// <summary>"SHA256SUMS.txt".</summary>
        public string ChecksumAssetName { get; private set; }
        public string ChecksumAssetUrl { get; private set; }
        /// <summary>Release page for humans; may be empty.</summary>
        public string HtmlUrl { get; private set; }
    }

    /// <summary>Result of parsing / checking for an update. Never null.</summary>
    public sealed class UpdateCheckResult
    {
        internal UpdateCheckResult(UpdateStatus status, UpdateVersion? currentVersion,
            UpdateReleaseInfo release, string message)
        {
            Status = status;
            CurrentVersion = currentVersion;
            Release = release;
            Message = message ?? string.Empty;
        }

        public UpdateStatus Status { get; private set; }
        /// <summary>Running version, when the caller supplied one.</summary>
        public UpdateVersion? CurrentVersion { get; private set; }
        /// <summary>
        /// Parsed release. Set on None / NoUpdate / UpdateAvailable, null on
        /// every failure kind.
        /// </summary>
        public UpdateReleaseInfo Release { get; private set; }
        /// <summary>English diagnostic detail; localize by Status instead.</summary>
        public string Message { get; private set; }

        public bool IsUpdateAvailable
        {
            get { return Status == UpdateStatus.UpdateAvailable && Release != null; }
        }
    }

    /// <summary>
    /// Result of downloading an installer. <see cref="InstallerBytes"/> is
    /// non-null only when <see cref="Verified"/> is true; on every failure
    /// (including checksum mismatch) it is null, so unverified bytes can
    /// never reach the disk or be executed by accident.
    /// </summary>
    public sealed class UpdateDownloadResult
    {
        internal UpdateDownloadResult(UpdateStatus status, UpdateReleaseInfo release,
            byte[] installerBytes, string expectedSha256, string actualSha256,
            string message)
        {
            Status = status;
            Release = release;
            InstallerBytes = installerBytes;
            ExpectedSha256 = expectedSha256 ?? string.Empty;
            ActualSha256 = actualSha256 ?? string.Empty;
            Message = message ?? string.Empty;
        }

        /// <summary>None = downloaded and verified; otherwise the failure.</summary>
        public UpdateStatus Status { get; private set; }
        public UpdateReleaseInfo Release { get; private set; }
        /// <summary>Verified installer bytes, or null on any failure.</summary>
        public byte[] InstallerBytes { get; private set; }
        /// <summary>Lowercase hex from SHA256SUMS.txt, when read.</summary>
        public string ExpectedSha256 { get; private set; }
        /// <summary>Lowercase hex computed over the downloaded bytes.</summary>
        public string ActualSha256 { get; private set; }
        public string Message { get; private set; }

        public bool Verified
        {
            get { return Status == UpdateStatus.None && InstallerBytes != null; }
        }
    }

    /// <summary>
    /// One installer-download progress sample. Percent/TotalBytes are
    /// null when the server sent no usable Content-Length (chunked or
    /// compressed responses): the UI must then show bytes-so-far as an
    /// indeterminate download, never invent a percent or freeze at a
    /// bare "Downloading…" with no sign of life.
    /// </summary>
    public struct UpdateDownloadProgress
    {
        public UpdateDownloadProgress(long bytesReceived,
            long? totalBytes, int? percent)
        {
            BytesReceived = bytesReceived;
            TotalBytes = totalBytes;
            Percent = percent;
        }

        public long BytesReceived { get; private set; }
        public long? TotalBytes { get; private set; }
        /// <summary>Whole percent 0-100, or null when indeterminate.</summary>
        public int? Percent { get; private set; }
        public bool IsIndeterminate
        {
            get { return !Percent.HasValue; }
        }
    }

    /// <summary>
    /// "Check for updates" against the public GitHub releases of
    /// ali-shortcuts/omnix. All decision logic is pure and takes injected
    /// fetch/download delegates, so it is fully testable with no network;
    /// the two real-network helpers at the bottom are thin, bounded and
    /// host-allowlisted. Nothing here shows UI, writes files or runs the
    /// installer: the caller saves <see cref="UpdateDownloadResult.InstallerBytes"/>
    /// (only when Verified) and launches it.
    /// </summary>
    public static class UpdateService
    {
        public const string LatestReleaseApiUrl =
            "https://api.github.com/repos/ali-shortcuts/omnix/releases/latest";
        public const string ChecksumAssetName = "SHA256SUMS.txt";

        /// <summary>Lite is ~3 MB; 64 MB is a generous absurdity cap.</summary>
        public const int DefaultMaxInstallerBytes = 64 * 1024 * 1024;
        public const int DefaultMaxChecksumBytes = 64 * 1024;
        public const int DefaultMaxReleaseJsonBytes = 1024 * 1024;

        private const int TimeoutMilliseconds = 15000;
        private const int DownloadReadTimeoutMilliseconds = 30000;
        // Whole-download deadline: ReadWriteTimeout alone only bounds one
        // read, so a slow-drip server (a byte every 29s) could hold the
        // update busy forever. 5 minutes is generous for a ~3 MB Lite.
        private static readonly TimeSpan DownloadDeadline =
            TimeSpan.FromMinutes(5);
        private const int MaxRedirects = 5;
        private const int JsonTotalTimeoutMilliseconds = 60000;
        private const int InstallerTotalTimeoutMilliseconds = 300000;

        private static readonly string[] AllowedHosts =
        {
            "github.com",
            "api.github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com"
        };

        private static bool _tlsConfigured;
        private static readonly object TlsGate = new object();

        // ----------------------------------------------------------------
        // Parsing (pure)
        // ----------------------------------------------------------------

        /// <summary>
        /// Parses the GitHub "latest release" JSON. On success Status is
        /// None and Release is set (compare it with the running version, or
        /// use CheckForUpdate). A body that is not the expected shape is
        /// MalformedResponse; a well-formed release without a usable Lite
        /// installer asset or SHA256SUMS.txt asset is MissingAsset. Asset
        /// URLs must be https on an allowlisted GitHub host, otherwise the
        /// asset counts as missing (never download from somewhere else).
        /// </summary>
        public static UpdateCheckResult ParseLatestReleaseJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return CheckFailure(UpdateStatus.MalformedResponse, null,
                    "Empty release response.");

            JObject root;
            try
            {
                root = JObject.Parse(json);
            }
            catch (Exception ex)
            {
                return CheckFailure(UpdateStatus.MalformedResponse, null,
                    "Release response is not valid JSON: " + ex.Message, ex);
            }

            // "latest" excludes these, but never trust a body that says
            // otherwise: a draft/prerelease must not become an update.
            // Fail closed on shape too: GitHub always sends both as
            // booleans, so a missing/wrong-typed value is malformed.
            if (!IsExplicitFalse(root["draft"]) ||
                !IsExplicitFalse(root["prerelease"]))
                return CheckFailure(UpdateStatus.MalformedResponse, null,
                    "Release is a draft/prerelease or omits that state; refusing it.");
            string tag = StringValue(root["tag_name"]);
            UpdateVersion version;
            if (!UpdateVersion.TryParse(tag, out version))
                return CheckFailure(UpdateStatus.MalformedResponse, null,
                    "Release tag is not a two-number version: " +
                    (string.IsNullOrEmpty(tag) ? "(missing)" : tag));

            // Feature-flag manifest piggyback (optional): a
            // "featureFlags" object in the release payload feeds the
            // kill-switch/canary registry with no extra request.
            // Absent/malformed = fail-open defaults; never blocks
            // the update check itself.
            try
            {
                var flags = root["featureFlags"] as JObject;
                Settings.FeatureFlagGate.SetRemoteManifest(
                    flags != null ? flags.ToString() : null);
            }
            catch { }
            JArray assets = root["assets"] as JArray;
            if (assets == null)
                return CheckFailure(UpdateStatus.MalformedResponse, null,
                    "Release response has no assets list.");

            string exactLiteName =
                "OMNIX-Setup-" + version.ToPlainString() + "-Lite.exe";
            string liteName = null, liteUrl = null;
            string checksumUrl = null;
            bool duplicateLite = false, duplicateChecksum = false;

            foreach (JToken token in assets)
            {
                JObject asset = token as JObject;
                if (asset == null) continue;
                string name = StringValue(asset["name"]);
                string url = StringValue(asset["browser_download_url"]);
                string state = StringValue(asset["state"]);
                // Fail closed: only an asset GitHub reports as fully
                // "uploaded" counts; missing/other states do not.
                if (!string.Equals(state, "uploaded",
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrEmpty(name))
                    continue;
                // Exact asset for THIS tag/version only, at its exact
                // ali-shortcuts/omnix release URL. Any other *-Lite.exe
                // (older version, other repo, other tag) is not this
                // update and must never be installed under its name.
                if (string.Equals(name, exactLiteName,
                        StringComparison.Ordinal))
                {
                    if (!IsReleaseAssetUrl(url, tag.Trim(), exactLiteName))
                        continue;
                    if (liteName != null) duplicateLite = true;
                    liteName = name;
                    liteUrl = url;
                }
                else if (string.Equals(name, ChecksumAssetName,
                             StringComparison.Ordinal))
                {
                    if (!IsReleaseAssetUrl(url, tag.Trim(),
                            ChecksumAssetName))
                        continue;
                    if (checksumUrl != null) duplicateChecksum = true;
                    checksumUrl = url;
                }
            }

            if (duplicateLite || duplicateChecksum)
                return CheckFailure(UpdateStatus.MalformedResponse, null,
                    "Release " + version + " lists its installer or " +
                    "checksum asset more than once; refusing ambiguity.");
            if (liteName == null)
                return CheckFailure(UpdateStatus.MissingAsset, null,
                    "Release " + version + " has no Lite installer asset.");
            if (checksumUrl == null)
                return CheckFailure(UpdateStatus.MissingAsset, null,
                    "Release " + version + " has no " + ChecksumAssetName +
                    " asset; refusing to update without a checksum.");

            string htmlUrl = StringValue(root["html_url"]);
            if (!IsReleasePageUrl(htmlUrl, tag.Trim())) htmlUrl = null;
            var release = new UpdateReleaseInfo(version, tag.Trim(),
                liteName, liteUrl, ChecksumAssetName, checksumUrl,
                htmlUrl);
            return new UpdateCheckResult(UpdateStatus.None, null, release,
                "Parsed release " + version + ".");
        }

        private static string StringValue(JToken token)
        {
            if (token == null || token.Type != JTokenType.String) return null;
            string value = (string)token;
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static bool IsExplicitFalse(JToken token)
        {
            return token != null && token.Type == JTokenType.Boolean &&
                   !(bool)token;
        }

        /// <summary>Exact installer file name for a version.</summary>
        public static string LiteAssetNameFor(UpdateVersion version)
        {
            return "OMNIX-Setup-" + version.ToPlainString() + "-Lite.exe";
        }

        /// <summary>
        /// True only for the exact asset URL of this repo/release:
        /// https://github.com/ali-shortcuts/omnix/releases/download/
        /// {tag}/{assetName}. A GitHub-host URL for another repo, tag or
        /// file (whose checksum file could agree with it) is refused.
        /// </summary>
        public static bool IsReleaseAssetUrl(string url, string tag,
            string assetName)
        {
            if (string.IsNullOrEmpty(tag) ||
                string.IsNullOrEmpty(assetName) ||
                assetName.IndexOf('/') >= 0 ||
                assetName.IndexOf('\\') >= 0)
                return false;
            string expected =
                "https://github.com/ali-shortcuts/omnix/releases/download/" +
                tag + "/" + assetName;
            return string.Equals((url ?? string.Empty).Trim(), expected,
                StringComparison.Ordinal);
        }

        public static bool IsReleasePageUrl(string url, string tag)
        {
            if (string.IsNullOrEmpty(tag)) return false;
            return string.Equals((url ?? string.Empty).Trim(),
                "https://github.com/ali-shortcuts/omnix/releases/tag/" + tag,
                StringComparison.Ordinal);
        }

        /// <summary>
        /// File name the UI may write/launch for this release, or null.
        /// Only the exact expected name: never a path, never another
        /// version's installer (path-traversal / wrong-file guard for
        /// Path.Combine in the caller).
        /// </summary>
        public static string SafeInstallerFileName(UpdateReleaseInfo release)
        {
            if (release == null) return null;
            string exact = LiteAssetNameFor(release.Version);
            return string.Equals(release.LiteAssetName, exact,
                StringComparison.Ordinal) ? exact : null;
        }

        private static UpdateCheckResult CheckFailure(UpdateStatus status,
            UpdateVersion? currentVersion, string message,
            Exception exception = null)
        {
            RecordUpdateFailure("update_check", status, message, exception);
            return new UpdateCheckResult(status, currentVersion, null, message);
        }

        // Every update failure lands in the sendable bug file under
        // category "update" (previously the catch points recorded
        // nothing, so check/download/checksum failures were invisible
        // in omnix-bugs.json). Warning, never fatal: a failed update
        // check must not look like an app crash. Monitor redacts and
        // bounds the message itself; never throws into update flow.
        private static void RecordUpdateFailure(string operation,
            UpdateStatus status, string message, Exception exception)
        {
            try
            {
                BugMonitor.RecordStructured("warning", "update", operation,
                    status.ToString(), message, null, 0, exception,
                    null, null, null, true);
            }
            catch { }
        }

        // ----------------------------------------------------------------
        // Checking (fetch injected; never throws)
        // ----------------------------------------------------------------

        /// <summary>
        /// Fetches <see cref="LatestReleaseApiUrl"/> through
        /// <paramref name="fetchJson"/> (URL in, body out) and compares the
        /// published version with <paramref name="currentVersion"/>. Any
        /// exception from the fetcher becomes NetworkError; this method
        /// never throws.
        /// </summary>
        public static UpdateCheckResult CheckForUpdate(
            UpdateVersion currentVersion, Func<string, string> fetchJson)
        {
            if (fetchJson == null)
                return CheckFailure(UpdateStatus.NetworkError, currentVersion,
                    "No release fetcher was supplied.");

            string json;
            try
            {
                json = fetchJson(LatestReleaseApiUrl);
            }
            catch (Exception ex)
            {
                return CheckFailure(UpdateStatus.NetworkError, currentVersion,
                    "Could not reach GitHub: " + ex.Message, ex);
            }

            UpdateCheckResult parsed = ParseLatestReleaseJson(json);
            if (parsed.Status != UpdateStatus.None || parsed.Release == null)
            {
                return new UpdateCheckResult(parsed.Status, currentVersion,
                    null, parsed.Message);
            }

            bool newer = parsed.Release.Version > currentVersion;
            return new UpdateCheckResult(
                newer ? UpdateStatus.UpdateAvailable : UpdateStatus.NoUpdate,
                currentVersion, parsed.Release,
                newer
                    ? "Update available: " + parsed.Release.Version +
                      " (running " + currentVersion + ")."
                    : "Already on the latest version " + currentVersion + ".");
        }

        /// <summary>
        /// Same as above with the running version as text ("0.2" / "v0.2").
        /// Unparsable text is MalformedResponse (a local versioning bug,
        /// surfaced honestly instead of throwing into the UI).
        /// </summary>
        public static UpdateCheckResult CheckForUpdate(
            string currentVersionText, Func<string, string> fetchJson)
        {
            UpdateVersion current;
            if (!UpdateVersion.TryParse(currentVersionText, out current))
                return CheckFailure(UpdateStatus.MalformedResponse, null,
                    "Running version is not a two-number version: " +
                    (currentVersionText ?? "(null)"));
            return CheckForUpdate(current, fetchJson);
        }

        /// <summary>Real-network check; see the injected overload.</summary>
        public static UpdateCheckResult CheckForUpdate(UpdateVersion currentVersion)
        {
            return CheckForUpdate(currentVersion, CancellationToken.None);
        }

        public static UpdateCheckResult CheckForUpdate(
            UpdateVersion currentVersion, CancellationToken cancellation)
        {
            return CheckForUpdate(currentVersion,
                url => FetchLatestReleaseJson(cancellation));
        }

        // ----------------------------------------------------------------
        // Checksums (pure)
        // ----------------------------------------------------------------

        /// <summary>
        /// Finds the expected SHA-256 (lowercase hex) for
        /// <paramref name="assetName"/> in SHA256SUMS.txt content. Accepts
        /// the standard "hash  name" and "hash *name" forms, tabs, CRLF,
        /// "./" or directory prefixes on the name, and any hex/name case.
        /// Returns null when there is no usable entry, or when matching
        /// entries disagree (ambiguous input must not verify anything).
        /// </summary>
        public static string ParseSha256Sums(string text, string assetName)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                string.IsNullOrWhiteSpace(assetName))
                return null;

            string wanted = assetName.Trim();
            if (wanted.IndexOf('/') >= 0 || wanted.IndexOf('\\') >= 0)
                return null;
            string found = null;

            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim().TrimStart('\uFEFF').Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                int split = IndexOfWhitespace(line);
                if (split <= 0) continue;
                string hash = line.Substring(0, split).Trim();
                string name = line.Substring(split).Trim();
                if (name.StartsWith("*", StringComparison.Ordinal))
                    name = name.Substring(1).Trim();
                if (!IsSha256Hex(hash)) continue;
                // Exact file name (optionally "./name") only: an entry
                // for "dist/OMNIX-Setup-0.2-Lite.exe" or any other path
                // is a different file's entry, not this asset's.
                string entryName = name.StartsWith("./",
                    StringComparison.Ordinal) ? name.Substring(2) : name;
                if (!string.Equals(entryName, wanted,
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                string normalized = hash.ToLowerInvariant();
                if (found != null && found != normalized) return null;
                found = normalized;
            }
            return found;
        }

        private static int IndexOfWhitespace(string line)
        {
            for (int i = 0; i < line.Length; i++)
                if (line[i] == ' ' || line[i] == '\t') return i;
            return -1;
        }

        private static bool IsSha256Hex(string text)
        {
            if (text == null || text.Length != 64) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool hex = (c >= '0' && c <= '9') ||
                           (c >= 'a' && c <= 'f') ||
                           (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        /// <summary>Lowercase hex SHA-256 of <paramref name="data"/>.</summary>
        public static string ComputeSha256Hex(byte[] data)
        {
            if (data == null) throw new ArgumentNullException("data");
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var builder = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    builder.Append(hash[i].ToString("x2"));
                return builder.ToString();
            }
        }

        /// <summary>
        /// True only when <paramref name="data"/> hashes to
        /// <paramref name="expectedHex"/> (any case, surrounding whitespace
        /// tolerated). Null data and malformed expected values are false.
        /// The comparison itself is fixed-time over the 64 hex characters.
        /// </summary>
        public static bool VerifySha256(byte[] data, string expectedHex)
        {
            if (data == null || expectedHex == null) return false;
            string expected = expectedHex.Trim().ToLowerInvariant();
            if (!IsSha256Hex(expected)) return false;
            string actual = ComputeSha256Hex(data);
            int diff = 0;
            for (int i = 0; i < actual.Length; i++)
                diff |= actual[i] ^ expected[i];
            return diff == 0;
        }

        // ----------------------------------------------------------------
        // Download + verify (download injected; never throws)
        // ----------------------------------------------------------------

        public static UpdateDownloadResult DownloadAndVerify(
            UpdateReleaseInfo release, Func<string, byte[]> download)
        {
            return DownloadAndVerify(release, download,
                DefaultMaxInstallerBytes, DefaultMaxChecksumBytes);
        }

        /// <summary>
        /// Downloads SHA256SUMS.txt first, then the Lite installer, and
        /// returns the installer bytes only if the checksum matches.
        /// Missing checksum asset/entry is MissingAsset, a differing hash
        /// is ChecksumMismatch, and transport failures, empty bodies and
        /// bodies over the size caps are DownloadError. In every failure
        /// case InstallerBytes is null. Never throws.
        /// </summary>
        public static UpdateDownloadResult DownloadAndVerify(
            UpdateReleaseInfo release, Func<string, byte[]> download,
            int maxInstallerBytes, int maxChecksumBytes)
        {
            return DownloadAndVerify(release, download,
                maxInstallerBytes, maxChecksumBytes,
                CancellationToken.None);
        }

        /// <summary>
        /// Cancellable form: the token is honoured before the checksum
        /// fetch, between the two fetches (cancelling during SHA256SUMS
        /// never starts the installer transfer) and after the installer
        /// fetch, and a downloader that aborts on the token surfaces as
        /// <see cref="UpdateStatus.Cancelled"/>, never DownloadError.
        /// </summary>
        public static UpdateDownloadResult DownloadAndVerify(
            UpdateReleaseInfo release, Func<string, byte[]> download,
            int maxInstallerBytes, int maxChecksumBytes,
            CancellationToken cancellationToken)
        {
            if (release == null)
                return DownloadFailure(UpdateStatus.MissingAsset, null, null,
                    null, "No release was supplied.");
            if (download == null)
                return DownloadFailure(UpdateStatus.DownloadError, release,
                    null, null, "No downloader was supplied.");
            if (string.IsNullOrEmpty(release.ChecksumAssetUrl) ||
                string.IsNullOrEmpty(release.LiteAssetUrl) ||
                string.IsNullOrEmpty(release.LiteAssetName))
                return DownloadFailure(UpdateStatus.MissingAsset, release,
                    null, null,
                    "Release is missing its installer or checksum asset; " +
                    "refusing to download unverified bytes.");
            // Re-validate identity before ANY download, even for a
            // hand-constructed release: exact Lite name for the version,
            // exact checksum name, both at this tag's repo URLs, tag
            // naming this version. Fail closed, fetch nothing.
            if (SafeInstallerFileName(release) == null ||
                !string.Equals(release.ChecksumAssetName, ChecksumAssetName,
                    StringComparison.Ordinal) ||
                !(string.Equals(release.Tag, release.Version.ToString(),
                      StringComparison.Ordinal) ||
                  string.Equals(release.Tag,
                      "V" + release.Version.ToPlainString(),
                      StringComparison.Ordinal) ||
                  string.Equals(release.Tag,
                      release.Version.ToPlainString(),
                      StringComparison.Ordinal)) ||
                !IsReleaseAssetUrl(release.LiteAssetUrl, release.Tag,
                    release.LiteAssetName) ||
                !IsReleaseAssetUrl(release.ChecksumAssetUrl, release.Tag,
                    ChecksumAssetName))
                return DownloadFailure(UpdateStatus.MissingAsset, release,
                    null, null,
                    "Release identity does not match its version/tag/" +
                    "repo asset URLs; refusing to download.");
            if (maxInstallerBytes <= 0 || maxChecksumBytes <= 0)
                return DownloadFailure(UpdateStatus.DownloadError, release,
                    null, null, "Invalid download size limits.");

            if (cancellationToken.IsCancellationRequested)
                return DownloadCancelled(release, null);
            byte[] sumsBytes;
            try
            {
                sumsBytes = download(release.ChecksumAssetUrl);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return DownloadCancelled(release, null);
            }
            catch (Exception ex)
            {
                return DownloadFailure(UpdateStatus.DownloadError, release,
                    null, null, "Could not download " + ChecksumAssetName +
                    ": " + ex.Message, ex);
            }
            if (sumsBytes == null || sumsBytes.Length == 0)
                return DownloadFailure(UpdateStatus.DownloadError, release,
                    null, null, ChecksumAssetName + " download was empty.");
            if (sumsBytes.Length > maxChecksumBytes)
                return DownloadFailure(UpdateStatus.DownloadError, release,
                    null, null, ChecksumAssetName + " is implausibly large (" +
                    sumsBytes.Length + " bytes).");

            string expected = ParseSha256Sums(
                Encoding.UTF8.GetString(sumsBytes), release.LiteAssetName);
            if (expected == null)
                return DownloadFailure(UpdateStatus.MissingAsset, release,
                    null, null, ChecksumAssetName + " has no entry for " +
                    release.LiteAssetName + "; refusing to download " +
                    "unverified bytes.");

            if (cancellationToken.IsCancellationRequested)
                return DownloadCancelled(release, expected);
            byte[] installer;
            try
            {
                installer = download(release.LiteAssetUrl);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return DownloadCancelled(release, expected);
            }
            catch (Exception ex)
            {
                return DownloadFailure(UpdateStatus.DownloadError, release,
                    expected, null, "Could not download " +
                    release.LiteAssetName + ": " + ex.Message, ex);
            }
            if (installer == null || installer.Length == 0)
                return DownloadFailure(UpdateStatus.DownloadError, release,
                    expected, null,
                    release.LiteAssetName + " download was empty.");
            if (installer.Length > maxInstallerBytes)
                return DownloadFailure(UpdateStatus.DownloadError, release,
                    expected, null, release.LiteAssetName +
                    " is implausibly large (" + installer.Length +
                    " bytes, cap " + maxInstallerBytes + ").");

            if (cancellationToken.IsCancellationRequested)
                return DownloadCancelled(release, expected);
            string actual = ComputeSha256Hex(installer);
            if (!VerifySha256(installer, expected))
                return DownloadFailure(UpdateStatus.ChecksumMismatch, release,
                    expected, actual,
                    "Checksum mismatch for " + release.LiteAssetName +
                    "; the downloaded file was discarded.");

            return new UpdateDownloadResult(UpdateStatus.None, release,
                installer, expected, actual,
                "Downloaded and verified " + release.LiteAssetName +
                " (" + release.Version + ").");
        }

        /// <summary>Real-network download + verify with default caps.</summary>
        public static UpdateDownloadResult DownloadAndVerify(
            UpdateReleaseInfo release)
        {
            return DownloadAndVerify(release, CancellationToken.None,
                (Action<UpdateDownloadProgress>)null);
        }

        /// <summary>
        /// Real-network cancellable download + verify. Cancelling aborts
        /// the in-flight HTTP request (not just the launch afterwards),
        /// so bandwidth, the busy flag and the cross-pane update mutex
        /// are released promptly. <paramref name="installerProgress"/>
        /// receives whole percents (0-100) of the installer body when
        /// the server reports a length; it runs on the download thread.
        /// </summary>
        public static UpdateDownloadResult DownloadAndVerify(
            UpdateReleaseInfo release, CancellationToken cancellationToken)
        {
            return DownloadAndVerify(release, cancellationToken,
                (Action<UpdateDownloadProgress>)null);
        }

        public static UpdateDownloadResult DownloadAndVerify(
            UpdateReleaseInfo release,
            CancellationToken cancellationToken,
            Action<int> installerProgress)
        {
            return DownloadAndVerify(release, cancellationToken,
                installerProgress == null
                    ? (Action<UpdateDownloadProgress>)null
                    : progress =>
                    {
                        if (progress.Percent.HasValue)
                            installerProgress(progress.Percent.Value);
                    });
        }

        /// <summary>
        /// Same, with full progress samples: indeterminate
        /// (bytes-so-far, no percent) when the server reports no
        /// Content-Length, so the banner still moves.
        /// </summary>
        public static UpdateDownloadResult DownloadAndVerify(
            UpdateReleaseInfo release,
            CancellationToken cancellationToken,
            Action<UpdateDownloadProgress> installerProgress)
        {
            return DownloadAndVerify(release,
                url => DownloadBytes(url,
                    url == (release == null ? null : release.ChecksumAssetUrl)
                        ? DefaultMaxChecksumBytes
                        : DefaultMaxInstallerBytes,
                    cancellationToken,
                    url == (release == null ? null : release.ChecksumAssetUrl)
                        ? null : installerProgress),
                DefaultMaxInstallerBytes, DefaultMaxChecksumBytes,
                cancellationToken);
        }

        /// <summary>
        /// Builds one progress sample. A missing/non-positive
        /// Content-Length (HttpWebResponse reports -1) is
        /// indeterminate; a length smaller than the bytes already read
        /// (lying/truncated header) clamps to 100, never over.
        /// </summary>
        public static UpdateDownloadProgress CreateProgress(
            long bytesReceived, long contentLength)
        {
            long bytes = bytesReceived < 0 ? 0 : bytesReceived;
            if (contentLength <= 0)
                return new UpdateDownloadProgress(bytes, null, null);
            int percent = (int)Math.Min(100,
                bytes * 100 / contentLength);
            return new UpdateDownloadProgress(bytes, contentLength,
                percent);
        }

        // User cancellation is not a failure: no failure record here
        // (the UI records the cancel itself), bytes always discarded.
        private static UpdateDownloadResult DownloadCancelled(
            UpdateReleaseInfo release, string expected)
        {
            return new UpdateDownloadResult(UpdateStatus.Cancelled,
                release, null, expected, null,
                "Update download cancelled by the user; the transfer " +
                "was aborted and nothing was run.");
        }

        private static UpdateDownloadResult DownloadFailure(UpdateStatus status,
            UpdateReleaseInfo release, string expected, string actual,
            string message, Exception exception = null)
        {
            RecordUpdateFailure("update_download", status, message, exception);
            return new UpdateDownloadResult(status, release, null,
                expected, actual, message);
        }

        // ----------------------------------------------------------------
        // Real network (thin; the logic above is what tests cover)
        // ----------------------------------------------------------------

        /// <summary>
        /// True only for an absolute https URL on an allowlisted GitHub
        /// host, with no user-info and no non-standard port.
        /// </summary>
        public static bool IsAllowedDownloadUrl(string url)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) ||
                !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps,
                    StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            if (!uri.IsDefaultPort) return false;
            for (int i = 0; i < AllowedHosts.Length; i++)
                if (string.Equals(uri.Host, AllowedHosts[i],
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>
        /// GETs the latest-release JSON from GitHub (bounded to 1 MB).
        /// Throws on transport failure / disallowed redirect target /
        /// oversize body; CheckForUpdate turns that into NetworkError.
        /// </summary>
        public static string FetchLatestReleaseJson()
        {
            return FetchLatestReleaseJson(CancellationToken.None);
        }

        public static string FetchLatestReleaseJson(
            CancellationToken cancellation)
        {
            byte[] bytes = DownloadBytesCore(LatestReleaseApiUrl,
                DefaultMaxReleaseJsonBytes, "application/vnd.github+json",
                cancellation, JsonTotalTimeoutMilliseconds, null);
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>
        /// Resolves one redirect hop: the absolute target only when it is
        /// itself an allowlisted https GitHub URL, else null. Every hop is
        /// validated (auto-redirect would silently traverse intermediate
        /// hosts and only the final URI could be checked).
        /// </summary>
        public static string ResolveRedirectUrl(string currentUrl,
            string location)
        {
            Uri current, target;
            if (string.IsNullOrWhiteSpace(location) ||
                !Uri.TryCreate(currentUrl, UriKind.Absolute, out current) ||
                !Uri.TryCreate(current, location.Trim(), out target))
                return null;
            return IsAllowedDownloadUrl(target.AbsoluteUri)
                ? target.AbsoluteUri : null;
        }

        /// <summary>True when the whole-download deadline has passed.</summary>
        public static bool IsDownloadDeadlineExceeded(DateTime startUtc,
            DateTime nowUtc, TimeSpan limit)
        {
            return limit > TimeSpan.Zero && nowUtc - startUtc > limit;
        }

        /// <summary>
        /// Bounded GET of an allowlisted https URL. Redirects are followed
        /// manually (GitHub asset URLs redirect to the release-assets
        /// host) with every hop re-validated against the allowlist, a
        /// whole-download deadline bounds slow-drip servers, and the
        /// checksum check in DownloadAndVerify is the final guard over
        /// whatever bytes arrive. Throws on any failure.
        /// </summary>
        public static bool IsRedirectStatus(int statusCode)
        {
            return statusCode == 301 || statusCode == 302 ||
                   statusCode == 303 || statusCode == 307 ||
                   statusCode == 308;
        }

        public static bool TryResolveRedirect(string currentUrl,
            string location, out string nextUrl)
        {
            nextUrl = ResolveRedirectUrl(currentUrl, location);
            return nextUrl != null;
        }

        public static byte[] DownloadBytes(string url, int maxBytes)
        {
            return DownloadBytes(url, maxBytes, CancellationToken.None,
                (Action<UpdateDownloadProgress>)null);
        }

        public static byte[] DownloadBytes(string url, int maxBytes,
            CancellationToken cancellation)
        {
            return DownloadBytes(url, maxBytes, cancellation,
                (Action<UpdateDownloadProgress>)null);
        }

        /// <summary>
        /// Cancellable bounded GET: cancelling aborts the live request
        /// and any in-progress body read, surfacing as
        /// <see cref="OperationCanceledException"/>. Progress reports
        /// whole percents when Content-Length is known.
        /// </summary>
        public static byte[] DownloadBytes(string url, int maxBytes,
            CancellationToken cancellationToken, Action<int> progress)
        {
            return DownloadBytes(url, maxBytes, cancellationToken,
                progress == null
                    ? (Action<UpdateDownloadProgress>)null
                    : sample =>
                    {
                        if (sample.Percent.HasValue)
                            progress(sample.Percent.Value);
                    });
        }

        /// <summary>
        /// Same, with full progress samples (indeterminate
        /// bytes-so-far when Content-Length is missing).
        /// </summary>
        public static byte[] DownloadBytes(string url, int maxBytes,
            CancellationToken cancellationToken,
            Action<UpdateDownloadProgress> progress)
        {
            return DownloadBytesCore(url, maxBytes, "*/*",
                cancellationToken, InstallerTotalTimeoutMilliseconds,
                progress);
        }

        private static byte[] DownloadBytesCore(string url, int maxBytes,
            string accept, CancellationToken cancellationToken,
            int totalTimeoutMilliseconds,
            Action<UpdateDownloadProgress> progress)
        {
            if (maxBytes <= 0)
                throw new ArgumentOutOfRangeException("maxBytes");
            if (!IsAllowedDownloadUrl(url))
                throw new InvalidOperationException(
                    "Refusing to download from a non-GitHub URL: " + url);

            EnsureTls();
            DateTime startedUtc = DateTime.UtcNow;
            TimeSpan totalBudget = TimeSpan.FromMilliseconds(
                totalTimeoutMilliseconds);
            string current = url.Trim();
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsDownloadDeadlineExceeded(startedUtc, DateTime.UtcNow,
                        totalBudget))
                    throw new TimeoutException(
                        "Download exceeded the " +
                        (int)totalBudget.TotalMinutes +
                        "-minute deadline: " + url);
                var request = (HttpWebRequest)WebRequest.Create(current);
                request.Method = "GET";
                request.UserAgent = "OMNIX";
                request.Accept = accept;
                request.Timeout = TimeoutMilliseconds;
                request.ReadWriteTimeout = DownloadReadTimeoutMilliseconds;
                request.AllowAutoRedirect = false;

                // Abort() is the only way to stop a blocking
                // GetResponse()/Read() on .NET Framework: without this
                // registration a "cancelled" download kept transferring
                // (and held the update mutex) until it finished.
                using (cancellationToken.Register(() =>
                {
                    try { request.Abort(); } catch { }
                }))
                using (var response = GetResponseOrCancelled(request,
                    cancellationToken))
                {
                    int code = (int)response.StatusCode;
                    if (code == 301 || code == 302 || code == 303 ||
                        code == 307 || code == 308)
                    {
                        string next = ResolveRedirectUrl(current,
                            response.Headers["Location"]);
                        if (next == null)
                            throw new InvalidOperationException(
                                "Download redirected to a non-GitHub host: " +
                                url);
                        if (hop == MaxRedirects)
                            throw new InvalidOperationException(
                                "Too many redirects downloading: " + url);
                        current = next;
                        continue;
                    }
                    if (response.StatusCode != HttpStatusCode.OK)
                        throw new InvalidOperationException(
                            "GitHub answered HTTP " + code + " for " + url);
                    if (response.ResponseUri == null ||
                        !IsAllowedDownloadUrl(response.ResponseUri.AbsoluteUri))
                        throw new InvalidOperationException(
                            "Download ended on a non-GitHub host: " +
                            (response.ResponseUri == null
                                ? "(unknown)"
                                : response.ResponseUri.Host));
                    if (response.ContentLength > maxBytes)
                        throw new InvalidOperationException(
                            "Download is implausibly large (" +
                            response.ContentLength + " bytes, cap " +
                            maxBytes + "): " + url);

                    using (Stream stream = response.GetResponseStream())
                    using (var buffer = new MemoryStream())
                    {
                        var chunk = new byte[81920];
                        int read;
                        long lastReportedBytes = -1;
                        int lastPercent = -1;
                        // First sample before any body byte: an
                        // indeterminate banner shows "0.0 MB so far"
                        // at once instead of looking frozen while the
                        // server prepares a chunked response.
                        ReportProgress(progress,
                            CreateProgress(0, response.ContentLength),
                            ref lastReportedBytes, ref lastPercent,
                            force: true);
                        while ((read = ReadOrCancelled(stream, chunk,
                                   cancellationToken)) > 0)
                        {
                            cancellationToken
                                .ThrowIfCancellationRequested();
                            if (IsDownloadDeadlineExceeded(startedUtc,
                                    DateTime.UtcNow, totalBudget))
                                throw new TimeoutException(
                                    "Download exceeded the " +
                                    (int)totalBudget.TotalMinutes +
                                    "-minute deadline: " + url);
                            if (buffer.Length + read > maxBytes)
                                throw new InvalidOperationException(
                                    "Download exceeded the " + maxBytes +
                                    "-byte cap: " + url);
                            buffer.Write(chunk, 0, read);
                            // Determinate: percent changes only.
                            // Indeterminate (no Content-Length):
                            // bytes-so-far, throttled to 64 KB steps
                            // so the banner visibly moves without a
                            // dispatcher flood.
                            ReportProgress(progress,
                                CreateProgress(buffer.Length,
                                    response.ContentLength),
                                ref lastReportedBytes, ref lastPercent,
                                force: false);
                        }
                        return buffer.ToArray();
                    }
                }
            }
            throw new InvalidOperationException(
                "Too many redirects downloading: " + url);
        }

        private static void ReportProgress(
            Action<UpdateDownloadProgress> progress,
            UpdateDownloadProgress sample,
            ref long lastReportedBytes, ref int lastPercent, bool force)
        {
            if (progress == null) return;
            bool due = force ||
                (sample.Percent.HasValue
                    ? sample.Percent.Value != lastPercent
                    : sample.BytesReceived - lastReportedBytes >= 65536);
            if (!due) return;
            lastReportedBytes = sample.BytesReceived;
            if (sample.Percent.HasValue)
                lastPercent = sample.Percent.Value;
            try { progress(sample); }
            catch { /* UI sink never breaks the transfer */ }
        }

        private static HttpWebResponse GetResponseOrCancelled(
            HttpWebRequest request, CancellationToken cancellationToken)
        {
            try { return (HttpWebResponse)request.GetResponse(); }
            catch (WebException) when (
                cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }

        private static int ReadOrCancelled(Stream stream, byte[] chunk,
            CancellationToken cancellationToken)
        {
            try { return stream.Read(chunk, 0, chunk.Length); }
            catch (Exception ex) when (
                cancellationToken.IsCancellationRequested &&
                (ex is IOException || ex is WebException ||
                 ex is ObjectDisposedException))
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }

        private static void EnsureTls()
        {
            if (_tlsConfigured) return;
            lock (TlsGate)
            {
                if (_tlsConfigured) return;
                try
                {
                    // Same policy as AiGateway's EnsureTls: strip legacy
                    // protocols, require TLS 1.2, preserve anything newer
                    // the host already enabled. Certificate validation
                    // stays the platform default.
                    const int legacy = 48 | 192 | 768; // Ssl3 | Tls | Tls11
                    int current = (int)ServicePointManager.SecurityProtocol;
                    ServicePointManager.SecurityProtocol =
                        (SecurityProtocolType)((current & ~legacy) |
                            (int)SecurityProtocolType.Tls12);
                }
                catch (Exception ex)
                {
                    // Newer runtimes manage TLS themselves; the request
                    // below still negotiates TLS 1.2+ by default there.
                    RecordUpdateFailure("update_tls", UpdateStatus.NetworkError,
                        "TLS pinning skipped: " + ex.Message, ex);
                }
                _tlsConfigured = true;
            }
        }
    }
}
