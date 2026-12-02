using CuiSharp.Interop;

namespace CuiSharp.Hosting;

// Keep the fallback out of AOT apps that never call the composed chrome primitives.
internal interface IComposedTitleBar
{
    void FinishFrame(nint context);
    int HitTest(nint hwnd, nint screenPoint);
}

internal sealed class ComposedTitleBar : IComposedTitleBar
{
    private readonly List<uint> _dragIds = [];
    private readonly List<NativeRect> _dragRects = [];
    private NativeRect _maximizeRect;
    private ulong _finishedFrame = ulong.MaxValue;

    internal uint MaximizeId;
    internal int DragRegionCount => _dragIds.Count;
    internal void AddDragRegion(uint id) => _dragIds.Add(id);
    private bool HasTargets => _dragRects.Count != 0 || _maximizeRect.W > 0;

    public void FinishFrame(nint context)
    {
        if (_dragIds.Count == 0 && MaximizeId == 0 && !HasTargets)
        {
            return;
        }

        ulong frame = Native.FrameCount(context);
        if (frame == _finishedFrame)
        {
            return; // A screenshot can have already completed this frame.
        }

        // A dialog or resize can pump messages during draw or paint. Leave the old hit targets
        // intact until CUI has laid out the new frame. Its later EndFrame is then a no-op.
        Native.EndFrame(context);
        _dragRects.Clear();
        foreach (uint id in _dragIds)
        {
            NativeRect rect = Native.GetRect(context, id);
            if (rect.W > 0 && rect.H > 0)
            {
                _dragRects.Add(rect);
            }
        }
        _maximizeRect = MaximizeId != 0 ? Native.GetRect(context, MaximizeId) : default;
        _dragIds.Clear();
        MaximizeId = 0;
        _finishedFrame = frame;
    }

    public int HitTest(nint hwnd, nint screenPoint)
    {
        if (!HasTargets || Win32.GetCapture() != 0)
        {
            return Win32.HtClient;
        }

        Win32.Point point = new()
        {
            X = unchecked((short)screenPoint),
            Y = unchecked((short)(screenPoint >> 16)),
        };
        uint dpi = Win32.GetDpiForWindow(hwnd);
        if (dpi == 0 || Win32.ScreenToClient(hwnd, ref point) == 0)
        {
            return Win32.HtClient;
        }

        float scale = 96f / dpi;
        float x = point.X * scale, y = point.Y * scale;
        if (Contains(_maximizeRect, x, y))
        {
            return Win32.HtMaxButton;
        }

        foreach (NativeRect rect in _dragRects)
        {
            if (Contains(rect, x, y))
            {
                return Win32.HtCaption;
            }
        }

        return Win32.HtClient;
    }

    private static bool Contains(NativeRect rect, float x, float y) =>
        x >= rect.X && x < rect.X + rect.W && y >= rect.Y && y < rect.Y + rect.H;
}
