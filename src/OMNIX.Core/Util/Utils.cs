using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace OMNIX.Core.Util
{
    /// <summary>Opens URLs/mailto with the OS default handler (spec Section 8 requirement: UseShellExecute=true).</summary>
    public static class ProcessLauncher
    {
        // True only when the OS handler was actually started: the
        // markdown click particle used to record opened=true even
        // for links refused here (metadata host, credentials).
        /// <summary>The one link-openability predicate, shared
        /// by the markdown renderer and this launcher: a link
        /// the launcher would refuse (embedded credentials,
        /// metadata host, hostless, mailto with prefilled
        /// headers) must never render as a clickable dead link
        /// with the credentials in its tooltip.</summary>
        public static bool IsOpenable(string url)
        {
            Uri uri;
            return IsOpenable(url, out uri);
        }

        public static bool IsOpenable(string url, out Uri uri)
        {
            uri = null;
            if (string.IsNullOrWhiteSpace(url)) return false;
            string trimmed = url.Trim();
            bool allowed = Uri.TryCreate(trimmed, UriKind.Absolute, out uri) &&
                string.IsNullOrEmpty(uri.UserInfo) &&
                !HasControlOrSpace(trimmed);
            if (allowed && string.Equals(uri.Scheme, Uri.UriSchemeMailto,
                    StringComparison.OrdinalIgnoreCase))
            {
                // One plain address only: model links must not prefill
                // subject/body/cc in the user's mail client.
                allowed = System.Text.RegularExpressions.Regex.IsMatch(
                    trimmed.Substring(uri.Scheme.Length + 1),
                    @"^[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}$");
            }
            else if (allowed)
            {
                allowed = (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
                          uri.Host.Length > 0 &&
                          !Security.EndpointPolicy.IsMetadataHost(uri.Host);
            }
            return allowed;
        }

        /// <summary>True only when the shell actually launched the
        /// target, so callers can show a failure instead of silence.
        /// Open is the same truthful outcome (markdown click
        /// particle records it).</summary>
        public static bool TryOpen(string url) { return Open(url); }

        public static bool Open(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            // Defense in depth at the shell boundary itself: model output
            // reaches this via markdown links, so only web/mail targets
            // may ever reach UseShellExecute (no file:, ms-* handlers,
            // UNC paths or executables), and never with embedded
            // credentials disguising the real host.
            Uri uri;
            string trimmed = url.Trim();
            bool allowed = IsOpenable(trimmed, out uri);
            if (!allowed)
            {
                Logging.Logger.Error("ui", "Refused to open non-web link.", null);
                Logging.RuntimeDiagnosticJournal.Ui("open_link_outcome",
                    "outcome=refused;scheme=" +
                    (uri != null ? uri.Scheme : "unknown"));
                return false;
            }
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = trimmed,
                    UseShellExecute = true
                };
                using (Process.Start(psi)) { }
                Logging.RuntimeDiagnosticJournal.Ui("open_link_outcome",
                    "outcome=opened;scheme=" + uri.Scheme +
                    (string.IsNullOrEmpty(uri.Host)
                        ? "" : ";host=" + uri.Host));
                return true;
            }
            catch (Exception ex)
            {
                // Scheme/host only: the full model-supplied URL can
                // carry query tokens and must never reach the log.
                Logging.Logger.Error("ui", "Could not open link scheme=" +
                    uri.Scheme + " host=" + uri.Host, ex);
                Logging.RuntimeDiagnosticJournal.Ui("open_link_outcome",
                    "outcome=failed;type=" + ex.GetType().Name);
                return false;
            }
        }

        private static bool HasControlOrSpace(string value)
        {
            foreach (char c in value)
                if (c <= ' ' || c == 0x7f) return true;
            return false;
        }
    }

    /// <summary>
    /// Vision capture helper (spec Section 6): produces PNG bytes in memory.
    /// Excel Chart.Export / PowerPoint Slide.Export REQUIRE a temporary file path —
    /// we use one temp file and delete it immediately (no unnecessary temp files left on disk).
    /// </summary>
    public static class TempImageCapture
    {
        public static byte[] FromExporter(Action<string> exportToPath)
        {
            string dir = Path.Combine(Path.GetTempPath(), "OMNIX");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "omnix-capture-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                exportToPath(path);
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= 0 || info.Length > ImageNormalizer.MaxOutputBytes)
                    throw new InvalidDataException("Office capture exceeded the 20 MB OMNIX safety limit.");
                byte[] bytes = File.ReadAllBytes(path);
                ImageNormalizer.ValidatePngBytes(bytes, "Office capture");
                return bytes;
            }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
    }

    /// <summary>
    /// Normalizes disk image uploads to actual PNG bytes before they enter ChatRequest.ImageAttachment.
    /// The old UI accepted JPG/JPEG/BMP but provider adapters label PngBytes as image/png; sending
    /// arbitrary source bytes with that MIME type is incorrect and can produce provider-specific
    /// failures. Decode + re-encode also verifies that the selected file is a real supported image.
    /// Pixel/dimension/output caps prevent ordinary compressed-image bombs from allocating without
    /// a clear upper bound inside Excel/Word/PowerPoint.
    /// </summary>
    public static class ImageNormalizer
    {
        // Machine codes in Exception.Data so the UI can show a
        // localized reason; the English Message is log-only and
        // used to be shown verbatim in the Persian pane.
        public const string CodeTooLarge = "image_too_large";
        public const string CodeInvalid = "image_invalid";
        public const string CodeMissing = "image_missing";

        private static InvalidDataException Coded(string code, string message)
        {
            var ex = new InvalidDataException(message);
            ex.Data["OmnixCode"] = code;
            return ex;
        }

        public const long MaxInputBytes = 20L * 1024L * 1024L;
        public const long MaxOutputBytes = 20L * 1024L * 1024L;
        public const long MaxPixels = 24L * 1024L * 1024L;
        public const int MaxDimension = 10000;

        public static byte[] LoadFileAsPng(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw Coded(CodeMissing, "Selected image file does not exist.");

            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxInputBytes)
                throw Coded(CodeTooLarge, "Image must be between 1 byte and 20 MB.");

            try
            {
                // The input stream must stay open until the PNG is encoded:
                // with DelayCreation the frame's pixels are not decoded at
                // Create time, and encoding after the stream closed throws
                // COMException from WIC (CI image-normalization failure).
                // Bounded byte read first: the length check above
                // races a growing file, and decoding straight from
                // the file stream could then allocate unbounded
                // memory inside Office. Cap re-checked on bytes read.
                byte[] raw;
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var ms = new MemoryStream())
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = file.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (ms.Length + read > MaxInputBytes)
                            throw Coded(CodeTooLarge,
                                "Image must be between 1 byte and 20 MB.");
                        ms.Write(buffer, 0, read);
                    }
                    raw = ms.ToArray();
                }
                if (raw.Length == 0)
                    throw Coded(CodeInvalid, "Image file is empty.");
                using (var input = new MemoryStream(raw))
                {
                    // DelayCreation: dimensions are checked BEFORE the
                    // pixels decode, so a small compressed image cannot
                    // allocate hundreds of MB inside Office first.
                    var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                        input,
                        System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat |
                        System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                        System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    if (decoder.Frames == null || decoder.Frames.Count == 0)
                        throw Coded(CodeInvalid, "The selected file contains no decodable image frame.");
                    var frame = decoder.Frames[0];

                    ValidateDimensions(frame.PixelWidth, frame.PixelHeight);

                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
                    using (var output = new MemoryStream())
                    {
                        encoder.Save(output);
                        if (output.Length <= 0 || output.Length > MaxOutputBytes)
                            throw Coded(CodeTooLarge, "Normalized PNG exceeds the 20 MB OMNIX safety limit.");
                        byte[] bytes = output.ToArray();
                        ValidatePngBytes(bytes, "normalized image");
                        return bytes;
                    }
                }
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (NotSupportedException)
            {
                throw Coded(CodeInvalid, "Unsupported or invalid image format. Use PNG, JPEG or BMP.");
            }
            catch (Exception ex)
            {
                throw Coded(CodeInvalid, "The selected image could not be decoded safely: " + ex.GetType().Name + ".");
            }
        }

        public static void ValidatePngBytes(byte[] bytes, string source)
        {
            if (bytes == null || bytes.Length < 8)
                throw new InvalidDataException((source ?? "Image") + " did not produce valid PNG data.");
            byte[] sig = { 137, 80, 78, 71, 13, 10, 26, 10 };
            for (int i = 0; i < sig.Length; i++)
                if (bytes[i] != sig[i])
                    throw new InvalidDataException((source ?? "Image") + " did not produce valid PNG data.");
            if (bytes.LongLength > MaxOutputBytes)
                throw new InvalidDataException((source ?? "Image") + " exceeds the 20 MB OMNIX safety limit.");
        }

        private static void ValidateDimensions(int width, int height)
        {
            if (width <= 0 || height <= 0)
                throw Coded(CodeInvalid, "Image dimensions are invalid.");
            if (width > MaxDimension || height > MaxDimension)
                throw Coded(CodeTooLarge, "Image dimensions exceed the 10,000-pixel OMNIX safety limit.");
            long pixels = (long)width * (long)height;
            if (pixels > MaxPixels)
                throw Coded(CodeTooLarge, "Image exceeds the 24-megapixel OMNIX safety limit.");
        }
    }

    /// <summary>Small string helpers.</summary>
    public static class TextUtil
    {
        public static string Truncate(string s, int maxChars)
        {
            if (s == null || maxChars <= 0) return string.Empty;
            if (s.Length <= maxChars) return s;
            int cut = maxChars;
            if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
            return s.Substring(0, cut) + Environment.NewLine + "…[TRUNCATED]";
        }

        public static string YesNo(bool b) { return b ? "yes" : "no"; }
    }
}
