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
    internal sealed record CodexOutputItem(Guid Card, string Session, string File, string Text, long Sequence);
    internal static CodexOutputItem LatestOutput(System.Collections.Generic.IEnumerable<CodexOutputItem> items) =>
        items.OrderByDescending(item => item.Sequence).First();
    internal static bool OutputSequenceSaved(long sequence, long currentSequence, long savedRevision, long revision) =>
        sequence <= currentSequence && savedRevision == revision;

    private void ToggleCodexOutput(Guid id)
    {
        if (_annotationDocument?.Items.FirstOrDefault(x => x.Id == id && x.IsAgentCard()) is not { } card) return;
        _annotationDocument.Update(card with { AgentOutputEnabled = !card.AgentOutputEnabled });
        if (card.AgentOutputEnabled)
        {
            CodexOutputNotify.Deactivate(id);
        }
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
                        if (new FileInfo(file).Length > 4_000_000) { File.Delete(file); continue; }
                        using var data = JsonDocument.Parse(File.ReadAllText(file));
                        if (data.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                            && text.GetString() is { Length: > 0 } value
                            && data.RootElement.TryGetProperty("sequence", out var sequence) && sequence.TryGetInt64(out long order))
                            result.Add(new(card, session, file, value, order));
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
        if (!owner.AgentOutputEnabled) return false;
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
        var projection = AgentOutputProjection.Project(owner, existing, item.Text, item.Sequence, priorSession);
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
