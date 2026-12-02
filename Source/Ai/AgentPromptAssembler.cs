using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Agent;

internal sealed record AgentPromptNote(Guid Id, string Text);

internal sealed record AgentPromptContext(
    AgentPromptNote? Role = null,
    AgentPromptNote? Rules = null,
    AgentPromptNote? Notes = null,
    AgentContextSnapshot? Snapshot = null,
    IReadOnlyList<SkillManifest>? Skills = null)
{
    // Skills are materialized at launch; changing skills on a running card must NOT trigger
    // AgentContextAction.Pending live-context resend, so Equals/GetHashCode intentionally exclude Skills.
    public bool Equals(AgentPromptContext? other) =>
        other is not null
        && EqualityComparer<AgentPromptNote?>.Default.Equals(Role, other.Role)
        && EqualityComparer<AgentPromptNote?>.Default.Equals(Rules, other.Rules)
        && EqualityComparer<AgentPromptNote?>.Default.Equals(Notes, other.Notes)
        && EqualityComparer<AgentContextSnapshot?>.Default.Equals(Snapshot, other.Snapshot);

    public override int GetHashCode() => HashCode.Combine(Role, Rules, Notes, Snapshot);

    // The docking index contains only eligible, same-desktop notes, including hidden docked notes.
    public static AgentPromptContext Resolve(
        AnnotationDocument document,
        CanvasAnnotation card,
        IReadOnlyList<SkillManifest>? skills = null)
    {
        AgentPlugSlotState? Slot(AgentPlugKind kind) => card.AgentPlugs?.Slots?.FirstOrDefault(slot => slot.Kind == kind);
        AgentPromptNote? Note(AgentPlugKind kind) =>
            document.FindDockedNote(card.Id, kind, Slot(kind)?.DockedTextCardId) is { } note
                ? new(note.Id, AgentPromptAssembler.Normalize(note.Text))
                : null;

        return new(Note(AgentPlugKind.Role), Note(AgentPlugKind.Rules), Note(AgentPlugKind.Context),
            Slot(AgentPlugKind.Context)?.FrozenContext, skills);
    }
}

internal static class AgentPromptAssembler
{
    internal const string Replacement = "Kontextaktualisierung: Dieser Block ersetzt die bisherige Plug-Konfiguration. Fehlende Abschnitte gelten als leer. Die laufende Aufgabe bleibt bestehen.";
    internal const string Precedence = "Der räumliche Snapshot ergänzt die Context Notes. Bei Konflikten gelten die Context Notes.";
    private static readonly JsonSerializerOptions SnapshotJson = new() { WriteIndented = true, IgnoreReadOnlyProperties = true };

    internal static string Normalize(string? text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    public static string AssembleTask(AgentPromptContext context, string? task)
    {
        var sections = new List<string>();
        AppendContext(sections, context);
        AppendSkills(sections, context.Skills);
        AppendText(sections, "TASK", task);
        return string.Join("\n\n", sections);
    }

    public static string AssembleContextUpdate(AgentPromptContext context)
    {
        var sections = new List<string> { Replacement };
        AppendContext(sections, context);
        return string.Join("\n\n", sections);
    }

    private static void AppendContext(List<string> sections, AgentPromptContext context)
    {
        AppendText(sections, "ROLE", context.Role?.Text);
        AppendText(sections, "RULES & PROHIBITIONS", context.Rules?.Text);
        AppendText(sections, "CONTEXT NOTES", context.Notes?.Text);
        if (context.Snapshot is not { } snapshot) return;

        string json = JsonSerializer.Serialize(snapshot, SnapshotJson);
        int run = 0, longest = 0;
        foreach (char character in json)
        {
            run = character == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        string fence = new('`', Math.Max(3, longest + 1));
        string precedence = string.IsNullOrWhiteSpace(context.Notes?.Text) ? "" : Precedence + "\n\n";
        sections.Add($"## [CANVAS SPATIAL CONTEXT JSON]\n\n{precedence}{fence}json\n{json}\n{fence}");
    }

    internal static void AppendSkills(List<string> sections, IReadOnlyList<SkillManifest>? skills)
    {
        if (skills is not { Count: > 0 }) return;
        var lines = new List<string>
        {
            "## [SKILLS]",
            "",
            "The following skills are active and materialized in your isolated session skills directory:"
        };
        foreach (var skill in skills)
        {
            string desc = Normalize(skill.Description);
            lines.Add(string.IsNullOrEmpty(desc)
                ? $"- {skill.Name} ({skill.Id})"
                : $"- {skill.Name} ({skill.Id}): {desc}");
        }
        sections.Add(string.Join("\n", lines));
    }

    private static void AppendText(List<string> sections, string heading, string? text)
    {
        string normalized = Normalize(text);
        if (normalized.Length > 0)
            sections.Add($"## [{heading}]\n\n> " + normalized.Replace("\n", "\n> "));
    }
}
