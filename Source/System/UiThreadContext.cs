using System.Threading;
using System.Windows.Forms;

namespace CanvasDesktop.Platform;

internal static class UiThreadContext
{
    internal static bool IsCurrentOwnerContext => SynchronizationContext.Current is WindowsFormsSynchronizationContext;
}
