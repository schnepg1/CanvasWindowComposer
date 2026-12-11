using System;
using System.Text;

namespace CanvasDesktop.Ai;

/// <summary>
/// Incremental terminal-output cleaner. It reassembles UTF-8 split across chunks,
/// removes ANSI escape sequences and keeps only printable text. A lone carriage
/// return is emitted as <c>'\r'</c> so the transcript engine can rewrite the current
/// line; CRLF pairs are normalized to a single newline.
/// </summary>
public sealed class AnsiTextSanitizer
{
    private enum State
    {
        Normal,
        Escape,
        Csi,
        Osc,
        OscEscape
    }

    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private State _state;
    private bool _pendingCarriageReturn;
    private char[] _buffer = [];

    /// <summary>Decodes and sanitizes one UTF-8 chunk, carrying partial state to the next call.</summary>
    public string Feed(ReadOnlySpan<byte> bytes)
    {
        int count = _decoder.GetCharCount(bytes, flush: false);
        if (count == 0) return "";
        if (_buffer.Length < count) _buffer = new char[Math.Max(count, 256)];
        _decoder.GetChars(bytes, _buffer, flush: false);
        return Process(_buffer.AsSpan(0, count));
    }

    /// <summary>Sanitizes the incomplete tail and resets the incremental decoder.</summary>
    public string Flush()
    {
        var tail = new StringBuilder();
        int count = _decoder.GetCharCount(ReadOnlySpan<byte>.Empty, flush: true);
        if (count > 0)
        {
            var chars = new char[count];
            _decoder.GetChars(ReadOnlySpan<byte>.Empty, chars, flush: true);
            tail.Append(Process(chars.AsSpan(0, count)));
        }
        if (_pendingCarriageReturn)
        {
            _pendingCarriageReturn = false;
            tail.Append('\r');
        }
        _state = State.Normal;
        return tail.ToString();
    }

    /// <summary>One-shot helper for complete strings.</summary>
    public static string Strip(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sanitizer = new AnsiTextSanitizer();
        return sanitizer.Feed(Encoding.UTF8.GetBytes(text)) + sanitizer.Flush();
    }

    public void Reset()
    {
        _decoder.Reset();
        _state = State.Normal;
        _pendingCarriageReturn = false;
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
                ConsumeEscape(c);
                continue;
            }

            switch (c)
            {
                case '\u001b':
                    _state = State.Escape;
                    break;
                case '\u009b':
                    _state = State.Csi;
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

    private void ConsumeEscape(char c)
    {
        switch (_state)
        {
            case State.Escape:
                if (c == '[') _state = State.Csi;
                else if (c is ']' or 'P' or '^' or '_') _state = State.Osc;
                else _state = State.Normal;
                break;
            case State.Csi:
                if (c is >= '\u0040' and <= '\u007e') _state = State.Normal;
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
}
