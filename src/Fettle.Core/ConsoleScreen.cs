using System.Text;

namespace Fettle.Core;

/// <summary>
/// A small console screen in memory. Tools move their progress bars by overwriting a few letters, so what
/// they send only makes sense once it is put in its place. Colours are dropped.
/// </summary>
public sealed class ConsoleScreen(int width, int height)
{
    private readonly char[][] _rows = [.. Enumerable.Range(0, height).Select(_ => Blank(width))];
    private int _x, _y; private string _code = ""; private int _mode; // 0 text, 1 after ESC, 2 inside ESC [, 3 inside ESC ], 4 one letter to skip
    private static char[] Blank(int n) { var r = new char[n]; Array.Fill(r, ' '); return r; }

    /// <summary>The line the tool wrote to last.</summary>
    public string Line { get; private set; } = "";
    public IEnumerable<string> Lines => _rows.Select(r => new string(r).TrimEnd()).Where(l => l.Length > 0);

    public void Write(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (_mode == 1) { _mode = c switch { '[' => 2, ']' => 3, '(' or ')' => 4, _ => 0 }; _code = ""; }
            else if (_mode == 2) { if (c is >= '@' and <= '~') { _mode = 0; Command(c); } else if (_code.Length < 64) _code += c; }
            else if (_mode == 3) { if (c == '\a') _mode = 0; else if (c == '\x1b') _mode = 4; }
            else if (_mode == 4) _mode = 0;
            else if (c == '\x1b') _mode = 1;
            else if (c == '\r') _x = 0;
            else if (c == '\n') Down();
            else if (c == '\b') _x = Math.Max(0, _x - 1);
            else if (c >= ' ')
            {
                if (_x >= width) { _x = 0; Down(); }
                _rows[_y][_x++] = c;
            }
        }
        var now = new string(_rows[_y]).TrimEnd(); if (now.Length > 0) Line = now;
    }

    private void Down() { if (_y < height - 1) { _y++; return; } for (var i = 1; i < height; i++) _rows[i - 1] = _rows[i]; _rows[^1] = Blank(width); }
    private void Command(char c)
    {
        var n = _code.TrimStart('?').Split(';').Select(p => int.TryParse(p, out var v) ? v : 0).ToArray(); var by = Math.Max(1, n[0]);
        switch (c)
        {
            case 'H' or 'f': _y = Math.Clamp(by - 1, 0, height - 1); _x = Math.Clamp((n.Length > 1 ? Math.Max(1, n[1]) : 1) - 1, 0, width - 1); break;
            case 'A': _y = Math.Max(0, _y - by); break;
            case 'B': _y = Math.Min(height - 1, _y + by); break;
            case 'C': _x = Math.Min(width - 1, _x + by); break;
            case 'D': _x = Math.Max(0, _x - by); break;
            case 'G': _x = Math.Clamp(by - 1, 0, width - 1); break;
            case 'X': Clear(_y, _x, _x + by); break;
            case 'K': Clear(_y, n[0] == 0 ? _x : 0, n[0] == 1 ? _x + 1 : width); break;
            case 'J': if (n[0] == 0) Clear(_y, _x, width); for (var i = n[0] == 0 ? _y + 1 : 0; i < (n[0] == 1 ? _y : height); i++) Clear(i, 0, width); break;
        }
    }
    private void Clear(int row, int from, int to) { for (var i = from; i < Math.Min(to, width); i++) _rows[row][i] = ' '; }
}
