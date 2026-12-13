using System.Runtime.InteropServices;

namespace ItemTrackerPlugin.Page;

/// <summary>A window rectangle in screen pixels, as user32's <c>GetWindowRect</c> fills it.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}
