using System;
using System.Drawing;

namespace CanvasDesktop.Platform;

internal interface IWindowInteractionApi
{
    bool PrepareInput(IntPtr window) => true;
    bool InputHealthy => true;
    void ReleaseInput() { }
    bool IsAvailable(IntPtr window);
    bool Activate(IntPtr window);
    bool TryResolveClient(IntPtr window, Point screen, out IntPtr child, out Point client);
    bool TryToClient(IntPtr window, Point screen, out Point client);
    bool IsChildOf(IntPtr window, IntPtr child);
    bool IsOwnedBy(IntPtr window, IntPtr owner) => false;
    bool Post(IntPtr window, uint message, uint flags, Point point);
    // Standard buttons can reject mouse-up when WindowFromPoint finds the
    // covering overview. Null leaves message-driven/custom controls unchanged.
    bool? ReleaseStandardButton(IntPtr window, uint flags, Point client, bool invoke) => null;
}
