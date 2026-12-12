using System;
using System.Collections.Generic;
using System.Globalization;

namespace CanvasDesktop.Agent;

/// <summary>
/// The small values a collapsed agent card shows about its chat: the last answer line, how
/// many tool steps the current turn ran, and how long the last turn took. The pane publishes
/// it on transcript change, so the card render pass never parses a transcript.
/// </summary>
internal sealed record AgentCardTranscriptSummary(string LastLine, int StepCount, TimeSpan? Elapsed)
{
    internal static readonly AgentCardTranscriptSummary Empty = new("", 0, null);

    internal bool HasContent => LastLine.Length > 0 || StepCount > 0 || Elapsed is not null;

    internal string StepText => StepCount switch
    {
        0 => "No tool steps",
        1 => "1 step",
        _ => $"{StepCount} steps"
    };

    internal string ElapsedText => Elapsed is { } elapsed ? FormatElapsed(elapsed) : "no timing";

    /// <summary>The one-line step and time summary under the last answer.</summary>
    internal string DetailText => StepText + " \u00B7 " + ElapsedText;

    /// <summary>The lines the collapsed card draws, in order.</summary>
    internal IReadOnlyList<string> ToLines() => LastLine.Length > 0
        ? [Shorten(LastLine), DetailText]
        : [DetailText];

    private static string Shorten(string line)
    {
        string trimmed = line.Trim();
        return trimmed.Length <= 72 ? trimmed : trimmed[..71] + "\u2026";
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        // Invariant: the summary reads the same on every user locale.
        return elapsed.TotalSeconds < 60
            ? ((int)elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " s"
            : $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
    }
}
