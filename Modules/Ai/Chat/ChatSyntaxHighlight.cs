using System;
using System.Collections.Generic;

namespace CanvasDesktop.Ai;

public enum ChatTokenKind
{
    Plain = 0,
    Keyword = 1,
    String = 2,
    Number = 3,
    Comment = 4,
    Type = 5,
    Addition = 6,
    Deletion = 7
}

/// <summary>One classified run of a code block. Tokens cover the whole text in order.</summary>
public readonly record struct ChatToken(int Start, int Length, ChatTokenKind Kind);

/// <summary>
/// Small single-pass tokenizer for the languages the agents actually emit. It never uses
/// regex, never backtracks, and returns one plain token for an unknown language or for
/// text above <see cref="MaximumLength"/>, so a pathological block cannot stall the UI.
/// </summary>
public static class ChatSyntaxHighlight
{
    internal const int MaximumLength = 200_000;

    public static bool IsSupported(string? language) => NormalizeLanguage(language).Length > 0;

    public static IReadOnlyList<ChatToken> Tokenize(string? code, string? language)
    {
        if (string.IsNullOrEmpty(code)) return [];
        if (code.Length > MaximumLength) return [new ChatToken(0, code.Length, ChatTokenKind.Plain)];
        string normalized = NormalizeLanguage(language);
        if (normalized.Length == 0) return [new ChatToken(0, code.Length, ChatTokenKind.Plain)];

        var scan = new Scan(code);
        switch (normalized)
        {
            case "csharp":
                ScanCLike(scan, CSharp);
                break;
            case "json":
                ScanCLike(scan, Json);
                break;
            case "powershell":
                ScanCLike(scan, PowerShell);
                break;
            case "bash":
                ScanCLike(scan, Bash);
                break;
            case "xml":
                ScanXml(scan);
                break;
            case "diff":
                ScanDiff(scan);
                break;
            default:
                return [new ChatToken(0, code.Length, ChatTokenKind.Plain)];
        }
        return scan.Finish();
    }

