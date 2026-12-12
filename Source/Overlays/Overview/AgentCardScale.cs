using System;
using System.IO;
using System.Text.Json;
using CanvasDesktop.Agent;
using CanvasDesktop.CanvasView;
using CanvasDesktop.Hosting;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Local, persisted size settings for agent cards and their terminals.
/// The card scale changes the full card box. Card content follows the box, so its text grows
/// with the card. The terminal scale multiplies the terminal font on top of the card scale,
/// so terminal text grows with the cards and can also change on its own.
/// </summary>
internal static class AgentCardScale
{
    public const double MinimumCardScale = 0.75;
    public const double MaximumCardScale = 2.0;
    public const double CardScaleStep = 0.25;

    public const double DefaultTerminalFontSize = 13;
    public const double MinimumTerminalFontSize = 8;
    public const double MaximumTerminalFontSize = 32;
    public const double MinimumTerminalScale = 0.5;
    public const double MaximumTerminalScale = 2.5;
    public const double TerminalScaleStep = 0.25;

    // Chat text has its own size. It follows the card box, but not the terminal scale, so
    // enlarging the terminal never changes the transcript and the reverse is also true.
    public const double DefaultChatFontSize = 13;
    public const double MinimumChatFontSize = 9;
    public const double MaximumChatFontSize = 24;
    public const double ChatFontSizeStep = 1;

    // Only larger cards scale: a card at or below the base box keeps the established layout, so
    // its controls stay exactly where they are today.
    private const double MinimumLayoutScale = 1.0;
    private const double MaximumLayoutScale = 3.0;

    internal static string SettingsPath { get; set; } =
        Path.Combine(AppConfig.ConfigDir, "agent-card-scale.json");

    private static readonly object Gate = new();
    private static bool _loaded;
    private static double _cardScale = 1.0;
    private static double _terminalScale = 1.0;
    private static double _chatFontSize = DefaultChatFontSize;
    private static bool _showResizeHandles = true;

    /// <summary>Size multiplier for a full agent card (1.0 = the 280x140 base card).</summary>
    public static double CardScale
    {
        get
        {
            Load();
            lock (Gate) return _cardScale;
        }
    }

    /// <summary>The stored chat text size at 100% card scale, in points.</summary>
    public static double ChatTextSize
    {
        get
        {
            Load();
            lock (Gate) return _chatFontSize;
        }
    }

    /// <summary>Extra terminal text multiplier. It is independent of the card scale.</summary>
    public static double TerminalScale
    {
        get
        {
            Load();
            lock (Gate) return _terminalScale;
        }
    }

    /// <summary>Draw the corner resize handles on full agent cards.</summary>
    public static bool ShowResizeHandles
    {
        get
        {
            Load();
            lock (Gate) return _showResizeHandles;
        }
    }

    public static double CardWidth => SubagentPlacementPlanner.FullCardWidth * CardScale;
    public static double CardHeight => SubagentPlacementPlanner.FullCardHeight * CardScale;

    /// <summary>Card height when the in-canvas console drawer is open (340 at 100%).</summary>
    public static double TerminalOpenCardHeight => 340 * CardScale;

    /// <summary>Font size of the native terminal overlay: follows the cards, then the terminal scale.</summary>
    public static double TerminalFontSize => ComputeTerminalFontSize(CardScale, TerminalScale);

    /// <summary>Chat font size: follows the cards, never the terminal scale.</summary>
    public static double ChatFontSize => ComputeChatFontSize(CardScale, ChatTextSize);

    /// <summary>Chat font for the given card scale and stored chat size, kept readable.</summary>
    public static double ComputeChatFontSize(double cardScale, double chatSize) => Math.Round(
        Math.Clamp(chatSize * cardScale, MinimumChatFontSize, MaximumChatFontSize), 1);

    /// <summary>Terminal font for the given scales, kept inside the readable range.</summary>
    public static double ComputeTerminalFontSize(double cardScale, double terminalScale) => Math.Round(
        Math.Clamp(DefaultTerminalFontSize * cardScale * terminalScale,
            MinimumTerminalFontSize, MaximumTerminalFontSize), 1);

    /// <summary>Card scale after whole steps. Zero resets to the default.</summary>
    public static double NextCardScale(double current, int steps) => steps == 0
        ? 1.0
        : Math.Round(Math.Clamp(current + steps * CardScaleStep, MinimumCardScale, MaximumCardScale), 2);

    /// <summary>Terminal text scale after whole steps. Zero resets to the default.</summary>
    public static double NextTerminalScale(double current, int steps) => steps == 0
        ? 1.0
        : Math.Round(Math.Clamp(current + steps * TerminalScaleStep, MinimumTerminalScale, MaximumTerminalScale), 2);

