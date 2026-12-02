namespace CuiSharp.Tests;

/// <summary>UTF-8 marshalling and the editable text buffer.</summary>
public class Utf8Tests
{
    [Fact]
    public void ArenaBumpAllocatesAndResets()
    {
        Utf8.BeginFrame();
        nint first = Utf8.Get("Overview");
        nint second = Utf8.Get("Overview");

        // A bump allocator hands out fresh blocks rather than interning.
        Assert.NotEqual(0, first);
        Assert.NotEqual(first, second);
        Assert.True(Utf8.FrameBytes >= 18);   // two 8-byte strings plus terminators

        // A new frame starts over at the same address: that is the whole point.
        Utf8.BeginFrame();
        Assert.Equal(0, Utf8.FrameBytes);
        Assert.Equal(first, Utf8.Get("Overview"));
    }

    [Fact]
    public void ArenaGrowsToFitOneLargeFrameWithoutLosingEarlierWrites()
    {
        Utf8.BeginFrame();
        nint first = Utf8.Get("kept");
        int before = Utf8.Capacity;

        // Force growth in a single frame; the earlier pointer must survive it.
        nint big = Utf8.Get(new string('x', 400_000));

        Assert.True(Utf8.Capacity > before);
        Assert.Equal("kept", ReadUtf8(first));
        Assert.Equal(400_000, ReadUtf8(big).Length);
    }

    [Fact]
    public void Utf8LiteralAndStringPathsAgree()
    {
        Utf8.BeginFrame();
        Assert.Equal("Save", ReadUtf8(Utf8.Get("Save")));
        Assert.Equal("Save", ReadUtf8(Utf8.Get("Save"u8)));
    }

    [Fact]
    public unsafe void HandlerAllocationDoesNotScaleWithWork()
    {
        // The point of the handler is that formatting cost is independent of how
        // many values are appended: no string, no boxed argument, no growing buffer.
        // Each size is the median of several runs, so a one-off runtime allocation cannot
        // masquerade as a formatting cost.
        static long CostOf(int values)
        {
            long[] samples = new long[5];
            for (int sample = 0; sample < samples.Length; sample++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Utf8Handler h = new(16, values);
                h.AppendLiteral("n=");
                for (int i = 0; i < values; i++)
                {
                    h.AppendFormatted(i);
                }

                samples[sample] = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.True(h.Ptr[0] != 0);
            }

            return samples.Median();
        }

        _ = CostOf(4);            // warm Encoding.UTF8 and any pooled encoder
        long small = CostOf(10);
        long large = CostOf(1_000);

        Assert.Equal(small, large);
        Assert.True(large < 1024, $"formatted 1000 values for {large} bytes");
    }

    // First use pays for Encoding.UTF8's lazily created state; keep it out of the measurement.
    private static unsafe void WarmUpEncoding()
    {
        Utf8Handler w = new(8, 2);
        w.AppendLiteral("abc");
        w.AppendFormatted(7);
        _ = (nint)w.Ptr;
    }

    [Fact]
    public unsafe void HandlerAllocationsAreDistinctWithinAFrame()
    {
        // CUI reads text during the frame's paint phase, so two strings made in
        // the same frame must live in different memory.
        Utf8.BeginFrame();

        Utf8Handler a = new(4, 1);
        a.AppendLiteral("row ");
        a.AppendFormatted(1);
        nint first = (nint)a.Ptr;

        Utf8Handler b = new(4, 1);
        b.AppendLiteral("row ");
        b.AppendFormatted(2);
        nint second = (nint)b.Ptr;

        Assert.NotEqual(first, second);
        Assert.Equal("row 1", ReadUtf8(first));
        Assert.Equal("row 2", ReadUtf8(second));
    }

    [Fact]
    public unsafe void HandlerSupportsStandardFormatSpecifiers()
    {
        Utf8.BeginFrame();

        Utf8Handler h = new(8, 3);
        h.AppendLiteral("p=");
        h.AppendFormatted(1.5, "F2");
        h.AppendLiteral(" n=");
        h.AppendFormatted(1234, "N0");
        h.AppendLiteral(" x=");
        h.AppendFormatted(255, "X");

        Assert.Equal("p=1.50 n=1,234 x=FF", ReadUtf8((nint)h.Ptr));
    }

    private static unsafe string ReadUtf8(nint pointer)
    {
        byte* b = (byte*)pointer;
        int len = 0;
        while (b[len] != 0)
        {
            len++;
        }

        return System.Text.Encoding.UTF8.GetString(new ReadOnlySpan<byte>(b, len));
    }

    [Fact]
    public void TextBufferRoundTrips()
    {
        using TextBuffer buffer = new(64);
        buffer.Set("Maya Okafor");

        Assert.Equal("Maya Okafor", buffer.Value);
        Assert.Equal(64, (int)buffer.Capacity);
    }

    [Fact]
    public void TextBufferRejectsValuesThatDoNotFit()
    {
        using TextBuffer buffer = new(8);
        Assert.Throws<ArgumentException>(() => buffer.Set("0123456789"));
    }

    [Fact]
    public void TextBufferStartsZeroed()
    {
        using TextBuffer buffer = new(16);
        Assert.Equal(string.Empty, buffer.Value);
    }

    [Fact]
    public unsafe void FixedBufferTakesWhatFitsAndTruncatesTheRest()
    {
        byte[] buffer = new byte[8];
        fixed (byte* target = buffer)
        {
            // Seven bytes plus the terminator: what a `char key[8]` in a record can hold.
            Utf8.WriteFixed("0123456789", target, buffer.Length);
            Assert.Equal("0123456", Utf8.ReadFixed(target, buffer.Length));
            Assert.Equal(0, target[7]);

            Utf8.WriteFixed(null, target, buffer.Length);
            Assert.Null(Utf8.ReadFixed(target, buffer.Length));
        }
    }

    [Fact]
    public unsafe void FixedBufferNeverCutsACharacterInHalf()
    {
        byte[] buffer = new byte[6];
        fixed (byte* target = buffer)
        {
            // Four ASCII bytes fit; the two three-byte characters after them do not, and half a
            // character would decode as U+FFFD. The buffer keeps "abcd" and nothing else.
            Utf8.WriteFixed("abcd€€", target, buffer.Length);
            Assert.Equal("abcd", Utf8.ReadFixed(target, buffer.Length));

            // A two-byte character that fits whole is kept: three ASCII bytes and the euro sign
            // are six bytes, so the buffer has to be seven with its terminator.
            byte[] wider = new byte[7];
            fixed (byte* roomy = wider)
            {
                Utf8.WriteFixed("abc€", roomy, wider.Length);
                Assert.Equal("abc€", Utf8.ReadFixed(roomy, wider.Length));
            }
        }
    }
}
