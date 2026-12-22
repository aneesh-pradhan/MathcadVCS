namespace MathcadVCS.Core;

/// <summary>Marks what differs between two pictures of the same size, given as 32-bit pixels (0xAARRGGBB).</summary>
public static class PictureDiff
{
    private const int Red = 230, Green = 40, Blue = 40;

    /// <summary>
    /// Tints every pixel of <paramref name="after"/> that differs from <paramref name="before"/> red, keeping a hint of
    /// the original so lines stay readable.
    /// </summary>
    /// <returns>Number of pixels that differ.</returns>
    public static int Mark(ReadOnlySpan<int> before, Span<int> after)
    {
        if (before.Length != after.Length) throw new ArgumentException("The pictures differ in size.");
        var differing = 0;
        for (var i = 0; i < after.Length; i++)
        {
            var c = after[i];
            if (before[i] == c) continue;
            differing++;
            after[i] = 0xFF << 24 | Blend(c >> 16, Red) << 16 | Blend(c >> 8, Green) << 8 | Blend(c, Blue);
        }
        return differing;

        static int Blend(int original, int tint) => ((original & 0xFF) + 3 * tint) / 4;
    }

    public static string Describe(int differing, int pixels)
    {
        if (differing == 0) return "The stored pictures are identical; the change is in settings the picture doesn't show.";
        var share = 100.0 * differing / pixels;
        return $"{differing:N0} pixels differ ({(share < 0.1 ? "<0.1" : share.ToString("0.#"))}% of the picture).";
    }
}
