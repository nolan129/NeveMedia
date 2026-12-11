namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Tightly packed, top-down BGRA pixels. Input buffers are owned by the caller and must not be mutated.</summary>
public sealed class ScrollFrame
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }
    public int Stride => checked(Width * 4);
    public ScrollFrame(int width, int height, byte[] pixels)
    {
        if (width < 1 || height < 1 || pixels.Length != checked(width * height * 4))
            throw new ArgumentException("Invalid BGRA frame dimensions.");
        Width = width; Height = height; Pixels = pixels;
    }
}

public sealed record ScrollSlice(ScrollFrame Frame, int Start, int Count);

/// <summary>Persistent row slices avoid copying the growing full-resolution image on each wheel event.</summary>
public sealed record ScrollStitchState(ScrollFrame Previous, IReadOnlyList<ScrollSlice> Slices, int Height, int Limit)
{
    public bool AtLimit => Height >= Limit;
}

public sealed record ScrollStitchResult(ScrollStitchState State, bool Appended, int Shift, int Header, int Footer);

/// <summary>Pure BGRA stitching, with no WPF, screen capture, clock, or mutable global state.</summary>
public static class ScrollStitcher
{
    public const int MaximumHeight = 30000;
    public static ScrollStitchState Start(ScrollFrame first, int limit = MaximumHeight)
    {
        if (limit is < 1 or > MaximumHeight) throw new ArgumentOutOfRangeException(nameof(limit));
        int height = Math.Min(first.Height, limit);
        return new(first, Array.AsReadOnly(new[] { new ScrollSlice(first, 0, height) }), height, limit);
    }

    public static ScrollStitchResult Append(ScrollStitchState state, ScrollFrame next)
    {
        var previous = state.Previous;
        if (next.Width != previous.Width || next.Height != previous.Height) throw new ArgumentException("Frame dimensions changed.");
        ScrollStitchResult Skip() => new(state, false, 0, 0, 0);
        if (state.AtLimit) return Skip();
        int height = next.Height, stride = next.Stride, top = 0, bottom = 0;
        while (top < height && RowEqual(previous, top, next, top)) top++;
        if (top == height) return Skip();
        while (bottom < height - top && RowEqual(previous, height - bottom - 1, next, height - bottom - 1)) bottom++;
        int body = height - top - bottom;
        // Require a meaningful overlap. A jump past the viewport cannot be reconstructed safely.
        int minimumOverlap = Math.Max(8, Math.Min(48, body / 5));
        if (body <= minimumOverlap) return Skip();
        var oldHashes = HashRows(previous); var newHashes = HashRows(next);
        var candidates = new List<(int Shift, double Error)>();
        for (int shift = -body + minimumOverlap; shift <= body - minimumOverlap; shift++)
        {
            int count = body - Math.Abs(shift);
            int oldStart = top + Math.Max(0, shift), newStart = top + Math.Max(0, -shift);
            double error = SampleError(previous, next, oldStart, newStart, count, oldHashes, newHashes);
            if (error <= 6) candidates.Add((shift, error));
        }
        candidates.Sort((a, b) => a.Error.CompareTo(b.Error));
        if (candidates.Count == 0 || candidates[0].Shift <= 0) return Skip();
        // Repeated/featureless rows do not establish a unique displacement. Prefer dropping to guessing.
        if (candidates.Count > 1 && candidates[1].Error - candidates[0].Error < 0.15) return Skip();
        int dy = candidates[0].Shift, overlap = body - dy;
        // Strict check first. Content that scrolls over a STATIC layer (a dialog with a fixed decorative background, sticky art, drifting
        // particles) cannot match everywhere at the scrolled alignment, so it gets a second, evidence-based chance.
        if (!Verify(previous, next, top + dy, top, overlap) && !VerifyLayered(previous, next, top + dy, top, overlap)) return Skip();

        int added = Math.Min(dy, state.Limit - state.Height);
        var slices = state.Slices.ToList();
        // Temporarily remove the sticky footer; it remains exactly once, at the final bottom.
        TrimEnd(slices, bottom);
        // Retain only new rows, not a complete viewport for every one-pixel scroll.
        slices.Add(CopyRows(next, height - bottom - dy, added));
        if (bottom > 0) slices.Add(CopyRows(next, height - bottom, bottom));
        return new(new(next, slices.AsReadOnly(), state.Height + added, state.Limit), true, dy, top, bottom);
    }

    public static ScrollFrame Compose(ScrollStitchState state)
    {
        int width = state.Previous.Width, stride = checked(width * 4), y = 0;
        var pixels = new byte[checked(stride * state.Height)];
        foreach (var slice in state.Slices)
        {
            Buffer.BlockCopy(slice.Frame.Pixels, slice.Start * stride, pixels, y * stride, slice.Count * stride);
            y += slice.Count;
        }
        return new(width, state.Height, pixels);
    }

    public static ScrollFrame Preview(ScrollStitchState state, int maximumWidth = 260)
    {
        int width = Math.Min(maximumWidth, state.Previous.Width);
        if (width < 1) throw new ArgumentOutOfRangeException(nameof(maximumWidth));
        double scale = (double)width / state.Previous.Width;
        int height = Math.Max(1, (int)Math.Ceiling(state.Height * scale)), sliceIndex = 0, origin = 0;
        var pixels = new byte[checked(width * height * 4)];
        // Whole-pixel (int) copies through a precomputed column map: this runs for every live-preview update.
        var columns = new int[width];
        for (int x = 0; x < width; x++) columns[x] = Math.Min(state.Previous.Width - 1, (int)(x / scale));
        var destination = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(pixels.AsSpan());
        for (int y = 0; y < height; y++)
        {
            int sourceY = Math.Min(state.Height - 1, (int)(y / scale));
            while (sourceY >= origin + state.Slices[sliceIndex].Count) origin += state.Slices[sliceIndex++].Count;
            var slice = state.Slices[sliceIndex];
            var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(slice.Frame.Pixels.AsSpan());
            int sourceRow = (slice.Start + sourceY - origin) * slice.Frame.Width, destinationRow = y * width;
            for (int x = 0; x < width; x++) destination[destinationRow + x] = source[sourceRow + columns[x]];
        }
        return new(width, height, pixels);
    }

