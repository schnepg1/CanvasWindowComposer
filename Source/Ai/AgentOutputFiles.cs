using System;
using System.IO;
using System.Text;

namespace CanvasDesktop.Agent;

/// <summary>Immutable full answers for generated notes; annotation files hold only their ids.</summary>
internal static class AgentOutputFiles
{
    internal static string Store(string root, Guid card, string text)
    {
        string key = AgentOutputProjection.Hash(text);
        string directory = Path.Combine(root, card.ToString("N"), "answers");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, key + ".txt");
        // Never acknowledge a queue entry using a pre-existing damaged answer file.
        if (File.Exists(path) && Read(root, card, key) == text) return key;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { try { File.Delete(temporary); } catch (IOException) { } }
        return key;
    }

    internal static string? Read(string root, Guid card, string? key)
    {
        if (key is not { Length: 64 } || key.AsSpan().IndexOfAnyExcept("0123456789ABCDEF") >= 0) return null;
        string path = Path.Combine(root, card.ToString("N"), "answers", key + ".txt");
        if (!File.Exists(path)) return null;
        string text = File.ReadAllText(path, Encoding.UTF8);
        return AgentOutputProjection.Hash(text) == key ? text : null;
    }
}
