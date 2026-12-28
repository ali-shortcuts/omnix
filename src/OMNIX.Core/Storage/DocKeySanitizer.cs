using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OMNIX.Core.Util;

namespace OMNIX.Core.Storage
{
    /// <summary>
    /// Produces safe local history keys. StableKey hashes the full document identity so two files
    /// with the same visible name do not share a conversation and the user's document path is not
    /// exposed in a history filename.
    ///
    /// Sanitize is collision-free for transformed keys: the old mapping
    /// replaced every invalid filename character with '_', so distinct
    /// keys collapsed onto one history file ("a/b" vs "a_b", and the
    /// All-chats key "x|sessions" vs a document keyed "x_sessions") and
    /// two documents could read/delete each other's conversation. Any
    /// key the mapping changes now carries a hash of the original.
    /// LegacySanitize is the old mapping, kept only so ChatHistoryStore
    /// can find, migrate and delete files written before this fix.
    /// </summary>
    public static class DocKeySanitizer
    {
        private static readonly char[] WindowsInvalidFileNameChars = BuildInvalidSet();

        private static char[] BuildInvalidSet()
        {
            var chars = new System.Collections.Generic.List<char>(
                new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' });
            for (int i = 0; i < 32; i++) chars.Add((char)i);
            return chars.ToArray();
        }

        public static string StableKey(string host, string documentPath, string documentName)
        {
            string hostPart = Sanitize(string.IsNullOrWhiteSpace(host) ? "office" : host).ToLowerInvariant();
            string identity = !string.IsNullOrWhiteSpace(documentPath)
                ? documentPath.Trim()
                : (documentName ?? "unnamed");
            // Local Windows paths are case-insensitive and accept both
            // separators: C:\Docs\Book.xlsx, c:/docs/book.xlsx and the
            // same path with a trailing separator are one document and
            // must share one history. URLs (SharePoint/OneDrive) keep
            // their case, which can be significant.
            // The same file also arrives as forward-slash UNC
            // (//server/share/...), extended-length form
            // (\\?\C:\..., \\?\UNC\server\share\...), with repeated
            // separators, and with "." / ".." segments (a shortcut or
            // a mapped drive reports those verbatim): each form used
            // to hash to its own history, so All chats for one file
            // appeared and vanished by path form and deleting one
            // form left the other conversation on disk. Normalize
            // every local form to one canonical path before hashing.
            // A quoted path ("\"C:\\Docs\\Book.xlsx\"", shortcut /
            // recent-file form) and a file: URI (file:///C:/...,
            // file://localhost/..., percent-encoded) are the
            // same document as the plain path: each form used to
            // hash to its own history.
            string unquoted = identity;
            // Single-quoted and angle-bracket (autolink) forms
            // name the same file as the double-quoted form.
            while (unquoted.Length >= 2 &&
                   ((unquoted[0] == '"' &&
                     unquoted[unquoted.Length - 1] == '"') ||
                    (unquoted[0] == '\'' &&
                     unquoted[unquoted.Length - 1] == '\'') ||
                    (unquoted[0] == '<' &&
                     unquoted[unquoted.Length - 1] == '>') ||
                    (unquoted[0] == '\u201C' &&
                     unquoted[unquoted.Length - 1] == '\u201D') ||
                    (unquoted[0] == '\u00AB' &&
                     unquoted[unquoted.Length - 1] == '\u00BB') ||
                    (unquoted[0] == '[' &&
                     unquoted[unquoted.Length - 1] == ']') ||
                    (unquoted[0] == '`' &&
                     unquoted[unquoted.Length - 1] == '`')))
                unquoted = unquoted.Substring(1,
                    unquoted.Length - 2).Trim();
            // A %VAR% document path ("%USERPROFILE%\Docs\...")
            // is the expanded path's document: unexpanded it
            // hashed apart and split All-chats history.
            unquoted = AppDataPaths.ExpandEnvironmentVariables(
                unquoted, null);
            // 8.3 short-name form (C:\Users\ALI~1\Docs\
            // Book.xlsx from a shortcut / recent-file list)
            // is the long-form document: lexically it hashed
            // apart and split All-chats history. On Windows
            // resolve an existing path through
            // GetLongPathNameW first; off Windows, or when
            // nothing on disk matches, the lexical form
            // stands (never guess a long name).
            string local = NormalizeLocalPath(
                ResolveShortNamePath(
                    FileUriToPath(unquoted) ?? unquoted));
            if (local != null) identity = local;
            else identity = NormalizeUrlAuthority(unquoted);

            string digest;
            using (var sha = SHA256.Create())
            {
                byte[] input = Encoding.UTF8.GetBytes(hostPart + "|" + identity);
                byte[] hash = sha.ComputeHash(input);
                // 96 bits is ample for a local non-security identifier and keeps filenames short.
                digest = BitConverter.ToString(hash, 0, 12).Replace("-", "").ToLowerInvariant();
            }
            return hostPart + "-" + digest;
        }

        // file: URI -> the Windows path it names, or null when
        // the identity is not a file URI (https SharePoint URLs
        // keep their exact, case-significant text). A host form
        // is the UNC share of the same name; empty/localhost/
        // loopback hosts are the local drive. Percent-escapes
        // decode (%20, UTF-8 Persian folder names); '+' is a
        // literal plus in a path, never a space.
        private static string FileUriToPath(string identity)
        {
            if (!identity.StartsWith("file:",
                    StringComparison.OrdinalIgnoreCase))
                return null;
            string rest = identity.Substring(5);
            int cut = rest.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) rest = rest.Substring(0, cut);
            string path;
            if (rest.StartsWith("//", StringComparison.Ordinal))
            {
                int slash = rest.IndexOf('/', 2);
                string host = slash < 0
                    ? rest.Substring(2)
                    : rest.Substring(2, slash - 2);
                string tail = slash < 0 ? "" : rest.Substring(slash);
                if (host.Length == 2 && char.IsLetter(host[0]) &&
                    (host[1] == ':' || host[1] == '|'))
                    // file://C:/... : the "host" is the drive.
                    path = host[0] + ":\\" +
                        tail.TrimStart('/').Replace('/', '\\');
                else if (host.Length == 0 ||
                    // Whole loopback family (127/8, mapped
                    // IPv6, localhost): only 127.0.0.1 was
                    // rewritten, so file://127.0.0.2/C:/...
                    // hashed apart from the same file.
                    AppDataPaths.IsLoopbackServer(host))
                    path = tail;
                else
                    path = "\\\\" + host + tail.Replace('/', '\\');
            }
            else path = rest;
            // Unescape BEFORE the drive check: a percent-encoded
            // drive ("file:///C%3A/...") is still drive C:, and
            // checking first hashed it as a root-relative path.
            try { path = Uri.UnescapeDataString(path); }
            catch (UriFormatException) { /* keep raw text */ }
            // "/C:/..." (and the legacy "/C|/...") is drive C:.
            if (path.Length >= 4 && path[0] == '/' &&
                char.IsLetter(path[1]) &&
                (path[2] == ':' || path[2] == '|') &&
                path[3] == '/')
                path = path[1] + ":\\" +
                       path.Substring(4).Replace('/', '\\');
            // file://localhost/C$/... is the loopback admin
            // share of drive C:, i.e. C:\... itself.
            else if (path.Length >= 4 && path[0] == '/' &&
                     char.IsLetter(path[1]) && path[2] == '$' &&
                     path[3] == '/')
                path = path[1] + ":\\" +
                       path.Substring(4).Replace('/', '\\');
            return path;
        }

