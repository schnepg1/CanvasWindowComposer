using System;
using System.Collections.Generic;
using System.Text;

namespace CanvasDesktop.Ai;

/// <summary>
/// Incremental terminal-output cleaner. It reassembles UTF-8 split across chunks,
/// removes ANSI escape sequences and keeps only printable text. A lone carriage
/// return is emitted as <c>'\r'</c> so the transcript engine can rewrite the current
/// line; CRLF pairs are normalized to a single newline. Layout escape sequences
/// (cursor position, erase, alternate screen) are emitted as private-use markers so
/// the transcript engine can mirror a redrawing terminal screen.
/// </summary>
public sealed class AnsiTextSanitizer
{
    internal const char MarkerStart = '\uE000';
    internal const char MarkerEnd = '\uE001';

    private enum State
    {
        Normal,
        Escape,
        Csi,
        Osc,
        OscEscape
    }

    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _csi = new();
    private State _state;
    private bool _pendingCarriageReturn;
    private char[] _buffer = [];

    /// <summary>Decodes and sanitizes one UTF-8 chunk, carrying partial state to the next call.</summary>
    public string Feed(ReadOnlySpan<byte> bytes)
    {
        int capacity = Encoding.UTF8.GetMaxCharCount(bytes.Length);
        if (_buffer.Length < capacity) _buffer = new char[Math.Max(capacity, 256)];
        int count = _decoder.GetChars(bytes, _buffer, flush: false);
        return Process(_buffer.AsSpan(0, count));
    }

    /// <summary>Sanitizes the incomplete tail and resets the incremental decoder.</summary>
    public string Flush()
    {
        var tail = new StringBuilder();
        var chars = new char[Encoding.UTF8.GetMaxCharCount(0)];
        int count = _decoder.GetChars(ReadOnlySpan<byte>.Empty, chars, flush: true);
        if (count > 0)
        {
            tail.Append(Process(chars.AsSpan(0, count)));
        }
        if (_pendingCarriageReturn)
        {
            _pendingCarriageReturn = false;
            tail.Append('\r');
        }
        _state = State.Normal;
        _csi.Clear();
        return tail.ToString();
    }

    /// <summary>One-shot helper for complete strings.</summary>
    public static string Strip(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sanitizer = new AnsiTextSanitizer();
        return RemoveMarkers(sanitizer.Feed(Encoding.UTF8.GetBytes(text)) + sanitizer.Flush());
    }

    internal static string RemoveMarkers(string text)
    {
        if (text.IndexOf(MarkerStart) < 0) return text;
        var result = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] != MarkerStart)
            {
                result.Append(text[index]);
                continue;
            }
            int end = text.IndexOf(MarkerEnd, index + 1);
            if (end < 0) break;
            index = end;
        }
        return result.ToString();
    }

    public void Reset()
    {
        _decoder.Reset();
        _state = State.Normal;
        _pendingCarriageReturn = false;
        _csi.Clear();
    }

    private string Process(ReadOnlySpan<char> chars)
    {
        var output = new StringBuilder(chars.Length);
        foreach (char c in chars)
        {
            if (_pendingCarriageReturn)
            {
                _pendingCarriageReturn = false;
                if (c == '\n')
                {
                    output.Append('\n');
                    continue;
                }
                output.Append('\r');
            }

            if (_state != State.Normal)
            {
                ConsumeEscape(c, output);
                continue;
            }

            switch (c)
            {
                case '\u001b':
                    _state = State.Escape;
                    break;
                case '\u009b':
                    _state = State.Csi;
                    _csi.Clear();
                    break;
                case '\r':
                    _pendingCarriageReturn = true;
                    break;
                case '\n':
                    output.Append('\n');
                    break;
                case '\t':
                    output.Append('\t');
                    break;
                default:
                    if (c < ' ' || c == '\u007f') break;
                    output.Append(c);
                    break;
            }
        }
        return output.ToString();
    }

    private void ConsumeEscape(char c, StringBuilder output)
    {
        switch (_state)
        {
            case State.Escape:
                if (c == '[')
                {
                    _state = State.Csi;
                    _csi.Clear();
                }
                else if (c is ']' or 'P' or '^' or '_') _state = State.Osc;
                else _state = State.Normal;
                break;
            case State.Csi:
                if (c is >= '\u0040' and <= '\u007e')
                {
                    EmitLayout(_csi.ToString(), c, output);
                    _csi.Clear();
                    _state = State.Normal;
                }
                else if (_csi.Length < 64)
                {
                    _csi.Append(c);
                }
                break;
            case State.Osc:
                if (c == '\u0007') _state = State.Normal;
                else if (c == '\u001b') _state = State.OscEscape;
                break;
            case State.OscEscape:
                if (c == '\\') _state = State.Normal;
                else if (c != '\u001b') _state = State.Osc;
                break;
        }
    }

    /// <summary>Encodes a layout sequence the transcript screen model understands.</summary>
    private static void EmitLayout(string parameters, char final, StringBuilder output)
    {
        string op;
        string args;
        switch (final)
        {
            case 'H':
            case 'f':
                op = "pos";
                args = IntParam(parameters, 0, 1) + "," + IntParam(parameters, 1, 1);
                break;
            case 'A':
                op = "up";
                args = IntParam(parameters, 0, 1).ToString();
                break;
            case 'B':
                op = "down";
                args = IntParam(parameters, 0, 1).ToString();
                break;
            case 'C':
                op = "right";
                args = IntParam(parameters, 0, 1).ToString();
                break;
            case 'D':
                op = "left";
                args = IntParam(parameters, 0, 1).ToString();
                break;
            case 'G':
                op = "col";
                args = IntParam(parameters, 0, 1).ToString();
                break;
            case 'd':
                op = "row";
                args = IntParam(parameters, 0, 1).ToString();
                break;
            case 'J':
                op = "eraseD";
                args = IntParam(parameters, 0, 0).ToString();
                break;
            case 'K':
                op = "eraseL";
                args = IntParam(parameters, 0, 0).ToString();
                break;
            case 'X':
                op = "eraseC";
                args = IntParam(parameters, 0, 1).ToString();
                break;
            case 'S':
                op = "scrollU";
                args = IntParam(parameters, 0, 1).ToString();
                break;
            case 'T':
                op = "scrollD";
                args = IntParam(parameters, 0, 1).ToString();
                break;
            case 'h':
            case 'l':
                if (!IsAlternateScreen(parameters)) return;
                op = "alt";
                args = "";
                break;
            default:
                return;
        }
        output.Append(MarkerStart).Append(op).Append(':').Append(args).Append(MarkerEnd);
    }

    private static bool IsAlternateScreen(string parameters)
    {
        if (!parameters.StartsWith("?", StringComparison.Ordinal)) return false;
        foreach (string part in parameters[1..].Split(';'))
        {
            if (part is "1049" or "1047" or "47") return true;
        }
        return false;
    }

    private static int IntParam(string parameters, int index, int fallback)
    {
        string[] parts = parameters.Split(';');
        if (index >= parts.Length) return fallback;
        string raw = parts[index].TrimStart('?');
        return int.TryParse(raw, out int value) && value > 0 ? value : fallback;
    }
}
