using System;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace CanvasDesktop.Platform;

/// <summary>
/// One reading of a browser's active address bar. <see cref="IsEditing"/> is set
/// when the address bar currently has keyboard focus, because a value there may
/// be uncommitted text rather than the page actually shown.
/// </summary>
internal readonly record struct BrowserAddressSample(string? Address, bool IsEditing)
{
    public bool HasCommittedAddress => !IsEditing && !string.IsNullOrEmpty(Address);
}

/// <summary>
/// Reads only the active address bar of a supported browser window. Callers must
/// invoke this off the UI thread and bound the call: UI Automation talks to
/// another process and can block while that process is busy.
/// </summary>
internal interface IBrowserAddressBarReader
{
    /// <summary>True only for process identities this reader can inspect safely.</summary>
    bool Supports(string executableName);

    /// <summary>Returns the active address bar sample; default when unreadable.</summary>
    BrowserAddressSample ReadActiveAddress(IntPtr handle, string executableName);
}

/// <summary>
/// Chromium browsers expose the active tab's omnibox through UI Automation.
/// Selection is language-independent: the omnibox has class
/// <c>OmniboxViewViews</c> under a <c>LocationBarView</c> / <c>ToolbarView</c>
/// ancestor. Localized names and broad edit-control searches are deliberately
/// avoided so another text field can never be mistaken for the address bar.
/// Firefox does not expose a reliable value through the same contract, so it is
/// deliberately treated as unsupported rather than guessed from a title or tree.
/// </summary>
internal sealed class ChromiumAddressBarReader : IBrowserAddressBarReader
{
    // Verified locally on Chrome and Edge; language independent.
    private const string OmniboxClass = "OmniboxViewViews";
    private const string LocationBarClass = "LocationBarView";
    private static readonly string[] ToolbarClasses = ["ToolbarView", "EdgeToolbarView"];

    public bool Supports(string executableName) => IsSupported(executableName);

    public BrowserAddressSample ReadActiveAddress(IntPtr handle, string executableName)
    {
        if (!IsSupported(executableName)) return default;
        try
        {
            AutomationElement root = AutomationElement.FromHandle(handle);
            if (root == null) return default;
            AutomationElement? omnibox = FindOmnibox(root, out AutomationElement? valueElement);
            if (omnibox == null || valueElement == null) return default;

            // An address bar with keyboard focus may hold text the user is still
            // typing; never treat it as the page that is actually shown.
            if (omnibox.Current.HasKeyboardFocus || valueElement.Current.HasKeyboardFocus)
                return new(null, IsEditing: true);

            if (!valueElement.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern)
                || pattern is not ValuePattern value) return default;
            return new(value.Current.Value, IsEditing: false);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException
            or COMException or UnauthorizedAccessException or ArgumentException) { return default; }
    }

    /// <summary>Chrome and Edge (Chromium) expose the active tab's omnibox through UIA.</summary>
    internal static bool IsSupported(string executableName)
        => string.Equals(executableName, "chrome.exe", StringComparison.OrdinalIgnoreCase)
        || string.Equals(executableName, "msedge.exe", StringComparison.OrdinalIgnoreCase);

    private static AutomationElement? FindOmnibox(AutomationElement root, out AutomationElement? valueElement)
    {
        valueElement = null;
        var byClass = root.FindAll(TreeScope.Subtree,
            new PropertyCondition(AutomationElement.ClassNameProperty, OmniboxClass));
        for (int i = 0; i < byClass.Count; i++)
        {
            AutomationElement candidate = byClass[i];
            // IsOffscreen is not a filter: the canvas legitimately clips tracked
            // browser windows off-screen during the overview, which is exactly
            // when discovery runs. Rely on the verified address-bar ancestry and
            // on the presence of a readable active value instead.
            if (!IsInLocationBar(candidate, root)) continue;
            AutomationElement? value = FindValueElement(candidate);
            if (value == null) continue;
            valueElement = value;
            return candidate;
        }
        return null;
    }

    /// <summary>The omnibox element may itself expose the value, or host an inner edit.</summary>
    private static AutomationElement? FindValueElement(AutomationElement omnibox)
    {
        if (omnibox.TryGetCurrentPattern(ValuePattern.Pattern, out _)) return omnibox;
        var edits = omnibox.FindAll(TreeScope.Subtree,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
        for (int i = 0; i < edits.Count; i++)
        {
            if (edits[i].TryGetCurrentPattern(ValuePattern.Pattern, out _)) return edits[i];
        }
        return null;
    }

    /// <summary>
    /// Requires the verified address-bar ancestry. If it does not match, fail
    /// closed instead of selecting some other edit control on the page.
    /// </summary>
    private static bool IsInLocationBar(AutomationElement element, AutomationElement root)
    {
        TreeWalker walker = TreeWalker.RawViewWalker;
        AutomationElement? node = SafeParent(walker, element);
        if (node == null || node.Current.ClassName != LocationBarClass) return false;
        node = SafeParent(walker, node);
        for (int depth = 0; node != null && depth < 4 && !root.Equals(node); depth++)
        {
            string className = node.Current.ClassName;
            foreach (string toolbar in ToolbarClasses)
                if (className == toolbar) return true;
            node = SafeParent(walker, node);
        }
        return false;
    }

    private static AutomationElement? SafeParent(TreeWalker walker, AutomationElement element)
    {
        try { return walker.GetParent(element); }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException
            or COMException) { return null; }
    }
}
