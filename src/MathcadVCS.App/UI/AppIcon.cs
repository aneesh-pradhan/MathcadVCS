using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MathcadVCS.App.UI;

/// <summary>Draws the tray icon at runtime so the repo carries no binary assets.</summary>
internal static class AppIcon
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public static Icon Create(Color accent)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var bg = new SolidBrush(accent);
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var font = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fg = new SolidBrush(Color.White);
            var size = g.MeasureString("M", font);
            g.DrawString("M", font, fg, (32 - size.Width) / 2 + 0.5f, (32 - size.Height) / 2);
            // small "history" tick at lower right
            using var pen = new Pen(Color.White, 2.2f);
            g.DrawArc(pen, 19, 19, 10, 10, 200, 250);
        }
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    public static readonly Color Ok = Color.FromArgb(0x1f, 0x6f, 0xb2);
    public static readonly Color Paused = Color.FromArgb(0x80, 0x80, 0x80);
    public static readonly Color Alert = Color.FromArgb(0xc2, 0x3b, 0x22);
}
