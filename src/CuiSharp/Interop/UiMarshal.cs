using System.Runtime.InteropServices;

namespace CuiSharp;

// Shared, allocation-free conversion primitives for generated options/wrappers.
// All arrays are copied into the frame arena: native CUI may read them during
// paint, after the originating span or pin has gone out of scope.
internal static unsafe class UiMarshal
{
    internal static nint Strings(ReadOnlySpan<string> values)
    {
        if (values.IsEmpty)
        {
            return 0;
        }

        nint* pointers = Utf8.AllocFrame<nint>(values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            pointers[i] = Utf8.Get(values[i]);
        }

        return (nint)pointers;
    }

    internal static nint Values<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        if (values.IsEmpty)
        {
            return 0;
        }

        T* target = Utf8.AllocFrame<T>(values.Length);
        values.CopyTo(new Span<T>(target, values.Length));
        return (nint)target;
    }

    /// <summary>
    /// Compares the inline native bytes left after the call with the snapshot taken before it.
    /// An equal record can stay in managed form, avoiding allocations and lossy round-trips.
    /// </summary>
    internal static bool BlockChanged<T>(T* sent, T* live, int count) where T : unmanaged =>
        count > 0
        && !MemoryMarshal.AsBytes(new ReadOnlySpan<T>(sent, count))
            .SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(live, count)));

    internal static Interop.NativeSize ToNative(Size value) => new() { Kind = value.Kind, Value = value.Value };
    internal static Interop.NativeColor ToNative(Color value) => new() { R = value.R, G = value.G, B = value.B, A = value.A };

    /// <summary>
    /// Colors as native entries: `Color` and `cui_color` are different structs, so an array of them
    /// converts one element at a time into the frame arena rather than being copied as bytes.
    /// </summary>
    internal static nint Colors(ReadOnlySpan<Color> values)
    {
        if (values.IsEmpty)
        {
            return 0;
        }

        Interop.NativeColor* target = Utf8.AllocFrame<Interop.NativeColor>(values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            target[i] = ToNative(values[i]);
        }

        return (nint)target;
    }
    internal static Interop.NativeDate ToNative(Date value) => new() { Year = value.Year, Month = value.Month, Day = value.Day };
    internal static Interop.NativeRect ToNative(RectF value) => new() { X = value.X, Y = value.Y, W = value.W, H = value.H };
    internal static Date FromNative(Interop.NativeDate value) => new(value.Year, value.Month, value.Day);
    internal static Color FromNative(Interop.NativeColor value) => new(value.R, value.G, value.B, value.A);
    internal static Size FromNative(Interop.NativeSize value) => Size.FromParts(value.Kind, value.Value);
    internal static RectF FromNative(Interop.NativeRect value) => new(value.X, value.Y, value.W, value.H);

    /// <summary>
    /// Writes up to <paramref name="capacity"/> values into a fixed C array, zeroing
    /// the rest: the record owns that storage, so nothing points into the frame arena.
    /// </summary>
    internal static void WriteValues<T>(ReadOnlySpan<T> values, T* destination, int capacity) where T : unmanaged
    {
        new Span<T>(destination, capacity).Clear();
        int written = Math.Min(values.Length, capacity);
        values[..written].CopyTo(new Span<T>(destination, written));
    }

    internal static T[] ReadValues<T>(T* source, int capacity) where T : unmanaged =>
        new Span<T>(source, capacity).ToArray();

    /// <summary>A C <c>bool[N]</c> is a byte per element, so booleans convert one at a time.</summary>
    internal static void WriteBooleans(ReadOnlySpan<bool> values, byte* destination, int capacity)
    {
        new Span<byte>(destination, capacity).Clear();
        for (int i = 0; i < Math.Min(values.Length, capacity); i++)
        {
            destination[i] = values[i] ? (byte)1 : (byte)0;
        }
    }

    internal static bool[] ReadBooleans(byte* source, int capacity)
    {
        bool[] result = new bool[capacity];
        for (int i = 0; i < capacity; i++)
        {
            result[i] = source[i] != 0;
        }

        return result;
    }

    /// <summary>Copies native colors back into the caller's span, up to its length.</summary>
    internal static void ReadColors(Interop.NativeColor* source, Span<Color> destination)
    {
        for (int i = 0; i < destination.Length; i++)
        {
            destination[i] = FromNative(source[i]);
        }
    }
}
