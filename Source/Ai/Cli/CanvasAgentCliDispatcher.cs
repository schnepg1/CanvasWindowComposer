using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed class CanvasAgentCliDispatcher(ICanvasAgentCliHost host)
{
    private readonly ICanvasAgentCliHost _host = host ?? throw new ArgumentNullException(nameof(host));

    public static bool TryParseCliArgs(
        string[] cliArgs,
        out CliCommandRequest? request,
        out string? error,
        out bool showHelp)
    {
        request = null;
        error = null;
        showHelp = false;

        if (cliArgs == null || cliArgs.Length == 0)
        {
            error = "Missing CLI command. Use '--cli --help' for usage.";
            return false;
        }

        if (cliArgs[0].Equals("--help", StringComparison.OrdinalIgnoreCase)
            || cliArgs[0].Equals("-h", StringComparison.OrdinalIgnoreCase)
            || cliArgs[0].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            showHelp = true;
            return false;
        }

        if (cliArgs.Length < 2 || cliArgs[0].StartsWith("--", StringComparison.Ordinal) || cliArgs[1].StartsWith("--", StringComparison.Ordinal))
        {
            error = "Expected '<group> <verb>' command (e.g. 'skill list', 'card create').";
            return false;
        }

        string command = $"{cliArgs[0].Trim().ToLowerInvariant()} {cliArgs[1].Trim().ToLowerInvariant()}";
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        for (int i = 2; i < cliArgs.Length; i++)
        {
            string token = cliArgs[i];
            if (token.Equals("--help", StringComparison.OrdinalIgnoreCase) || token.Equals("-h", StringComparison.OrdinalIgnoreCase))
            {
                showHelp = true;
                return false;
            }

            if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length <= 2)
            {
                error = $"Unexpected positional argument '{token}'. Options must start with '--'.";
                return false;
            }

            string rawKey = token[2..];
            string key = NormalizeKey(rawKey);
            if (i + 1 < cliArgs.Length && !cliArgs[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                string val = cliArgs[++i];
                if (bool.TryParse(val, out bool bVal) && IsBooleanFlag(key))
                    dict[key] = bVal;
                else if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double dVal) && IsNumericFlag(key))
                    dict[key] = dVal;
                else
                    dict[key] = val;
            }
            else
            {
                dict[key] = true;
            }
        }

        JsonElement argsElement = JsonSerializer.SerializeToElement(dict);
        request = new CliCommandRequest(command, argsElement);
        return true;
    }

    public static string FormatUsage() =>
        """
        CanvasDesktop --cli <command> [options]

        Commands:
          skill list
          skill create --name <name> --description <desc> [--body <md>] [--slug <slug>] [--tags <a,b>] [--category <cat>]
          skill import [--folder <path>]
          template list
          template create --name <name> [--profile <id>] [--role <text>] [--rules <text>] [--skills <a,b>] [--ignore-project-skills] [--ignore-team-skills]
          card create --template <name-or-id> [--x <num>] [--y <num>] [--task <task-id>]
          card set-skills --card <id-or-name> --skills <a,b> [--ignore-project-skills <true|false>] [--ignore-team-skills <true|false>]
          team create --name <name> [--templates <a,b>] [--x <num>] [--y <num>] [--skills <a,b>] [--ignore-project-skills]
          kanban boards
          kanban list --project <zone-id|main-repo-folder> [--status <backlog|ready|running|review|done|blocked|archived>]
          kanban claim --task <id> [--project <zone-id|folder>] [--card <id-or-name>] [--worktree <path>] [--branch <name>] [--template <id>] [--role <programmer|reviewer|merger>] [--note <text>]
          kanban move --task <id> --status <review|blocked|ready|done|running> [--project <zone-id|folder>] [--card <id-or-name>] [--note <text>]
          kanban link (--task <id> | --card <id-or-name>) [--worktree <path>] [--branch <name>] [--template <id>] [--role <text>] [--status <text>] [--note <text>]
          kanban send-home --card <id-or-name> [--cleanup <keep|worktree|all>] [--force]
        """;

    public async Task<CliCommandResponse> DispatchAsync(CliCommandRequest request, CancellationToken cancellation = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Command))
            return new CliCommandResponse(false, Error: "Command is required.");

        string command = request.Command.Trim().ToLowerInvariant();
        JsonElement args = request.Args;

        try
        {
            return command switch
            {
                "skill list" => new CliCommandResponse(true, await _host.ListSkillsAsync(cancellation).ConfigureAwait(false)),
                "skill create" => await HandleSkillCreateAsync(args, cancellation).ConfigureAwait(false),
                "skill import" => await HandleSkillImportAsync(args, cancellation).ConfigureAwait(false),
                "template list" => new CliCommandResponse(true, await _host.ListTemplatesAsync(cancellation).ConfigureAwait(false)),
                "template create" => await HandleTemplateCreateAsync(args, cancellation).ConfigureAwait(false),
                "card create" => await HandleCardCreateAsync(args, cancellation).ConfigureAwait(false),
                "card set-skills" => await HandleCardSetSkillsAsync(args, cancellation).ConfigureAwait(false),
                "team create" => await HandleTeamCreateAsync(args, cancellation).ConfigureAwait(false),
                "kanban boards" => await HandleKanbanBoardsAsync(args, cancellation).ConfigureAwait(false),
                "kanban list" => await HandleKanbanListAsync(args, cancellation).ConfigureAwait(false),
                "kanban claim" => await HandleKanbanClaimAsync(args, cancellation).ConfigureAwait(false),
                "kanban move" => await HandleKanbanMoveAsync(args, cancellation).ConfigureAwait(false),
                "kanban link" => await HandleKanbanLinkAsync(args, cancellation).ConfigureAwait(false),
                "kanban send-home" => await HandleKanbanSendHomeAsync(args, cancellation).ConfigureAwait(false),
                _ => new CliCommandResponse(false, Error: $"Unknown command '{request.Command}'.")
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            return new CliCommandResponse(false, Error: ex.Message);
        }
        catch (OperationCanceledException)
        {
            return new CliCommandResponse(false, Error: "Command was canceled.");
        }
    }

    private async Task<CliCommandResponse> HandleSkillCreateAsync(JsonElement args, CancellationToken cancellation)
    {
        string name = GetRequiredString(args, "name");
        string description = GetRequiredString(args, "description");
        string slug = GetOptionalString(args, "slug") ?? name;
        string body = GetOptionalString(args, "body") ?? string.Empty;
        string? category = GetOptionalString(args, "category");
        IReadOnlyList<string> tags = GetStringList(args, "tags");

        SkillManifest created = await _host.CreateSkillAsync(
            slug, name, description, body, tags, category, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, created);
    }

    private async Task<CliCommandResponse> HandleSkillImportAsync(JsonElement args, CancellationToken cancellation)
    {
        string? folder = GetOptionalString(args, "folder");
        SkillImportResult result = await _host.ImportSkillsAsync(folder, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, result);
    }

    private async Task<CliCommandResponse> HandleTemplateCreateAsync(JsonElement args, CancellationToken cancellation)
    {
        string name = GetRequiredString(args, "name");
        string profileId = GetOptionalString(args, "profile") ?? HerdrSessions.DefaultAgent.Id;
        string? roleText = GetOptionalString(args, "role");
        string? rulesText = GetOptionalString(args, "rules");
        IReadOnlyList<string> skillIds = GetStringList(args, "skills");
        bool ignoreProject = GetOptionalBool(args, "ignoreProjectSkills") ?? false;
        bool ignoreTeam = GetOptionalBool(args, "ignoreTeamSkills") ?? false;

        AgentTemplate created = await _host.CreateTemplateAsync(
            name, profileId, roleText, rulesText, skillIds, ignoreProject, ignoreTeam, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, created);
    }

    private async Task<CliCommandResponse> HandleCardCreateAsync(JsonElement args, CancellationToken cancellation)
    {
        string template = GetRequiredString(args, "template");
        double x = GetOptionalDouble(args, "x") ?? 0;
        double y = GetOptionalDouble(args, "y") ?? 0;
        string? taskId = GetOptionalString(args, "task");

        CliCreatedCardResult created = await _host.CreateCardAsync(template, x, y, taskId, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, created);
    }

    private async Task<CliCommandResponse> HandleCardSetSkillsAsync(JsonElement args, CancellationToken cancellation)
    {
        string card = GetRequiredString(args, "card");
        if (!TryGetProperty(args, "skills", out _))
            throw new ArgumentException("Missing required argument '--skills'.");

        IReadOnlyList<string> skillIds = GetStringList(args, "skills");
        bool? ignoreProject = GetOptionalBool(args, "ignoreProjectSkills");
        bool? ignoreTeam = GetOptionalBool(args, "ignoreTeamSkills");

        CliCardSkillsResult updated = await _host.SetCardSkillsAsync(
            card, skillIds, ignoreProject, ignoreTeam, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, updated);
    }

    private async Task<CliCommandResponse> HandleTeamCreateAsync(JsonElement args, CancellationToken cancellation)
    {
        string name = GetRequiredString(args, "name");
        IReadOnlyList<string> templates = GetStringList(args, "templates");
        double? x = GetOptionalDouble(args, "x");
        double? y = GetOptionalDouble(args, "y");
        IReadOnlyList<string>? skillIds = TryGetProperty(args, "skills", out _) ? GetStringList(args, "skills") : null;
        bool ignoreProject = GetOptionalBool(args, "ignoreProjectSkills") ?? false;

        CliCreatedTeamResult created = await _host.CreateTeamAsync(
            name, templates, x, y, skillIds, ignoreProject, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, created);
    }

    private async Task<CliCommandResponse> HandleKanbanBoardsAsync(JsonElement args, CancellationToken cancellation)
    {
        IReadOnlyList<CliKanbanBoardSummary> boards = await _host.KanbanBoardsAsync(cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, boards);
    }

    private async Task<CliCommandResponse> HandleKanbanListAsync(JsonElement args, CancellationToken cancellation)
    {
        string project = GetRequiredString(args, "project");
        string? statusFilter = GetOptionalString(args, "status");
        CliKanbanListResult result = await _host.KanbanListAsync(project, statusFilter, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, result);
    }

    private async Task<CliCommandResponse> HandleKanbanClaimAsync(JsonElement args, CancellationToken cancellation)
    {
        var claimArgs = new CliKanbanClaimArgs(
            GetOptionalString(args, "project"),
            GetRequiredString(args, "task"),
            GetOptionalString(args, "card"),
            GetOptionalString(args, "worktree"),
            GetOptionalString(args, "branch"),
            GetOptionalString(args, "template"),
            GetOptionalString(args, "role"),
            GetOptionalString(args, "note"));
        CliKanbanClaimResult result = await _host.KanbanClaimAsync(claimArgs, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, result);
    }

    private async Task<CliCommandResponse> HandleKanbanMoveAsync(JsonElement args, CancellationToken cancellation)
    {
        var moveArgs = new CliKanbanMoveArgs(
            GetOptionalString(args, "project"),
            GetRequiredString(args, "task"),
            GetRequiredString(args, "status"),
            GetOptionalString(args, "card"),
            GetOptionalString(args, "note"));
        CliKanbanMoveResult result = await _host.KanbanMoveAsync(moveArgs, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, result);
    }

    private async Task<CliCommandResponse> HandleKanbanLinkAsync(JsonElement args, CancellationToken cancellation)
    {
        string? taskId = GetOptionalString(args, "task");
        string? cardId = GetOptionalString(args, "card");
        if (string.IsNullOrWhiteSpace(taskId) && string.IsNullOrWhiteSpace(cardId))
            throw new ArgumentException("Missing required argument '--task' or '--card'.");

        var linkArgs = new CliKanbanLinkArgs(
            taskId,
            cardId,
            GetOptionalString(args, "worktree"),
            GetOptionalString(args, "branch"),
            GetOptionalString(args, "template"),
            GetOptionalString(args, "role"),
            GetOptionalString(args, "status"),
            GetOptionalString(args, "note"));
        CliKanbanLink? result = await _host.KanbanLinkAsync(linkArgs, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, result);
    }

    private async Task<CliCommandResponse> HandleKanbanSendHomeAsync(JsonElement args, CancellationToken cancellation)
    {
        var sendHomeArgs = new CliKanbanSendHomeArgs(
            GetRequiredString(args, "card"),
            GetOptionalString(args, "cleanup"),
            GetOptionalBool(args, "force"));
        CliKanbanSendHomeResult result = await _host.KanbanSendHomeAsync(sendHomeArgs, cancellation).ConfigureAwait(false);
        return new CliCommandResponse(true, result);
    }

    private static string NormalizeKey(string kebabOrCamel) => kebabOrCamel.ToLowerInvariant() switch
    {
        "ignore-project-skills" => "ignoreProjectSkills",
        "ignore-team-skills" => "ignoreTeamSkills",
        _ => kebabOrCamel
    };

    private static bool IsBooleanFlag(string key) =>
        key.Equals("ignoreProjectSkills", StringComparison.OrdinalIgnoreCase)
        || key.Equals("ignoreTeamSkills", StringComparison.OrdinalIgnoreCase)
        || key.Equals("force", StringComparison.OrdinalIgnoreCase);

    private static bool IsNumericFlag(string key) =>
        key.Equals("x", StringComparison.OrdinalIgnoreCase)
        || key.Equals("y", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetProperty(JsonElement args, string name, out JsonElement value)
    {
        if (args.ValueKind != JsonValueKind.Object)
        {
            value = default;
            return false;
        }

        if (args.TryGetProperty(name, out value))
            return true;

        foreach (JsonProperty prop in args.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string GetRequiredString(JsonElement args, string name)
    {
        string? value = GetOptionalString(args, name);
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"Missing required argument '--{name}'.");
        return value;
    }

    private static string? GetOptionalString(JsonElement args, string name)
    {
        if (!TryGetProperty(args, name, out JsonElement value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        return value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : value.ToString();
    }

    private static double? GetOptionalDouble(JsonElement args, string name)
    {
        if (!TryGetProperty(args, name, out JsonElement value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double d))
            return d;

        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            return parsed;

        throw new ArgumentException($"Argument '--{name}' must be a valid number.");
    }

    private static bool? GetOptionalBool(JsonElement args, string name)
    {
        if (!TryGetProperty(args, name, out JsonElement value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return value.GetBoolean();

        if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out bool parsed))
            return parsed;

        throw new ArgumentException($"Argument '--{name}' must be a boolean.");
    }

    private static IReadOnlyList<string> GetStringList(JsonElement args, string name)
    {
        if (!TryGetProperty(args, name, out JsonElement value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return [];

        if (value.ValueKind == JsonValueKind.Array)
        {
            return value.EnumerateArray()
                .Where(e => e.ValueKind != JsonValueKind.Null && e.ValueKind != JsonValueKind.Undefined)
                .Select(e => (e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString())?.Trim() ?? string.Empty)
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        string raw = value.ValueKind == JsonValueKind.String ? (value.GetString() ?? string.Empty) : value.ToString();
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
