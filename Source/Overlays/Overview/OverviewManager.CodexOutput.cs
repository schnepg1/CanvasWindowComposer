using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private bool _readingCodexOutput;
    private System.Windows.Window? _fullOutputWindow;
    internal sealed record CodexOutputItem(Guid Card, string Session, string File, string Text, long Sequence,
        string? FullKey = null, bool Provisional = false);
    internal static CodexOutputItem LatestOutput(System.Collections.Generic.IEnumerable<CodexOutputItem> items) =>
        items.OrderByDescending(item => item.Sequence).First();
    internal static bool OutputSequenceSaved(long sequence, long currentSequence, long savedRevision, long revision) =>
        sequence <= currentSequence && savedRevision == revision;

    private void ToggleCodexOutput(Guid id)
    {
        if (_annotationDocument?.Items.FirstOrDefault(x => x.Id == id && x.IsAgentCard()) is not { } card) return;
        bool wasEnabled = card.WantsAgentOutput;
        _agentRuntime.ClearAcceptedFeedback(id);
        _annotationDocument.Update(card with { AgentOutputEnabled = !wasEnabled });
        if (wasEnabled)
        {
            CodexOutputNotify.Deactivate(id);
        }
    }

    private async void ShowFullCodexOutput(Guid noteId)
    {
        if (_disposed || _fullOutputWindow != null || _annotationDocument?.Items.FirstOrDefault(x => x.Id == noteId) is not { } note
            || note.AgentOutputFullCardId is not { } card || note.AgentOutputFullKey is not { } key) return;
        string? text;
        try { text = await Task.Run(() => AgentOutputFiles.Read(CodexOutputNotify.Root, card, key)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { text = null; }
        if (_disposed || _fullOutputWindow != null) return;
        if (_annotationDocument?.Items.FirstOrDefault(x => x.Id == noteId) is not { } current
            || current.AgentOutputFullCardId != card || current.AgentOutputFullKey != key) return;
        if (text == null)
        {
            System.Windows.Forms.MessageBox.Show("The full answer file is unavailable or has changed.", "Canvas answer",
                System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
            return;
        }
        var editor = new System.Windows.Controls.TextBox
        {
            Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = System.Windows.TextWrapping.Wrap,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled,
            FontSize = 14, Padding = new System.Windows.Thickness(14)
        };
        var window = new System.Windows.Window { Title = "Full agent answer", Content = editor,
            Width = 760, Height = 620, MinWidth = 350, MinHeight = 250,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner };
        if (CanvasPanelOwner != IntPtr.Zero) new System.Windows.Interop.WindowInteropHelper(window).Owner = CanvasPanelOwner;
        _fullOutputWindow = window;
        const string layer = "FullCodexOutput";
        _layerCoordinator.Register(CanvasLayerTier.ModalDialogs, layer,
            () => CanvasZOrder.PlaceAtCeiling(new System.Windows.Interop.WindowInteropHelper(window).Handle, ShouldClampCanvasPanelsBelowTaskbar),
            () => window.IsVisible);
        window.Loaded += (_, _) => _layerCoordinator.RaiseAbove(CanvasLayerTier.ContextPopups);
        try { window.ShowDialog(); }
        finally { _layerCoordinator.Unregister(layer); _fullOutputWindow = null; }
    }

    private async void RefreshCodexOutputs()
    {
        if (_readingCodexOutput || _disposed || _annotationDocument == null) return;
        _readingCodexOutput = true;
        try
        {
            var items = await Task.Run(ReadCodexOutputs);
            if (_disposed || _annotationDocument == null) return;
            foreach (var group in items.GroupBy(item => item.Card))
            {
                var latest = LatestOutput(group);
                if (ApplyCodexOutput(latest))
                    foreach (var item in group) Acknowledge(item.File);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        finally { _readingCodexOutput = false; }
    }

    private static CodexOutputItem[] ReadCodexOutputs()
    {
        if (!Directory.Exists(CodexOutputNotify.Root)) return [];
        var result = new System.Collections.Generic.List<CodexOutputItem>();
        foreach (var directory in Directory.EnumerateDirectories(CodexOutputNotify.Root))
        {
            try
            {
                if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var card)) continue;
                _ = CodexOutputNotify.ReadCurrent(card, directory);
                foreach (string queue in Directory.EnumerateDirectories(directory))
                {
                string session = Path.GetFileName(queue);
                if (!Guid.TryParseExact(session, "N", out _)) continue;
                foreach (string file in Directory.EnumerateFiles(queue, "*.json").Order().Take(501))
                {
                    try
                    {
                        // Keep oversized queue entries rather than discarding an answer.
                        if (new FileInfo(file).Length > 64_000_000) continue;
                        using var data = JsonDocument.Parse(File.ReadAllText(file));
                        if (data.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                            && text.GetString() is { Length: > 0 } value
                            && data.RootElement.TryGetProperty("sequence", out var sequence) && sequence.TryGetInt64(out long order))
                        {
                            string? key = value.Length > AnnotationDocument.MaximumTextLength - 200
                                ? AgentOutputFiles.Store(CodexOutputNotify.Root, card, value) : null;
                            bool provisional = data.RootElement.TryGetProperty("provisional", out var provisionalValue)
                                && provisionalValue.ValueKind == JsonValueKind.True;
                            result.Add(new(card, session, file, value, order, key, provisional));
                        }
                        else File.Delete(file);
                    }
                    catch (JsonException) { try { File.Delete(file); } catch (IOException) { } }
                }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return [.. result];
    }

    private bool ApplyCodexOutput(CodexOutputItem item)
    {
        var document = _annotationDocument!;
        var owner = document.Items.FirstOrDefault(x => x.Id == item.Card && x.IsAgentCard());
        if (owner == null) return _annotationSavedRevision == document.Revision;
        if (!owner.WantsAgentOutput) return false;
        if (item.Sequence <= owner.AgentOutputSequence)
        {
            // An in-memory sequence is not an acknowledgement until persistence succeeds.
            return OutputSequenceSaved(item.Sequence, owner.AgentOutputSequence, _annotationSavedRevision, document.Revision);
        }
        // A replaced terminal cannot write to the current session's output card.
        bool priorSession = !CodexOutputNotify.IsCurrent(item.Card, item.Session);
        CanvasAnnotation? existing = owner.AgentOutputCardId is { } id
            ? document.Items.FirstOrDefault(x => x.Id == id && x.AgentOutputOwnerId == owner.Id) : null;
        if (owner.AgentOutputCardId != null && existing == null)
        {
            document.Update(owner with { AgentOutputEnabled = false, AgentOutputCardId = null });
            return false;
        }
        if (existing != null && _annotationEditor?.CurrentItem.Id == existing.Id) return false;
        if (string.IsNullOrWhiteSpace(item.Text)) return false;
        var projection = AgentOutputProjection.Project(owner, existing, item.Text, item.Sequence, priorSession,
            item.FullKey, item.Provisional);
        try
        {
            CanvasAnnotation[] changes = projection.Detached == null
                ? [projection.Owner, projection.Output] : [projection.Owner, projection.Output, projection.Detached];
            document.ApplyBatch(document.Revision, owner.DesktopId, changes);
            return _annotationLastSaveSucceeded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return false; }
    }

    private static void Acknowledge(string path) => _ = Task.Run(() =>
    { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
}
