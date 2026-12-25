using CanvasDesktop.CanvasView;
using CanvasDesktop.Overlays;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Focused checks for the card and terminal sizing math: layout scale, terminal font formula,
/// menu step math and the scale-aware terminal drawer rect. These use the pure helpers so the
/// tests do not read or write the user's local settings file.
/// </summary>
public class AgentCardScaleTests
{
    private static readonly double BaseWidth = SubagentPlacementPlanner.FullCardWidth;
    private static readonly double BaseHeight = SubagentPlacementPlanner.FullCardHeight;

    [Fact]
    public void BaseCardBoxKeepsScaleOfOne()
    {
        Assert.Equal(1.0, AgentCardScale.ForSize(BaseWidth, BaseHeight), 6);
        // The established minimum card is never shrunk, so its controls stay where they are.
        Assert.Equal(1.0, AgentCardScale.ForSize(160, 50), 6);
        Assert.Equal(1.0, AgentCardScale.ForSize(BaseWidth * 0.75, BaseHeight * 0.75), 6);
    }

    [Theory]
    [InlineData(1.25, 1.25)]
    [InlineData(1.5, 1.5)]
    [InlineData(2.0, 2.0)]
    [InlineData(3.0, 3.0)]
    public void LargerCardBoxScalesLayout(double cardScale, double expected)
    {
        Assert.Equal(expected, AgentCardScale.ForSize(BaseWidth * cardScale, BaseHeight * cardScale), 6);
    }

    [Fact]
    public void LayoutScaleUsesTheSmallerSideAndStopsAtThree()
    {
        // A wide card is limited by its height.
        Assert.Equal(1.5, AgentCardScale.ForSize(BaseWidth * 2, BaseHeight * 1.5), 6);
        // A tall card is limited by its width.
        Assert.Equal(1.5, AgentCardScale.ForSize(BaseWidth * 1.5, BaseHeight * 2), 6);
        // Very large cards stop growing so text stays readable and in the card.
        Assert.Equal(3.0, AgentCardScale.ForSize(BaseWidth * 10, BaseHeight * 10), 6);
        Assert.Equal(3.0, AgentCardScale.ForBounds(new CanvasRect(0, 0, 5000, 3000)), 6);
    }

    [Fact]
    public void CardSizeStepsFollowTheQuarterStepRange()
    {
        Assert.Equal(1.25, AgentCardScale.NextCardScale(1.0, 1), 6);
        Assert.Equal(1.5, AgentCardScale.NextCardScale(1.25, 1), 6);
        Assert.Equal(2.0, AgentCardScale.NextCardScale(1.75, 1), 6);
        // The upper bound holds.
        Assert.Equal(2.0, AgentCardScale.NextCardScale(2.0, 1), 6);
        Assert.Equal(0.75, AgentCardScale.NextCardScale(1.0, -1), 6);
        // The lower bound holds.
        Assert.Equal(0.75, AgentCardScale.NextCardScale(0.75, -1), 6);
        // Zero means reset to the default size.
        Assert.Equal(1.0, AgentCardScale.NextCardScale(1.75, 0), 6);
        Assert.Equal(1.0, AgentCardScale.NextCardScale(1.0, 0), 6);
    }

    [Fact]
    public void TerminalTextStepsFollowTheQuarterStepRange()
    {
        Assert.Equal(1.25, AgentCardScale.NextTerminalScale(1.0, 1), 6);
        Assert.Equal(2.5, AgentCardScale.NextTerminalScale(2.5, 1), 6);
        Assert.Equal(0.5, AgentCardScale.NextTerminalScale(0.5, -1), 6);
        Assert.Equal(1.0, AgentCardScale.NextTerminalScale(1.5, 0), 6);
    }

