namespace ChatTwo.Ui.ChatLog;

// Per-window layout, owned by the UI thread. The source list is locked while in use.
internal sealed class ChatRows
{
    internal readonly record struct Layout(float Width, float FontSize, nint Font, float Padding,
        bool Table, bool Timestamp, bool Use24Hour, bool Emotes, bool Anonymous, bool Collapse);

    internal struct Row(Message message, int copies)
    {
        public readonly Message Message = message;
        public readonly int Copies = copies;
        public float Height;
    }

    // A block can be skipped in one step after every row in it has been measured.
    // Use whole-pixel heights for the fast path to preserve ImGui cursor rounding.
    private const int BlockSize = 64;
    private const int MaxExactFloatInteger = 16_777_216;

    private struct HeightBlock
    {
        public double Height;
        public int WholePixelRows;

        public void Add(float height, int direction)
        {
            if (height > 0 && float.IsFinite(height) && height == MathF.Truncate(height))
            {
                Height += direction * (double)height;
                WholePixelRows += direction;
            }
        }
    }

    private Row[] Rows = [];
    private HeightBlock[] Blocks = [];
    private Layout CurrentLayout;
    private long Revision = -1;
    private int DisplayLimit;
    private long ResizeUntil;
    private float LastWidth;

    public int Count { get; private set; }
    public ref readonly Row this[int index] => ref Rows[index];

    public void SetHeight(int index, float height)
    {
        ref var row = ref Rows[index];
        if (row.Height == height)
            return;

        ref var block = ref Blocks[index / BlockSize];
        block.Add(row.Height, -1);
        row.Height = height;
        block.Add(height, 1);
    }

    public void Prepare(IReadOnlyList<Message> messages, long version, int maxLines, Layout key, long now)
    {
        // Avoid measuring the whole log on every drag frame, including in pop-outs.
        if (key.Width != LastWidth)
        {
            LastWidth = key.Width;
            ResizeUntil = now + 250;
        }
        if (Revision >= 0 && now < ResizeUntil)
            key = key with { Width = CurrentLayout.Width };

        var reuse = CurrentLayout == key;
        if (reuse && version == Revision && maxLines == DisplayLimit)
            return;

        int start = Math.Max(0, messages.Count - maxLines);
        int length = messages.Count - start;
        if (Rows.Length < length)
            Array.Resize(ref Rows, Math.Max(length, Math.Max(32, Rows.Length * 2)));
        int blockCount = (length + BlockSize - 1) / BlockSize;
        if (Blocks.Length < blockCount)
            Array.Resize(ref Blocks, blockCount);
        Array.Clear(Blocks, 0, blockCount);

        // A rolling log drops rows from the front. Align the retained suffix by
        // identity so that an append or prune does not discard its measurements.
        int old = 0;
        if (reuse && length > 0 && Count > 0 && !ReferenceEquals(Rows[0].Message, messages[start]))
        {
            // The new first message may be inside a previously collapsed group.
            // In that case the next group still identifies the retained suffix.
            int second = start + 1;
            while (key.Collapse && second < messages.Count && messages[second].Hash == messages[start].Hash)
                second++;
            while (old < Count && !ReferenceEquals(Rows[old].Message, messages[start]))
            {
                if (old + 1 < Count && second < messages.Count && ReferenceEquals(Rows[old + 1].Message, messages[second]))
                    break;
                old++;
            }
        }

        int next = 0;
        for (int i = start; i < messages.Count;)
        {
            var message = messages[i++];
            int copies = 1;
            if (key.Collapse)
            {
                while (i < messages.Count && messages[i].Hash == message.Hash)
                {
                    copies++;
                    i++;
                }
            }

            var row = new Row(message, copies);
            if (reuse && old < Count && ReferenceEquals(Rows[old].Message, message) && Rows[old].Copies == copies)
                row.Height = Rows[old].Height;
            Blocks[next / BlockSize].Add(row.Height, 1);
            Rows[next++] = row;
            old++;
        }
        if (next < Count)
            Array.Clear(Rows, next, Count - next);
        Count = next;
        CurrentLayout = key;
        Revision = version;
        DisplayLimit = maxLines;
    }

    // Return the first row to draw and the exact combined height of the gap.
    // Unknown rows need measuring. Always draw the tail for auto-scroll.
    public int Skip(int first, float y, float top, float bottom, out float gap)
    {
        int i = first;
        gap = 0;
        while (i < Count - 1)
        {
            // Never skip an unmeasured row or the final row. A whole-pixel
            // block and gap can be added exactly within float's integer range.
            if (i % BlockSize == 0 && i + BlockSize <= Count - 1 && gap == MathF.Truncate(gap))
            {
                ref readonly var block = ref Blocks[i / BlockSize];
                if (block.WholePixelRows == BlockSize && gap + block.Height <= MaxExactFloatInteger)
                {
                    float end = gap + (float)block.Height;
                    if (y + gap >= bottom || y + end < top)
                    {
                        gap = end;
                        i += BlockSize;
                        continue;
                    }
                }
            }

            float height = Rows[i].Height;
            if (!(height > 0) || (y + gap < bottom && y + gap + height > top))
                break;
            gap += height;
            i++;
        }
        return i;
    }
}
