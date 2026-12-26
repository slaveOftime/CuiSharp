using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace CuiSharp.Browser;

// NetWasm lends JavaScript a typed-array view for a Span<byte> parameter instead of exposing a
// heap. The page copies what it needs before calling back into managed code.
internal static unsafe partial class CuiBrowserInterop
{
    private static partial void PresentSoftwareBridge(
        byte[] pixels, int width, int height, int x, int y, int dirtyWidth, int dirtyHeight) =>
        Present(new ReadOnlySpan<byte>(pixels), width, height, x, y, dirtyWidth, dirtyHeight);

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
            new ReadOnlySpan<byte>((void*)vertices, vertexBytes),
            new ReadOnlySpan<byte>((void*)indices, indexBytes),
            new ReadOnlySpan<byte>((void*)commands, commandBytes),
            width, height, commandCount, clearColor, atlas);

    private static partial int TextureCreateBridge(
        int width, int height, int format, nint pixels, int byteLength) =>
        TextureCreate(
            width,
            height,
            format,
            pixels == 0 ? default : new ReadOnlySpan<byte>((void*)pixels, byteLength));

    private static partial void TextureUpdateBridge(
        int texture, int x, int y, int width, int height, nint pixels, int stride, int byteLength) =>
        TextureUpdate(texture, x, y, width, height, new ReadOnlySpan<byte>((void*)pixels, byteLength), stride);

    private static partial void TextureDestroyBridge(int texture) => TextureDestroy(texture);

    /// <summary>Renders one emoji with the browser's font; <paramref name="rgba"/> is px by px, straight alpha.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte DrawEmojiThunk(void* user, byte* utf8, int length, int size, byte* rgba)
    {
        _ = user;
        return (byte)(EmojiDraw(
            new ReadOnlySpan<byte>(utf8, length),
            size,
            new Span<byte>(rgba, checked(size * size * 4))) ? 1 : 0);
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
        ReadOnlySpan<byte> rgba, int width, int height, int x, int y, int dirtyWidth, int dirtyHeight);

    [JSImport("presentGpu", "cui.browser")]
    private static partial void PresentGpu(
        ReadOnlySpan<byte> vertices,
        ReadOnlySpan<byte> indices,
        ReadOnlySpan<byte> commands,
        int width,
        int height,
        int commandCount,
        int clearColor,
        int atlas);

    [JSImport("textures.create", "cui.browser")]
    private static partial int TextureCreate(int width, int height, int format, ReadOnlySpan<byte> pixels);

    [JSImport("textures.update", "cui.browser")]
    private static partial void TextureUpdate(
        int texture, int x, int y, int width, int height, ReadOnlySpan<byte> pixels, int stride);

    [JSImport("textures.destroy", "cui.browser")]
    private static partial void TextureDestroy(int texture);

    [JSImport("emoji.draw", "cui.browser")]
    private static partial bool EmojiDraw(ReadOnlySpan<byte> utf8, int size, Span<byte> rgba);

    [JSImport("ime.place", "cui.browser")]
    private static partial void SetTextInputRect(float x, float y, float height, bool focused);

    [JSImport("clipboard.set", "cui.browser")]
    private static partial void ClipboardSet(string text);

    [JSImport("background.set", "cui.browser")]
    private static partial void BackgroundSet(int rgb);

    [JSImport("fail", "cui.browser")]
    private static partial void Fail(string message);
}
