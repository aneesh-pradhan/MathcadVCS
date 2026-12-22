using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using MathcadVCS.Core;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace XmcdHistory;

/// <summary>Turns a changed plot or picture into a card. Pixels that differ are marked if both pictures have the same size.</summary>
internal static class PictureLoader
{
    private sealed record Pixels(int[] Data, int Width, int Height);

    public static async Task<PictureCard> CardAsync(DiffItem change)
    {
        var (before, after) = (change.Before?.Graphic, change.After?.Graphic);
        var (a, b) = (await DecodeAsync(before?.Image), await DecodeAsync(after?.Image));
        var (marked, note) = (false, "");
        // Only compare pixels when the content changed; a resized picture shows the same image at another size.
        if (a is not null && b is not null && (before!.ContentHash != after!.ContentHash || after.DataChanged))
        {
            if (a.Width == b.Width && a.Height == b.Height)
            {
                var differing = await Task.Run(() => PictureDiff.Mark(a.Data, b.Data));
                (marked, note) = (differing > 0, PictureDiff.Describe(differing, b.Data.Length));
            }
            else note = $"The pictures differ in size ({a.Width}×{a.Height} → {b.Width}×{b.Height} px).";
        }
        var kind = change.Any.Kind;
        return new PictureCard
        {
            Title = $"{char.ToUpperInvariant(kind[0])}{kind[1..]} {change.Any.Display}",
            What = change.Kind switch
            {
                ChangeKind.Added => "Added",
                ChangeKind.Removed => "Removed",
                _ => before is not null && after is not null ? WorksheetDiff.DescribeGraphicChange(kind, before, after) : "Changed",
            },
            Before = Bitmap(a), After = Bitmap(b), BeforeFile = before?.Image, AfterFile = after?.Image,
            BeforeMissing = change.Before is null ? "Not there" : "No picture stored",
            AfterMissing = change.After is null ? "Removed" : "No picture stored",
            AfterCaption = marked ? "After (changes in red)" : "After",
            Note = note,
        };
    }

    private static async Task<Pixels?> DecodeAsync(byte[]? file)
    {
        if (file is null) return null;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(file.AsBuffer());
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return new Pixels(MemoryMarshal.Cast<byte, int>(data.DetachPixelData()).ToArray(), (int)decoder.PixelWidth, (int)decoder.PixelHeight);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException) { return null; } // not a picture Windows can read
    }

    private static WriteableBitmap? Bitmap(Pixels? p)
    {
        if (p is null) return null;
        var bitmap = new WriteableBitmap(p.Width, p.Height);
        MemoryMarshal.AsBytes(p.Data.AsSpan()).ToArray().CopyTo(bitmap.PixelBuffer);
        bitmap.Invalidate();
        return bitmap;
    }
}
