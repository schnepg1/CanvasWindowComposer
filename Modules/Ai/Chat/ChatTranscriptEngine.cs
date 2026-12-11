using System;
using System.Collections.Generic;
using System.Text;

namespace CanvasDesktop.Ai;

/// <summary>
/// UI-free transcript state for one agent session. The engine is thread-safe: the
/// Herdr pump feeds bytes on a background thread while the pane drains deltas on the
/// dispatcher. All capacity limits are enforced here so the pane never buffers
/// unbounded terminal output.
/// </summary>
public sealed class ChatTranscriptEngine
{
    private const int MaximumEntryLength = 256 * 1024;
    private const int MaximumEntries = 1000;
    private const int MaximumTotalLength = 4 * 1024 * 1024;
    private const string TruncationNotice = "Output truncated — clear the chat or switch to the terminal.";
    private static readonly int ContentLimit = MaximumTotalLength - TruncationNotice.Length;
    private const int MaximumLineLength = MaximumEntryLength;
    private static readonly TimeSpan CompletionQuietWindow = TimeSpan.FromMilliseconds(500);
    private static readonly string[] ToolPrefixes =
        ["\u23FA", "\u25CF", "\u23BF", "> ", "$ ", "\u2713", "\u2717", "[tool]"];

    private readonly object _gate = new();
    private readonly AnsiTextSanitizer _sanitizer = new();
    private readonly TimeProvider _time;
    private readonly List<ChatEntry> _entries = [];
    private readonly List<ChatTranscriptDelta> _pending = [];
    private readonly StringBuilder _line = new();
    private long _revision;
    private int _totalLength;
    private Guid _historyId;
    private Guid _userPendingId;
    private Guid _assistantId;
    private Guid _toolId;
    private bool _sawUserPrompt;
    private bool _echoPending;
    private string _echoText = "";
    private bool _bufferingStopped;
    private DateTimeOffset _lastOutput;

