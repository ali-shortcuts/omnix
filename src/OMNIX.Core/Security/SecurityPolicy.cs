using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Security
{
    /// <summary>Where a user-configured custom-provider endpoint lives.</summary>
    public enum EndpointClass
    {
        Loopback,   // this PC only (localhost / 127.0.0.0/8 / ::1)
        PrivateLan, // user LAN (RFC1918, CGNAT/Tailscale, ULA, *.local, intranet name)
        Public      // everything else: HTTPS only, cloud privacy rules
    }

    public enum EndpointError
    {
        None,
        Empty,
        InvalidUrl,       // not an absolute http(s) URL, or malformed host
        EmbeddedSecret,   // userinfo / query / fragment could carry a credential
        MetadataBlocked,  // cloud instance-metadata / link-local target
        HttpsRequired     // clear-text HTTP to a public host
    }

    /// <summary>
    /// Pure security policy for the three places untrusted-ish strings become
    /// network or file access: custom-provider endpoint URLs, model-supplied
    /// picture paths, and user-picked export paths. No IO, no DNS, no COM, so
    /// every rule is unit-tested directly (tests/OMNIX.DatabaseTests).
    ///
    /// SSRF decision (documented in docs/SECURITY.md): the endpoint is typed
    /// by the user in Settings, so loopback and private-LAN servers
    /// (Ollama / LM Studio / a LAN box) are an explicit user intent and keep
    /// working over HTTP. What is never a legitimate AI endpoint is a cloud
    /// instance-metadata service, so metadata hostnames and link-local /
    /// metadata IP literals (including integer/hex/octal encodings and
    /// IPv4-mapped IPv6) are blocked for every scheme. Public hosts must use
    /// HTTPS. Redirects are disabled globally (HttpClientFactory), so an
    /// allowed endpoint cannot bounce OMNIX (with its Authorization header)
    /// to a blocked one. A public hostname that DNS-resolves to a private or
    /// metadata address is NOT blocked: OMNIX does no DNS pre-resolution
    /// (it would be racy/TOCTOU and break offline LAN names); the user typed
    /// that hostname themselves and the response is treated as untrusted
    /// model output, never as instructions or code.
    /// </summary>
    public static class EndpointPolicy
    {
        public const int MaxUrlChars = 2048;

        private static readonly string[] MetadataNames =
        {
            "metadata.google.internal", "metadata.goog", "metadata",
            "instance-data", "instance-data-compute"
        };

        public static bool TryValidateCustomEndpoint(string raw, out Uri uri,
            out EndpointClass endpointClass, out EndpointError error)
        {
            uri = null;
            endpointClass = EndpointClass.Public;
            error = EndpointError.None;
            if (string.IsNullOrWhiteSpace(raw)) { error = EndpointError.Empty; return false; }
            string value = raw.Trim();
            if (value.Length > MaxUrlChars || HasControlOrSpace(value) ||
                !Uri.TryCreate(value, UriKind.Absolute, out uri) ||
                !(string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) ||
                string.IsNullOrEmpty(uri.Host))
            {
                uri = null;
                error = EndpointError.InvalidUrl;
                return false;
            }
            if (!string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) ||
                !string.IsNullOrEmpty(uri.Fragment))
            {
                error = EndpointError.EmbeddedSecret;
                return false;
            }
            if (IsMetadataHost(uri.Host))
            {
                error = EndpointError.MetadataBlocked;
                return false;
            }
            endpointClass = Classify(uri.Host);
            if (endpointClass == EndpointClass.Public &&
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = EndpointError.HttpsRequired;
                return false;
            }
            return true;
        }

        public static EndpointClass Classify(string host)
        {
            string h = NormalizeHost(host);
            if (h == "localhost" || h.EndsWith(".localhost", StringComparison.Ordinal))
                return EndpointClass.Loopback;
            IPAddress ip;
            if (TryParseIpLiteral(h, out ip))
            {
                byte[] b = IPv4Bytes(ip);
                if (b != null)
                {
                    if (b[0] == 127) return EndpointClass.Loopback;
                    if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                        (b[0] == 192 && b[1] == 168) ||
                        (b[0] == 100 && b[1] >= 64 && b[1] <= 127)) // CGNAT incl. Tailscale
                        return EndpointClass.PrivateLan;
                    return EndpointClass.Public;
                }
                if (IPAddress.IPv6Loopback.Equals(ip)) return EndpointClass.Loopback;
                byte[] b6 = ip.GetAddressBytes();
                if ((b6[0] & 0xfe) == 0xfc) return EndpointClass.PrivateLan; // fc00::/7 ULA
                return EndpointClass.Public;
            }
            // mDNS / intranet single-label names only resolve on the LAN.
            if (h.EndsWith(".local", StringComparison.Ordinal) || h.IndexOf('.') < 0)
                return EndpointClass.PrivateLan;
            return EndpointClass.Public;
        }

        /// <summary>True for cloud metadata names/IPs and link-local targets, any encoding.</summary>
        public static bool IsMetadataHost(string host)
        {
            string h = NormalizeHost(host);
            if (h.Length == 0) return true;
            foreach (string name in MetadataNames)
                if (h == name || h.EndsWith("." + name, StringComparison.Ordinal)) return true;
            IPAddress ip;
            if (!TryParseIpLiteral(h, out ip)) return false;
            byte[] b = IPv4Bytes(ip);
            if (b != null)
            {
                if (b[0] == 169 && b[1] == 254) return true;        // link-local + AWS/GCP/Azure IMDS
                if (b[0] == 100 && b[1] == 100 && b[2] == 100 && b[3] == 200) return true; // Alibaba
                if (b[0] == 0) return true;                          // 0.0.0.0/8 "this host"
                return false;
            }
            if (ip.Equals(IPAddress.IPv6Any)) return true;
            byte[] b6 = ip.GetAddressBytes();
            // Transition mechanisms embedding an IPv4 target: NAT64
            // 64:ff9b::/96, 6to4 2002::/16, Teredo 2001:0000::/32
            // (server IPv4 in bytes 4-7). The embedded address gets the
            // same metadata/link-local verdict as a plain IPv4 literal.
            byte[] embedded = null;
            if (b6[0] == 0x00 && b6[1] == 0x64 && b6[2] == 0xff && b6[3] == 0x9b &&
                b6[4] == 0 && b6[5] == 0 && b6[6] == 0 && b6[7] == 0 &&
                b6[8] == 0 && b6[9] == 0 && b6[10] == 0 && b6[11] == 0)
                embedded = new[] { b6[12], b6[13], b6[14], b6[15] };
            else if (b6[0] == 0x20 && b6[1] == 0x02)
                embedded = new[] { b6[2], b6[3], b6[4], b6[5] };
            else if (b6[0] == 0x20 && b6[1] == 0x01 && b6[2] == 0 && b6[3] == 0)
                embedded = new[] { b6[4], b6[5], b6[6], b6[7] };
            if (embedded != null &&
                ((embedded[0] == 169 && embedded[1] == 254) || embedded[0] == 0 ||
                 (embedded[0] == 100 && embedded[1] == 100 && embedded[2] == 100 && embedded[3] == 200)))
                return true;
            if (b6[0] == 0xfe && (b6[1] & 0xc0) == 0x80) return true; // fe80::/10 link-local
            // fd00:ec2::254 (AWS IMDS over IPv6)
            bool ec2 = b6[0] == 0xfd && b6[1] == 0x00 && b6[2] == 0x0e && b6[3] == 0xc2 &&
                       b6[14] == 0x02 && b6[15] == 0x54; // ::254 == last group 0x0254
            if (ec2)
            {
                for (int i = 4; i < 14; i++) if (b6[i] != 0) { ec2 = false; break; }
                if (ec2) return true;
            }
            return false;
        }

        private static string NormalizeHost(string host)
        {
            string h = (host ?? "").Trim().Trim('[', ']').ToLowerInvariant();
            while (h.EndsWith(".", StringComparison.Ordinal)) h = h.Substring(0, h.Length - 1);
            return h;
        }

        /// <summary>
        /// Parses dotted IPv4/IPv6 plus the integer/hex/octal IPv4 spellings
        /// browsers and Winsock accept (2852039166, 0xa9fea9fe, 0251.0376.0251.0376),
        /// which Uri may leave as a "hostname".
        /// </summary>
        internal static bool TryParseIpLiteral(string host, out IPAddress ip)
        {
            ip = null;
            if (IPAddress.TryParse(host, out ip)) return true;
            string[] parts = host.Split('.');
            if (parts.Length > 4) return false;
            var values = new long[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!TryParseNumericPart(parts[i], out values[i])) return false;
            }
            // inet_aton semantics: last part fills the remaining bytes.
            long lastMax = 1L << (8 * (5 - parts.Length));
            for (int i = 0; i < parts.Length - 1; i++)
                if (values[i] > 255) return false;
            if (values[parts.Length - 1] >= lastMax) return false;
            var bytes = new byte[4];
            for (int i = 0; i < parts.Length - 1; i++) bytes[i] = (byte)values[i];
            long last = values[parts.Length - 1];
            for (int i = 3; i >= parts.Length - 1; i--) { bytes[i] = (byte)(last & 0xff); last >>= 8; }
            ip = new IPAddress(bytes);
            return true;
        }

        private static bool TryParseNumericPart(string part, out long value)
        {
            value = 0;
            if (string.IsNullOrEmpty(part) || part.Length > 11) return false;
            int radix = 10;
            string digits = part;
            if (part.Length > 2 && part[0] == '0' && (part[1] == 'x' || part[1] == 'X'))
            { radix = 16; digits = part.Substring(2); }
            else if (part.Length > 1 && part[0] == '0') radix = 8;
            if (digits.Length == 0) return false;
            foreach (char c in digits)
            {
                int d = c >= '0' && c <= '9' ? c - '0'
                    : c >= 'a' && c <= 'f' ? c - 'a' + 10
                    : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                if (d < 0 || d >= radix) return false;
                value = value * radix + d;
                if (value > 0xffffffffL) return false;
            }
            return true;
        }

        private static byte[] IPv4Bytes(IPAddress ip)
        {
            if (ip.AddressFamily == AddressFamily.InterNetwork) return ip.GetAddressBytes();
            if (ip.IsIPv4MappedToIPv6) return ip.MapToIPv4().GetAddressBytes();
            return null;
        }

        private static bool HasControlOrSpace(string value)
        {
            foreach (char c in value) if (c <= ' ' || c == 0x7f) return true;
            return false;
        }
    }

    /// <summary>
    /// Path rules. Model-supplied paths (picture insertion) are the strict
    /// case: absolute local drive paths only — no UNC, device, extended-length,
    /// ADS, traversal segments, reserved device names or trailing dot/space
    /// tricks. User-picked export paths (SaveFileDialog) are explicit user
    /// intent, so UNC shares are allowed, but device/ADS/reserved-name shapes
    /// a dialog would never produce are still refused.
    /// </summary>
    public static class PathPolicy
    {
        public const int MaxPathChars = 1024;

        private static readonly HashSet<string> ReservedNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "CON", "PRN", "AUX", "NUL",
              "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
              "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        /// <summary>Structural check for a model-supplied local file path. Returns error or null.</summary>
        public static string ValidateModelLocalPath(string path)
        {
            string p = (path ?? "").Trim();
            if (p.Length == 0) return "path is required.";
            if (p.Length > MaxPathChars) return "path is too long.";
            if (p.IndexOf("://", StringComparison.Ordinal) >= 0)
                return "path must be a local file path, not a URL.";
            if (p.StartsWith("\\\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal))
                return "Network (UNC) and device paths are not allowed; use a local file.";
            bool driveRooted = p.Length >= 3 && IsDriveLetter(p[0]) && p[1] == ':' &&
                               (p[2] == '\\' || p[2] == '/');
            if (!driveRooted)
                return "path must be an absolute local path (for example C:\\Pictures\\chart.png).";
            return ValidateSegments(p, 2);
        }

        /// <summary>
        /// Structural check for a destination the user picked in a save dialog.
        /// UNC is allowed (explicit intent); device/extended prefixes, ADS,
        /// traversal segments, reserved names and a wrong extension are not.
        /// Returns error or null.
        /// </summary>
        public static string ValidateUserPickedExportPath(string path, string requiredExtension)
        {
            string p = (path ?? "").Trim();
            if (p.Length == 0) return "destination is required.";
            if (p.Length > MaxPathChars) return "destination path is too long.";
            string lower = p.ToLowerInvariant();
            if (lower.StartsWith("\\\\.\\", StringComparison.Ordinal) ||
                lower.StartsWith("\\\\?\\", StringComparison.Ordinal) ||
                lower.StartsWith("//./", StringComparison.Ordinal) ||
                lower.StartsWith("//?/", StringComparison.Ordinal))
                return "device paths are not valid export destinations.";
            bool unc = p.StartsWith("\\\\", StringComparison.Ordinal) ||
                       p.StartsWith("//", StringComparison.Ordinal);
            bool driveRooted = p.Length >= 3 && IsDriveLetter(p[0]) && p[1] == ':' &&
                               (p[2] == '\\' || p[2] == '/');
            if (!unc && !driveRooted)
                return "destination must be an absolute path.";
            if (unc)
            {
                // \\server\share\file — need at least server + share + file.
                string[] parts = p.Substring(2).Split('\\', '/');
                int nonEmpty = 0;
                foreach (string part in parts) if (part.Length > 0) nonEmpty++;
                if (nonEmpty < 3) return "destination must name a file on the share.";
                string err = ValidateSegments(p, 0);
                if (err != null) return err;
            }
            else
            {
                string err = ValidateSegments(p, 2);
                if (err != null) return err;
            }
            if (!string.IsNullOrEmpty(requiredExtension) &&
                !p.EndsWith(requiredExtension, StringComparison.OrdinalIgnoreCase))
                return "destination must end with " + requiredExtension + ".";
            return null;
        }

        /// <summary>
        /// True when candidate resolves inside directory (both made absolute,
        /// separators normalized, case-insensitive like Windows). Used wherever
        /// a name is joined under a restricted root.
        /// </summary>
        public static bool IsWithinDirectory(string directory, string candidate)
        {
            if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(candidate))
                return false;
            string dir = NormalizeForCompare(directory);
            string cand = NormalizeForCompare(candidate);
            if (dir.Length == 0 || cand.Length <= dir.Length) return false;
            return cand.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeForCompare(string path)
        {
            string p = path.Trim().Replace('/', '\\');
            var segments = new List<string>();
            foreach (string segment in p.Split('\\'))
            {
                if (segment.Length == 0 || segment == ".") continue;
                if (segment == "..")
                {
                    if (segments.Count > 1) segments.RemoveAt(segments.Count - 1);
                    continue;
                }
                segments.Add(segment);
            }
            return string.Join("\\", segments.ToArray());
        }

        private static bool IsDriveLetter(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        private static string ValidateSegments(string p, int colonAllowedUpTo)
        {
            foreach (char c in p)
            {
                if (c < 0x20 || c == 0x7f || c == '<' || c == '>' || c == '"' ||
                    c == '|' || c == '?' || c == '*')
                    return "path contains characters Windows does not allow in file names.";
            }
            // A colon past the drive letter is an NTFS alternate data stream.
            if (p.IndexOf(':', colonAllowedUpTo) >= 0)
                return "path must be a plain file path (no alternate data streams).";
            foreach (string segment in p.Split('\\', '/'))
            {
                if (segment.Length == 0) continue;
                if (segment == ".." || segment == ".")
                    return "path must not contain '.' or '..' segments; use the full path.";
                if (segment.EndsWith(".", StringComparison.Ordinal) ||
                    segment.EndsWith(" ", StringComparison.Ordinal))
                    return "path segments must not end with a dot or space.";
                string stem = segment;
                int dot = stem.IndexOf('.');
                if (dot > 0) stem = stem.Substring(0, dot);
                stem = stem.TrimEnd(' ', '.');
                if (ReservedNames.Contains(stem))
                    return "path uses a reserved Windows device name.";
            }
            return null;
        }
    }

    /// <summary>
    /// Legacy plaintext API-key migration. Current builds store keys only as
    /// DPAPI(CurrentUser) blobs under "protectedKeys"; if a settings file from
    /// any older/hand-edited shape carries plaintext key fields, they are
    /// lifted into the protected store and the file is re-saved without them,
    /// so plaintext never lingers on disk. Pure JSON logic; SettingsManager
    /// owns the DPAPI side.
    /// </summary>
    public static class LegacyKeyMigration
    {
        private static readonly string[] KeyMapFields =
            { "apiKeys", "plainKeys", "plaintextKeys", "keys" };
        private static readonly string[] SingleKeyFields =
            { "apiKey", "api_key", "key" };

        /// <summary>
        /// Returns providerId -> plaintext key found in legacy fields, and sets
        /// foundPlaintextField when any legacy field exists at all (even empty),
        /// meaning the caller must re-save to purge it.
        /// </summary>
        public static Dictionary<string, string> ExtractPlaintextKeys(JObject root,
            out bool foundPlaintextField)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foundPlaintextField = false;
            if (root == null) return result;
            ScanContainer(root, result, ref foundPlaintextField);
            // A bare apiKey at the root/settings level is plaintext too:
            // flag it for purge even when its provider is unknown, and
            // attribute it to the selected provider when one is named.
            ScanBareKey(root, result, ref foundPlaintextField);
            JObject settings = ChildObject(root, "settings");
            if (settings != null)
            {
                ScanBareKey(settings, result, ref foundPlaintextField);
                ScanContainer(settings, result, ref foundPlaintextField);
                // A bare key inside a custom-endpoint config belongs to that provider.
                ScanEndpoint(ChildObject(settings, "CustomProvider"), "custom", result, ref foundPlaintextField);
                ScanEndpoint(ChildObject(settings, "AgentRouter"), "agentrouter", result, ref foundPlaintextField);
                ScanEndpoint(ChildObject(settings, "customProvider"), "custom", result, ref foundPlaintextField);
                ScanEndpoint(ChildObject(settings, "agentRouter"), "agentrouter", result, ref foundPlaintextField);
            }
            return result;
        }

        private static void ScanContainer(JObject obj, Dictionary<string, string> result,
            ref bool found)
        {
            foreach (string field in KeyMapFields)
            {
                JProperty prop = FindProperty(obj, field);
                if (prop == null) continue;
                found = true;
                JObject map = prop.Value as JObject;
                if (map == null) continue;
                foreach (JProperty entry in map.Properties())
                {
                    string value = entry.Value != null && entry.Value.Type == JTokenType.String
                        ? ((string)entry.Value).Trim() : "";
                    if (value.Length > 0 && value.Length <= 8192 &&
                        entry.Name.Length > 0 && entry.Name.Length <= 64)
                        result[entry.Name] = value;
                }
            }
        }

        private static void ScanEndpoint(JObject obj, string providerId,
            Dictionary<string, string> result, ref bool found)
        {
            if (obj == null) return;
            foreach (string field in SingleKeyFields)
            {
                JProperty prop = FindProperty(obj, field);
                if (prop == null) continue;
                found = true;
                string value = prop.Value != null && prop.Value.Type == JTokenType.String
                    ? ((string)prop.Value).Trim() : "";
                if (value.Length > 0 && value.Length <= 8192) result[providerId] = value;
            }
        }

        private static void ScanBareKey(JObject obj, Dictionary<string, string> result,
            ref bool found)
        {
            string providerId = null;
            foreach (string nameField in new[] { "selectedProviderId", "SelectedProviderId", "providerId" })
            {
                JProperty nameProp = FindProperty(obj, nameField);
                if (nameProp != null && nameProp.Value != null &&
                    nameProp.Value.Type == JTokenType.String)
                {
                    string candidate = ((string)nameProp.Value).Trim();
                    if (candidate.Length > 0 && candidate.Length <= 64) providerId = candidate;
                    break;
                }
            }
            foreach (string field in SingleKeyFields)
            {
                JProperty prop = FindProperty(obj, field);
                if (prop == null) continue;
                found = true;
                string value = prop.Value != null && prop.Value.Type == JTokenType.String
                    ? ((string)prop.Value).Trim() : "";
                if (providerId != null && value.Length > 0 && value.Length <= 8192 &&
                    !result.ContainsKey(providerId))
                    result[providerId] = value;
            }
        }

        private static JObject ChildObject(JObject obj, string name)
        {
            JProperty prop = FindProperty(obj, name);
            return prop == null ? null : prop.Value as JObject;
        }

        private static JProperty FindProperty(JObject obj, string name)
        {
            foreach (JProperty prop in obj.Properties())
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    return prop;
            return null;
        }
    }
}
