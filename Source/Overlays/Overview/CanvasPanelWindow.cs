using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace CanvasDesktop.Overlays;

/// <summary>Interactive screen-space UI, owned by the canvas while it is visible.</summary>
internal class CanvasPanelWindow : Window
{
    internal Func<bool>? ClampBelowTaskbar { get; set; }
    protected bool ShouldClampBelowTaskbar => ClampBelowTaskbar?.Invoke() ?? true;

    protected CanvasPanelWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        EnsureStretchButtonDefault();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        EnsureStretchButtonDefault();
        var handle = (HWND)new WindowInteropHelper(this).Handle;
        int style = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        // ShowInTaskbar alone does not exclude borderless WPF windows from Alt-Tab.
        // Keep activation and mouse input available for search, buttons and capture.
        PInvoke.SetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (style | 0x80) & ~0x40000);
        CanvasZOrder.AttachWpfClampHook(this, () => ShouldClampBelowTaskbar);
    }

    private void EnsureStretchButtonDefault()
    {
        // The WPF-UI ControlsDictionary now merged by the temporary drawer styles the plain
        // Button with HorizontalAlignment=Left. These fixed-width panels rely on WPF's default
        // Stretch: the drawer's 36px rail button must fill that column. Left alignment sizes it
        // to its glyph, leaving alpha-0 strips inside the layered window; Win32 WindowFromPoint
        // ignores zero-alpha pixels and returns the fullscreen canvas behind the rail instead.
        if (Resources.Keys.OfType<Type>().Contains(typeof(Button))) return;
        if (TryFindResource(typeof(Button)) is not Style buttonStyle) return;
        if (!SetsHorizontalAlignmentLeft(buttonStyle)) return;

        var stretchStyle = new Style(typeof(Button), buttonStyle);
        stretchStyle.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
        Resources[typeof(Button)] = stretchStyle;
    }

    private static bool SetsHorizontalAlignmentLeft(Style style)
    {
        for (var current = style; current != null; current = current.BasedOn)
        {
            foreach (var setter in current.Setters.OfType<Setter>())
            {
                if (setter.Property == HorizontalAlignmentProperty)
                    return Equals(setter.Value, HorizontalAlignment.Left);
            }
        }
        return false;
    }

    public void SetCanvasOwner(IntPtr owner)
    {
        var interop = new WindowInteropHelper(this);
        if (interop.Owner != owner) interop.Owner = owner;
    }
}
