namespace CuiSharp.Browser;

// The browser bridge partial methods are implemented by Browser/WebAssembly or Browser/NetWasm
// when an app compiles the host. This reference-only assembly only needs them to compile.
internal static unsafe partial class CuiBrowserInterop
{
    private static partial void PresentSoftwareBridge(
        byte[] pixels, int width, int height, int x, int y, int dirtyWidth, int dirtyHeight)
    {
    }

    private static partial void PresentGpuBridge(
        nint vertices, int vertexBytes, nint indices, int indexBytes, nint commands, int commandBytes,
        int width, int height, int commandCount, int clearColor, int atlas)
    {
    }

    private static partial int TextureCreateBridge(int width, int height, int format, nint pixels, int byteLength) => 0;

    private static partial void TextureUpdateBridge(
        int texture, int x, int y, int width, int height, nint pixels, int stride, int byteLength)
    {
    }

    private static partial void TextureDestroyBridge(int texture)
    {
    }

    private static partial nint GetDrawEmojiThunkPointer() => 0;

    private static partial void SetTextInputRectBridge(float x, float y, float height, bool focused)
    {
    }

    private static partial void SetClipboardBridge(string text)
    {
    }

    private static partial void SetBackgroundBridge(int rgb)
    {
    }

    private static partial void FailBridge(string message)
    {
    }
}
