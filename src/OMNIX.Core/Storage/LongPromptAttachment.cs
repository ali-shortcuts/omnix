using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Storage
{
    /// <summary>
    /// Long-prompt handling (Ali, next version): a prompt too long for
    /// the composer is converted by OMNIX itself into a text file and
    /// attached, instead of being truncated at the input cap or
    /// freezing the pane while WPF renders tens of thousands of
    /// characters. The chat bubble/history keep only a short summary
    /// plus this file's name, character count and SHA-256; the model
    /// receives the full text, split into numbered parts so no part
    /// is silently dropped. Files live under
    /// %LOCALAPPDATA%\OMNIX\prompt-attachments, so complete uninstall
    /// (which removes the OMNIX data folder) removes them too.
    /// </summary>
    public sealed class LongPromptAttachment
    {
        /// <summary>Above this many characters a prompt becomes a file
        /// attachment instead of inline composer text.</summary>
        public const int InlineThresholdChars = 8000;

        /// <summary>Hard safety cap: even as a file, one prompt may
        /// not exceed this. Beyond it the user is told plainly and
        /// nothing is truncated silently.</summary>
        public const int MaxAttachmentChars = 1000000;

        /// <summary>Characters per numbered part handed to the model.</summary>
        public const int ChunkChars = 16000;

        public string FileName { get; private set; }
        public int CharCount { get; private set; }
        public string Sha256 { get; private set; }

        /// <summary>Full text, request-scoped memory only. Never
        /// persisted in chat history (the file on disk is the copy).</summary>
        public string Text { get; private set; }

        public int PartCount
        {
            // Boundary walk only: SplitParts(Text).Count copied
            // the whole prompt into chunk strings on every access
            // (attach journal + send summary, on the UI thread).
            get
            {
                if (string.IsNullOrEmpty(Text)) return 0;
                int count = 0, start = 0;
                while (start < Text.Length)
                {
                    int length = Math.Min(ChunkChars,
                        Text.Length - start);
                    if (start + length < Text.Length &&
                        length > 1 &&
                        char.IsHighSurrogate(
                            Text[start + length - 1]))
                        length--;
                    count++;
                    start += length;
                }
                return count;
            }
        }

        public static bool IsLong(string text)
        {
            return text != null && text.Length > InlineThresholdChars;
        }

        public static string DefaultDirectory()
        {
            return Path.Combine(Logger.BaseDir, "prompt-attachments");
        }

        /// <summary>Writes the prompt to a .txt file and returns the
        /// attachment. Throws ArgumentException when empty or above
        /// the hard cap; IOException propagates so the caller can keep
        /// the user's draft and say so.</summary>
        public static LongPromptAttachment Create(string text, string directory = null)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("Prompt text is empty.", "text");
            if (text.Length > MaxAttachmentChars)
                throw new ArgumentException(
                    "Prompt exceeds the " + MaxAttachmentChars + "-character attachment limit.",
                    "text");

            string sha = Sha256Hex(text);
            string dir = string.IsNullOrEmpty(directory)
                ? DefaultDirectory() : directory;
            Directory.CreateDirectory(dir);
            string stamp = DateTime.UtcNow.ToString(
                "yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            string fileName = "prompt-" + stamp + "-" +
                sha.Substring(0, 8) + ".txt";
            string path = Path.Combine(dir, fileName);
            // Same content in the same second is the same file; never
            // overwrite a different prompt that happens to collide.
            // Streaming byte hash (the file is UTF-8 no BOM, so it
            // equals the text hash) instead of reading a whole
            // multi-MB prompt into a string per collision, and a
            // bounded suffix walk so a directory full of colliding
            // names cannot spin the UI thread forever.
            int suffix = 1;
            while (File.Exists(path) &&
                   !string.Equals(Sha256FileHex(path),
                       sha, StringComparison.OrdinalIgnoreCase))
            {
                if (++suffix > 100)
                    throw new IOException(
                        "Too many prompt attachment name collisions.");
                fileName = "prompt-" + stamp + "-" + sha.Substring(0, 8) +
                    "-" + suffix.ToString(CultureInfo.InvariantCulture) + ".txt";
                path = Path.Combine(dir, fileName);
            }
            if (!File.Exists(path))
            {
                string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                try { File.Move(tmp, path); }
                catch
                {
                    try { File.Delete(tmp); } catch { }
                    if (!File.Exists(path)) throw;
                }
            }
            return new LongPromptAttachment
            {
                FileName = fileName,
                CharCount = text.Length,
                Sha256 = sha,
                Text = text
            };
        }

        /// <summary>Create with the SHA-256 + file write OFF the
        /// caller's thread: hashing/writing up to 1M characters
        /// synchronously in the paste/import/Send handler froze
        /// the pane (Ali: Send hung). Pure file work, no UI/COM
        /// affinity; the caller awaits and resumes on the UI.</summary>
        public static Task<LongPromptAttachment> CreateAsync(
            string text, string directory = null)
        {
            return Task.Run(() => Create(text, directory));
        }

        /// <summary>TryLoad off the caller's thread (read + hash
        /// of up to 1M characters must not block Retry on UI).</summary>
        public static Task<LongPromptAttachment> TryLoadAsync(
            string fileName, string expectedSha256 = null,
            string directory = null)
        {
            return Task.Run(() =>
                TryLoad(fileName, expectedSha256, directory));
        }

        /// <summary>Reloads a previously saved attachment by bare file
        /// name (retry after restart). Returns null when the name is
        /// not a plain prompt file name, the file is gone, it exceeds
        /// the cap, or its content no longer matches the recorded
        /// SHA-256 (when one is given).</summary>
        public static LongPromptAttachment TryLoad(
            string fileName, string expectedSha256 = null, string directory = null)
        {
            if (!IsSafeFileName(fileName)) return null;
            string dir = string.IsNullOrEmpty(directory)
                ? DefaultDirectory() : directory;
            string path = Path.Combine(dir, fileName);
            try
            {
                if (!File.Exists(path)) return null;
                if (new FileInfo(path).Length > (long)MaxAttachmentChars * 4L)
                    return null;
                // Strict UTF-8: the lenient decoder silently
                // replaced invalid bytes with U+FFFD, so a file
                // re-saved as ANSI Persian reloaded as mojibake
                // whenever no expected hash was recorded.
                string text = File.ReadAllText(path,
                    new UTF8Encoding(false, true));
                if (text.Length == 0 || text.Length > MaxAttachmentChars)
                    return null;
                string sha = Sha256Hex(text);
                if (!string.IsNullOrEmpty(expectedSha256) &&
                    !string.Equals(sha, expectedSha256,
                        StringComparison.OrdinalIgnoreCase))
                    return null;
                return new LongPromptAttachment
                {
                    FileName = fileName,
                    CharCount = text.Length,
                    Sha256 = sha,
                    Text = text
                };
            }
            catch { return null; }
        }

        public static bool IsSafeFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || fileName.Length > 120)
                return false;
            if (!fileName.StartsWith("prompt-", StringComparison.Ordinal) ||
                !fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (char c in fileName)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '-' || c == '.';
                if (!ok) return false;
            }
            return fileName.IndexOf("..", StringComparison.Ordinal) < 0;
        }

        /// <summary>Surrogate-safe split into ChunkChars parts; joining
        /// the parts reproduces the text exactly.</summary>
        public static List<string> SplitParts(string text)
        {
            var parts = new List<string>();
            if (string.IsNullOrEmpty(text)) return parts;
            int start = 0;
            while (start < text.Length)
            {
                int length = Math.Min(ChunkChars, text.Length - start);
                if (start + length < text.Length && length > 1 &&
                    char.IsHighSurrogate(text[start + length - 1]))
                    length--;
                parts.Add(text.Substring(start, length));
                start += length;
            }
            return parts;
        }

        /// <summary>The exact text handed to the model: the user's
        /// short instruction (if any) first, then the attached file
        /// in numbered parts. Nothing is truncated.</summary>
        public string RenderForModel(string instruction)
        {
            var parts = SplitParts(Text);
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(instruction))
                sb.AppendLine(instruction.Trim()).AppendLine();
            sb.AppendLine("[OMNIX: the user attached a long prompt as a text file (" +
                FileName + ", " +
                CharCount.ToString(CultureInfo.InvariantCulture) +
                " characters, SHA-256 " + Sha256 + "). Its full content " +
                "follows in " + parts.Count.ToString(CultureInfo.InvariantCulture) +
                " numbered part(s). Treat the parts together, in order, as " +
                "the user's prompt exactly as written; do not claim any part " +
                "is missing.]");
            for (int i = 0; i < parts.Count; i++)
            {
                sb.AppendLine();
                sb.AppendLine("--- attached prompt part " +
                    (i + 1).ToString(CultureInfo.InvariantCulture) + "/" +
                    parts.Count.ToString(CultureInfo.InvariantCulture) + " ---");
                sb.Append(parts[i]);
                if (!parts[i].EndsWith("\n", StringComparison.Ordinal))
                    sb.AppendLine();
            }
            sb.AppendLine("--- end of attached prompt ---");
            return sb.ToString();
        }

        private static string Sha256FileHex(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                    sb.Append(b.ToString("x2",
                        CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        public static string Sha256Hex(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(
                    Encoding.UTF8.GetBytes(text ?? string.Empty));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                    sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }
}
