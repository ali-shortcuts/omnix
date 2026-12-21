using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Ribbon button images. The buttons are size="large" but previously
    /// declared no image at all, so Office rendered a blank icon area
    /// above each label. Images are drawn in code (no binary assets, no
    /// imageMso id guessing) at 32x32 — the large-button size — in the
    /// OMNIX accent, and returned as IPictureDisp for the RibbonX
    /// getImage callback. Bitmaps/pictures are cached for the process
    /// lifetime: Office may re-query after Invalidate() on a language
    /// switch and must never receive a disposed picture.
    /// </summary>
    public static class RibbonImage
    {
        private static readonly Dictionary<string, stdole.IPictureDisp> Cache =
            new Dictionary<string, stdole.IPictureDisp>();
        private static readonly List<Bitmap> KeepAlive = new List<Bitmap>();

        // AxHost.GetIPictureDispFromPicture is protected; this is the
        // standard VSTO bridge to stdole.IPictureDisp.
        private sealed class PictureHost : AxHost
        {
            private PictureHost() : base("") { }
            public static stdole.IPictureDisp FromBitmap(Bitmap bitmap)
            {
                return (stdole.IPictureDisp)GetIPictureDispFromPicture(bitmap);
            }
        }

        /// <summary>Image for a ribbon control id, or null for controls
        /// without one (tab/groups) and on any drawing failure — a ribbon
        /// callback must never throw into Office.</summary>
        public static stdole.IPictureDisp ForControl(string controlId)
        {
            string kind = RibbonLabels.ImageKindFor(controlId);
            if (kind == null) return null;
            lock (Cache)
            {
                stdole.IPictureDisp cached;
                if (Cache.TryGetValue(kind, out cached)) return cached;
                try
                {
                    Bitmap bitmap = Draw(kind);
                    KeepAlive.Add(bitmap);
                    stdole.IPictureDisp picture = PictureHost.FromBitmap(bitmap);
                    Cache[kind] = picture;
                    return picture;
                }
                catch (Exception ex)
                {
                    Logging.Logger.Error("ui", "Ribbon image failed", ex);
                    return null;
                }
            }
        }

        private static Bitmap Draw(string kind)
        {
            var bitmap = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var accent = new SolidBrush(Color.FromArgb(0x6B, 0x46, 0xE5)))
                using (var white = new SolidBrush(Color.White))
                using (var pen = new Pen(Color.White, 2.4f))
                {
                    // Rounded accent tile shared by both buttons.
                    using (var tile = RoundedRect(1, 1, 30, 30, 7))
                        g.FillPath(accent, tile);
                    if (kind == "settings")
                    {
                        // Gear: ring + spokes + hub.
                        for (int i = 0; i < 8; i++)
                        {
                            double a = i * Math.PI / 4.0;
                            g.DrawLine(pen,
                                16 + (float)(Math.Cos(a) * 6.5), 16 + (float)(Math.Sin(a) * 6.5),
                                16 + (float)(Math.Cos(a) * 10.5), 16 + (float)(Math.Sin(a) * 10.5));
                        }
                        g.FillEllipse(white, 10, 10, 12, 12);
                        g.FillEllipse(accent, 13.5f, 13.5f, 5, 5);
                    }
                    else
                    {
                        // Workspace: chat bubble with tail + dots.
                        using (var bubble = RoundedRect(6, 7, 20, 15, 5))
                            g.FillPath(white, bubble);
                        g.FillPolygon(white, new[]
                        {
                            new PointF(11, 21), new PointF(11, 27), new PointF(18, 21)
                        });
                        g.FillEllipse(accent, 10, 12.5f, 3.4f, 3.4f);
                        g.FillEllipse(accent, 14.3f, 12.5f, 3.4f, 3.4f);
                        g.FillEllipse(accent, 18.6f, 12.5f, 3.4f, 3.4f);
                    }
                }
            }
            return bitmap;
        }

        private static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
        {
            var path = new GraphicsPath();
            path.AddArc(x, y, r * 2, r * 2, 180, 90);
            path.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
            path.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
