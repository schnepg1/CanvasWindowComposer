namespace CanvasDesktop.Kanban;

/// <summary>Pure text mapping when a canvas text card becomes a task card and back.</summary>
public static class KanbanCardTransfer
{
    public const string UntitledTaskTitle = "Untitled task";

    /// <summary>Matches the canvas annotation text limit; a task converted back always fits a text card.</summary>
    public const int MaximumTextCardLength = 10000;

    /// <summary>The first non-empty line becomes the title; the remaining lines become the description.</summary>
    public static KanbanTaskDraft FromTextCard(string? text)
    {
        string source = Normalize(text).Trim();
        string title = UntitledTaskTitle;
        string description = "";
        if (source.Length > 0)
        {
            var lines = source.Split('\n');
            int titleIndex = Array.FindIndex(lines, line => line.Trim().Length > 0);
            if (titleIndex >= 0)
            {
                title = Truncate(lines[titleIndex].Trim(), KanbanRules.MaximumTitleLength);
                string remaining = string.Join("\n", lines.Skip(titleIndex + 1).Select(line => line.TrimEnd())).Trim();
                description = Truncate(remaining, KanbanRules.MaximumDescriptionLength);
            }
        }
        return new KanbanTaskDraft(title, description, Array.Empty<Guid>());
    }

    public static string ToTextCardText(KanbanTaskView task)
    {
        ArgumentNullException.ThrowIfNull(task);
        string title = Normalize(task.Title).Trim();
        string description = Normalize(task.Description).Trim();
        string text = description.Length == 0 || string.Equals(description, title, StringComparison.Ordinal)
            ? title : title + "\n" + description;
        if (text.Length == 0) text = UntitledTaskTitle;
        return Truncate(text, MaximumTextCardLength);
    }

    private static string Normalize(string? value)
        => (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

    private static string Truncate(string value, int maximum)
        => value.Length <= maximum ? value : value[..maximum].TrimEnd();
}
