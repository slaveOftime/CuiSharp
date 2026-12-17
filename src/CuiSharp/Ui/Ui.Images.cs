// The typed image API: pixel upload, file decode and release. The mechanical
// mapping left these out because a texture handle has no managed owner; the
// widgets that take one (Image, ImageViewer, Cropper, ImageCompare,
// AvatarUpload) all read the same ulong.
using CuiSharp.Interop;

namespace CuiSharp;

public unsafe ref partial struct Ui
{
    /// <summary>
    /// Uploads RGBA8 pixels as a texture. The pixels are copied, so the span may live
    /// on the stack. Release the handle with <see cref="DestroyImage"/> when the page
    /// that shows it is done with it — <see cref="State{T}(UiText, Action)"/> with an
    /// <c>onFree</c> callback is the usual owner.
    /// </summary>
    public ulong CreateImage(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (width <= 0 || width > int.MaxValue / 4)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        if (rgba.Length < (long)width * height * 4)
        {
            throw new ArgumentException("rgba must hold width * height RGBA8 pixels.", nameof(rgba));
        }

        fixed (byte* pixels = rgba)
        {
            return Native.ImageCreate(Handle, width, height, (nint)pixels);
        }
    }

    /// <summary>
    /// Updates a rectangle within an existing RGBA8 texture in place and requests a redraw, so
    /// live video, a camera preview or a dynamic bitmap never reallocates the texture.
    /// </summary>
    /// <remarks>The caller must keep the destination rectangle inside the live texture.</remarks>
    /// <param name="texture">The texture to update, from <see cref="CreateImage"/> or a <c>LoadImage</c> overload.</param>
    /// <param name="x">Left edge of the updated rectangle, in pixels.</param>
    /// <param name="y">Top edge of the updated rectangle, in pixels.</param>
    /// <param name="width">Width of the updated rectangle, in pixels.</param>
    /// <param name="height">Height of the updated rectangle, in pixels.</param>
    /// <param name="rgba">The new pixels, row by row from the rectangle's top left.</param>
    /// <param name="stride">Byte distance between source rows; 0 means tightly packed width * 4.</param>
    public void UpdateImage(ulong texture, int x, int y, int width, int height, ReadOnlySpan<byte> rgba, int stride = 0)
    {
        if (texture == 0)
        {
            throw new ArgumentException("The texture must be a live handle.", nameof(texture));
        }

        if (width <= 0 || width > int.MaxValue / 4)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        if (x < 0 || x > int.MaxValue - width)
        {
            throw new ArgumentOutOfRangeException(nameof(x));
        }

        if (y < 0 || y > int.MaxValue - height)
        {
            throw new ArgumentOutOfRangeException(nameof(y));
        }

        int rowBytes = width * 4;
        if (stride == 0)
        {
            stride = rowBytes;
        }

        if (stride < rowBytes)
        {
            throw new ArgumentException("stride must be at least width * 4 bytes.", nameof(stride));
        }

        if (rgba.Length < (long)stride * (height - 1) + rowBytes)
        {
            throw new ArgumentException("rgba must hold stride * (height - 1) + width * 4 bytes.", nameof(rgba));
        }

        fixed (byte* pixels = rgba)
        {
            Native.ImageUpdate(Handle, (nuint)texture, x, y, width, height, (nint)pixels, stride);
        }
    }

    /// <summary>
    /// Decodes a PNG or JPEG from disk into a texture and reports its pixel size.
    /// Returns false when the file cannot be read or decoded; the texture is then 0.
    /// Release it with <see cref="DestroyImage"/>.
    /// </summary>
    public bool LoadImage(UiText path, out ulong texture, out int width, out int height)
    {
        int w = 0, h = 0;
        nuint tex = Native.ImageLoad(Handle, Utf8.Get(path), ref w, ref h);
        texture = tex;
        width = w;
        height = h;
        return tex != 0;
    }

    /// <summary>
    /// Decodes a PNG or JPEG from memory into a texture — the same decode as the
    /// path overload, for bytes that arrived over the network or sit in an embedded
    /// resource — and reports its pixel size. Returns false when the bytes are
    /// not a PNG or JPEG; the texture is then 0. CUI keeps nothing of
    /// <paramref name="data"/> after it returns. Release it with
    /// <see cref="DestroyImage"/>.
    /// </summary>
    public bool LoadImage(ReadOnlySpan<byte> data, out ulong texture, out int width, out int height)
    {
        int w = 0, h = 0;
        nuint tex = 0;
        fixed (byte* bytes = data)
        {
            tex = Native.ImageLoadMemory(Handle, (nint)bytes, (nuint)data.Length, ref w, ref h);
        }

        texture = tex;
        width = w;
        height = h;
        return tex != 0;
    }

    /// <summary>
    /// Frees a texture obtained from <see cref="CreateImage"/>, a <c>LoadImage</c> overload
    /// or a widget that loaded one for you (the avatar upload). Passing 0 does
    /// nothing, so a field can be cleared and released in one step.
    /// </summary>
    public void DestroyImage(ulong texture)
    {
        if (texture != 0)
        {
            Native.ImageDestroy(Handle, (nuint)texture);
        }
    }
}