        // URL identity normalized the RFC 3986 way: scheme
        // and authority lowercased (both case-insensitive),
        // default port and trailing-dot host dropped,
        // unreserved percent-escapes decoded (%7E is ~,
        // %42 is B), remaining escapes uppercased, and dot
        // segments resolved. Each form used to hash to its
        // own history for the same SharePoint document.
        // The path/query keep their case, which can be
        // significant. Non-URL identities pass through exact.
        private static string NormalizeUrlAuthority(string identity)
        {
            int schemeEnd = identity.IndexOf("://",
                StringComparison.Ordinal);
            if (schemeEnd <= 0) return identity;
            for (int i = 0; i < schemeEnd; i++)
            {
                char c = identity[i];
                bool ok = (c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (i > 0 && ((c >= '0' && c <= '9') ||
                               c == '+' || c == '-' || c == '.'));
                if (!ok) return identity;
            }
            string scheme = identity.Substring(0, schemeEnd)
                .ToLowerInvariant();
            int authorityStart = schemeEnd + 3;
            int authorityEnd = identity.IndexOfAny(
                new[] { '/', '?', '#' }, authorityStart);
            if (authorityEnd < 0) authorityEnd = identity.Length;
            string authority = identity.Substring(
                authorityStart, authorityEnd - authorityStart);
            int at = authority.LastIndexOf('@');
            string userInfo = at >= 0
                ? authority.Substring(0, at + 1) : "";
            string hostPort = (at >= 0
                ? authority.Substring(at + 1) : authority)
                .ToLowerInvariant();
            // Split host/port (bracketed IPv6 keeps its
            // colons), drop the scheme's default port and a
            // trailing root dot on the host name.
            string host = hostPort;
            string port = null;
            if (hostPort.StartsWith("[",
                    StringComparison.Ordinal))
            {
                int close = hostPort.IndexOf(']');
                if (close >= 0 && close + 1 < hostPort.Length &&
                    hostPort[close + 1] == ':')
                {
                    host = hostPort.Substring(0, close + 1);
                    port = hostPort.Substring(close + 2);
                }
            }
            else
            {
                int colon = hostPort.LastIndexOf(':');
                if (colon > 0)
                {
                    host = hostPort.Substring(0, colon);
                    port = hostPort.Substring(colon + 1);
                }
                if (host.EndsWith(".", StringComparison.Ordinal) &&
                    host.Length > 1)
                    host = host.Substring(0, host.Length - 1);
            }
            int portNumber;
            string defaultPort =
                scheme == "https" || scheme == "wss" ? "443" :
                scheme == "http" || scheme == "ws" ? "80" :
                scheme == "ftp" ? "21" : null;
            string authorityOut = userInfo + host;
            if (port != null && port.Length > 0 &&
                !(defaultPort != null &&
                  int.TryParse(port, out portNumber) &&
                  portNumber.ToString(
                      System.Globalization.CultureInfo
                          .InvariantCulture) == defaultPort))
                authorityOut += ":" + port;
            string rest = identity.Substring(authorityEnd);
            int queryAt = rest.IndexOfAny(new[] { '?', '#' });
            string path = queryAt < 0 ? rest
                : rest.Substring(0, queryAt);
            string tail = queryAt < 0 ? ""
                : rest.Substring(queryAt);
            return scheme + "://" + authorityOut +
                   NormalizeUrlPath(path) +
                   PercentNormalize(tail);
        }

        private static string NormalizeUrlPath(string path)
        {
            string decoded = PercentNormalize(path);
            if (decoded.Length == 0) return "/";
            var segments = new System.Collections.Generic
                .List<string>();
            foreach (string segment in decoded.Split('/'))
            {
                if (segment == ".") continue;
                if (segment == "..")
                {
                    if (segments.Count > 1)
                        segments.RemoveAt(segments.Count - 1);
                    continue;
                }
                segments.Add(segment);
            }
            string joined = string.Join("/",
                segments.ToArray());
            if ((decoded.EndsWith("/", StringComparison.Ordinal) ||
                 decoded.EndsWith("/.", StringComparison.Ordinal) ||
                 decoded.EndsWith("/..", StringComparison.Ordinal)) &&
                !joined.EndsWith("/", StringComparison.Ordinal))
                joined += "/";
            return joined.Length == 0 ? "/" : joined;
        }

        // Decode percent-escapes of unreserved characters
        // and uppercase the hex of the rest (%2f == %2F,
        // but neither becomes a separator).
        private static string PercentNormalize(string text)
        {
            if (text.IndexOf('%') < 0) return text;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '%' && i + 2 < text.Length &&
                    IsHex(text[i + 1]) && IsHex(text[i + 2]))
                {
                    int value = HexValue(text[i + 1]) * 16 +
                                HexValue(text[i + 2]);
                    char decoded = (char)value;
                    bool unreserved =
                        (decoded >= 'a' && decoded <= 'z') ||
                        (decoded >= 'A' && decoded <= 'Z') ||
                        (decoded >= '0' && decoded <= '9') ||
                        decoded == '-' || decoded == '.' ||
                        decoded == '_' || decoded == '~';
                    if (unreserved) sb.Append(decoded);
                    else
                    {
                        sb.Append('%');
                        sb.Append(char.ToUpperInvariant(text[i + 1]));
                        sb.Append(char.ToUpperInvariant(text[i + 2]));
                    }
                    i += 2;
                }
                else sb.Append(text[i]);
            }
            return sb.ToString();
        }

