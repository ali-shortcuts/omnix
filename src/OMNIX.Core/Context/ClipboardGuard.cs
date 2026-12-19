using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using OMNIX.Core.Tools;

namespace OMNIX.Core.Context
{
    /// <summary>
    /// Clipboard preservation around captures that must go through the
    /// Windows clipboard (Excel Range.CopyPicture, Word
    /// Range.CopyAsPicture). The clipboard belongs to the user: snapshot
    /// every format first, capture, then restore — or do not capture at
    /// all when the snapshot cannot guarantee restoration (locked
    /// clipboard, unrestorable format, oversized payload). The decision
    /// rules are pure and tested in VisualLoop.DecideClipboardCapture;
    /// this class is only the WPF mechanics. PowerPoint Slide.Export and
    /// Excel Chart.Export never touch the clipboard and need no guard.
    ///
    /// Must run on the Office UI (STA) thread, like every adapter call.
    /// </summary>
    public static class ClipboardGuard
    {
        /// <summary>
        /// Run <paramref name="capture"/> only if the user's clipboard can
        /// be restored afterwards; restore happens even when capture
        /// throws. Returns false when capture was skipped to protect the
        /// clipboard (caller falls back to the structural check).
        /// </summary>
        public static bool TryCapturePreservingClipboard(Action capture, string host)
        {
            if (capture == null) return false;

            System.Windows.DataObject snapshot;
            var decision = TrySnapshot(out snapshot);
            if (!decision.MayCapture)
            {
                Logging.Logger.Gateway("Clipboard guard (" + host +
                    "): capture skipped, clipboard preserved (" + decision.Reason + ").");
                return false;
            }

            try
            {
                capture();
                return true;
            }
            finally
            {
                Restore(decision.Restore, snapshot, host);
            }
        }

        private static ClipboardCaptureDecision TrySnapshot(
            out System.Windows.DataObject snapshot)
        {
            snapshot = null;
            System.Windows.IDataObject data;
            try
            {
                data = GetDataObjectWithRetry();
            }
            catch (Exception ex)
            {
                // Locked by another app (COMException CLIPBRD_E_CANT_OPEN)
                // or otherwise unreadable: contents unknown, never clobber.
                Logging.Logger.Gateway("Clipboard guard: snapshot read failed (" +
                    ex.GetType().Name + "); capture will be skipped.");
                return VisualLoop.DecideClipboardCapture(false, false, 0, 0, false);
            }

            string[] formats;
            try
            {
                formats = data != null ? data.GetFormats(false) : null;
            }
            catch
            {
                return VisualLoop.DecideClipboardCapture(false, false, 0, 0, false);
            }
            if (formats == null || formats.Length == 0)
                return VisualLoop.DecideClipboardCapture(true, true, 0, 0, false);

            var copy = new System.Windows.DataObject();
            int restorable = 0, unrestorable = 0;
            long totalBytes = 0;
            foreach (string format in formats)
            {
                if (VisualLoop.IsTransientClipboardFormat(format)) continue;
                object value;
                try
                {
                    // autoConvert=false: snapshot the native format only;
                    // converted duplicates (e.g. Text for UnicodeText) are
                    // re-derived by Windows on paste.
                    value = data.GetData(format, false);
                }
                catch
                {
                    value = null;
                }
                object detached = Detach(value, ref totalBytes);
                if (detached == null)
                {
                    unrestorable++;
                    continue;
                }
                if (totalBytes > VisualLoop.MaxClipboardSnapshotBytes)
                    return VisualLoop.DecideClipboardCapture(true, false, restorable, unrestorable, true);
                try
                {
                    copy.SetData(format, detached, false);
                    restorable++;
                }
                catch
                {
                    unrestorable++;
                }
            }

            var decision = VisualLoop.DecideClipboardCapture(
                true, false, restorable, unrestorable, false);
            if (decision.MayCapture) snapshot = copy;
            return decision;
        }

        /// <summary>Detach a clipboard payload from its (delayed-rendering)
        /// source so it survives the capture overwriting the clipboard.
        /// Returns null for payloads we cannot faithfully restore.</summary>
        private static object Detach(object value, ref long totalBytes)
        {
            if (value == null) return null;

            string text = value as string;
            if (text != null)
            {
                totalBytes += (long)text.Length * 2;
                return text;
            }
            string[] files = value as string[];
            if (files != null)
            {
                foreach (string file in files) totalBytes += ((file ?? "").Length + 1) * 2L;
                return (string[])files.Clone();
            }
            byte[] bytes = value as byte[];
            if (bytes != null)
            {
                totalBytes += bytes.Length;
                return (byte[])bytes.Clone();
            }
            var stream = value as Stream;
            if (stream != null)
            {
                try
                {
                    if (stream.CanSeek) stream.Position = 0;
                    using (var buffer = new MemoryStream())
                    {
                        var chunk = new byte[81920];
                        int read;
                        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                        {
                            totalBytes += read;
                            if (totalBytes > VisualLoop.MaxClipboardSnapshotBytes) return null;
                            buffer.Write(chunk, 0, read);
                        }
                        return new MemoryStream(buffer.ToArray());
                    }
                }
                catch { return null; }
            }
            var bitmap = value as System.Windows.Media.Imaging.BitmapSource;
            if (bitmap != null)
            {
                totalBytes += (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
                if (totalBytes > VisualLoop.MaxClipboardSnapshotBytes) return null;
                var clone = bitmap.Clone();
                clone.Freeze();
                return clone;
            }
            // Other payloads (e.g. a live OLE object) cannot be detached
            // faithfully; count as unrestorable so capture is skipped
            // rather than destroying the user's copy.
            return null;
        }

        private static void Restore(ClipboardRestoreAction action,
            System.Windows.DataObject snapshot, string host)
        {
            if (action == ClipboardRestoreAction.None) return;
            int failed = 0;
            while (true)
            {
                try
                {
                    if (action == ClipboardRestoreAction.Clear)
                        System.Windows.Clipboard.Clear();
                    else
                        // copy=true flushes to the clipboard so the data
                        // survives OMNIX/Office exiting.
                        System.Windows.Clipboard.SetDataObject(snapshot, true);
                    return;
                }
                catch (Exception ex)
                {
                    failed++;
                    if (!VisualLoop.ShouldRetryClipboardRestore(failed))
                    {
                        Logging.Logger.Error("ui",
                            "Clipboard guard (" + host + "): restore failed after " +
                            failed + " attempts; capture image may remain on clipboard.", ex);
                        return;
                    }
                    Thread.Sleep(30);
                }
            }
        }

        private static System.Windows.IDataObject GetDataObjectWithRetry()
        {
            int failed = 0;
            while (true)
            {
                try { return System.Windows.Clipboard.GetDataObject(); }
                catch
                {
                    failed++;
                    if (!VisualLoop.ShouldRetryClipboardRestore(failed)) throw;
                    Thread.Sleep(30);
                }
            }
        }
    }
}
