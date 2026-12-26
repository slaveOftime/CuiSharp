// Browser bridge sources compile in the consumer assembly. Only the small rendering ABI is public;
// no access to private context/widget interop is needed or granted to a browser app.
global using NativeColor = CuiSharp.Rendering.RenderColor;
global using NativeDrawCmd = CuiSharp.Rendering.DrawCommand;
global using NativeDrawData = CuiSharp.Rendering.DrawData;
global using NativePlatformIface = CuiSharp.Rendering.PlatformCallbacks;
global using NativeRect = CuiSharp.Rendering.RenderRect;
global using NativeRendererIface = CuiSharp.Rendering.RendererCallbacks;
global using NativeScrollBlit = CuiSharp.Rendering.ScrollBlit;
global using NativeVertex = CuiSharp.Rendering.Vertex;