        private static bool IsHex(char c)
        {
            return (c >= '0' && c <= '9') ||
                   (c >= 'a' && c <= 'f') ||
                   (c >= 'A' && c <= 'F');
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return c - 'A' + 10;
        }

        // Canonical lowercase form of a local Windows path, or null
        // when the identity is not one (URL, bare name, unsaved
        // marker): those keep their exact text. Lexical only, no
        // disk access: "." drops, ".." pops one segment but never
        // above the drive root / UNC share, repeated separators
        // collapse, trailing dots/spaces per segment are stripped
        // the way Win32 strips them.
        private static string NormalizeLocalPath(string identity)
        {
            string path = identity.Replace('/', '\\');
            string prefix;
            string rest;
            // NT object form \??\C:\... (and \??\UNC\...)
            // names the same file as the Win32 form.
            if (path.StartsWith("\\??\\UNC\\",
                    StringComparison.OrdinalIgnoreCase))
                path = "\\\\" + path.Substring(8);
            else if (path.StartsWith("\\??\\",
                         StringComparison.Ordinal) &&
                     path.Length >= 7 && char.IsLetter(path[4]) &&
                     path[5] == ':' && path[6] == '\\')
                path = path.Substring(4);
            if (path.StartsWith("\\\\?\\UNC\\",
                    StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("\\\\.\\UNC\\",
                    StringComparison.OrdinalIgnoreCase))
            {
                // Extended and device UNC forms are the plain
                // UNC share of the same file.
                prefix = "\\\\";
                rest = path.Substring(8);
            }
            else if (path.StartsWith("\\\\?\\",
                    StringComparison.Ordinal))
            {
                rest = path.Substring(4);
                if (rest.Length < 3 || !char.IsLetter(rest[0]) ||
                    rest[1] != ':' || rest[2] != '\\')
                    return null;
                prefix = rest.Substring(0, 3);
                rest = rest.Substring(3);
            }
            else if (path.StartsWith("\\\\.\\", StringComparison.Ordinal) &&
                     path.Length >= 7 && char.IsLetter(path[4]) &&
                     path[5] == ':' && path[6] == '\\')
            {
                // Device form \\.\C:\... is the same file as C:\...
                prefix = path.Substring(4, 3);
                rest = path.Substring(7);
            }
            else if (path.StartsWith("\\\\", StringComparison.Ordinal))
            {
                prefix = "\\\\";
                rest = path.Substring(2);
            }
            else if (path.Length >= 3 && char.IsLetter(path[0]) &&
                     path[1] == ':' && path[2] == '\\')
            {
                prefix = path.Substring(0, 3);
                rest = path.Substring(3);
            }
            else if (path.StartsWith("\\", StringComparison.Ordinal))
            {
                // Root-relative \Docs\Book.xlsx: Win32 is
                // case-insensitive here too; exact-text hashing
                // split it from \docs\book.xlsx.
                prefix = "\\";
                rest = path.Substring(1);
            }
            else if (path.Length >= 2 && char.IsLetter(path[0]) &&
                     path[1] == ':')
            {
                // Drive-relative C:Docs\Book.xlsx (distinct from
                // rooted C:\Docs, so the prefix keeps no slash):
                // still case-insensitive on Win32.
                prefix = path.Substring(0, 2);
                rest = path.Substring(2);
            }
            else if (path.IndexOf('\\') > 0 &&
                     path.Split('\\')[0].IndexOf(':') < 0)
            {
                // Plain relative path (Docs\Sub\..\Book.xlsx):
                // same Win32 case/separator/dot-segment rules
                // as the rooted forms; exact-text hashing split
                // its history by spelling. A bare name (no
                // separator) and scheme forms keep exact text.
                prefix = "";
                rest = path;
            }
            else return null;

            var segments = new System.Collections.Generic.List<string>();
            foreach (string raw in rest.Split('\\'))
            {
                // "." / ".." first: the trailing-dot strip below
                // would erase them before they can resolve.
                string segment = raw.TrimEnd(' ');
                if (segment == ".") continue;
                if (segment == "..")
                {
                    // Never pop the UNC server/share pair. A
                    // relative path keeps leading ".." segments:
                    // they name a parent folder, and dropping
                    // them merged distinct documents.
                    int floor = prefix == "\\\\" ? 2 : 0;
                    if (segments.Count > floor &&
                        segments[segments.Count - 1] != "..")
                        segments.RemoveAt(segments.Count - 1);
                    else if (prefix.Length == 0)
                        segments.Add("..");
                    continue;
                }
                segment = segment.TrimEnd('.', ' ');
                if (segment.Length == 0) continue;
                // NTFS default-stream form (Book.xlsx::$DATA)
                // is the file itself, not another document.
                if (segment.EndsWith("::$DATA",
                        StringComparison.OrdinalIgnoreCase))
                    segment = segment.Substring(
                        0, segment.Length - 7);
                if (segment.Length == 0) continue;
                segments.Add(segment);
            }
            if (prefix == "\\\\" && segments.Count < 2)
                return null; // share-less UNC is not a document path
            if (prefix == "\\\\" && segments.Count >= 2 &&
                AppDataPaths.IsLoopbackServer(segments[0]) &&
                segments[1].Length == 2 &&
                char.IsLetter(segments[1][0]) && segments[1][1] == '$')
            {
                // \\localhost\C$\Docs\Book.xlsx is C:\Docs\Book.xlsx:
                // opening via the loopback admin share split the
                // history from opening the same file directly.
                // A remote server's C$ and a named localhost share
                // are NOT rewritten (guarded in tests).
                prefix = segments[1][0] + ":\\";
                segments.RemoveRange(0, 2);
            }
            return (prefix + string.Join("\\", segments.ToArray()))
                .ToLowerInvariant();
        }

        // True when any path segment has the NTFS 8.3 alias
        // shape: a stem ending in ~<digits> ("ALI~1",
        // "BOOK~12.XLSX"). A literal ~ inside a long name
        // ("a~b") is not an alias and never triggers a
        // disk lookup.
        internal static bool HasShortNameSegment(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            foreach (string segment in path.Split(
                         new[] { '\\', '/' }))
            {
                int dot = segment.IndexOf('.');
                string stem = dot >= 0
                    ? segment.Substring(0, dot) : segment;
                int i = stem.Length;
                while (i > 0 && stem[i - 1] >= '0' &&
                       stem[i - 1] <= '9')
                    i--;
                if (i < stem.Length && i >= 2 &&
                    stem[i - 1] == '~')
                    return true;
            }
            return false;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode,
            SetLastError = true)]
        private static extern uint GetLongPathNameW(
            string shortPath, StringBuilder longPath,
            uint bufferLength);