    [Fact]
    public void TerminalFontFollowsCardsAndTerminalScaleTogether()
    {
        Assert.Equal(13.0, AgentCardScale.ComputeTerminalFontSize(1.0, 1.0), 6);
        // 13 x 1.25 = 16.25, rounded to one decimal.
        Assert.Equal(16.2, AgentCardScale.ComputeTerminalFontSize(1.0, 1.25), 6);
        Assert.Equal(16.2, AgentCardScale.ComputeTerminalFontSize(1.25, 1.0), 6);
        Assert.Equal(26.0, AgentCardScale.ComputeTerminalFontSize(2.0, 1.0), 6);
        // Both scales multiply, so a big card and a big terminal give the largest text.
        Assert.Equal(32.0, AgentCardScale.ComputeTerminalFontSize(2.0, 2.5), 6);
        // Small settings stay readable.
        Assert.Equal(8.0, AgentCardScale.ComputeTerminalFontSize(0.75, 0.5), 6);
    }

    [Fact]
    public void TerminalDrawerRectFollowsTheCardScale()
    {
        var card = new CanvasRect(100, 100, BaseWidth * 2, 480);
        var drawer = AgentCardLayout.FromDip(card).TerminalDrawerRect!.Value;

        // Large expanded cards cap chrome at 150% and share one details row.
        Assert.Equal(115, drawer.X, 6);
        Assert.Equal(208, drawer.Y, 6);
        Assert.Equal(card.Width - 30, drawer.Width, 6);
        Assert.Equal(card.Height - 174, drawer.Height, 6);
        Assert.True(drawer.X >= card.X && drawer.Y >= card.Y);
        Assert.True(drawer.X + drawer.Width <= card.X + card.Width, "Drawer stays inside the card width.");
        Assert.True(drawer.Y + drawer.Height <= card.Y + card.Height, "Drawer stays inside the card height.");
    }

    [Fact]
    public void ContextMenuOffersSeparateCardAndTerminalSizeControls()
    {
        int? cardSteps = null;
        int? terminalSteps = null;
        var note = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
            new(100, 100), new(380, 240), Text: "Codex", AgentTaskId: "task-size", AgentRole: "codex");

        using var menu = AgentCardContextMenuBuilder.Build(note, isLive: false,
            _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { },
            onCardSizeStep: steps => cardSteps = steps,
            onTerminalTextStep: steps => terminalSteps = steps);

        var items = menu.Items.OfType<ToolStripMenuItem>().ToArray();
        var sizeMenu = Assert.Single(items, i => i.Text!.StartsWith("Card size:", StringComparison.Ordinal));
        var textMenu = Assert.Single(items, i => i.Text!.StartsWith("Terminal text:", StringComparison.Ordinal));

        Assert.Contains("%", sizeMenu.Text);
        Assert.Contains("pt", textMenu.Text);
        Assert.Equal(3, sizeMenu.DropDownItems.Count);
        Assert.Equal(3, textMenu.DropDownItems.Count);

        var biggerCard = sizeMenu.DropDownItems.OfType<ToolStripMenuItem>()
            .Single(i => i.Text!.Contains("Bigger", StringComparison.Ordinal));
        biggerCard.PerformClick();
        Assert.Equal(1, cardSteps);
        Assert.Null(terminalSteps);

        var smallerText = textMenu.DropDownItems.OfType<ToolStripMenuItem>()
            .Single(i => i.Text!.Contains("Smaller", StringComparison.Ordinal));
        smallerText.PerformClick();
        Assert.Equal(-1, terminalSteps);
        Assert.Equal(1, cardSteps);

