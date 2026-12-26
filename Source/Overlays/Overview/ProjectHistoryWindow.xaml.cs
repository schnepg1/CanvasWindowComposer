using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CanvasDesktop.Overlays;

internal sealed record HistoryRow(HistoryEntry Entry)
{
    public string Title => (Entry.Pinned ? "★  " : "") + Entry.Conversation.Title;
    public string Owner => $"{Entry.Card.CardTitle}   ·   {HerdrSessions.FindAgent(Entry.Card.ProfileId).DisplayName}" +
        (Entry.Archived ? "   ·   Archived" : "");
    public string When => Entry.Conversation.UpdatedAt.ToLocalTime().ToString("g");
    public string? Preview => Entry.MatchPreview;
    public override string ToString() => $"{Title}, {Owner}, {When}";
}

internal sealed partial class ProjectHistoryWindow : Window
{
    private readonly ProjectHistoryStore _store = new();
    private readonly string _folder;
    private readonly IReadOnlyList<HistoryCard> _cards;
    private readonly Func<HistoryEntry, string?> _checkOwner;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _pending;
    private HistoryEntry? Selected => (Results.SelectedItem as HistoryRow)?.Entry;
    internal HistoryEntry? ResumeEntry { get; private set; }
    internal bool Fork { get; private set; }

    internal ProjectHistoryWindow(string folder, IReadOnlyList<HistoryCard> cards, Func<HistoryEntry, string?> checkOwner)
    {
        _folder = folder;
        _cards = cards;
        _checkOwner = checkOwner;
        InitializeComponent();
        FolderLabel.Text = folder;
        FolderLabel.ToolTip = folder;
        Query.ToolTip = "Search titles, card names and available local messages. Large histories may be searched only in part.";
        Loaded += async (_, _) => { Query.Focus(); await RefreshAsync(); };
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
        Query.TextChanged += async (_, _) => await RefreshAsync(debounce: true);
        Archived.Click += async (_, _) => await RefreshAsync();
        Results.SelectionChanged += (_, _) => UpdateSelection();
        Results.KeyDown += (_, e) => { if (e.Key == Key.Enter) TryResume(); };
        Results.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(Results, source) is ListBoxItem)
                TryResume();
        };
        Resume.Click += (_, _) => TryResume();
        Branch.Click += (_, _) => TryResume(fork: true);
        ReadChat.Click += async (_, _) => await OpenReaderAsync();
        Back.Click += (_, _) => CloseReader();
        CopyBrief.Click += (_, _) => CopyHandoff();
        Export.Click += async (_, _) => await ExportAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Reader.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                CloseReader();
            }
        };
        TitleInput.TextChanged += (_, _) => UpdateRename();
        TitleInput.KeyDown += async (_, e) => { if (e.Key == Key.Enter && Rename.IsEnabled) await SaveAsync(Edit.Rename); };
        Rename.Click += async (_, _) => await SaveAsync(Edit.Rename);
        Pin.Click += async (_, _) => await SaveAsync(Edit.Pin);
        Archive.Click += async (_, _) => await SaveAsync(Edit.Archive);
        UpdateSelection();
    }

    private void TryResume(bool fork = false)
    {
        if (!Resume.IsEnabled || Selected is not { } entry || fork && !Branch.IsEnabled || Reader.IsVisible) return;
        if (_checkOwner(entry) is { } problem) { Status.Text = problem; return; }
        Fork = fork;
        ResumeEntry = entry;
        DialogResult = true;
    }

    private void UpdateRename() => Rename.IsEnabled = TitleInput.IsEnabled && Selected is { } entry &&
        !string.IsNullOrWhiteSpace(TitleInput.Text) && TitleInput.Text.Trim() != entry.Conversation.Title;

    private void UpdateSelection()
    {
        var entry = Selected;
        Pin.IsEnabled = Archive.IsEnabled = TitleInput.IsEnabled = entry != null && Results.IsEnabled;
        TitleInput.Text = entry?.Conversation.Title ?? "";
        UpdateRename();
        Pin.Content = entry?.Pinned == true ? "Un_pin" : "_Pin";
        Archive.Content = entry?.Archived == true ? "Rest_ore" : "Archi_ve";
        Resume.IsEnabled = entry is { Archived: false } && Results.IsEnabled;
        ReadChat.IsEnabled = entry != null && Results.IsEnabled;
        Branch.IsEnabled = Resume.IsEnabled && entry?.Card.ProfileId is "codex" or "opencode" or "claude";
        if (entry != null) Status.Text = entry.Archived ? "Restore this conversation to resume it." :
            _checkOwner(entry) ?? "Resume opens the original agent card.";
    }

    private async Task RefreshAsync(bool debounce = false, string? feedback = null)
    {
        _pending?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pending = request;
        var prior = Selected;
        Results.ItemsSource = null;
        Status.Text = "Searching…";
        try
        {
            if (debounce) await Task.Delay(250, request.Token);
            var results = await _store.SearchAsync(_folder, _cards, Query.Text, Archived.IsChecked == true, request.Token);
            if (request.IsCancellationRequested) return;
            var rows = results.Select(e => new HistoryRow(e)).ToArray();
            Results.ItemsSource = rows;
            Results.SelectedItem = rows.FirstOrDefault(r => r.Entry.Card == prior?.Card &&
                r.Entry.Conversation.SessionId == prior.Conversation.SessionId) ?? rows.FirstOrDefault();
            if (Results.SelectedItem != null) Results.ScrollIntoView(Results.SelectedItem);
            if (rows.Length == 0) Status.Text = "No matching conversations in this folder.";
            if (results is HistoryResults { IsPartial: true }) Status.Text += "  Some history could not be read.";
            if (feedback != null) Status.Text = feedback + "  " + Status.Text;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            if (!request.IsCancellationRequested) Status.Text = "Could not read history. Check access to the project and try again.";
        }
        finally { if (_pending == request) _pending = null; }
    }

    private enum Edit { Rename, Pin, Archive }

    private async Task SaveAsync(Edit edit)
    {
        if (!Results.IsEnabled || Selected is not { } entry) return;
        bool pinned = edit == Edit.Pin ? !entry.Pinned : entry.Pinned;
        bool archived = edit == Edit.Archive ? !entry.Archived : entry.Archived;
        var title = edit == Edit.Rename ? TitleInput.Text.Trim() : null;
        var token = _lifetime.Token;
        Query.IsEnabled = Archived.IsEnabled = Results.IsEnabled = false;
        UpdateSelection();
        Status.Text = "Saving…";
        try
        {
            await _store.UpdateAsync(_folder, entry, title, pinned, archived, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            if (!token.IsCancellationRequested)
            {
                Query.IsEnabled = Archived.IsEnabled = Results.IsEnabled = true;
                UpdateSelection();
                if (title != null) TitleInput.Text = title;
                Status.Text = "Could not save your change. Check access and try again.";
            }
            return;
        }
        if (token.IsCancellationRequested) return;
        Query.IsEnabled = Archived.IsEnabled = Results.IsEnabled = true;
        await RefreshAsync(feedback: edit switch
        {
            Edit.Rename => "Renamed.",
            Edit.Pin => pinned ? "Pinned." : "Unpinned.",
            _ => archived ? "Archived." : "Restored."
        });
    }

    private static bool IsStorageFailure(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or System.Text.Json.JsonException or NotSupportedException;
}
