// Keep the implementation's native ABI vocabulary private. Consumers see only the deliberately
// small renderer/host contract in CuiSharp.Rendering, not the generated widget/context structs.
global using CuiSharp.Rendering;
global using NativeColor = CuiSharp.Rendering.RenderColor;
global using NativeDrawCmd = CuiSharp.Rendering.DrawCommand;
global using NativeDrawData = CuiSharp.Rendering.DrawData;
global using NativePlatformIface = CuiSharp.Rendering.PlatformCallbacks;
global using NativeRect = CuiSharp.Rendering.RenderRect;
global using NativeRendererIface = CuiSharp.Rendering.RendererCallbacks;
global using NativeScrollBlit = CuiSharp.Rendering.ScrollBlit;
global using NativeVertex = CuiSharp.Rendering.Vertex;
