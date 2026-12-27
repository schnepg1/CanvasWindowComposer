using System;
using System.Collections.Generic;
using System.Text;

namespace CanvasDesktop.Ai;

/// <summary>
/// A small, bounded terminal screen model. Cursor-addressed TUI output (Codex, Claude
/// Code, OpenCode) redraws the same rows in place, so a plain text stream cannot show
/// what the terminal shows. This model applies the layout operations to a fixed grid and
/// keeps a bounded scrollback, so the chat can derive the current visible lines.
/// </summary>
internal sealed class TerminalScreen
{
    private const int MaximumScrollbackLines = 600;
    private readonly List<List<char>> _rows = [];
    private readonly List<string> _scrollback = [];
    private int _row;
    private int _col;
    private int _width = 120;
    private int _height = 40;

    public int Width => _width;
    public int Height => _height;
    public int CursorRow => _row;

    public TerminalScreen() => ResetRows();

    public void SetGrid(int cols, int rows)
    {
        if (cols < 2) cols = 2;
        if (rows < 2) rows = 2;
        _width = cols;
        _height = rows;
        while (_rows.Count < rows) _rows.Add([]);
        if (_rows.Count > rows) _rows.RemoveRange(rows, _rows.Count - rows);
        if (_row >= rows) _row = rows - 1;
        if (_col >= cols) _col = cols - 1;
    }

    public void Reset()
    {
        _scrollback.Clear();
        _row = 0;
        _col = 0;
        ResetRows();
    }

    private void ResetRows()
    {
        _rows.Clear();
        for (int index = 0; index < _height; index++) _rows.Add([]);
        _row = 0;
        _col = 0;
    }

    public void AlternateScreen()
    {
        // Entering or leaving the alternate screen repaints the whole area. The attach
        // history sends a full redraw right after this, so clearing loses nothing.
        Reset();
    }

    public void Print(char c)
    {
        if (c == '\t')
        {
            int next = (_col / 8 + 1) * 8;
            while (_col < next) Put(' ');
            return;
        }
        Put(c);
        _col++;
    }

    private void Put(char c)
    {
        var line = _rows[_row];
        while (line.Count < _col) line.Add(' ');
        if (_col < line.Count) line[_col] = c;
        else line.Add(c);
    }

    public void NewLine()
    {
        _col = 0;
        _row++;
        if (_row >= _height)
        {
            ScrollUp();
            _row = _height - 1;
        }
    }

    public void CarriageReturn() => _col = 0;

    public void MoveTo(int row, int col)
    {
        if (row < 0) row = 0;
        if (row >= _height) row = _height - 1;
        if (col < 0) col = 0;
        _row = row;
        _col = col;
    }

    public void MoveRelative(int rows, int cols)
    {
        MoveTo(_row + rows, Math.Max(0, _col + cols));
    }

    public void MoveColumn(int col) => _col = Math.Max(0, col);
    public void MoveRow(int row) => MoveTo(row, _col);

    public void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (int row = _row + 1; row < _rows.Count; row++) _rows[row].Clear();
                break;
            case 1:
                for (int row = 0; row < _row; row++) _rows[row].Clear();
                EraseLine(1);
                break;
            default:
                foreach (var line in _rows) line.Clear();
                break;
        }
    }

    public void EraseLine(int mode)
    {
        var line = _rows[_row];
        switch (mode)
        {
            case 0:
                if (_col < line.Count) line.RemoveRange(_col, line.Count - _col);
                break;
            case 1:
                int end = Math.Min(_col, line.Count - 1);
                for (int index = 0; index <= end; index++) line[index] = ' ';
                break;
            default:
                line.Clear();
                break;
        }
    }

    public void EraseChars(int count)
    {
        var line = _rows[_row];
        for (int index = _col; index < Math.Min(line.Count, _col + count); index++) line[index] = ' ';
    }

    public void ScrollUp(int count = 1)
    {
        for (int step = 0; step < count; step++)
        {
            if (_rows.Count == 0) return;
            _scrollback.Add(RenderRow(_rows[0]));
            if (_scrollback.Count > MaximumScrollbackLines) _scrollback.RemoveAt(0);
            _rows.RemoveAt(0);
            _rows.Add([]);
        }
    }

    public void ScrollDown(int count = 1)
    {
        for (int step = 0; step < count; step++)
        {
            _rows.Insert(0, []);
            if (_rows.Count > _height) _rows.RemoveAt(_rows.Count - 1);
        }
    }

    /// <summary>All lines the user can see, scrollback first, without trailing blank rows.</summary>
    public IReadOnlyList<string> AllLines()
    {
        var result = new List<string>(_scrollback.Count + _rows.Count);
        foreach (var line in _scrollback) result.Add(line);
        int last = _rows.Count - 1;
        while (last >= 0 && RenderRow(_rows[last]).Length == 0) last--;
        for (int index = 0; index <= last; index++) result.Add(RenderRow(_rows[index]));
        return result;
    }

    /// <summary>True when the cursor sits below the last visible line, so the last line ended.</summary>
    public bool EndsWithNewline()
    {
        int last = _rows.Count - 1;
        while (last >= 0 && RenderRow(_rows[last]).Length == 0) last--;
        return last < 0 || _row > last;
    }

    private static string RenderRow(List<char> line)
    {
        int end = line.Count - 1;
        while (end >= 0 && line[end] == ' ') end--;
        if (end < 0) return "";
        return new string(line.GetRange(0, end + 1).ToArray());
    }
}
