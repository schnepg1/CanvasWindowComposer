using System;

namespace CanvasDesktop.Ai;

/// <summary>Who produced a transcript entry.</summary>
public enum ChatRole
{
    User = 0,
    Assistant = 1,
    Tool = 2,
    System = 3,
    History = 4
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

/// <summary>One immutable line group in the transcript.</summary>
public sealed record ChatEntry(
    Guid Id,
    ChatRole Role,
    ChatDelivery Delivery,
    string Text,
    bool Streaming,
    bool Truncated);

public enum ChatTranscriptChangeKind
{
    Upsert,
    Reset
}

/// <summary>A coalesced change the UI applies in order.</summary>
public sealed record ChatTranscriptDelta(
    ChatTranscriptChangeKind Kind,
    ChatEntry? Entry,
    long Revision);