    public ChatTranscriptEngine(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    public long Revision
    {
        get { lock (_gate) return _revision; }
    }

    /// <summary>Starts a fresh transcript and captures all pre-prompt output as history.</summary>
    public void BeginHistory()
    {
        lock (_gate)
        {
            ClearLocked(emitReset: true);
            _sawUserPrompt = false;
        }
    }

    /// <summary>Records the prompt the app just sent and arms best-effort echo suppression.</summary>
    public void NoteSentPrompt(string text)
    {
        lock (_gate)
        {
            if (_bufferingStopped) ResumeAfterTruncationLocked();
            _echoPending = false;
            FlushLineLocked(newline: false);
            // Flushing the pending line can hit a cap on its own. Make room again so the
            // prompt the app just sent is never dropped from the transcript.
            if (_bufferingStopped || !HasRoomForPromptLocked(text)) ResumeAfterTruncationLocked();
            _sawUserPrompt = true;
            _assistantId = Guid.Empty;
            _toolId = Guid.Empty;
            _echoPending = true;
            _echoText = NormalizePrompt(text);
            var entry = new ChatEntry(Guid.NewGuid(), ChatRole.User, ChatDelivery.Pending, text ?? "", false, false);
            AddEntryLocked(entry);
            _userPendingId = entry.Id;
            _lastOutput = _time.GetUtcNow();
        }
    }

    private bool HasRoomForPromptLocked(string? text) =>
        _entries.Count < MaximumEntries - 1 && _totalLength + (text?.Length ?? 0) <= ContentLimit;

    private void ResumeAfterTruncationLocked()
    {
        ClearLocked(emitReset: true);
        AddRawLocked(new ChatEntry(Guid.NewGuid(), ChatRole.System, ChatDelivery.None,
            "Earlier transcript truncated and cleared.", false, true));
    }

    public void Feed(ReadOnlySpan<byte> bytes)
    {
        lock (_gate) FeedText(_sanitizer.Feed(bytes));
    }

    public void Feed(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Feed(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>Flushes the decoder and pending line when the stream ends.</summary>
    public void Complete()
    {
        lock (_gate)
        {
            FeedText(_sanitizer.Flush());
            FlushLineLocked(newline: false);
            int index = IndexOf(_assistantId);
            if (index >= 0 && _entries[index].Streaming)
                UpdateEntryLocked(index, _entries[index] with { Streaming = false });
        }
    }

    public void AppendSystem(string text)
    {
        lock (_gate) AddRawLocked(new ChatEntry(Guid.NewGuid(), ChatRole.System, ChatDelivery.None, text ?? "", false, false));
    }

    public void MarkSendResult(ChatDelivery delivery, string? message = null)
    {
        lock (_gate)
        {
            int index = IndexOf(_userPendingId);
            if (index >= 0) UpdateEntryLocked(index, _entries[index] with { Delivery = delivery, Streaming = false });
            _userPendingId = Guid.Empty;
            if (!string.IsNullOrEmpty(message) && delivery != ChatDelivery.Accepted)
                AddRawLocked(new ChatEntry(Guid.NewGuid(), ChatRole.System, ChatDelivery.None, message, false, false));
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            int user = IndexOf(_userPendingId);
            if (user >= 0) UpdateEntryLocked(user, _entries[user] with { Delivery = ChatDelivery.Cancelled, Streaming = false });
            _userPendingId = Guid.Empty;
            int assistant = IndexOf(_assistantId);
            if (assistant >= 0 && _entries[assistant].Streaming)
                UpdateEntryLocked(assistant, _entries[assistant] with { Streaming = false });
            _line.Clear();
        }
    }

    public void Reset()
    {
        lock (_gate) ClearLocked(emitReset: true);
    }

    public void Tick() => Tick(_time.GetUtcNow());

    /// <summary>Flushes the pending partial line and closes a quiet streaming response.</summary>
    public void Tick(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_bufferingStopped && _line.Length > 0 && !_echoPending)
            {
                string line = _line.ToString();
                _line.Clear();
                AppendRoutedLocked(line, newline: false);
                _lastOutput = now;
            }

            int index = IndexOf(_assistantId);
            if (index < 0) return;
            var entry = _entries[index];
            if (entry.Streaming && now - _lastOutput >= CompletionQuietWindow)
                UpdateEntryLocked(index, entry with { Streaming = false });
        }
    }

    public IReadOnlyList<ChatEntry> Snapshot()
    {
        lock (_gate) return _entries.ToArray();
    }

    public IReadOnlyList<ChatTranscriptDelta> DrainDeltas()
    {
        lock (_gate)
        {
            var copy = _pending.ToArray();
            _pending.Clear();
            return copy;
        }
    }

    private void FeedText(string text)
    {
        if (text.Length == 0) return;
        lock (_gate)
        {
            if (_bufferingStopped) return;
            int assistant = IndexOf(_assistantId);
            if (assistant >= 0 && !_entries[assistant].Streaming)
                UpdateEntryLocked(assistant, _entries[assistant] with { Streaming = true });
            _lastOutput = _time.GetUtcNow();
            foreach (char c in text)
            {
                if (_bufferingStopped) break;
                if (c == '\r')
                {
                    _line.Clear();
                    continue;
                }
                if (c == '\n')
                {
                    FlushLineLocked(newline: true);
                    _lastOutput = _time.GetUtcNow();
                    continue;
                }

                _line.Append(c);
                if (_line.Length < MaximumLineLength) continue;
                string overflow = _line.ToString();
                _line.Clear();
                AppendRoutedLocked(overflow, newline: false);
                _lastOutput = _time.GetUtcNow();
            }
        }
    }

    private void FlushLineLocked(bool newline)
    {
        if (_line.Length == 0) return;
        string line = _line.ToString();
        _line.Clear();
        if (line.Length > 0) AppendRoutedLocked(line, newline);
    }

    private void AppendRoutedLocked(string line, bool newline)
    {
        string text = newline ? line + "\n" : line;
        if (!_sawUserPrompt)
        {
            EnsureHistoryLocked();
            AppendTextLocked(_historyId, text);
            return;
        }

        if (_echoPending)
        {
            if (string.Equals(NormalizeEchoLine(line), _echoText, StringComparison.Ordinal))
            {
                _echoPending = false;
                return;
            }
            _echoPending = false;
        }

        if (IsToolLine(line))
        {
            EnsureToolLocked();
            AppendTextLocked(_toolId, text);
        }
        else
        {
            EnsureAssistantLocked();
            AppendTextLocked(_assistantId, text);
        }
    }

    private void EnsureHistoryLocked()
    {
        if (IndexOf(_historyId) >= 0) return;
        _historyId = Guid.NewGuid();
        AddEntryLocked(new ChatEntry(_historyId, ChatRole.History, ChatDelivery.None, "", false, false));
    }

    private void EnsureAssistantLocked()
    {
        if (IndexOf(_assistantId) >= 0) return;
        _assistantId = Guid.NewGuid();
        AddEntryLocked(new ChatEntry(_assistantId, ChatRole.Assistant, ChatDelivery.None, "", true, false));
    }

    private void EnsureToolLocked()
    {
        if (IndexOf(_toolId) >= 0) return;
        _toolId = Guid.NewGuid();
        AddEntryLocked(new ChatEntry(_toolId, ChatRole.Tool, ChatDelivery.None, "", false, false));
    }

    private void AddEntryLocked(ChatEntry entry)
    {
        if (_bufferingStopped) return;
        if (_entries.Count >= MaximumEntries - 1)
        {
            StopBufferingLocked();
            return;
        }

        int room = Math.Min(MaximumEntryLength, Math.Max(0, ContentLimit - _totalLength));
        if (entry.Text.Length > room)
        {
            entry = entry with { Text = room > 0 ? entry.Text[..room] : "", Truncated = true };
        }

        _entries.Add(entry);
        _totalLength += entry.Text.Length;
        BumpAndQueue(entry);
        if (entry.Truncated) StopBufferingLocked();
    }

    private void AddRawLocked(ChatEntry entry)
    {
        if (_bufferingStopped) return;
        if (_entries.Count >= MaximumEntries - 1)
        {
            StopBufferingLocked();
            return;
        }
        int room = Math.Min(MaximumEntryLength, Math.Max(0, ContentLimit - _totalLength));
        bool truncated = entry.Text.Length > room;
        if (truncated) entry = entry with { Text = entry.Text[..room], Truncated = true };
        _entries.Add(entry);
        _totalLength += entry.Text.Length;
        BumpAndQueue(entry);
        if (truncated) StopBufferingLocked();
    }

    private void AppendTextLocked(Guid id, string text)
    {
        int index = IndexOf(id);
        if (index < 0) return;
        var entry = _entries[index];
        if (entry.Truncated) return;

        bool truncated = false;
        int room = MaximumEntryLength - entry.Text.Length;
        if (text.Length > room)
        {
            text = room > 0 ? text[..room] : "";
            truncated = true;
        }
        int totalRoom = Math.Max(0, ContentLimit - _totalLength);
        if (text.Length > totalRoom)
        {
            text = totalRoom > 0 ? text[..totalRoom] : "";
            truncated = true;
        }

        if (text.Length > 0)
        {
            entry = entry with { Text = entry.Text + text, Streaming = entry.Role == ChatRole.Assistant || entry.Streaming };
            _totalLength += text.Length;
        }
        if (truncated) entry = entry with { Truncated = true };
        _entries[index] = entry;
        BumpAndQueue(entry);

        if (truncated) StopBufferingLocked();
    }

    private void UpdateEntryLocked(int index, ChatEntry entry)
    {
        var previous = _entries[index];
        _totalLength += entry.Text.Length - previous.Text.Length;
        _entries[index] = entry;
        BumpAndQueue(entry);
    }

    private void StopBufferingLocked()
    {
        if (_bufferingStopped) return;
        _bufferingStopped = true;
        _line.Clear();
        if (_entries.Count >= MaximumEntries || _totalLength + TruncationNotice.Length > MaximumTotalLength) return;
        var notice = new ChatEntry(Guid.NewGuid(), ChatRole.System, ChatDelivery.None, TruncationNotice, false, true);
        _entries.Add(notice);
        _totalLength += notice.Text.Length;
        BumpAndQueue(notice);
    }

    private void ClearLocked(bool emitReset)
    {
        _entries.Clear();
        _pending.Clear();
        _sanitizer.Reset();
        _line.Clear();
        _totalLength = 0;
        _historyId = Guid.Empty;
        _userPendingId = Guid.Empty;
        _assistantId = Guid.Empty;
        _toolId = Guid.Empty;
        _sawUserPrompt = false;
        _echoPending = false;
        _echoText = "";
        _bufferingStopped = false;
        if (!emitReset) return;
        _revision++;
        _pending.Add(new ChatTranscriptDelta(ChatTranscriptChangeKind.Reset, null, _revision));
    }

    private void BumpAndQueue(ChatEntry entry)
    {
        _revision++;
        _pending.Add(new ChatTranscriptDelta(ChatTranscriptChangeKind.Upsert, entry, _revision));
    }

    private int IndexOf(Guid id) => id == Guid.Empty ? -1 : _entries.FindIndex(entry => entry.Id == id);

    private static bool IsToolLine(string line)
    {
        string trimmed = line.TrimStart();
        foreach (var prefix in ToolPrefixes)
            if (trimmed.StartsWith(prefix, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string NormalizePrompt(string? text)
    {
        foreach (var line in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string normalized = NormalizeEchoLine(line);
            if (normalized.Length > 0) return normalized;
        }
        return (text ?? "").Trim();
    }

    private static string NormalizeEchoLine(string line)
    {
        string trimmed = line.Trim();
        while (trimmed.Length > 0 && trimmed[0] is '>' or '$' or '\u23FA' or '\u25CF' or '\u23BF' or '\u276F')
            trimmed = trimmed[1..].TrimStart();
        return trimmed;
    }
}