    /// <summary>Chat font size after whole steps. Zero resets to the default.</summary>
    public static double NextChatFontSize(double current, int steps) => steps == 0
        ? DefaultChatFontSize
        : Math.Round(Math.Clamp(current + steps * ChatFontSizeStep, MinimumChatFontSize, MaximumChatFontSize), 1);

    /// <summary>Layout scale of a card box, so rows and text follow the box (1.0 .. 3.0).</summary>
    public static double ForSize(double width, double height) => Math.Clamp(
        Math.Min(width / SubagentPlacementPlanner.FullCardWidth, height / SubagentPlacementPlanner.FullCardHeight),
        MinimumLayoutScale, MaximumLayoutScale);

    public static double ForBounds(CanvasRect bounds) => ForSize(bounds.Width, bounds.Height);

    /// <summary>Drops the cached settings so the next read loads the file again. Tests only.</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _loaded = false;
            _cardScale = 1.0;
            _terminalScale = 1.0;
            _chatFontSize = DefaultChatFontSize;
            _showResizeHandles = true;
        }
    }

    /// <summary>Changes the card scale by whole steps. Zero resets to the default.</summary>
    public static bool AdjustCardScale(int steps) => SetCardScale(NextCardScale(CardScale, steps));

    /// <summary>Changes the terminal text scale by whole steps. Zero resets to the default.</summary>
    public static bool AdjustTerminalScale(int steps) => SetTerminalScale(NextTerminalScale(TerminalScale, steps));

    /// <summary>Changes the chat text size by whole steps. Zero resets to the default.</summary>
    public static bool AdjustChatScale(int steps) => SetChatFontSize(NextChatFontSize(ChatTextSize, steps));

    /// <summary>Shows or hides the corner resize handles and remembers the choice.</summary>
    public static bool ToggleResizeHandles() => SetResizeHandles(!ShowResizeHandles);

    private static bool SetResizeHandles(bool value)
    {
        Load();
        lock (Gate)
        {
            if (_showResizeHandles == value) return false;
            _showResizeHandles = value;
            Write();
        }
        return true;
    }

    private static bool SetCardScale(double value)
    {
        value = Math.Round(Math.Clamp(value, MinimumCardScale, MaximumCardScale), 2);
        Load();
        lock (Gate)
        {
            if (Math.Abs(_cardScale - value) < 0.001) return false;
            _cardScale = value;
            Write();
        }
        return true;
    }

    private static bool SetChatFontSize(double value)
    {
        value = Math.Round(Math.Clamp(value, MinimumChatFontSize, MaximumChatFontSize), 1);
        Load();
        lock (Gate)
        {
            if (Math.Abs(_chatFontSize - value) < 0.001) return false;
            _chatFontSize = value;
            Write();
        }
        return true;
    }

    private static bool SetTerminalScale(double value)
    {
        value = Math.Round(Math.Clamp(value, MinimumTerminalScale, MaximumTerminalScale), 2);
        Load();
        lock (Gate)
        {
            if (Math.Abs(_terminalScale - value) < 0.001) return false;
            _terminalScale = value;
            Write();
        }
        return true;
    }

    private static void Load()
    {
        if (_loaded) return;
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            Read();
        }
    }

    private static void Read()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var settings = JsonSerializer.Deserialize<CardScaleSettings>(File.ReadAllText(SettingsPath));
            if (settings == null) return;
            if (double.IsFinite(settings.CardScale))
                _cardScale = Math.Clamp(settings.CardScale, MinimumCardScale, MaximumCardScale);
            if (double.IsFinite(settings.TerminalScale))
                _terminalScale = Math.Clamp(settings.TerminalScale, MinimumTerminalScale, MaximumTerminalScale);
            // Files written before the chat size existed keep the default.
            if (settings.ChatFontSize is { } chat && double.IsFinite(chat))
                _chatFontSize = Math.Clamp(chat, MinimumChatFontSize, MaximumChatFontSize);
            if (settings.ShowResizeHandles is bool showHandles)
                _showResizeHandles = showHandles;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException)
        {
            // Keep the defaults when the local settings file cannot be read.
        }
    }

    private static void Write()
    {
        try
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(SettingsPath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new CardScaleSettings
            {
                CardScale = _cardScale,
                TerminalScale = _terminalScale,
                ChatFontSize = _chatFontSize,
                ShowResizeHandles = _showResizeHandles
            }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException)
        {
            // A read-only settings folder must not break sizing.
        }
    }

    private sealed class CardScaleSettings
    {
        public double CardScale { get; set; } = 1.0;
        public double TerminalScale { get; set; } = 1.0;
        // Null keeps the default for files written before chat text had its own size.
        public double? ChatFontSize { get; set; }
        // Null keeps the default for files written before the handles existed.
        public bool? ShowResizeHandles { get; set; }
    }
}
