using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Agent;

/// <summary>
/// Persists reusable agent templates to <c>agent-templates.json</c> under <see cref="AppConfig.ConfigDir"/>.
/// Local canvas agent cards never write to this store implicitly; promotion is always explicit.
/// </summary>
internal sealed class AgentTemplateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _path;
    private readonly object _gate = new();
    private IReadOnlyList<AgentTemplate> _templates;

    public AgentTemplateStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path)
            ? Path.Combine(AppConfig.ConfigDir, "agent-templates.json")
            : Path.GetFullPath(path);
        _templates = LoadFromDisk(_path);
    }

    public string FilePath => _path;

    public IReadOnlyList<AgentTemplate> Templates
    {
        get
        {
            lock (_gate)
                return _templates;
        }
    }

    public event Action? Changed;

    public AgentTemplate Save(AgentTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        string name = template.Name?.Trim() ?? "";
        if (name.Length == 0)
            throw new ArgumentException("Template name cannot be empty.", nameof(template));

        string profileId = string.IsNullOrWhiteSpace(template.ProfileId)
            ? HerdrSessions.DefaultAgent.Id
            : HerdrSessions.FindAgent(template.ProfileId).Id;

        string? roleText = string.IsNullOrWhiteSpace(template.RoleText) ? null : template.RoleText.Trim();
        string? rulesText = string.IsNullOrWhiteSpace(template.RulesText) ? null : template.RulesText.Trim();
        IReadOnlyList<string> skillIds = NormalizeSkillIds(template.SkillIds);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid id = template.Id == Guid.Empty ? Guid.NewGuid() : template.Id;

        AgentTemplate saved;
        lock (_gate)
        {
            var list = _templates.ToList();
            int existingIndex = list.FindIndex(t => t.Id == id);
            DateTimeOffset createdAt = existingIndex >= 0
                ? list[existingIndex].CreatedAtUtc
                : (template.CreatedAtUtc == default ? now : template.CreatedAtUtc);

            saved = new AgentTemplate(
                id,
                name,
                profileId,
                roleText,
                rulesText,
                skillIds,
                template.IgnoreProjectSkills,
                template.IgnoreTeamSkills,
                createdAt,
                now);

            if (existingIndex >= 0)
                list[existingIndex] = saved;
            else
                list.Add(saved);

            PersistAtomically(_path, list);
            _templates = list.AsReadOnly();
        }

        Changed?.Invoke();
        return saved;
    }

    public bool Delete(Guid id)
    {
        if (id == Guid.Empty)
            return false;

        bool removed;
        lock (_gate)
        {
            var list = _templates.ToList();
            int index = list.FindIndex(t => t.Id == id);
            if (index < 0)
                return false;

            list.RemoveAt(index);
            PersistAtomically(_path, list);
            _templates = list.AsReadOnly();
            removed = true;
        }

        if (removed)
            Changed?.Invoke();
        return removed;
    }

    public AgentTemplate? Find(string nameOrId)
    {
        if (string.IsNullOrWhiteSpace(nameOrId))
            return null;

        string query = nameOrId.Trim();
        lock (_gate)
        {
            if (Guid.TryParse(query, out Guid id))
            {
                foreach (var template in _templates)
                {
                    if (template.Id == id)
                        return template;
                }
            }

            foreach (var template in _templates)
            {
                if (string.Equals(template.Name, query, StringComparison.OrdinalIgnoreCase))
                    return template;
            }
        }

        return null;
    }

    public static AgentTemplate ExtractFromCard(string name, CanvasAnnotation card, AnnotationDocument? document = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        string resolvedName = string.IsNullOrWhiteSpace(name)
            ? (string.IsNullOrWhiteSpace(card.Text) ? HerdrSessions.FindAgent(card.AgentRole).DisplayName : card.Text.Trim())
            : name.Trim();

        string profileId = HerdrSessions.FindAgent(card.AgentRole).Id;
        var slots = card.AgentPlugs?.Slots;

        string? roleText = ResolveDockedNoteText(card.Id, AgentPlugKind.Role, slots, document);
        string? rulesText = ResolveDockedNoteText(card.Id, AgentPlugKind.Rules, slots, document);

        var skillsSlot = slots?.FirstOrDefault(s => s.Kind == AgentPlugKind.Skills);
        IReadOnlyList<string> skillIds = skillsSlot?.SelectedSkillIds is { IsDefaultOrEmpty: false } ids
            ? NormalizeSkillIds(ids)
            : [];

        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new AgentTemplate(
            Guid.NewGuid(),
            resolvedName,
            profileId,
            roleText,
            rulesText,
            skillIds,
            skillsSlot?.IgnoreProjectSkills ?? false,
            skillsSlot?.IgnoreTeamSkills ?? false,
            now,
            now);
    }

    internal static string? ResolveDockedNoteText(
        Guid cardId,
        AgentPlugKind kind,
        System.Collections.Immutable.ImmutableArray<AgentPlugSlotState>? slots,
        AnnotationDocument? document)
    {
        if (document == null || slots == null)
            return null;

        var slot = slots.Value.FirstOrDefault(s => s.Kind == kind);
        var note = document.FindDockedNote(cardId, kind, slot?.DockedTextCardId);
        return string.IsNullOrWhiteSpace(note?.Text) ? null : note.Text.Trim();
    }

    private static IReadOnlyList<string> NormalizeSkillIds(IReadOnlyList<string>? skillIds)
    {
        if (skillIds == null || skillIds.Count == 0)
            return [];

        return skillIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<AgentTemplate> LoadFromDisk(string path)
    {
        try
        {
            if (!File.Exists(path))
                return [];

            string json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return [];

            var doc = JsonSerializer.Deserialize<AgentTemplateFileDocument>(json, JsonOptions);
            if (doc?.Templates is not { Count: > 0 })
                return [];

            return doc.Templates
                .Where(t => t != null && !string.IsNullOrWhiteSpace(t.Name))
                .Select(t => t with
                {
                    Id = t.Id == Guid.Empty ? Guid.NewGuid() : t.Id,
                    Name = t.Name.Trim(),
                    ProfileId = string.IsNullOrWhiteSpace(t.ProfileId) ? HerdrSessions.DefaultAgent.Id : t.ProfileId.Trim(),
                    SkillIds = NormalizeSkillIds(t.SkillIds)
                })
                .ToArray();
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static void PersistAtomically(string path, List<AgentTemplate> templates)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = Path.Combine(
            dir ?? ".",
            $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

        var doc = new AgentTemplateFileDocument { Version = 1, Templates = templates };
        string json = JsonSerializer.Serialize(doc, JsonOptions);

        try
        {
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            if (File.Exists(path))
                File.Replace(tempPath, path, path + ".bak");
            else
                File.Move(tempPath, path);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception)
            {
                // Best-effort cleanup of temp file.
            }
        }
    }
}