        var resetText = textMenu.DropDownItems.OfType<ToolStripMenuItem>()
            .Single(i => i.Text!.Contains("Reset", StringComparison.Ordinal));
        resetText.PerformClick();
        Assert.Equal(0, terminalSteps);
    }

    [Fact]
    public void ChatTextFollowsTheCardSizeButNotTheTerminalSize()
    {
        Assert.Equal(13.0, AgentCardScale.ComputeChatFontSize(1.0, AgentCardScale.DefaultChatFontSize), 6);
        // 13 x 1.25 = 16.25, rounded to one decimal, exactly like the terminal formula.
        Assert.Equal(16.2, AgentCardScale.ComputeChatFontSize(1.25, 13), 6);
        // The terminal scale is not an input, so it cannot move the chat text.
        Assert.Equal(13.0, AgentCardScale.ComputeChatFontSize(1.0, AgentCardScale.DefaultChatFontSize), 6);
        // And the chat size does not enter the terminal formula.
        Assert.Equal(16.2, AgentCardScale.ComputeTerminalFontSize(1.0, 1.25), 6);
        Assert.Equal(13.0, AgentCardScale.ComputeTerminalFontSize(1.0, 1.0), 6);
    }

    [Fact]
    public void ChatSizeStepsStayInsideTheirOwnRange()
    {
        Assert.Equal(14.0, AgentCardScale.NextChatFontSize(13, 1), 6);
        Assert.Equal(12.0, AgentCardScale.NextChatFontSize(13, -1), 6);
        // The upper and lower bounds hold.
        Assert.Equal(AgentCardScale.MaximumChatFontSize, AgentCardScale.NextChatFontSize(AgentCardScale.MaximumChatFontSize, 1), 6);
        Assert.Equal(AgentCardScale.MinimumChatFontSize, AgentCardScale.NextChatFontSize(AgentCardScale.MinimumChatFontSize, -1), 6);
        // Zero means reset to the default size.
        Assert.Equal(AgentCardScale.DefaultChatFontSize, AgentCardScale.NextChatFontSize(20, 0), 6);
    }

    [Fact]
    public void ChatSizePersistsAndAnOldSettingsFileKeepsTheDefault()
    {
        string path = AgentCardScale.SettingsPath;
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            // A file written before chat text existed has no ChatFontSize key.
            System.IO.File.WriteAllText(path, "{\"CardScale\":1.0,\"TerminalScale\":1.0}");
            AgentCardScale.ResetForTests();
            Assert.Equal(AgentCardScale.DefaultChatFontSize, AgentCardScale.ChatTextSize, 6);

            Assert.True(AgentCardScale.AdjustChatScale(2));
            Assert.Equal(15.0, AgentCardScale.ChatTextSize, 6);
            Assert.Equal(15.0, AgentCardScale.ChatFontSize, 6);
            AgentCardScale.ResetForTests();
            Assert.Equal(15.0, AgentCardScale.ChatTextSize, 6);
            // The terminal size is untouched by a chat change.
            Assert.Equal(1.0, AgentCardScale.TerminalScale, 6);
        }
        finally
        {
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            AgentCardScale.ResetForTests();
        }
    }

    [Fact]
    public void ContextMenuOffersAChatTextSizeNextToTheTerminalOne()
    {
        int? chatSteps = null;
        var note = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
            new(100, 100), new(380, 240), Text: "Codex", AgentTaskId: "task-chat-size", AgentRole: "codex");

        using var menu = AgentCardContextMenuBuilder.Build(note, isLive: false,
            _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { },
            onChatTextStep: steps => chatSteps = steps);

        var chatMenu = Assert.Single(menu.Items.OfType<ToolStripMenuItem>(),
            i => i.Text!.StartsWith("Chat text:", StringComparison.Ordinal));
        Assert.Contains("pt", chatMenu.Text);
        Assert.Equal(3, chatMenu.DropDownItems.Count);
        var bigger = chatMenu.DropDownItems.OfType<ToolStripMenuItem>()
            .Single(i => i.Text!.Contains("Bigger", StringComparison.Ordinal));
        bigger.PerformClick();
        Assert.Equal(1, chatSteps);
    }

    [Fact]
    public void CardAndTerminalScalesAreIndependentOfTheLayoutScale()
    {
        // The layout scale comes from the card box only, so terminal text can grow without the card.
        Assert.Equal(1.0, AgentCardScale.ForSize(BaseWidth, BaseHeight), 6);
        Assert.Equal(19.5, AgentCardScale.ComputeTerminalFontSize(1.0, 1.5), 6);
    }
}
