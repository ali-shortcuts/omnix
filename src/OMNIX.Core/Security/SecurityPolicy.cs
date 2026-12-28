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
    /// metadata IP literals (including integer/hex/octal encodings,
    /// IPv4-mapped IPv6 and IPv4 embedded in NAT64/6to4/Teredo/compatible/
    /// translated transition forms) are blocked for every scheme. A
    /// transition form embedding a private address classifies PrivateLan,
    /// never Loopback: traffic still leaves via a translator/relay.
    /// Public hosts must use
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
            // Transition forms (NAT64/6to4/Teredo/ISATAP/compatible)
            // classify PrivateLan for privacy, but traffic leaves via
            // a translator/relay: cleartext HTTP would expose the key
            // and document off-LAN, so HTTPS is required like Public.
            if ((endpointClass == EndpointClass.Public ||
                 IsTransitionForm(uri.Host)) &&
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
            // localhost and *.localhost are loopback (RFC 6761:
            // resolvers must treat the whole .localhost TLD as
            // loopback); PrivacyGate shares this classification
            // so LocalOnly and endpoint validation agree.
            if (h == "localhost" ||
                h.EndsWith(".localhost", StringComparison.Ordinal))
                return EndpointClass.Loopback;
            IPAddress ip;
            if (TryParseIpLiteral(h, out ip))
            {
                byte[] b = IPv4Bytes(ip);
                if (b != null) return ClassifyIPv4(b);
                if (IPAddress.IPv6Loopback.Equals(ip)) return EndpointClass.Loopback;
                byte[] b6 = ip.GetAddressBytes();
                if ((b6[0] & 0xfe) == 0xfc) return EndpointClass.PrivateLan; // fc00::/7 ULA
                if (b6[0] == 0xfe && (b6[1] & 0xc0) == 0xc0)
                    return EndpointClass.PrivateLan; // fec0::/10 site-local (deprecated LAN)
                // Transition forms (NAT64/6to4/Teredo/compatible/translated)
                // embed an IPv4 target: classify by that target so an
                // embedded private address is not treated as public (HTTPS
                // demand + cloud notes), but never as Loopback — traffic
                // still leaves via a translator/relay, so privacy rules for
                // a local endpoint must not apply.
                foreach (byte[] embedded in EmbeddedIPv4Candidates(b6))
                {
                    EndpointClass embeddedClass = ClassifyIPv4(embedded);
                    if (embeddedClass != EndpointClass.Public)
                        return EndpointClass.PrivateLan;
                }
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
            // Wildcard-DNS names that embed the target IPv4 in the hostname
            // itself (169.254.169.254.nip.io, 169-254-169-254.sslip.io):
            // the name is "public" but resolves to the embedded address, so
            // an embedded metadata/link-local quad is blocked exactly like
            // the literal. Embedded private/loopback quads stay Public
            // (HTTPS + cloud privacy, fail-safe) — never upgraded to Local.
            foreach (byte[] embeddedQuad in EmbeddedHostnameQuads(h))
                if (IsBlockedIPv4(embeddedQuad)) return true;
            // Dashed-IPv6 wildcard-DNS labels (fd00-ec2--254.sslip.io
            // -> fd00:ec2::254, fe80--1.nip.io -> fe80::1): decode
            // and apply the same IPv6 verdict as the literal.
            foreach (string label in h.Split('.'))
            {
                IPAddress dashedIp;
                if (TryParseDashedIPv6Label(label, out dashedIp) &&
                    (IsBlockedIPv6(dashedIp) ||
                     dashedIp.Equals(IPAddress.IPv6Loopback)))
                    return true;
            }
            IPAddress ip;
            if (!TryParseIpLiteral(h, out ip)) return false;
            byte[] b = IPv4Bytes(ip);
            if (b != null) return IsBlockedIPv4(b);
            return IsBlockedIPv6(ip);
        }

        private static bool TryParseDashedIPv6Label(string label,
            out IPAddress ip)
        {
            ip = null;
            if (string.IsNullOrEmpty(label) ||
                label.IndexOf('-') < 0) return false;
            string[] parts = label.Split('-');
            // Only the wildcard-DNS shape: hex groups (empty = the
            // "::" compression); "--" forms need two separators
            // (fe80--1), plain dashed forms three, so ordinary
            // dashed names never decode to a blocked address.
            if (parts.Length < (label.Contains("--") ? 3 : 4))
                return false;
            foreach (string part in parts)
            {
                if (part.Length == 0) continue;
                if (part.Length > 4) return false;
                foreach (char c in part)
                    if (!Uri.IsHexDigit(c)) return false;
            }
            string candidate = label.Replace("--", "::")
                .Replace("-", ":");
            return IPAddress.TryParse(candidate, out ip) &&
                   ip.AddressFamily ==
                       System.Net.Sockets.AddressFamily.InterNetworkV6;
        }

        private static bool IsBlockedIPv6(IPAddress ip)
        {
            if (ip.Equals(IPAddress.IPv6Any)) return true;
            byte[] b6 = ip.GetAddressBytes();
            if (b6[0] == 0xff) return true; // ff00::/8 multicast: never an AI endpoint
            // Every IPv4 address a transition form embeds (NAT64 well-known
            // and local-use, 6to4, Teredo server + obfuscated client,
            // IPv4-compatible, IPv4-translated) gets the same
            // metadata/link-local verdict as a plain IPv4 literal.
            foreach (byte[] embedded in EmbeddedIPv4Candidates(b6))
                if (IsBlockedIPv4(embedded)) return true;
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

        /// <summary>Every dotted quad (169.254.169.254.example) or dashed
        /// quad label (169-254-169-254.example) embedded in a hostname.
        /// Wildcard-DNS services resolve arbitrary prefix labels too
        /// (app.169.254.169.254.nip.io reaches the same address), so the
        /// quad is not only checked at the front. Only plain decimal
        /// octets: wildcard-DNS services use exactly that shape, and
        /// looser parsing would false-block real names.</summary>
        private static List<byte[]> EmbeddedHostnameQuads(string host)
        {
            var result = new List<byte[]>();
            string[] labels = host.Split('.');
            for (int start = 0; start + 4 <= labels.Length; start++)
            {
                var dotted = new byte[4];
                bool ok = true;
                for (int i = 0; i < 4; i++)
                    if (!TryDecimalOctet(labels[start + i], out dotted[i]))
                    { ok = false; break; }
                if (ok) result.Add(dotted);
            }
            if (labels.Length >= 2)
            {
                foreach (string label in labels)
                {
                    // Any consecutive 4-octet window in the dashed
                    // label: sslip.io/nip.io also resolve prefixed
                    // forms (www-169-254-169-254.sslip.io), not only
                    // the exact dashed quad.
                    string[] parts = label.Split('-');
                    for (int start = 0; start + 4 <= parts.Length; start++)
                    {
                        var dashed = new byte[4];
                        bool ok = true;
                        for (int i = 0; i < 4; i++)
                            if (!TryDecimalOctet(parts[start + i], out dashed[i]))
                            { ok = false; break; }
                        if (ok) result.Add(dashed);
                    }
                }
            }
            return result;
        }

        private static bool TryDecimalOctet(string label, out byte value)
        {
            value = 0;
            if (string.IsNullOrEmpty(label) || label.Length > 3) return false;
            int parsed = 0;
            foreach (char c in label)
            {
                if (c < '0' || c > '9') return false;
                parsed = parsed * 10 + (c - '0');
            }
            if (parsed > 255) return false;
            // Leading-zero labels ("0169") are not the wildcard-DNS shape.
            if (label.Length > 1 && label[0] == '0') return false;
            value = (byte)parsed;
            return true;
        }

        private static string NormalizeHost(string host)
        {
            string h = (host ?? "").Trim().Trim('[', ']').ToLowerInvariant();
            // IPv6 zone id ([fe80::1%25eth0] / fe80::1%eth0): classify by
            // the address itself, or the zone suffix hides link-local /
            // metadata literals from IP parsing.
            int zone = h.IndexOf('%');
            if (zone > 0) h = h.Substring(0, zone);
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

        private static EndpointClass ClassifyIPv4(byte[] b)
        {
            if (b[0] == 127) return EndpointClass.Loopback;
            if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                (b[0] == 192 && b[1] == 168) ||
                (b[0] == 100 && b[1] >= 64 && b[1] <= 127)) // CGNAT incl. Tailscale
                return EndpointClass.PrivateLan;
            return EndpointClass.Public;
        }

        private static bool IsBlockedIPv4(byte[] b)
        {
            if (b[0] == 169 && b[1] == 254) return true;        // link-local + AWS/GCP/Azure IMDS
            if (b[0] == 100 && b[1] == 100 && b[2] == 100 && b[3] == 200) return true; // Alibaba
            if (b[0] == 0) return true;                          // 0.0.0.0/8 "this host"
            if (b[0] >= 224 && b[0] <= 239) return true;         // multicast: never an endpoint
            if (b[0] >= 240) return true;                        // 240/4 reserved + 255.255.255.255 broadcast
            if (b[0] == 192 && b[1] == 0 && b[2] == 0) return true; // 192.0.0.0/24 IETF special-purpose
            return false;
        }

        /// <summary>
        /// IPv4 addresses embedded in IPv6 transition forms. Teredo carries
        /// two (server in bytes 4-7, client XOR-obfuscated in the last 4);
        /// local-use NAT64 (64:ff9b:1::/48, RFC 6052 /48 embedding) is
        /// checked under both its /48 layout and the trailing-32 layout so
        /// a metadata target cannot hide in either reading.
        /// </summary>
        private static bool IsTransitionForm(string host)
        {
            IPAddress ip;
            if (!TryParseIpLiteral(NormalizeHost(host), out ip)) return false;
            if (ip.AddressFamily != AddressFamily.InterNetworkV6 ||
                ip.IsIPv4MappedToIPv6) return false;
            return EmbeddedIPv4Candidates(ip.GetAddressBytes()).Count > 0;
        }

        private static List<byte[]> EmbeddedIPv4Candidates(byte[] b6)
        {
            var result = new List<byte[]>();
            if (b6 == null || b6.Length != 16) return result;
            // ISATAP interface identifier 0000:5efe:a.b.c.d under any
            // prefix embeds the IPv4 target in the last 32 bits.
            if (b6[8] == 0 && b6[9] == 0 && b6[10] == 0x5e && b6[11] == 0xfe)
                result.Add(new[] { b6[12], b6[13], b6[14], b6[15] });
            bool headZero = true;
            for (int i = 0; i < 10; i++) if (b6[i] != 0) { headZero = false; break; }
            if (headZero && b6[10] == 0 && b6[11] == 0)
            {
                // IPv4-compatible ::a.b.c.d (excluding :: and ::1, handled
                // by callers as any/loopback before this point).
                if (!(b6[12] == 0 && b6[13] == 0 && b6[14] == 0 && b6[15] <= 1))
                    result.Add(new[] { b6[12], b6[13], b6[14], b6[15] });
            }
            else if (headZero && b6[10] == 0xff && b6[11] == 0xff)
            {
                // IPv4-mapped ::ffff:a.b.c.d is unwrapped by IPv4Bytes
                // before reaching here; nothing more to add.
            }
            else if (b6[0] == 0 && b6[1] == 0 && b6[2] == 0 && b6[3] == 0 &&
                     b6[4] == 0 && b6[5] == 0 && b6[6] == 0 && b6[7] == 0 &&
                     b6[8] == 0xff && b6[9] == 0xff && b6[10] == 0 && b6[11] == 0)
            {
                // IPv4-translated ::ffff:0:a.b.c.d (SIIT).
                result.Add(new[] { b6[12], b6[13], b6[14], b6[15] });
            }
            else if (b6[0] == 0x00 && b6[1] == 0x64 && b6[2] == 0xff && b6[3] == 0x9b)
            {
                if (b6[4] == 0 && b6[5] == 0 && b6[6] == 0 && b6[7] == 0 &&
                    b6[8] == 0 && b6[9] == 0 && b6[10] == 0 && b6[11] == 0)
                    // NAT64 well-known 64:ff9b::/96.
                    result.Add(new[] { b6[12], b6[13], b6[14], b6[15] });
                else if (b6[4] == 0x00 && b6[5] == 0x01)
                {
                    // NAT64 local-use 64:ff9b:1::/48: /48 embedding puts
                    // IPv4 bytes at 6,7,9,10 (byte 8 is the u octet);
                    // also check the trailing 32 bits.
                    result.Add(new[] { b6[6], b6[7], b6[9], b6[10] });
                    result.Add(new[] { b6[12], b6[13], b6[14], b6[15] });
                }
            }
            else if (b6[0] == 0x20 && b6[1] == 0x02)
            {
                // 6to4 2002::/16.
                result.Add(new[] { b6[2], b6[3], b6[4], b6[5] });
            }
            else if (b6[0] == 0x20 && b6[1] == 0x01 && b6[2] == 0 && b6[3] == 0)
            {
                // Teredo 2001:0000::/32: server IPv4 plain, client IPv4
                // XOR-obfuscated with FFFFFFFF in the last 32 bits.
                result.Add(new[] { b6[4], b6[5], b6[6], b6[7] });
                result.Add(new[]
                {
                    (byte)(b6[12] ^ 0xff), (byte)(b6[13] ^ 0xff),
                    (byte)(b6[14] ^ 0xff), (byte)(b6[15] ^ 0xff)
                });
            }
            return result;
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
            { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
              "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
              "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
              // Superscript forms Windows also treats as the device.
              "COM\u00B9", "COM\u00B2", "COM\u00B3",
              "LPT\u00B9", "LPT\u00B2", "LPT\u00B3" };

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
            // Both sides must be rooted (drive or UNC): a relative
            // "temp\a.png" is not proven inside "temp" once the process
            // working directory is taken into account.
            if (!IsRootedForCompare(directory) || !IsRootedForCompare(candidate))
                return false;
            string dir = NormalizeForCompare(directory);
            string cand = NormalizeForCompare(candidate);
            if (dir == null || cand == null) return false;
            if (dir.Length == 0 || cand.Length <= dir.Length) return false;
            return cand.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRootedForCompare(string path)
        {
            string p = path.Trim();
            if (p.StartsWith("\\\\", StringComparison.Ordinal) ||
                p.StartsWith("//", StringComparison.Ordinal))
                return true;
            return p.Length >= 3 && IsDriveLetter(p[0]) && p[1] == ':' &&
                   (p[2] == '\\' || p[2] == '/');
        }

        private static string NormalizeForCompare(string path)
        {
            string p = path.Trim().Replace('/', '\\');
            var segments = new List<string>();
            foreach (string rawSegment in p.Split('\\'))
            {
                if (rawSegment.Length == 0) continue;
                // Windows strips trailing dots/spaces per segment, so
                // "temp.\\a.png" IS "temp\\a.png"; comparing the raw
                // spelling let alias spellings dodge the prefix check
                // (and "temp .\\..\\secret" dodge it the other way).
                // ".." (even ".. " after the space strip) is the parent
                // segment and must pop BEFORE trailing dots are removed,
                // or "temp\..\secret" would compare as inside temp.
                if (rawSegment.TrimEnd(' ') == "..")
                {
                    if (segments.Count > 1) segments.RemoveAt(segments.Count - 1);
                    continue;
                }
                string segment = rawSegment.TrimEnd(' ', '.');
                if (segment.Length == 0 || segment == ".") continue;
                // A colon past the drive segment is an ADS/device
                // spelling ("a.png:evil"), never a plain child file.
                if (segments.Count > 0 && segment.IndexOf(':') >= 0)
                    return null;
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
            { "apiKeys", "api_keys", "plainKeys", "plain_keys",
              "plaintextKeys", "plaintext_keys", "keys", "credentials",
              "secrets" };
        private static readonly string[] SingleKeyFields =
            { "apiKey", "api_key", "key" };

        // Prefixes whose shape can never be a DPAPI blob in this file:
        // protectedKeys values are standard base64, whose alphabet has
        // no '-' or '_', so any value starting with one of these is a
        // raw key someone (hand edit, foreign tool, older build)
        // wrote into the protected store. It must be migrated into
        // DPAPI storage, never preserved verbatim as "ciphertext"
        // (which left the plaintext on disk forever and the key
        // unusable).
        private static readonly string[] NonBase64KeyPrefixes =
        {
            "sk-", "sk_", "gsk_", "xai-", "hf_", "nvapi-", "csk-",
            "pplx-", "r8_", "fw_", "pa-", "ghp_", "gho_", "ghu_",
            "ghs_", "ghr_", "github_pat_", "xoxb-", "xoxp-",
            "glpat-", "ya29."
        };

        /// <summary>True when a protectedKeys value is recognizably a
        /// raw API key, not DPAPI base64: a known non-base64 prefix,
        /// or a base64-alphabet prefix with its exact issued shape
        /// (Google AIza+35, AWS AKIA/ASIA+16) — a DPAPI blob is far
        /// longer than those exact lengths, so no real ciphertext
        /// matches. Length/charset bounded like a stored key.</summary>
        // Characters a sendable API key can contain. A stored value
        // outside this set (e.g. "!!!not-base64!!!") is not plausible
        // plaintext: it is preserved verbatim, never migrated as a
        // usable key and never silently deleted (net1937).
        public static bool HasOnlyKeyCharset(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (char c in value.Trim())
            {
                bool ok = (c >= 'A' && c <= 'Z') ||
                    (c >= 'a' && c <= 'z') ||
                    (c >= '0' && c <= '9') ||
                    c == '-' || c == '_' || c == '.' || c == '~' ||
                    c == '+' || c == '/' || c == '=' || c == ':';
                if (!ok) return false;
            }
            return true;
        }

        public static bool LooksLikeRawApiKey(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string v = value.Trim();
            if (v.Length < 12 || v.Length > 4096) return false;
            foreach (char c in v)
                if (c <= ' ' || c == 0x7f) return false;
            string lower = v.ToLowerInvariant();
            foreach (string prefix in NonBase64KeyPrefixes)
                if (lower.StartsWith(prefix, StringComparison.Ordinal))
                    return v.Length > prefix.Length + 4;
            if (v.Length == 39 &&
                v.StartsWith("AIza", StringComparison.Ordinal))
                return IsKeyCharset(v, 4);
            if (v.Length == 20 &&
                (v.StartsWith("AKIA", StringComparison.Ordinal) ||
                 v.StartsWith("ASIA", StringComparison.Ordinal)))
                return IsKeyCharset(v, 4);
            // Unknown-prefix raw key: protectedKeys values are
            // standard base64 (alphabet A-Za-z0-9+/=). A key-shaped
            // value containing '-'/'_'/'.'/'~' (JWTs, custom-provider
            // keys) can NEVER be that ciphertext — preserving it
            // verbatim left plaintext on disk forever and the key
            // unusable. Migrate it like a known-prefix key.
            bool hasNonBase64 = false;
            bool keyCharset = true;
            foreach (char c in v)
            {
                bool alnum = (c >= 'A' && c <= 'Z') ||
                    (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                if (!alnum && c != '+' && c != '/' && c != '=')
                    hasNonBase64 = true;
                if (!alnum && c != '-' && c != '_' && c != '.' &&
                    c != '~' && c != '+' && c != '/' && c != '=')
                    keyCharset = false;
            }
            if (hasNonBase64 && keyCharset) return true;
            // Base64-alphabet-only unknown key (hex/base62, 20-512
            // chars): a real DPAPI blob is 180+ base64 chars with
            // the fixed AQAAANCMnd8 prefix, so a short alnum-only
            // value in protectedKeys cannot be OMNIX ciphertext.
            // Preserving it kept possible plaintext on disk forever;
            // migrating it makes it usable (or visibly wrong, and
            // re-enterable) instead of silently dead.
            if (v.Length >= 20 && v.Length <= 512 &&
                !v.StartsWith("AQAAANCMnd8", StringComparison.Ordinal) &&
                // Known exact-shape prefixes with the wrong length
                // are truncated keys: dropped by HasRawKeyPrefix,
                // never migrated as usable keys.
                !v.StartsWith("AIza", StringComparison.Ordinal) &&
                !v.StartsWith("AKIA", StringComparison.Ordinal) &&
                !v.StartsWith("ASIA", StringComparison.Ordinal) &&
                IsKeyCharset(v, 0))
                return true;
            // Long base64-alphabet raw key (513-4096 chars): it was
            // called indistinguishable from another user's DPAPI
            // blob and preserved verbatim forever. It is not: every
            // DPAPI blob starts with the fixed AQAAANCMnd8 prefix,
            // so a long base64 value without it cannot be OMNIX
            // ciphertext (another user's blob keeps the prefix and
            // stays preserved). Migrate it like the short form.
            if (v.Length > 512 && v.Length <= 4096 &&
                !v.StartsWith("AQAAANCMnd8", StringComparison.Ordinal) &&
                IsBase64Charset(v))
                return true;
            return false;
        }

        private static bool IsBase64Charset(string v)
        {
            foreach (char c in v)
            {
                bool ok = (c >= 'A' && c <= 'Z') ||
                    (c >= 'a' && c <= 'z') ||
                    (c >= '0' && c <= '9') ||
                    c == '+' || c == '/' || c == '=';
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>Known raw-key prefix but not a usable key shape
        /// (oversized paste, truncated): still plaintext that must
        /// never be preserved in protectedKeys; caller drops it and
        /// flags the purge re-save.</summary>
        public static bool HasRawKeyPrefix(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string v = value.Trim();
            string lower = v.ToLowerInvariant();
            // Truncated exact-shape keys (AIza/AKIA/ASIA wrong
            // length): plaintext that must drop + purge. Exact
            // shapes migrate via LooksLikeRawApiKey before this.
            if (v.StartsWith("AIza", StringComparison.Ordinal) ||
                v.StartsWith("AKIA", StringComparison.Ordinal) ||
                v.StartsWith("ASIA", StringComparison.Ordinal))
                return true;
            foreach (string prefix in NonBase64KeyPrefixes)
                if (lower.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            // Oversized/truncated unknown-prefix raw key: key
            // charset with non-base64 characters can never be
            // DPAPI ciphertext at any length, so it must drop +
            // purge instead of being preserved as plaintext.
            // (A real oversized DPAPI blob starts AQAAANCMnd8 and
            // is base64-alphabet only.)
            if (v.StartsWith("AQAAANCMnd8", StringComparison.Ordinal))
                return false;
            // Oversized long-base64 raw key (>4096, no DPAPI prefix):
            // unusable shape, still plaintext — drop + purge instead
            // of preserving it as supposed ciphertext.
            if (v.Length > 4096 && IsBase64Charset(v)) return true;
            bool hasNonBase64 = false;
            foreach (char c in v)
            {
                bool alnum = (c >= 'A' && c <= 'Z') ||
                    (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                if (!alnum && c != '+' && c != '/' && c != '=')
                {
                    if (c != '-' && c != '_' && c != '.' && c != '~')
                        return false;
                    hasNonBase64 = true;
                }
            }
            return hasNonBase64 && v.Length >= 12;
        }

        /// <summary>True only for a KNOWN secret prefix/shape
        /// (sk-, gsk_, AIza exact, JWT header): safe to apply to
        /// model-id fields, where a wrong-field key paste must not
        /// persist plaintext or be sent as the model, while
        /// legitimate model ids (meta-llama/llama-3.1-70b) pass.</summary>
        public static bool HasKnownSecretPrefix(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            string lower = v.ToLowerInvariant();
            foreach (string prefix in NonBase64KeyPrefixes)
                if (lower.StartsWith(prefix, StringComparison.Ordinal) &&
                    v.Length > prefix.Length + 8)
                    return true;
            if (v.Length == 39 &&
                v.StartsWith("AIza", StringComparison.Ordinal))
                return true;
            // JWT: three base64url segments, header starts eyJ.
            if (v.StartsWith("eyJ", StringComparison.Ordinal) &&
                v.Split('.').Length == 3 && v.Length > 40)
                return true;
            return false;
        }

        private static bool IsKeyCharset(string v, int from)
        {
            for (int i = from; i < v.Length; i++)
            {
                char c = v[i];
                bool ok = (c >= 'A' && c <= 'Z') ||
                    (c >= 'a' && c <= 'z') ||
                    (c >= '0' && c <= '9') ||
                    c == '-' || c == '_';
                if (!ok) return false;
            }
            return true;
        }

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
            // Hand-edited/foreign shapes nest keys where the targeted scans
            // above never look ({"providers":[{"id":"groq","apiKey":...}]},
            // {"settings":{"groq":{"accessToken":...}}}). A bounded
            // recursive sweep flags every secret-named string field for
            // purge (the re-save drops unknown fields) and attributes it
            // when a sibling id names the provider. protectedKeys is the
            // DPAPI store itself and is never swept.
            int budget = 4096;
            ScanRecursive(root, null, 0, result, ref foundPlaintextField, ref budget);
            return result;
        }

        private static readonly string[] SecretFieldNames =
        {
            "apiKey", "api_key", "apikey", "api-key", "key", "accessToken", "access_token",
            "authToken", "auth_token", "bearerToken", "refreshToken",
            "refresh_token", "x-api-key", "x_api_key", "x-goog-api-key", "authorization",
            "clientSecret", "client_secret", "secretKey", "secret_key",
            "sessionToken", "session_token", "password", "token",
            "privateKey", "private_key"
        };

        private static void ScanRecursive(JToken token, string parentName, int depth,
            Dictionary<string, string> result, ref bool found, ref int budget)
        {
            if (token == null || depth > 64) return;
            // Known non-secret bulk collections (thousands of saved-model
            // strings) must not exhaust the sweep budget before a nested
            // secret field is reached, or plaintext keys linger unpurged.
            if (parentName != null &&
                (string.Equals(parentName, "SavedModels", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(parentName, "Models", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(parentName, "StandingInstructions", StringComparison.OrdinalIgnoreCase)))
                return;
            // Only containers consume budget; scalar leaves are checked
            // by name in the parent loop and cannot hide subtrees.
            if ((token is JObject || token is JArray) && budget-- <= 0) return;
            var obj = token as JObject;
            if (obj != null)
            {
                // Parent property name attributes {"groq":{...}} shapes,
                // but structural containers are not provider ids: a bare
                // key under "settings"/"CustomProvider" was already
                // handled (or deliberately left unattributed) above.
                string providerId = SiblingProviderId(obj) ??
                    (IsStructuralName(parentName) ? null : parentName);
                foreach (JProperty prop in obj.Properties())
                {
                    if (string.Equals(prop.Name, "protectedKeys",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        // Only the ROOT protectedKeys is the DPAPI
                        // store SettingsManager loads. A nested one
                        // (settings.protectedKeys, providers[].protectedKeys)
                        // was exempt from the sweep AND never loaded,
                        // so raw keys inside it stayed plaintext on
                        // disk forever with no purge re-save. Treat a
                        // nested map exactly like a legacy key map:
                        // migrate its entries, flag the purge.
                        if (depth == 0) continue;
                        found = true;
                        var nested = prop.Value as JObject;
                        if (nested != null)
                            foreach (JProperty entry in nested.Properties())
                            {
                                string nestedValue = entry.Value != null &&
                                    entry.Value.Type == JTokenType.String
                                    ? ((string)entry.Value).Trim() : "";
                                // A DPAPI-looking blob is not a
                                // plaintext key to migrate (it would
                                // be stored as the key itself); the
                                // purge re-save still drops the
                                // nested container.
                                if (nestedValue.Length > 0 &&
                                    nestedValue.Length <= 8192 &&
                                    !nestedValue.StartsWith(
                                        "AQAAANCMnd8", StringComparison.Ordinal) &&
                                    entry.Name.Length > 0 &&
                                    entry.Name.Length <= 64 &&
                                    !result.ContainsKey(entry.Name))
                                    result[entry.Name] = nestedValue;
                            }
                        continue;
                    }
                    // Known non-secret containers whose values are
                    // model ids / instruction text: recursing into
                    // thousands of kept-model strings burned the scan
                    // budget before real secret shapes were reached.
                    // Their DTO types cannot carry a nested key field.
                    if (IsSkippedContainer(prop.Name))
                        continue;
                    // A key-map container at ANY depth
                    // ({"api_keys":{"groq":"..."}}): its string values
                    // are plaintext keys keyed by provider; the bare
                    // provider-named strings match no secret field
                    // name, so without this they were never flagged
                    // or migrated and lingered on disk.
                    if (IsKeyMapField(prop.Name))
                    {
                        found = true;
                        var map = prop.Value as JObject;
                        if (map != null)
                            foreach (JProperty entry in map.Properties())
                            {
                                string mapValue = entry.Value != null &&
                                    entry.Value.Type == JTokenType.String
                                    ? ((string)entry.Value).Trim() : "";
                                if (mapValue.Length > 0 &&
                                    mapValue.Length <= 8192 &&
                                    entry.Name.Length > 0 &&
                                    entry.Name.Length <= 64 &&
                                    !result.ContainsKey(entry.Name))
                                    result[entry.Name] = mapValue;
                                else if (entry.Value is JObject)
                                    ScanRecursive(entry.Value, entry.Name,
                                        depth + 2, result, ref found,
                                        ref budget);
                            }
                        continue;
                    }
                    if (IsSecretFieldName(prop.Name))
                    {
                        found = true;
                        string value = prop.Value != null &&
                                       prop.Value.Type == JTokenType.String
                            ? ((string)prop.Value).Trim() : "";
                        // "Bearer <key>" / "ApiKey <key>" header shapes:
                        // keep only the credential half for the DPAPI store.
                        int space = value.IndexOf(' ');
                        if (space > 0 && space < 16)
                            value = value.Substring(space + 1).Trim();
                        if (providerId != null && providerId.Length <= 64 &&
                            value.Length > 0 && value.Length <= 8192 &&
                            !result.ContainsKey(providerId))
                            result[providerId] = value;
                        continue;
                    }
                    ScanRecursive(prop.Value, prop.Name, depth + 1,
                        result, ref found, ref budget);
                }
                return;
            }
            var array = token as JArray;
            if (array != null)
                foreach (JToken item in array)
                    ScanRecursive(item, parentName, depth + 1,
                        result, ref found, ref budget);
        }

        private static bool IsStructuralName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            switch (name.ToLowerInvariant())
            {
                case "settings":
                case "customprovider":
                case "agentrouter":
                case "providers":
                case "models":
                case "savedmodels":
                case "protectedkeys":
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsKeyMapField(string name)
        {
            foreach (string field in KeyMapFields)
                if (string.Equals(name, field, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static bool IsSkippedContainer(string name)
        {
            // savedModels: provider -> string[] of kept model ids
            // (up to 500 per provider). No property can hide inside a
            // string array, and its size alone exhausted the budget.
            return string.Equals(name, "savedModels",
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSecretFieldName(string name)
        {
            foreach (string field in SecretFieldNames)
                if (string.Equals(name, field, StringComparison.OrdinalIgnoreCase))
                    return true;
            // Variant spellings hand-edited/foreign files use:
            // apiKeyValue, providerApiKey, access-token,
            // client_secret_value. Normalized (separators/case
            // removed), a long secret stem as prefix or suffix is
            // secret-named; short stems (key/token) match exactly
            // only, so keyConfigured/tokenCount metadata survives.
            if (string.IsNullOrEmpty(name)) return false;
            string normalized = name.Replace("_", "").Replace("-", "")
                .Replace(" ", "").ToLowerInvariant();
            string[] stems =
            {
                "apikey", "accesstoken", "authtoken", "bearertoken",
                "refreshtoken", "clientsecret", "secretkey",
                "privatekey", "password", "xapikey", "xgoogapikey",
                "authorization"
            };
            foreach (string stem in stems)
                if (normalized.StartsWith(stem, StringComparison.Ordinal) ||
                    normalized.EndsWith(stem, StringComparison.Ordinal))
                    return true;
            return normalized == "key" || normalized == "token" ||
                   normalized == "secret" || normalized == "pwd";
        }


        public static bool HasKnownKeyPrefix(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string v = value.Trim();
            foreach (string prefix in NonBase64KeyPrefixes)
                if (v.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            return v.StartsWith("AIza", StringComparison.Ordinal) ||
                   v.StartsWith("AKIA", StringComparison.Ordinal) ||
                   v.StartsWith("ASIA", StringComparison.Ordinal);
        }

        // Classic DPAPI blob header: version DWORD 1 + provider GUID
        // {df9d8cd0-1501-11d1-8c7a-00c04fc297eb} in wire byte order.
        // Every CryptProtectData blob (any user/machine) begins with
        // these 20 bytes, which separates another user's ciphertext
        // from a raw base64-alphabet API key structurally instead of
        // by alphabet guessing.
        private static readonly byte[] DpapiBlobHeader =
        {
            0x01, 0x00, 0x00, 0x00, 0xD0, 0x8C, 0x9D, 0xDF,
            0x01, 0x15, 0xD1, 0x11, 0x8C, 0x7A, 0x00, 0xC0,
            0x4F, 0xC2, 0x97, 0xEB
        };

        /// <summary>True when a stored value decodes (standard or
        /// URL-safe base64) to a classic DPAPI blob. OMNIX's own
        /// current writes additionally carry a "dpapi1:" marker.</summary>
        public static bool IsDpapiBlobValue(string value)
        {
            byte[] bytes;
            if (!TryDecodeBase64Loose(value, out bytes)) return false;
            try
            {
                if (bytes.Length < DpapiBlobHeader.Length + 40) return false;
                for (int i = 0; i < DpapiBlobHeader.Length; i++)
                    if (bytes[i] != DpapiBlobHeader[i]) return false;
                return true;
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        public static bool TryDecodeBase64Loose(string value,
            out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            if (v.StartsWith("dpapi1:", StringComparison.Ordinal))
                v = v.Substring(7);
            v = v.Replace('-', '+').Replace('_', '/');
            int remainder = v.Length % 4;
            if (remainder == 1) return false;
            if (remainder > 0) v = v.PadRight(v.Length + (4 - remainder), '=');
            try { bytes = Convert.FromBase64String(v); return true; }
            catch (FormatException) { return false; }
        }

        /// <summary>
        /// True when a stored protectedKeys value is recognizably a raw
        /// plaintext API key rather than a DPAPI blob: a known key
        /// prefix, a whitespace-free token with characters outside the
        /// base64 alphabets, or a base64-alphabet token that does NOT
        /// decode to a DPAPI blob header (a long raw key with no known
        /// prefix was previously preserved verbatim forever — plaintext
        /// at rest and unavailable). A real other-user DPAPI blob is
        /// recognized by its header and never claimed here.
        /// </summary>
        public static bool LooksLikePlaintextKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            if (v.Length < 8 || v.Length > 4096) return false;
            if (v.StartsWith("dpapi1:", StringComparison.Ordinal))
                return false;
            if (HasKnownKeyPrefix(v)) return true;
            if (IsDpapiBlobValue(v)) return false;
            foreach (char c in v)
                if (char.IsWhiteSpace(c) || char.IsControl(c)) return false;
            return true;
        }


        private static string SiblingProviderId(JObject obj)
        {
            foreach (string nameField in new[]
                     { "id", "providerId", "provider", "selectedProviderId" })
            {
                JProperty prop = FindProperty(obj, nameField);
                if (prop != null && prop.Value != null &&
                    prop.Value.Type == JTokenType.String)
                {
                    string candidate = ((string)prop.Value).Trim();
                    if (candidate.Length > 0 && candidate.Length <= 64)
                        return candidate;
                }
            }
            return null;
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
    /// <summary>
    /// Content check for model-supplied picture files: the extension alone
    /// proves nothing, so the file head must carry the signature of the
    /// claimed format. A renamed executable/document/script must never
    /// reach an Office picture parser, and an SVG must not carry script,
    /// event handlers, entities or external references (Office renders
    /// SVG; an external href would fetch on open). Pure: caller supplies
    /// the first bytes (64 KB is ample for every signature and for the
    /// SVG prolog checks).
    /// </summary>
    public static class PictureContentPolicy
    {
        public const int HeadBytes = 64 * 1024;

        /// <summary>Returns error or null when head matches extension.</summary>
        public static string Validate(string path, byte[] head)
        {
            string ext = System.IO.Path.GetExtension(path ?? "")
                .ToLowerInvariant();
            if (head == null || head.Length < 4)
                return "picture file is too small to be a real image.";
            switch (ext)
            {
                case ".png":
                    return StartsWith(head, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)
                        ? null : Mismatch(ext);
                case ".jpg":
                case ".jpeg":
                    return StartsWith(head, 0xFF, 0xD8, 0xFF) ? null : Mismatch(ext);
                case ".gif":
                    return StartsWith(head, (byte)'G', (byte)'I', (byte)'F', (byte)'8')
                        ? null : Mismatch(ext);
                case ".bmp":
                    return StartsWith(head, (byte)'B', (byte)'M') ? null : Mismatch(ext);
                case ".tif":
                case ".tiff":
                    return StartsWith(head, 0x49, 0x49, 0x2A, 0x00) ||
                           StartsWith(head, 0x4D, 0x4D, 0x00, 0x2A)
                        ? null : Mismatch(ext);
                case ".emf":
                    // EMR_HEADER: iType=1 then " EMF" signature at offset 40.
                    return head.Length >= 44 &&
                           head[0] == 1 && head[1] == 0 && head[2] == 0 && head[3] == 0 &&
                           head[40] == 0x20 && head[41] == (byte)'E' &&
                           head[42] == (byte)'M' && head[43] == (byte)'F'
                        ? null : Mismatch(ext);
                case ".wmf":
                    return StartsWith(head, 0xD7, 0xCD, 0xC6, 0x9A) ||
                           StartsWith(head, 0x01, 0x00, 0x09, 0x00)
                        ? null : Mismatch(ext);
                case ".svg":
                    return ValidateSvg(head);
                default:
                    return "unsupported picture type '" + ext + "'.";
            }
        }

        private static string Mismatch(string ext)
        {
            return "picture file content does not match its '" + ext +
                   "' extension; refusing to insert a renamed non-image file.";
        }

        private static bool StartsWith(byte[] head, params byte[] sig)
        {
            if (head.Length < sig.Length) return false;
            for (int i = 0; i < sig.Length; i++)
                if (head[i] != sig[i]) return false;
            return true;
        }

        private static string ValidateSvg(byte[] head)
        {
            string text = System.Text.Encoding.UTF8.GetString(head);
            // The XML parser decodes numeric character references before
            // resolving hrefs: href="&#104;ttps://evil" is an external
            // reference the literal regexes below cannot see. Decode
            // numeric/hex references (the only entities XML defines
            // beyond the five named ones) before checking.
            text = System.Text.RegularExpressions.Regex.Replace(text,
                @"&#(x[0-9a-fA-F]+|[0-9]+);",
                delegate(System.Text.RegularExpressions.Match m)
                {
                    string body = m.Groups[1].Value;
                    int code;
                    bool ok = body[0] == 'x' || body[0] == 'X'
                        ? int.TryParse(body.Substring(1),
                              System.Globalization.NumberStyles.HexNumber,
                              System.Globalization.CultureInfo.InvariantCulture,
                              out code)
                        : int.TryParse(body, out code);
                    return ok && code > 0 && code < 128
                        ? ((char)code).ToString() : m.Value;
                });
            string lower = text.ToLowerInvariant();
            if (!lower.Contains("<svg"))
                return Mismatch(".svg");
            string[] banned =
            {
                "<script", "<!entity", "<foreignobject", "<iframe",
                "javascript:", "data:text/html", "@import"
            };
            foreach (string b in banned)
                if (lower.Contains(b))
                    return "SVG contains script, entities or external " +
                           "references and is refused; use a plain local SVG " +
                           "or a raster image (png/jpg).";
            // External references with any spacing/quoting:
            // href = 'https://..', xlink:href="//..", url( file:.. ).
            if (System.Text.RegularExpressions.Regex.IsMatch(lower,
                    @"(href|src)\s*=\s*[\""']\s*(https?:|file:|//)") ||
                System.Text.RegularExpressions.Regex.IsMatch(lower,
                    @"url\(\s*[\""']?\s*(https?:|file:|//)"))
                return "SVG contains script, entities or external " +
                       "references and is refused; use a plain local SVG " +
                       "or a raster image (png/jpg).";
            // Event-handler attributes (onload=, onclick=, ...).
            if (System.Text.RegularExpressions.Regex.IsMatch(lower,
                    @"\son[a-z]+\s*="))
                return "SVG contains event-handler attributes and is " +
                       "refused; use a plain local SVG or a raster image (png/jpg).";
            return null;
        }
    }
}
