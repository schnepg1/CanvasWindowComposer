using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace CanvasDesktop.Overlays;

internal sealed partial class ProjectHistoryWindow
{
    private CancellationTokenSource? _reading;
    private string? _markdown;

    private async Task OpenReaderAsync()
    {
        if (Selected is not { } entry || Reader.Visibility == Visibility.Visible) return;
        ListPane.Visibility = Visibility.Collapsed;
        Reader.Visibility = Visibility.Visible;
        ReadTitle.Text = entry.Conversation.Title;
        Origin.Text = $"{new HistoryRow(entry).Owner}  ·  {entry.Conversation.SessionId}";
        Origin.ToolTip = Origin.Text;
        CopyBrief.IsEnabled = Export.IsEnabled = Draft.IsEnabled = false;
        ReadStatus.Text = "Reading saved messages…";
        Back.Focus();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _reading = request;
        try
        {
            var lines = await _store.TranscriptAsync(_folder, entry, request.Token);
            if (request.IsCancellationRequested) return;
            if (lines.Count == 0)
            {
                ReadStatus.Text = "No readable text in this session.";
                return;
            }
            string title = ReadTitle.Text, origin = Origin.Text;
            var rendered = await Task.Run(() => (
                Text: string.Join("\n\n", lines.Select(line => $"{line.Role}\n{line.Text}")),
                Markdown: ConversationText.Markdown(title, origin, lines),
                Brief: ConversationText.Brief(lines, 1200)), request.Token);
            if (request.IsCancellationRequested) return;
            _markdown = rendered.Markdown;
            Transcript.Text = rendered.Text;
            Transcript.ScrollToHome();
            Draft.Text = rendered.Brief;
            CopyBrief.IsEnabled = Export.IsEnabled = Draft.IsEnabled = true;
            ReadStatus.Text = $"{lines.Count} saved text entries. Tools and reasoning excluded.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            if (!request.IsCancellationRequested) ReadStatus.Text = "Cannot read this session. Check the provider history.";
        }
        finally { if (_reading == request) _reading = null; }
    }

    private void CloseReader()
    {
        _reading?.Cancel();
        Reader.Visibility = Visibility.Collapsed;
        ListPane.Visibility = Visibility.Visible;
        _markdown = null;
        Transcript.Clear();
        Draft.Clear();
        Results.Focus();
    }

    private void CopyHandoff()
    {
        if (_markdown == null) return;
        try
        {
            Clipboard.SetText($"Conversation reference — {ReadTitle.Text}\n{Origin.Text}\n\n{Draft.Text}");
            ReadStatus.Text = "Copied. Paste into another agent’s draft to review and send.";
        }
        catch (System.Runtime.InteropServices.ExternalException) { ReadStatus.Text = "Clipboard busy. Try again."; }
    }

    private async Task ExportAsync()
    {
        if (_markdown is not { } text) return;
        var dialog = new SaveFileDialog { Filter = "Markdown (*.md)|*.md", DefaultExt = ".md", FileName = "Conversation.md" };
        if (dialog.ShowDialog(this) != true) return;
        Export.IsEnabled = false;
        try
        {
            await File.WriteAllTextAsync(dialog.FileName, text);
            if (_markdown == text) ReadStatus.Text = "Transcript exported.";
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            if (_markdown == text) ReadStatus.Text = "Unable to export. Choose another location.";
        }
        finally { if (_markdown == text) Export.IsEnabled = true; }
    }
}