    private static void TrimEnd(List<ScrollSlice> slices, int count)
    {
        while (count > 0)
        {
            var last = slices[^1]; int removed = Math.Min(last.Count, count); count -= removed;
            if (removed == last.Count) slices.RemoveAt(slices.Count - 1);
            else slices[^1] = last with { Count = last.Count - removed };
        }
    }
    private static ScrollSlice CopyRows(ScrollFrame frame, int start, int count) =>
        new(new(frame.Width, count, frame.Pixels.AsSpan(start * frame.Stride, count * frame.Stride).ToArray()), 0, count);
    private static bool RowEqual(ScrollFrame a, int ay, ScrollFrame b, int by) =>
        a.Pixels.AsSpan(ay * a.Stride, a.Stride).SequenceEqual(b.Pixels.AsSpan(by * b.Stride, b.Stride));
    private static ulong[] HashRows(ScrollFrame frame)
    {
        var result = new ulong[frame.Height];
        for (int y = 0; y < frame.Height; y++)
        {
            ulong hash = 14695981039346656037UL;
            for (int i = y * frame.Stride; i < (y + 1) * frame.Stride; i++) hash = unchecked((hash ^ frame.Pixels[i]) * 1099511628211UL);
            result[y] = hash;
        }
        return result;
    }
    private static double SampleError(ScrollFrame a, ScrollFrame b, int ay, int by, int count, ulong[] ah, ulong[] bh)
    {
        int rows = Math.Min(24, count), columns = Math.Min(32, a.Width); double total = 0;
        for (int r = 0; r < rows; r++)
        {
            int offset = rows == 1 ? 0 : r * (count - 1) / (rows - 1);
            if (ah[ay + offset] == bh[by + offset]) continue;
            double difference = 0;
            for (int c = 0; c < columns; c++)
            {
                int x = columns == 1 ? 0 : c * (a.Width - 1) / (columns - 1);
                int ai = (ay + offset) * a.Stride + x * 4, bi = (by + offset) * b.Stride + x * 4;
                for (int channel = 0; channel < 3; channel++) difference += Math.Abs(a.Pixels[ai + channel] - b.Pixels[bi + channel]);
            }
            // A blinking caret may spoil one or two rows, but cannot validate an unrelated overlap.
            total += Math.Min(30, difference / (columns * 3));
            if (total > 6 * rows) return 100;
        }
        return total / rows;
    }
    /// <summary>
    /// A pixel is consistent when it matches the previous frame EITHER at the scrolled alignment (the scrolling layer) OR at the same
    /// screen position (a layer that did not move). Accepting that needs proof that something really scrolled (at least 1% of the
    /// overlap matches only when scrolled) and a small leftover of unexplained pixels (drifting particles, anti-aliasing over the
    /// static layer). Measured on a real dialog: the true shift leaves 3-12% bad rows and under 0.8% bad pixels, while a shift off by
    /// a single pixel leaves over 50% bad rows and over 6.8% bad pixels, so the thresholds below keep a wide margin on both sides.
    /// </summary>
    private static bool VerifyLayered(ScrollFrame a, ScrollFrame b, int ay, int by, int count)
    {
        if (count < 1) return false;
        int badRows = 0; long badPixels = 0, moved = 0, total = (long)count * a.Width;
        for (int y = 0; y < count; y++)
        {
            int bad = 0;
            for (int x = 0; x < a.Width; x++)
            {
                int scrolledIndex = (ay + y) * a.Stride + x * 4, nextIndex = (by + y) * b.Stride + x * 4, stillIndex = (by + y) * a.Stride + x * 4;
                int scrolled = 0, still = 0;
                for (int c = 0; c < 3; c++)
                {
                    scrolled = Math.Max(scrolled, Math.Abs(a.Pixels[scrolledIndex + c] - b.Pixels[nextIndex + c]));
                    still = Math.Max(still, Math.Abs(a.Pixels[stillIndex + c] - b.Pixels[nextIndex + c]));
                }
                bool scrolledMatch = scrolled <= 12, stillMatch = still <= 12;
                if (!scrolledMatch && !stillMatch) bad++;
                else if (scrolledMatch && !stillMatch) moved++;
            }
            if (bad > Math.Max(2, a.Width / 50)) badRows++;
            badPixels += bad;
        }
        return badRows * 5 <= count * 2 && badPixels * 100 <= total * 3 && moved * 100 >= total;
    }
    private static bool Verify(ScrollFrame a, ScrollFrame b, int ay, int by, int count)
    {
        int badRows = 0; long total = 0;
        for (int y = 0; y < count; y++)
        {
            long difference = 0; int badPixels = 0;
            for (int x = 0; x < a.Width; x++)
            {
                int ai = (ay + y) * a.Stride + x * 4, bi = (by + y) * b.Stride + x * 4, maximum = 0;
                for (int c = 0; c < 3; c++) { int d = Math.Abs(a.Pixels[ai + c] - b.Pixels[bi + c]); difference += d; maximum = Math.Max(maximum, d); }
                if (maximum > 12) badPixels++;
            }
            if (badPixels > Math.Max(2, a.Width / 50)) badRows++;
            total += difference;
        }
        return badRows <= Math.Max(1, count / 50) && total <= (long)count * a.Width * 3 * 2;
    }
}
