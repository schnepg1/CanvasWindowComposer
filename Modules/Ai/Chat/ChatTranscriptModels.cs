using System;
using System.Collections.Generic;

namespace CanvasDesktop.Ai;

/// <summary>Who produced a transcript entry.</summary>
public enum ChatRole
{
    User = 0,
    Assistant = 1,
    Tool = 2,
    System = 3,
    History = 4,
    /// <summary>A diff block the user opened from the changed-file strip.</summary>
    FileDiff = 5
}

/// <summary>Delivery state of a user entry, mirroring the app's agent delivery result.</summary>
public enum ChatDelivery
{
    None = 0,
    Pending = 1,
    Accepted = 2,
    Rejected = 3,
    Unconfirmed = 4,
    TooLarge = 5,
    Cancelled = 6,
    Busy = 7,
    ConfirmationRequired = 8,
    SessionUnavailable = 9
}

/// <summary>Lifecycle of one tool step. <see cref="None"/> is not a tool entry.</summary>
public enum ChatToolStepState
{
    None = 0,
    Running = 1,
    Done = 2,
    Failed = 3,
    /// <summary>The turn was stopped before the step reported a result, so it did not finish.</summary>
    Cancelled = 4
}

/// <summary>One immutable line group in the transcript.</summary>
/// <remarks>
/// The members after <see cref="Truncated"/> are optional so every existing construction keeps
/// compiling. <see cref="PendingCommand"/> is display data only: this build has no approval
/// channel and never records a decision.
/// </remarks>
public sealed record ChatEntry(
    Guid Id,
    ChatRole Role,
    ChatDelivery Delivery,
    string Text,
    bool Streaming,
    bool Truncated,
    ChatToolStepState ToolState = ChatToolStepState.None,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? CompletedAt = null,
    bool Superseded = false,
    string? PendingCommand = null,
    IReadOnlyList<ChatFileChange>? FileChanges = null)
{
    /// <summary>The step duration, or null while the step is still running or was never timed.</summary>
    public TimeSpan? Duration =>
        StartedAt is { } started && CompletedAt is { } completed && completed >= started
            ? completed - started
            : null;
}

public enum ChatTranscriptChangeKind
{
    Upsert,
    Reset,
    /// <summary>Drop the entry with this id; it left the transcript (edit-and-resend).</summary>
    Remove
}

/// <summary>A coalesced change the UI applies in order.</summary>
public sealed record ChatTranscriptDelta(
    ChatTranscriptChangeKind Kind,
    ChatEntry? Entry,
    long Revision);
