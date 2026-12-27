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

    private sealed class ScreenEntryState
    {
        public Guid Id;
        public ChatRole Role;
        public string Text = "";
        public ChatToolStepState ToolState;
        public DateTimeOffset? StartedAt;
        public DateTimeOffset? CompletedAt;
    }

    private readonly object _gate = new();
    private readonly AnsiTextSanitizer _sanitizer = new();
    private readonly TerminalScreen _screen = new();
    private readonly List<ScreenEntryState> _screenEntries = [];
    private readonly TimeProvider _time;
    private bool _screenMode;
    private int _initialHistoryCount = -1;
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
    private DateTimeOffset? _turnStartedAt;

    public ChatTranscriptEngine(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Tells the screen model the live terminal grid, so cursor positions match.</summary>
    public void SetGrid(int cols, int rows)
    {
        lock (_gate) _screen.SetGrid(cols, rows);
    }

    public long Revision
    {
        get { lock (_gate) return _revision; }
    }

    /// <summary>
    /// True while a prompt awaits delivery, an answer streams, or a tool step runs. The pane
    /// derives Stop enablement and its working indicator from this one state.
    /// </summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                int user = IndexOf(_userPendingId);
                bool pending = user >= 0 && _entries[user].Delivery == ChatDelivery.Pending;
                int assistant = IndexOf(_assistantId);
                bool streaming = assistant >= 0 && _entries[assistant].Streaming;
                int tool = IndexOf(_toolId);
                bool running = tool >= 0 && _entries[tool].ToolState == ChatToolStepState.Running;
                return pending || streaming || running;
            }
        }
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
            _screenEntries.Clear();
            if (_screenMode && _initialHistoryCount < 0)
                _initialHistoryCount = _screen.AllLines().Count;
            _echoPending = !_screenMode;
            CloseToolStepLocked();
            // The previous answer may still be open; read its changed files before it is orphaned.
            RefreshFileChangesLocked(_assistantId);
            FlushLineLocked(newline: false);
            // Flushing the pending line can hit a cap on its own. Make room again so the
            // prompt the app just sent is never dropped from the transcript.
            if (_bufferingStopped || !HasRoomForPromptLocked(text)) ResumeAfterTruncationLocked();
            _sawUserPrompt = true;
            _assistantId = Guid.Empty;
            _toolId = Guid.Empty;
            // The turn clock starts when the prompt is sent, so the footer's duration covers
            // the whole wait, not just the time after the first answer byte arrived.
            _turnStartedAt = _time.GetUtcNow();
            _echoPending = !_screenMode;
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
            if (_screenMode) RenderScreenLocked();
            FlushLineLocked(newline: false);
            CloseToolStepLocked();
            int index = IndexOf(_assistantId);
            if (index >= 0 && _entries[index].Streaming)
                UpdateEntryLocked(index, _entries[index] with
                {
                    Streaming = false,
                    CompletedAt = _entries[index].CompletedAt ?? _time.GetUtcNow()
                });
            CloseScreenEntries(completed: true);
            RefreshFileChangesLocked(_assistantId);
        }
    }

    /// <summary>Parses the changed files of a finished entry once, not on every delta.</summary>
    private void RefreshFileChangesLocked(Guid id)
    {
        int index = IndexOf(id);
        if (index < 0) return;
        var entry = _entries[index];
        if (entry.FileChanges is { Count: > 0 }) return;
        var changes = ChatFileChanges.Parse(entry.Text);
        if (changes.Count == 0) return;
        UpdateEntryLocked(index, entry with { FileChanges = changes });
    }

    public void AppendSystem(string text)
    {
        lock (_gate) AddRawLocked(new ChatEntry(Guid.NewGuid(), ChatRole.System, ChatDelivery.None, text ?? "", false, false));
    }

    public void MarkSendResult(ChatDelivery delivery, string? message = null, string? pendingCommand = null)
    {
        lock (_gate)
        {
            int index = IndexOf(_userPendingId);
            if (index >= 0)
            {
                // The pending command is display data for the approval card. Nothing here
                // records, forwards or fakes a decision: there is no approval channel yet.
                string? command = delivery == ChatDelivery.ConfirmationRequired ? pendingCommand : null;
                UpdateEntryLocked(index, _entries[index] with
                {
                    Delivery = delivery,
                    Streaming = false,
                    PendingCommand = command
                });
            }
            _userPendingId = Guid.Empty;
            CloseToolStepLocked();
            if (!string.IsNullOrEmpty(message) && delivery != ChatDelivery.Accepted)
                AddRawLocked(new ChatEntry(Guid.NewGuid(), ChatRole.System, ChatDelivery.None, message, false, false));
        }
    }

    /// <summary>
    /// Marks the answer to a retried prompt as superseded, so the transcript shows that it was
    /// replaced instead of silently duplicating the prompt.
    /// </summary>
    public void MarkSuperseded(Guid entryId)
    {
        lock (_gate)
        {
            int index = IndexOf(entryId);
            if (index < 0 || _entries[index].Superseded) return;
            UpdateEntryLocked(index, _entries[index] with { Superseded = true });
        }
    }

    /// <summary>The text of the nearest earlier user prompt, or null when there is none.</summary>
    public string? FindPrecedingPrompt(Guid entryId)
    {
        lock (_gate)
        {
            int index = IndexOf(entryId);
            if (index <= 0) return null;
            for (int cursor = index - 1; cursor >= 0; cursor--)
            {
                if (_entries[cursor].Role == ChatRole.User && _entries[cursor].Text.Length > 0)
                    return _entries[cursor].Text;
            }
            return null;
        }
    }

    /// <summary>
    /// Drops the named entry and every entry after it. Edit-and-resend uses this so the old
    /// prompt and its answer leave the transcript before the edited prompt is sent, and no
    /// streaming entry is left dangling.
    /// </summary>
    public bool TruncateFrom(Guid entryId)
    {
        lock (_gate)
        {
            int index = IndexOf(entryId);
            if (index < 0) return false;
            for (int cursor = _entries.Count - 1; cursor >= index; cursor--)
            {
                var removed = _entries[cursor];
                _totalLength -= removed.Text.Length;
                _entries.RemoveAt(cursor);
                BumpAndQueueRemove(removed);
            }

            if (IndexOf(_userPendingId) < 0) _userPendingId = Guid.Empty;
            if (IndexOf(_assistantId) < 0) _assistantId = Guid.Empty;
            if (IndexOf(_toolId) < 0) _toolId = Guid.Empty;
                        if (IndexOf(_historyId) < 0) _historyId = Guid.Empty;
            _screenEntries.RemoveAll(state => IndexOf(state.Id) < 0);
            _echoPending = false;
            _echoText = "";
            _sawUserPrompt = _entries.Exists(entry => entry.Role == ChatRole.User);
            return true;
        }
    }

    /// <summary>
    /// The transcript prefix up to and including <paramref name="entryId"/>, as prompt text for
    /// a forked agent card. History and diff rows are left out because they are terminal noise.
    /// </summary>
    public string ForkTranscript(Guid entryId)
    {
        lock (_gate)
        {
            int end = IndexOf(entryId);
            if (end < 0) return "";
            var text = new StringBuilder();
            for (int cursor = 0; cursor <= end; cursor++)
            {
                var entry = _entries[cursor];
                if (entry.Role is ChatRole.History or ChatRole.FileDiff) continue;
                string body = entry.Text.TrimEnd();
                if (body.Length == 0) continue;
                text.Append(entry.Role switch
                {
                    ChatRole.User => "User: ",
                    ChatRole.Tool => "Tool: ",
                    ChatRole.System => "System: ",
                    _ => "Assistant: "
                }).Append(body).Append("\n\n");
            }
            return text.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// The changed files of the current turn: every tool step after the last user prompt,
    /// merged per path. The pane draws its per-turn strip from this and clears it on the next
    /// prompt automatically, because a prompt starts a new turn.
    /// </summary>
    public IReadOnlyList<ChatFileChange> CurrentTurnFileChanges()
    {
        lock (_gate)
        {
            int start = 0;
            for (int cursor = _entries.Count - 1; cursor >= 0; cursor--)
            {
                if (_entries[cursor].Role != ChatRole.User) continue;
                start = cursor + 1;
                break;
            }

            var merged = new List<ChatFileChange>();
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int cursor = start; cursor < _entries.Count; cursor++)
            {
                if (_entries[cursor].FileChanges is not { Count: > 0 } files) continue;
                foreach (var file in files)
                {
                    if (index.TryGetValue(file.Path, out int existing))
                    {
                        var previous = merged[existing];
                        merged[existing] = previous with
                        {
                            Insertions = previous.Insertions + file.Insertions,
                            Deletions = previous.Deletions + file.Deletions
                        };
                    }
                    else
                    {
                        index[file.Path] = merged.Count;
                        merged.Add(file);
                    }
                }
            }
            return merged;
        }
    }

    /// <summary>
    /// Adds a diff block for the file the user opened from the changed-file strip. A second
    /// click on the same chip replaces the diff row it added before, so repeated clicks do
    /// not grow the transcript with duplicates.
    /// </summary>
    public void AppendFileDiff(string path, string diff)
    {
        lock (_gate)
        {
            string label = (path ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (label.Length == 0 || string.IsNullOrWhiteSpace(diff)) return;
            string header = "### Changes in " + label + "\n";
            string text = header + "\n```diff\n" + diff.TrimEnd('\n') + "\n```";
            if (_entries.Count > 0 && _entries[^1] is { Role: ChatRole.FileDiff } last
                && last.Text.StartsWith(header, StringComparison.Ordinal))
            {
                UpdateEntryLocked(_entries.Count - 1, last with { Text = text });
                return;
            }
            AddRawLocked(new ChatEntry(Guid.NewGuid(), ChatRole.FileDiff, ChatDelivery.None, text, false, false));
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            int user = IndexOf(_userPendingId);
            if (user >= 0) UpdateEntryLocked(user, _entries[user] with { Delivery = ChatDelivery.Cancelled, Streaming = false });
            _userPendingId = Guid.Empty;
            // A stopped step did not finish, so it must not claim Done and its clean duration.
            CloseToolStepLocked(cancelled: true);
            int assistant = IndexOf(_assistantId);
            if (assistant >= 0 && _entries[assistant].Streaming)
                UpdateEntryLocked(assistant, _entries[assistant] with
                {
                    Streaming = false,
                    CompletedAt = _entries[assistant].CompletedAt ?? _time.GetUtcNow()
                });
            _line.Clear();
            CloseScreenEntries(completed: false);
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
            if (!_bufferingStopped && _line.Length > 0)
            {
                // While the sent prompt may still echo, hold back only a partial line that
                // is still a prefix of that echo. Any other output is real and must show now.
                if (_echoPending)
                {
                    string partial = NormalizeEchoLine(_line.ToString());
                    if (partial.Length > 0 && !_echoText.StartsWith(partial, StringComparison.Ordinal))
                        _echoPending = false;
                }
                if (!_echoPending)
                {
                    string line = _line.ToString();
                    _line.Clear();
                    AppendRoutedLocked(line, newline: false);
                    _lastOutput = now;
                }
            }

            if (_screenMode) CloseQuietScreenEntries(now);

            int index = IndexOf(_assistantId);
            if (index < 0) return;
            var entry = _entries[index];
            if (!entry.Streaming || now - _lastOutput < CompletionQuietWindow) return;
            UpdateEntryLocked(index, entry with
            {
                Streaming = false,
                CompletedAt = entry.CompletedAt ?? now
            });
            // A finished answer is the natural place to read changed files: one parse per
            // answer, never one per delta.
            RefreshFileChangesLocked(entry.Id);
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
            int index = 0;
            while (index < text.Length)
            {
                if (_bufferingStopped) break;
                char c = text[index++];
                if (c == AnsiTextSanitizer.MarkerStart)
                {
                    int end = text.IndexOf(AnsiTextSanitizer.MarkerEnd, index);
                    if (end < 0) break;
                    ApplyScreenMarkerLocked(text.AsSpan(index, end - index));
                    index = end + 1;
                    continue;
                }
                if (_screenMode)
                {
                    FeedScreenCharLocked(c);
                    continue;
                }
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
            if (_screenMode) RenderScreenLocked();
        }
    }

    /// <summary>
    /// Applies one layout marker from the sanitizer to the terminal screen. The first
    /// marker switches the engine from plain line routing to screen mirroring, because
    /// cursor-addressed output only makes sense on a screen.
    /// </summary>
    private void ApplyScreenMarkerLocked(ReadOnlySpan<char> marker)
    {
        if (!_screenMode)
        {
            _screenMode = true;
            _line.Clear();
            _echoPending = false;
        }
        int colon = marker.IndexOf(':');
        ReadOnlySpan<char> op = colon < 0 ? marker : marker[..colon];
        ReadOnlySpan<char> args = colon < 0 ? ReadOnlySpan<char>.Empty : marker[(colon + 1)..];
        switch (op)
        {
            case "pos":
                if (TryArgs(args, out int row, out int col)) _screen.MoveTo(row - 1, col - 1);
                break;
            case "up": _screen.MoveRelative(-IntArg(args, 1), 0); break;
            case "down": _screen.MoveRelative(IntArg(args, 1), 0); break;
            case "right": _screen.MoveRelative(0, IntArg(args, 1)); break;
            case "left": _screen.MoveRelative(0, -IntArg(args, 1)); break;
            case "col": _screen.MoveColumn(IntArg(args, 1) - 1); break;
            case "row": _screen.MoveRow(IntArg(args, 1) - 1); break;
            case "eraseD": _screen.EraseDisplay(IntArg(args, 0)); break;
            case "eraseL": _screen.EraseLine(IntArg(args, 0)); break;
            case "eraseC": _screen.EraseChars(IntArg(args, 1)); break;
            case "scrollU": _screen.ScrollUp(IntArg(args, 1)); break;
            case "scrollD": _screen.ScrollDown(IntArg(args, 1)); break;
            case "alt": _screen.AlternateScreen(); break;
        }
    }

    private static bool TryArgs(ReadOnlySpan<char> args, out int first, out int second)
    {
        first = 1;
        second = 1;
        int comma = args.IndexOf(',');
        if (comma < 0) return int.TryParse(args, out first);
        return int.TryParse(args[..comma], out first) && int.TryParse(args[(comma + 1)..], out second);
    }

    private static int IntArg(ReadOnlySpan<char> args, int fallback)
        => int.TryParse(args, out int value) && value > 0 ? value : fallback;

    private void FeedScreenCharLocked(char c)
    {
        switch (c)
        {
            case '\r': _screen.CarriageReturn(); break;
            case '\n': _screen.NewLine(); break;
            default: _screen.Print(c); break;
        }
    }

    /// <summary>
    /// Rebuilds the transcript from the terminal screen: lines before the first prompt
    /// are the collapsed history, and the lines after the prompt are the current answer
    /// and its tool steps. The text is replaced in place, so ``Working (3m 12s …)`` and
    /// other redrawn status lines update live instead of appending duplicates.
    /// </summary>
    private void RenderScreenLocked()
    {
        if (!_screenMode || _bufferingStopped) return;
        var lines = _screen.AllLines();
        if (!_sawUserPrompt)
        {
            SetHistoryTextLocked(string.Join("\n", lines));
            return;
        }

        int promptRow = FindPromptRow(lines, _echoText);
        int historyEnd = _initialHistoryCount >= 0
            ? Math.Min(_initialHistoryCount, lines.Count)
            : lines.Count;
        int responseStart;
        if (promptRow >= 0)
        {
            historyEnd = Math.Min(historyEnd, promptRow);
            responseStart = promptRow + 1;
            // A long prompt wraps onto following rows; skip those echo rows too.
            string matched = NormalizeEchoLine(lines[promptRow]);
            if (matched.Length < _echoText.Length)
            {
                string remaining = _echoText[matched.Length..].TrimStart();
                while (responseStart < lines.Count && remaining.Length > 0)
                {
                    string next = NormalizeEchoLine(lines[responseStart]);
                    if (next.Length == 0 || !remaining.StartsWith(next, StringComparison.Ordinal)) break;
                    remaining = remaining[next.Length..].TrimStart();
                    responseStart++;
                }
            }
        }
        else
        {
            responseStart = Math.Min(historyEnd, lines.Count);
        }

        int historyTake = Math.Max(0, Math.Min(historyEnd, lines.Count));
        var historyLines = new List<string>(historyTake);
        for (int i = 0; i < historyTake; i++) historyLines.Add(lines[i]);
        SetHistoryTextLocked(string.Join("\n", historyLines));

        int responseEnd = FindInputPlaceholder(lines, responseStart);
        if (responseEnd < 0) responseEnd = lines.Count;
        var responseLines = new List<string>(Math.Max(0, responseEnd - responseStart));
        for (int i = responseStart; i < responseEnd; i++) responseLines.Add(lines[i]);
        SyncScreenEntriesLocked(BuildScreenResponse(responseLines));
    }

    private void SetHistoryTextLocked(string text)
    {
        if (text.Length > MaximumEntryLength) text = text[..MaximumEntryLength];
        EnsureHistoryLocked();
        int index = IndexOf(_historyId);
        if (index < 0) return;
        var entry = _entries[index];
        if (entry.Text == text) return;
        UpdateEntryLocked(index, entry with { Text = text });
    }

    private static List<(ChatRole Role, string Text)> BuildScreenResponse(List<string> lines)
    {
        int start = 0;
        int end = lines.Count;
        while (start < end && lines[start].Trim().Length == 0) start++;
        while (end > start && lines[end - 1].Trim().Length == 0) end--;
        var desired = new List<(ChatRole Role, string Text)>();
        ChatRole? role = null;
        var text = new StringBuilder();
        for (int i = start; i < end; i++)
        {
            ChatRole lineRole = IsToolLine(lines[i]) ? ChatRole.Tool : ChatRole.Assistant;
            if (role is null || lineRole != role)
            {
                if (role is not null) desired.Add((role.Value, text.ToString()));
                text.Clear();
                role = lineRole;
            }
            else
            {
                text.Append('\n');
            }
            text.Append(lines[i]);
        }
        if (role is not null) desired.Add((role.Value, text.ToString()));
        return desired;
    }

    private void SyncScreenEntriesLocked(List<(ChatRole Role, string Text)> desired)
    {
        int shared = Math.Min(_screenEntries.Count, desired.Count);
        int cut = 0;
        while (cut < shared && _screenEntries[cut].Role == desired[cut].Role) cut++;

        for (int i = _screenEntries.Count - 1; i >= cut; i--)
        {
            var state = _screenEntries[i];
            int index = IndexOf(state.Id);
            if (index >= 0)
            {
                var removed = _entries[index];
                _totalLength -= removed.Text.Length;
                _entries.RemoveAt(index);
                BumpAndQueueRemove(removed);
            }
            _screenEntries.RemoveAt(i);
        }

        var now = _time.GetUtcNow();
        for (int i = 0; i < cut; i++)
            UpdateScreenEntryLocked(i, desired[i].Role, desired[i].Text, i == desired.Count - 1, now);
        for (int i = cut; i < desired.Count; i++)
            AddScreenEntryLocked(desired[i].Role, desired[i].Text, i == desired.Count - 1, now);
    }

    private void UpdateScreenEntryLocked(int screenIndex, ChatRole role, string text, bool isLast, DateTimeOffset now)
    {
        var state = _screenEntries[screenIndex];
        if (text.Length > MaximumEntryLength) text = text[..MaximumEntryLength];
        int index = IndexOf(state.Id);
        if (index < 0) return;
        var entry = _entries[index];
        bool changed = state.Text != text || entry.Text != text;
        if (role == ChatRole.Tool)
        {
            if (isLast)
            {
                if (state.ToolState != ChatToolStepState.Running) changed = true;
                state.StartedAt ??= now;
                state.CompletedAt = null;
                state.ToolState = ChatToolStepState.Running;
            }
            else if (state.ToolState == ChatToolStepState.Running)
            {
                state.CompletedAt = now;
                state.ToolState = IsFailedStep(text) ? ChatToolStepState.Failed : ChatToolStepState.Done;
                changed = true;
            }
        }
        if (!changed) return;
        state.Text = text;
        var updated = entry with
        {
            Text = text,
            Streaming = role == ChatRole.Assistant,
            ToolState = role == ChatRole.Tool ? state.ToolState : entry.ToolState,
            StartedAt = role == ChatRole.Tool ? state.StartedAt : entry.StartedAt,
            CompletedAt = role == ChatRole.Tool ? state.CompletedAt : entry.CompletedAt
        };
        UpdateEntryLocked(index, updated);
    }

    private void AddScreenEntryLocked(ChatRole role, string text, bool isLast, DateTimeOffset now)
    {
        if (text.Length > MaximumEntryLength) text = text[..MaximumEntryLength];
        var id = Guid.NewGuid();
        ChatToolStepState tool = ChatToolStepState.None;
        DateTimeOffset? started = null;
        DateTimeOffset? completed = null;
        if (role == ChatRole.Tool)
        {
            started = now;
            if (isLast)
            {
                tool = ChatToolStepState.Running;
            }
            else
            {
                tool = IsFailedStep(text) ? ChatToolStepState.Failed : ChatToolStepState.Done;
                completed = now;
            }
        }
        else if (role == ChatRole.Assistant)
        {
            started = _turnStartedAt ?? now;
        }
        var entry = new ChatEntry(id, role, ChatDelivery.None, text, role == ChatRole.Assistant, false,
            tool, started, completed);
        AddEntryLocked(entry);
        if (IndexOf(id) < 0) return;
        _screenEntries.Add(new ScreenEntryState
        {
            Id = id,
            Role = role,
            Text = text,
            ToolState = tool,
            StartedAt = started,
            CompletedAt = completed
        });
    }

    private void CloseQuietScreenEntries(DateTimeOffset now)
    {
        foreach (var state in _screenEntries)
        {
            int index = IndexOf(state.Id);
            if (index < 0) continue;
            var entry = _entries[index];
            if (entry.Role != ChatRole.Assistant || !entry.Streaming) continue;
            if (now - _lastOutput < CompletionQuietWindow) continue;
            UpdateEntryLocked(index, entry with
            {
                Streaming = false,
                CompletedAt = entry.CompletedAt ?? now
            });
        }
    }

    private void CloseScreenEntries(bool completed)
    {
        var now = _time.GetUtcNow();
        foreach (var state in _screenEntries)
        {
            int index = IndexOf(state.Id);
            if (index < 0) continue;
            var entry = _entries[index];
            if (entry.Role == ChatRole.Assistant && entry.Streaming)
            {
                UpdateEntryLocked(index, entry with
                {
                    Streaming = false,
                    CompletedAt = entry.CompletedAt ?? now
                });
            }
            else if (entry.Role == ChatRole.Tool && entry.ToolState == ChatToolStepState.Running)
            {
                state.ToolState = completed
                    ? (IsFailedStep(entry.Text) ? ChatToolStepState.Failed : ChatToolStepState.Done)
                    : ChatToolStepState.Cancelled;
                state.CompletedAt = now;
                UpdateEntryLocked(index, entry with
                {
                    ToolState = state.ToolState,
                    CompletedAt = now
                });
            }
        }
    }

    private static int FindPromptRow(IReadOnlyList<string> lines, string echo)
    {
        if (echo.Length == 0) return -1;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string line = lines[i];
                string trimmed = line.TrimStart();
                bool glyph = trimmed.Length > 0 && trimmed[0] is '>' or '\u203A' or '\u276F' or '$';
                if (pass == 0 && !glyph) continue;
                string normalized = NormalizeEchoLine(line);
                if (normalized.Length == 0) continue;
                bool exact = string.Equals(normalized, echo, StringComparison.Ordinal);
                bool wrapped = normalized.Length >= 12 && echo.StartsWith(normalized, StringComparison.Ordinal);
                if (exact || wrapped) return i;
            }
        }
        return -1;
    }

    private static int FindInputPlaceholder(IReadOnlyList<string> lines, int from)
    {
        for (int i = lines.Count - 1; i >= from; i--)
        {
            string trimmed = lines[i].TrimStart();
            if (trimmed.Length == 0) continue;
            if (trimmed[0] is not ('>' or '\u203A' or '\u276F')) continue;
            string rest = trimmed[1..].Trim();
            if (rest.Length == 0
                || rest.StartsWith("Ask ", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("Try ", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("Type ", StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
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
            // The first non-tool line ends the open step, so its duration stops there.
            CloseToolStepLocked();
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
        // StartedAt/CompletedAt are the turn's own timing for an answer; the pane reads the
        // duration into its footer instead of keeping a second clock.
        AddEntryLocked(new ChatEntry(_assistantId, ChatRole.Assistant, ChatDelivery.None, "", true, false,
            StartedAt: _turnStartedAt ?? _time.GetUtcNow()));
    }

    private void EnsureToolLocked()
    {
        if (IndexOf(_toolId) >= 0) return;
        _toolId = Guid.NewGuid();
        AddEntryLocked(new ChatEntry(_toolId, ChatRole.Tool, ChatDelivery.None, "", false, false,
            ChatToolStepState.Running, _time.GetUtcNow()));
    }

    /// <summary>
    /// Closes the open tool step. The state is read from the step's first line, so a failed step
    /// stays visible while its row is collapsed. File changes are parsed once here, not on every
    /// appended line.
    /// </summary>
    private void CloseToolStepLocked(DateTimeOffset? now = null, bool cancelled = false)
    {
        if (_toolId == Guid.Empty) return;
        int index = IndexOf(_toolId);
        _toolId = Guid.Empty;
        if (index < 0) return;
        var entry = _entries[index];
        if (entry.ToolState != ChatToolStepState.Running) return;

        var completed = now ?? _time.GetUtcNow();
        var started = entry.StartedAt ?? completed;
        if (completed < started) completed = started;
        var changes = ChatFileChanges.Parse(entry.Text);
        UpdateEntryLocked(index, entry with
        {
            ToolState = cancelled ? ChatToolStepState.Cancelled
                : IsFailedStep(entry.Text) ? ChatToolStepState.Failed
                : ChatToolStepState.Done,
            CompletedAt = completed,
            FileChanges = changes.Count == 0 ? null : changes
        });
    }

    private static bool IsFailedStep(string text)
    {
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            return trimmed[0] is '\u2717' or '\u2718' or '\u26A0';
        }
        return false;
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
        _turnStartedAt = null;
        _screenEntries.Clear();
        _screen.Reset();
        _screenMode = false;
        _initialHistoryCount = -1;
        if (!emitReset) return;
        _revision++;
        _pending.Add(new ChatTranscriptDelta(ChatTranscriptChangeKind.Reset, null, _revision));
    }

    private void BumpAndQueue(ChatEntry entry)
    {
        _revision++;
        _pending.Add(new ChatTranscriptDelta(ChatTranscriptChangeKind.Upsert, entry, _revision));
    }

    private void BumpAndQueueRemove(ChatEntry entry)
    {
        _revision++;
        _pending.Add(new ChatTranscriptDelta(ChatTranscriptChangeKind.Remove, entry, _revision));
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
        while (trimmed.Length > 0 && trimmed[0] is '>' or '$' or '\u23FA' or '\u25CF' or '\u23BF' or '\u276F' or '\u203A')
            trimmed = trimmed[1..].TrimStart();
        return trimmed;
    }
}