        // Long form of an existing 8.3 path, or the input
        // unchanged. The final component may be gone (the
        // document was deleted after its history was
        // written): resolve the longest existing ancestor
        // and re-attach the remainder, so deleting history
        // by the short form still finds the long-form key.
        private static string ResolveShortNamePath(string path)
        {
            try
            {
                if (!HasShortNameSegment(path) ||
                    Environment.OSVersion.Platform !=
                        PlatformID.Win32NT)
                    return path;
                string candidate = path.Replace('/', '\\');
                string remainder = "";
                while (candidate.Length > 3)
                {
                    var buffer = new StringBuilder(32768);
                    uint length = GetLongPathNameW(
                        candidate, buffer,
                        (uint)buffer.Capacity);
                    if (length > 0 &&
                        length < buffer.Capacity)
                        return buffer.ToString() + remainder;
                    int cut = candidate.LastIndexOf('\\');
                    if (cut <= 2) break;
                    remainder = candidate.Substring(cut) +
                                remainder;
                    candidate = candidate.Substring(0, cut);
                }
            }
            catch
            {
                // Resolution is best-effort identity help;
                // the lexical key is the fallback.
            }
            return path;
        }

        public static string Sanitize(string docKey)
        {
            string original = string.IsNullOrWhiteSpace(docKey) ? "unnamed" : docKey;
            string safe = LegacySanitize(original);
            // Device keys the legacy stem check missed (CONIN$,
            // COM0/LPT0, superscript COM, spaced "CON .txt"):
            // Windows refuses the history file outright, so the
            // conversation could never be stored. LegacySanitize
            // itself stays byte-identical for migration lookup;
            // the prefix here makes Sanitize hash-suffix it.
            string stem = safe.Split('.')[0].Trim()
                .ToUpperInvariant();
            if (stem == "CONIN$" || stem == "CONOUT$" ||
                stem == "CLOCK$" ||
                stem == "CON" || stem == "PRN" ||
                stem == "AUX" || stem == "NUL" ||
                (stem.Length == 4 &&
                 (stem.StartsWith("COM", StringComparison.Ordinal) ||
                  stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                 ((stem[3] >= '0' && stem[3] <= '9') ||
                  stem[3] == '\u00B9' || stem[3] == '\u00B2' ||
                  stem[3] == '\u00B3')))
                safe = "_" + safe;
            if (string.Equals(safe, original, StringComparison.Ordinal) &&
                !HasHashSuffixShape(safe))
                return safe;
            // A plain key already shaped like a transformed
            // key ("a_b-<12 hex>") would land on that key's
            // history file: reserve the suffix namespace by
            // hash-suffixing the mimic too.
            // The mapping changed the key (invalid chars, trailing
            // dots/spaces, reserved name, truncation): suffix a hash of
            // the original so distinct keys never share a file.
            string hash;
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(original));
                hash = BitConverter.ToString(h, 0, 6).Replace("-", "").ToLowerInvariant();
            }
            int cut = Math.Min(safe.Length, 47);
            if (cut > 0 && char.IsHighSurrogate(safe[cut - 1])) cut--;
            return safe.Substring(0, cut) + "-" + hash;
        }

        // Ends with "-<12 hex>" (either case: history files
        // live on case-insensitive Windows), the shape a
        // transformed key carries.
        private static bool HasHashSuffixShape(string safe)
        {
            if (safe.Length < 13 || safe[safe.Length - 13] != '-')
                return false;
            for (int i = safe.Length - 12; i < safe.Length; i++)
            {
                char c = safe[i];
                bool hex = (c >= '0' && c <= '9') ||
                    (c >= 'a' && c <= 'f') ||
                    (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        /// <summary>Pre-fix mapping. Only for locating/migrating/deleting
        /// history files written by older builds; never for new files.</summary>
        public static string LegacySanitize(string docKey)
        {
            if (string.IsNullOrWhiteSpace(docKey)) docKey = "unnamed";
            // Explicit Windows set, not Path.GetInvalidFileNameChars:
            // history files live on Windows, and the OS-dependent set
            // (Linux allows | : * ? etc.) made the mapping — and its
            // collisions — differ by the OS the code happened to run on.
            var invalid = WindowsInvalidFileNameChars;
            var sb = new StringBuilder();
            foreach (char c in docKey)
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            // Windows strips trailing dots/spaces, so "doc." and "doc"
            // would collide on disk; reserved device names cannot be
            // created at all. Normalize both away.
            string safe = sb.ToString().Trim().TrimEnd('.', ' ');
            if (safe.Length > 60)
            {
                string hash;
                using (var sha = SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(docKey));
                    hash = BitConverter.ToString(h, 0, 6).Replace("-", "").ToLowerInvariant();
                }
                int cut = 50;
                if (cut > 0 && char.IsHighSurrogate(safe[cut - 1])) cut--;
                safe = safe.Substring(0, cut) + "-" + hash;
            }
            if (string.IsNullOrEmpty(safe)) return "unnamed";
            string stem = safe.Split('.')[0].ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL"
                || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT"))
                    && stem[3] >= '1' && stem[3] <= '9'))
                safe = "_" + safe;
            return safe;
        }
    }
}