    internal static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "";
        return language.Trim().ToLowerInvariant() switch
        {
            "cs" or "c#" or "csharp" or "c-sharp" => "csharp",
            "json" or "jsonc" or "json5" => "json",
            "xml" or "xaml" or "html" or "svg" or "csproj" or "msbuild" => "xml",
            "ps1" or "ps" or "pwsh" or "powershell" => "powershell",
            "sh" or "bash" or "shell" or "zsh" or "shellscript" or "console" => "bash",
            "diff" or "patch" or "udiff" => "diff",
            _ => ""
        };
    }

    private sealed record LanguageSpec(
        HashSet<string> Keywords,
        HashSet<string> Types,
        string? LineComment,
        string? BlockCommentOpen,
        string? BlockCommentClose,
        bool CommentNeedsBoundary);

    private static readonly LanguageSpec CSharp = new(
        [.. new[]
        {
            "abstract", "as", "async", "await", "base", "break", "case", "catch", "class", "const",
            "continue", "default", "delegate", "do", "else", "enum", "event", "explicit", "extern",
            "finally", "fixed", "for", "foreach", "get", "goto", "if", "implicit", "in", "interface",
            "internal", "is", "lock", "namespace", "new", "operator", "out", "override", "params",
            "partial", "private", "protected", "public", "readonly", "record", "ref", "return",
            "sealed", "set", "static", "struct", "switch", "this", "throw", "try", "typeof", "using",
            "var", "virtual", "void", "volatile", "when", "where", "while", "yield", "nameof", "with",
            "init", "required", "file", "global", "scoped"
        }],
        [.. new[]
        {
            "bool", "byte", "char", "decimal", "double", "float", "int", "long", "object", "sbyte",
            "short", "string", "uint", "ulong", "ushort", "nint", "nuint", "dynamic"
        }],
        "//", "/*", "*/", false);

    private static readonly LanguageSpec Json = new(
        [.. new[] { "true", "false", "null" }],
        [],
        null, null, null, false);

    private static readonly LanguageSpec PowerShell = new(
        [.. new[]
        {
            "begin", "break", "catch", "class", "continue", "data", "do", "dynamicparam", "else",
            "elseif", "end", "enum", "exit", "filter", "finally", "for", "foreach", "from",
            "function", "hidden", "if", "in", "param", "process", "return", "static", "switch",
            "throw", "trap", "try", "until", "using", "while", "workflow"
        }],
        [],
        "#", "<#", "#>", true);

    private static readonly LanguageSpec Bash = new(
        [.. new[]
        {
            "if", "then", "else", "elif", "fi", "for", "while", "until", "do", "done", "case",
            "esac", "in", "function", "return", "exit", "export", "local", "readonly", "declare",
            "set", "unset", "source", "shift", "break", "continue", "select", "time", "coproc"
        }],
        [],
        "#", null, null, true);

    private static void ScanCLike(Scan scan, LanguageSpec spec)
    {
        string text = scan.Text;
        while (scan.Position < text.Length)
        {
            char current = text[scan.Position];

            if (spec.LineComment is { Length: > 0 } lineComment
                && Matches(text, scan.Position, lineComment)
                && (!spec.CommentNeedsBoundary || IsCommentBoundary(text, scan.Position)))
            {
                int end = text.IndexOf('\n', scan.Position);
                if (end < 0) end = text.Length;
                scan.Classified(scan.Position, end - scan.Position, ChatTokenKind.Comment);
                scan.Position = end;
                continue;
            }

            if (spec.BlockCommentOpen is { Length: > 0 } open && spec.BlockCommentClose is { Length: > 0 } close
                && Matches(text, scan.Position, open))
            {
                int end = text.IndexOf(close, scan.Position + open.Length, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + close.Length;
                scan.Classified(scan.Position, end - scan.Position, ChatTokenKind.Comment);
                scan.Position = end;
                continue;
            }

            if (current is '"' or '\'')
            {
                int end = ScanQuoted(text, scan.Position, current, backslashEscape: true);
                scan.Classified(scan.Position, end - scan.Position, ChatTokenKind.String);
                scan.Position = end;
                continue;
            }

            if (char.IsAsciiDigit(current)
                || (current == '-' && scan.Position + 1 < text.Length && char.IsAsciiDigit(text[scan.Position + 1])))
            {
                int end = scan.Position + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '.' or '_'))
                    end++;
                scan.Classified(scan.Position, end - scan.Position, ChatTokenKind.Number);
                scan.Position = end;
                continue;
            }

            if (char.IsLetter(current) || current == '_' || current == '$')
            {
                int end = scan.Position + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '-'))
                    end++;
                string word = text[scan.Position..end];
                if (spec.Keywords.Contains(word))
                    scan.Classified(scan.Position, end - scan.Position, ChatTokenKind.Keyword);
                else if (spec.Types.Contains(word))
                    scan.Classified(scan.Position, end - scan.Position, ChatTokenKind.Type);
                scan.Position = end;
                continue;
            }

            scan.Position++;
        }
    }

    private static void ScanXml(Scan scan)
    {
        string text = scan.Text;
        int position = 0;
        while (position < text.Length)
        {
            if (text[position] != '<')
            {
                position++;
                continue;
            }

            if (Matches(text, position, "<!--"))
            {
                int commentEnd = text.IndexOf("-->", position + 4, StringComparison.Ordinal);
                int end = commentEnd < 0 ? text.Length : commentEnd + 3;
                scan.Classified(position, end - position, ChatTokenKind.Comment);
                position = end;
                continue;
            }

            int tagEnd = text.IndexOf('>', position + 1);
            if (tagEnd < 0) break;
            int nameStart = position + 1;
            if (nameStart < tagEnd && text[nameStart] is '/' or '?' or '!') nameStart++;
            int nameEnd = nameStart;
            while (nameEnd < tagEnd && (char.IsLetterOrDigit(text[nameEnd]) || text[nameEnd] is '_' or '-' or ':' or '.'))
                nameEnd++;
            if (nameEnd > nameStart) scan.Classified(nameStart, nameEnd - nameStart, ChatTokenKind.Type);

            int cursor = nameEnd;
            while (cursor < tagEnd)
            {
                if (text[cursor] is '"' or '\'')
                {
                    int quotedEnd = Math.Min(ScanQuoted(text, cursor, text[cursor], backslashEscape: false), tagEnd);
                    if (quotedEnd > cursor) scan.Classified(cursor, quotedEnd - cursor, ChatTokenKind.String);
                    cursor = Math.Max(quotedEnd, cursor + 1);
                    continue;
                }
                cursor++;
            }

            position = tagEnd + 1;
        }
        scan.Position = text.Length;
    }

    private static void ScanDiff(Scan scan)
    {
        string text = scan.Text;
        int position = 0;
        while (position < text.Length)
        {
            int newline = text.IndexOf('\n', position);
            int lineEnd = newline < 0 ? text.Length : newline;
            if (lineEnd > position)
            {
                var kind = text[position] switch
                {
                    '+' => ChatTokenKind.Addition,
                    '-' => ChatTokenKind.Deletion,
                    '@' => ChatTokenKind.Comment,
                    _ => ChatTokenKind.Plain
                };
                if (kind != ChatTokenKind.Plain) scan.Classified(position, lineEnd - position, kind);
            }
            if (newline < 0) break;
            position = newline + 1;
        }
        scan.Position = text.Length;
    }

    private static bool Matches(string text, int position, string value) =>
        position + value.Length <= text.Length
        && string.CompareOrdinal(text, position, value, 0, value.Length) == 0;

    private static bool IsCommentBoundary(string text, int position) =>
        position == 0 || char.IsWhiteSpace(text[position - 1])
        || text[position - 1] is ';' or '|' or '&' or '(' or '{' or ')';

    private static int ScanQuoted(string text, int start, char quote, bool backslashEscape)
    {
        int index = start + 1;
        while (index < text.Length)
        {
            char current = text[index];
            if (current == '\n') return index;
            if (backslashEscape && current == '\\' && index + 1 < text.Length)
            {
                index += 2;
                continue;
            }
            if (current == quote) return index + 1;
            index++;
        }
        return text.Length;
    }

    private sealed class Scan
    {
        private readonly List<ChatToken> _tokens = [];
        private int _plainStart;

        public Scan(string text) => Text = text;

        public string Text { get; }

        public int Position { get; set; }

        public void Classified(int start, int length, ChatTokenKind kind)
        {
            if (length <= 0 || start < _plainStart || start + length > Text.Length) return;
            if (start > _plainStart) _tokens.Add(new ChatToken(_plainStart, start - _plainStart, ChatTokenKind.Plain));
            _tokens.Add(new ChatToken(start, length, kind));
            _plainStart = start + length;
        }

        public IReadOnlyList<ChatToken> Finish()
        {
            if (_plainStart < Text.Length)
                _tokens.Add(new ChatToken(_plainStart, Text.Length - _plainStart, ChatTokenKind.Plain));
            return _tokens;
        }
    }
}
