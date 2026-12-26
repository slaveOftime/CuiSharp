using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace CuiSharp.Browser;

// The .NET WebAssembly runtime hands JavaScript addresses into its heap; the page reads typed
// arrays over that memory.
internal static unsafe partial class CuiBrowserInterop
{
    private static partial void PresentSoftwareBridge(
        byte[] pixels, int width, int height, int x, int y, int dirtyWidth, int dirtyHeight)
    {
        fixed (byte* p = pixels)
        {
            Present((nint)p, width, height, x, y, dirtyWidth, dirtyHeight);
        }
    }

    private static partial void PresentGpuBridge(
        nint vertices,
        int vertexBytes,
        nint indices,
        int indexBytes,
        nint commands,
        int commandBytes,
        int width,
        int height,
        int commandCount,
        int clearColor,
        int atlas) =>
        PresentGpu(
            vertices, vertexBytes, indices, indexBytes, commands, commandBytes,
            width, height, commandCount, clearColor, atlas);

    private static partial int TextureCreateBridge(
        int width, int height, int format, nint pixels, int byteLength) =>
        TextureCreate(width, height, format, pixels, byteLength);

    private static partial void TextureUpdateBridge(
        int texture, int x, int y, int width, int height, nint pixels, int stride, int byteLength) =>
        TextureUpdate(texture, x, y, width, height, pixels, stride, byteLength);

    private static partial void TextureDestroyBridge(int texture) => TextureDestroy(texture);

    /// <summary>Renders one emoji with the browser's font; <paramref name="rgba"/> is px by px, straight alpha.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte DrawEmojiThunk(void* user, byte* utf8, int length, int size, byte* rgba)
    {
        _ = user;
        return (byte)(EmojiDraw((nint)utf8, length, size, (nint)rgba) ? 1 : 0);
    }

    private static partial nint GetDrawEmojiThunkPointer() =>
        (nint)(delegate* unmanaged[Cdecl]<void*, byte*, int, int, byte*, byte>)&DrawEmojiThunk;

    private static partial void SetTextInputRectBridge(float x, float y, float height, bool focused) =>
        SetTextInputRect(x, y, height, focused);

    private static partial void SetClipboardBridge(string text) => ClipboardSet(text);

    private static partial void SetBackgroundBridge(int rgb) => BackgroundSet(rgb);

    private static partial void FailBridge(string message) => Fail(message);

    [JSImport("present", "cui.browser")]
    private static partial void Present(
        nint pixels, int width, int height, int x, int y, int dirtyWidth, int dirtyHeight);

    [JSImport("presentGpu", "cui.browser")]
    private static partial void PresentGpu(
        nint vertices, int vertexBytes,
        nint indices, int indexBytes,
        nint commands, int commandBytes,
        int width, int height, int commandCount, int clearColor, int atlas);

    [JSImport("textures.create", "cui.browser")]
    private static partial int TextureCreate(int width, int height, int format, nint pixels, int byteLength);

    [JSImport("textures.update", "cui.browser")]
    private static partial void TextureUpdate(
        int texture, int x, int y, int width, int height, nint pixels, int stride, int byteLength);

    [JSImport("textures.destroy", "cui.browser")]
    private static partial void TextureDestroy(int texture);

    [JSImport("emoji.draw", "cui.browser")]
    private static partial bool EmojiDraw(nint utf8, int utf8Length, int size, nint rgba);

    [JSImport("ime.place", "cui.browser")]
    private static partial void SetTextInputRect(float x, float y, float height, bool focused);

    [JSImport("clipboard.set", "cui.browser")]
    private static partial void ClipboardSet(string text);

    [JSImport("background.set", "cui.browser")]
    private static partial void BackgroundSet(int rgb);

    [JSImport("fail", "cui.browser")]
    private static partial void Fail(string message);
}
