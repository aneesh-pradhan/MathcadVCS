using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MathcadVCS.Core;

namespace MathcadVCS.App.UI;

/// <summary>
/// Shows each changed, added or removed plot or picture as a card with its before and after pictures. When both
/// pictures are the same size, the pixels that differ are tinted red in the "after" picture.
/// </summary>
internal sealed class GraphicChangesPanel : FlowLayoutPanel
{
    private const int MaxThumbWidth = 280, MaxThumbHeight = 180;
    private static readonly Color Changed = Color.FromArgb(230, 40, 40);
    private readonly List<Image> _images = [];
    private readonly ToolTip _tip = new();

    public GraphicChangesPanel()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        WrapContents = false;
        FlowDirection = FlowDirection.LeftToRight;
        Padding = new Padding(4);
        BackColor = SystemColors.Window;
    }

    public int Count { get; private set; }

    public void ShowChanges(IReadOnlyList<DiffItem> changes)
    {
        SuspendLayout();
        foreach (Control c in Controls.Cast<Control>().ToList()) c.Dispose();
        Controls.Clear();
        foreach (var img in _images) img.Dispose();
        _images.Clear();
        foreach (var change in changes) Controls.Add(Card(change));
        Count = changes.Count;
        ResumeLayout();
    }

    private Control Card(DiffItem change)
    {
        var kind = change.Any.Kind;
        var (sign, what) = change.Kind switch
        {
            ChangeKind.Added => ("+", "added"),
            ChangeKind.Removed => ("−", "removed"),
            _ => ("~", change.Before!.Graphic is { } g1 && change.After!.Graphic is { } g2 ? WorksheetDiff.DescribeGraphicChange(kind, g1, g2) : "changed"),
        };
        var box = new GroupBox
        {
            Text = $"{sign} {kind} {change.Any.Display}",
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6), Margin = new Padding(4),
        };
        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        table.Controls.Add(new Label { Text = what, AutoSize = true, MaximumSize = new Size(2 * MaxThumbWidth + 12, 0), Padding = new Padding(0, 0, 0, 4) }, 0, 0);
        table.SetColumnSpan(table.GetControlFromPosition(0, 0)!, 2);

        var before = Load(change.Before?.Graphic?.Image);
        var after = Load(change.After?.Graphic?.Image);
        string? note = null;
        Image? marked = null;
        // Only compare pixels when the content changed; a resized picture shows the same image at another size.
        var contentChanged = change.Before?.Graphic?.ContentHash != change.After?.Graphic?.ContentHash
            || change.After?.Graphic?.DataChanged == true;
        if (before is not null && after is not null && contentChanged)
        {
            if (before.Size == after.Size) (marked, note) = MarkDifferences(before, after);
            else note = $"Pictures differ in size ({before.Width}×{before.Height} → {after.Width}×{after.Height} px).";
        }

        table.Controls.Add(Column("Before", change.Before is null ? null : before, change.Before is null ? "(not there)" : "(no picture stored)"), 0, 1);
        table.Controls.Add(Column(marked is null ? "After" : "After (changes in red)", change.After is null ? null : marked ?? after,
            change.After is null ? "(removed)" : "(no picture stored)", original: after), 1, 1);
        if (note is not null)
        {
            var n = new Label { Text = note, AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 4, 0, 0) };
            table.Controls.Add(n, 0, 2);
            table.SetColumnSpan(n, 2);
        }
        box.Controls.Add(table);
        return box;
    }

    private Control Column(string caption, Image? shown, string missing, Image? original = null)
    {
        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 8, 0) };
        col.Controls.Add(new Label { Text = caption, AutoSize = true, Font = new Font(Font, FontStyle.Bold) });
        if (shown is null)
        {
            col.Controls.Add(new Label { Text = missing, AutoSize = false, Size = new Size(160, 60), ForeColor = SystemColors.GrayText, TextAlign = ContentAlignment.MiddleCenter, BorderStyle = BorderStyle.FixedSingle });
            return col;
        }
        var scale = Math.Min(1.0, Math.Min((double)MaxThumbWidth / shown.Width, (double)MaxThumbHeight / shown.Height));
        var pic = new PictureBox
        {
            Image = shown, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, Cursor = Cursors.Hand,
            Size = new Size(Math.Max(16, (int)(shown.Width * scale)) + 2, Math.Max(16, (int)(shown.Height * scale)) + 2),
        };
        _tip.SetToolTip(pic, "Click to open full size");
        pic.Click += (_, _) => OpenFullSize(original ?? shown);
        col.Controls.Add(pic);
        return col;
    }

    private Image? Load(byte[]? bytes)
    {
        if (bytes is null) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            using var decoded = Image.FromStream(ms);
            var copy = new Bitmap(decoded); // independent of the stream
            _images.Add(copy);
            return copy;
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException) { return null; }
    }

    /// <summary>A copy of <paramref name="after"/> with every pixel that differs from <paramref name="before"/> tinted.</summary>
    private (Image? Marked, string Note) MarkDifferences(Image before, Image after)
    {
        using var a = new Bitmap(before);
        var b = new Bitmap(after);
        var rect = new Rectangle(Point.Empty, a.Size);
        var da = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var db = b.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int differing;
        try
        {
            var pa = new int[da.Stride / 4 * a.Height];
            var pb = new int[db.Stride / 4 * b.Height];
            Marshal.Copy(da.Scan0, pa, 0, pa.Length);
            Marshal.Copy(db.Scan0, pb, 0, pb.Length);
            differing = 0;
            for (var i = 0; i < pb.Length; i++)
            {
                if (pa[i] == pb[i]) continue;
                differing++;
                var c = Color.FromArgb(pb[i]);
                // Blend toward red, keeping a hint of the original so lines stay readable.
                pb[i] = Color.FromArgb(255, (c.R + 3 * Changed.R) / 4, (c.G + 3 * Changed.G) / 4, (c.B + 3 * Changed.B) / 4).ToArgb();
            }
            Marshal.Copy(pb, 0, db.Scan0, pb.Length);
        }
        finally
        {
            a.UnlockBits(da);
            b.UnlockBits(db);
        }
        if (differing == 0)
        {
            b.Dispose();
            return (null, "The stored pictures are identical; the change is in settings the picture doesn't show.");
        }
        _images.Add(b);
        var share = 100.0 * differing / (a.Width * a.Height);
        return (b, $"{differing:N0} pixels differ ({(share < 0.1 ? "<0.1" : share.ToString("0.#"))}% of the picture).");
    }

    private static void OpenFullSize(Image image)
    {
        try
        {
            var path = Path.Combine(TempCopies.DefaultDir, $"picture-{Guid.NewGuid():N}.png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            image.Save(path, ImageFormat.Png);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or ExternalException or System.ComponentModel.Win32Exception)
        {
            Log.Error("Opening a picture failed", ex);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var img in _images) img.Dispose();
            _images.Clear();
            _tip.Dispose();
        }
        base.Dispose(disposing);
    }
}
