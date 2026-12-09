namespace AimDNA.Starter;

/// <summary>
/// Draws a crisp tray / header icon (mouse tip + accent) without external assets.
/// </summary>
internal static class AppTrayIcon
{
    public static Icon Create(int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

            var pad = size * 0.08f;
            var rect = new RectangleF(pad, pad, size - pad * 2, size - pad * 2);

            // Slightly lifted dark tile so it remains visible on Win11 dark tray.
            using (var bg = new SolidBrush(Color.FromArgb(48, 52, 64)))
            using (var path = RoundedRect(rect, size * 0.22f))
            {
                g.FillPath(bg, path);
            }

            using (var border = new Pen(Color.FromArgb(76, 132, 255), Math.Max(1f, size * 0.05f)))
            using (var path = RoundedRect(rect, size * 0.22f))
            {
                g.DrawPath(border, path);
            }

            var tipX = size * 0.30f;
            var tipY = size * 0.22f;
            var points = new[]
            {
                new PointF(tipX, tipY),
                new PointF(tipX, tipY + size * 0.52f),
                new PointF(tipX + size * 0.16f, tipY + size * 0.40f),
                new PointF(tipX + size * 0.28f, tipY + size * 0.58f),
                new PointF(tipX + size * 0.36f, tipY + size * 0.52f),
                new PointF(tipX + size * 0.22f, tipY + size * 0.34f),
                new PointF(tipX + size * 0.42f, tipY + size * 0.34f)
            };

            using (var fill = new SolidBrush(Color.FromArgb(232, 236, 244)))
            using (var outline = new Pen(Color.FromArgb(18, 20, 26), Math.Max(1f, size * 0.04f)))
            {
                g.FillPolygon(fill, points);
                g.DrawPolygon(outline, points);
            }

            var dotR = size * 0.09f;
            using var accent = new SolidBrush(Color.FromArgb(76, 132, 255));
            g.FillEllipse(accent, tipX + size * 0.02f, tipY + size * 0.02f, dotR * 2, dotR * 2);
        }

        var hIcon = bmp.GetHicon();
        using var tmp = Icon.FromHandle(hIcon);
        var icon = (Icon)tmp.Clone();
        DestroyIcon(hIcon);
        return icon;
    }

    public static Image CreateBitmap(int size = 32)
    {
        using var icon = Create(size);
        return icon.ToBitmap();
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var diameter = radius * 2;
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern bool DestroyIcon(IntPtr handle);
}
