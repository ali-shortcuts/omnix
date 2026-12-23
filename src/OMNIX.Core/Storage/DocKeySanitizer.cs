using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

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
            bool isLocalPath = (identity.Length >= 3 && char.IsLetter(identity[0])
                    && identity[1] == ':' && (identity[2] == '\\' || identity[2] == '/'))
                || identity.StartsWith("\\\\", StringComparison.Ordinal);
            if (isLocalPath)
                identity = identity.Replace('/', '\\').TrimEnd('\\', '.').ToLowerInvariant();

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

        public static string Sanitize(string docKey)
        {
            string original = string.IsNullOrWhiteSpace(docKey) ? "unnamed" : docKey;
            string safe = LegacySanitize(original);
            if (string.Equals(safe, original, StringComparison.Ordinal))
                return safe;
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
