// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Games.Vagrant.Installation;

namespace Wol.Games.Vagrant.Ending;

/// <summary>
/// Portable ENDING/ENDING.PRG credits player: runs the retail 60 Hz credits script, 32-task scheduler,
/// illustration LZSS unpacking, rippling GTE title mesh, text roll, fades and Start skip onto a
/// <see cref="Ps1GpuCanvas"/> with zero Godot references.
/// </summary>
public sealed class EndingPlayer
{
    public const uint Base = 0x80068800;
    public const uint Script = 0x8006E3FC;
    public const uint Widths = 0x8006FF7C;
    public static readonly uint[] Tims = { 0x8007005C, 0x800CF33C, 0x800D7F7C, 0x800D975C, 0x800D837C, 0x800DB09C, 0x800DB26C, 0x8007709C, 0x80088ABC, 0x8009A4DC, 0x800ABEFC, 0x800BD91C };
    public const double FrameTime = 1.001 / 60;

    private enum Job { None, Background, Text, Illustrations, Ripple, Title, Mark, Logo, FadeIn, FadeOut, Skip }

    private sealed class Task
    {
        public Job Job;
        public int State, Count, Text, Index, X, Y;
    }

    private readonly Ps1GpuCanvas _canvas;
    private readonly Action<string>? _warn;
    private readonly Task[] _tasks = new Task[32];
    private byte[] _program = Array.Empty<byte>();
    private readonly byte[]?[] _files = new byte[16][];
    private byte[]? _unpacked;
    private ushort[] _sine = Array.Empty<ushort>();
    private int _pc, _wait, _master, _speed = -128, _phase, _rippleCount;
    private bool _done, _skipping;
    private readonly ushort[] _holds = new ushort[16];
    private readonly byte[] _distances = new byte[81];
    private int _shade, _pictureX, _pictureClut;

    public bool Done => _done;
    public int Frames { get; private set; }

    public EndingPlayer(Ps1GpuCanvas canvas, Action<string>? warn = null)
    {
        _canvas = canvas;
        _warn = warn;
        for (int i = 0; i < _tasks.Length; i++) _tasks[i] = new Task();
    }

    public void Load(byte[] program, byte[] executable, Func<int, byte[]?> loadIllustration)
    {
        _program = program;
        int sine = (int)(0x80040210 - BitConverter.ToUInt32(executable, 0x18)) + 0x800;
        _sine = new ushort[1026];
        for (int i = 0; i < _sine.Length; i++) _sine[i] = BitConverter.ToUInt16(executable, sine + i * 2);
        foreach (uint tim in Tims) _canvas.LoadTim(_program, (int)(tim - Base));
        for (int entry = 5; entry <= 15; entry++) _files[entry] = loadIllustration(entry + 1);
        for (int i = 0; i < _tasks.Length; i++) _tasks[i] = new Task();
        _pc = (int)(Script - Base);
        _wait = 0;
        _master = 0;
        _speed = -128;
        _done = false;
        _skipping = false;
        Frames = 0;
        Spawn(Job.Background);
    }

    /// <summary>Loads synthetic data for renderer-free unit tests.</summary>
    public void LoadSynthetic(byte[] program, int scriptOffset, ushort[] sine)
    {
        _program = program;
        _sine = sine;
        for (int i = 0; i < _tasks.Length; i++) _tasks[i] = new Task();
        _pc = scriptOffset;
        _wait = 0;
        _master = 0;
        _speed = -128;
        _done = false;
        _skipping = false;
        Frames = 0;
        Spawn(Job.Background);
    }

    /// <summary>Runs one 60 Hz frame of ENDING.PRG (0x8006A888). Caller calls <see cref="Ps1GpuCanvas.EndFrame"/> (or presenter EndFrame) after.</summary>
    public bool Step(bool startPressed)
    {
        _canvas.BeginFrame(2048, true, 32, false);
        Advance();
        for (int slot = 0; slot < _tasks.Length; slot++)
        {
            var task = _tasks[slot];
            if (task.State < 0) task.State = 0;
            else if (task.State > 0) Run(task);
        }
        if (startPressed && !_skipping)
        {
            Spawn(Job.Skip);
            _skipping = true;
        }
        Frames++;
        return _done;
    }

    private Task? Spawn(Job job)
    {
        for (int slot = 1; slot < _tasks.Length; slot++)
        {
            if (_tasks[slot].State != 0) continue;
            _tasks[slot] = new Task { Job = job, State = 1 };
            return _tasks[slot];
        }
        _warn?.Invoke("ENDING: every task slot is taken");
        return null;
    }

    private void Advance()
    {
        if (_wait != 0) { _wait--; return; }
        while (_pc >= 0 && _pc < _program.Length)
        {
            switch (_program[_pc])
            {
                case 1:
                    _wait = _program[_pc + 1] * 2;
                    _pc += 2;
                    return;
                case 2:
                    _pc++;
                    if (Spawn(Job.Text) is { } line) line.Text = _pc;
                    _pc += _program[_pc] + 1;
                    break;
                case 3:
                    _pc++;
                    Spawn(Job.Illustrations);
                    break;
                case 4:
                    int piece = _program[_pc + 1];
                    _pc += 2;
                    if (piece <= 3) Spawn(piece switch { 0 => Job.Logo, 1 => Job.Title, 2 => Job.Mark, _ => Job.Ripple });
                    break;
                case 5 or 6:
                    if (_tasks[0].State == 0) _tasks[0] = new Task { Job = _program[_pc] == 5 ? Job.FadeIn : Job.FadeOut, State = 1 };
                    _pc++;
                    break;
                case 7:
                    _pc++;
                    _speed = 0;
                    break;
                case 8:
                    _holds[_program[_pc + 1]] = (ushort)(_program[_pc + 2] + _program[_pc + 3] * 256 - 160);
                    _pc += 4;
                    break;
                case 255:
                    _done = true;
                    return;
                default:
                    return;
            }
        }
    }

    private void Run(Task task)
    {
        switch (task.Job)
        {
            case Job.Background: Background(); break;
            case Job.Text: Text(task); break;
            case Job.Illustrations: Illustrations(task); break;
            case Job.Ripple: Ripple(task); break;
            case Job.Title: Title(task); break;
            case Job.Mark: Mark(task); break;
            case Job.Logo: Logo(task); break;
            case Job.FadeIn:
                if (task.State == 1) { task.Count = 0; task.State = 2; }
                if (++task.Count == 128) task.State = -1;
                _master = Ease(0, task.Count, 128) >> 5;
                break;
            case Job.FadeOut:
                if (task.State == 1) { task.State = 2; task.Count = 0; }
                if (++task.Count == 128) task.State = -1;
                _master = 128 - (Ease(0, task.Count, 128) << 7 >> 12);
                break;
            case Job.Skip: Skip(task); break;
        }
    }

    public int Ease(int kind, int time, int length) => kind switch
    {
        0 => (short)time * 4096 / (short)length,
        1 => Sine((short)time * 1024 / (short)length),
        2 => (Sine((short)time * 2048 / (short)length + 2048 + 1024) + 4096) >> 1,
        _ => Sine((short)time * 1024 / (short)length - 1024) + 4096,
    };

    public int Sine(int angle)
    {
        int value;
        if ((angle & 0x400) != 0)
        {
            if ((angle & 0x3FF) == 0) return (angle & 0x800) != 0 ? -4096 : 4096;
            angle = 2048 - angle;
        }
        int step = angle & 0x1FF;
        value = (angle & 0x200) != 0 ? _sine[(512 - step) * 2 + 1] : _sine[step * 2];
        return (angle & 0x800) != 0 ? -value : value;
    }

    private void Sprite(int entry, int x, int y, int width, int height, int u, int v, int clut, int shade, bool semi) =>
        _canvas.Order(entry, () => _canvas.Sprite(x, y, width, height, u, v, clut, shade, shade, shade, semi));

    private void Mode(int entry, int page) => _canvas.Order(entry, () => _canvas.DrawMode(page, true));

    private void Background()
    {
        int shade = _master & 255;
        Sprite(2047, 0, 10, 256, 204, 0, 10, 16368, shade, false);
        Mode(2047, 44);
        Sprite(2047, 256, 10, 64, 204, 0, 10, 16368, shade, false);
        Mode(2047, 45);
        _canvas.Order(2, () => _canvas.Polygon(new Ps1Corner[] { new(0, 10, 0, 0, 255, 255, 255), new(320, 10, 0, 0, 255, 255, 255), new(0, 30, 0, 0, 0, 0, 0), new(320, 30, 0, 0, 0, 0, 0) }, -1, 0, true, true));
        _canvas.Order(2, () => _canvas.Polygon(new Ps1Corner[] { new(0, 194, 0, 0, 0, 0, 0), new(320, 194, 0, 0, 0, 0, 0), new(0, 214, 0, 0, 255, 255, 255), new(320, 214, 0, 0, 255, 255, 255) }, -1, 0, true, true));
        _canvas.Order(2, () => _canvas.Tile(0, 0, 320, 10, 0, 0, 0, false));
        _canvas.Order(2, () => _canvas.Tile(0, 0, 320, 10, 0, 0, 0, false));
        _canvas.Order(2, () => _canvas.Tile(0, 214, 320, 10, 0, 0, 0, false));
        Mode(2, 192);
    }

    private int Width(int text)
    {
        int width = 0, letters = 0;
        for (int i = 0; i < _program[text]; i++)
        {
            int c = _program[text + 1 + i];
            if (c >= 32) width += _program[Widths - Base + ((letters + c - 32) & 255)] - 1;
            else if (c == 1) letters = 0;
            else if (c == 2) letters = 112;
            else if (c == 31) width--;
        }
        return (short)width;
    }

    private void Text(Task task)
    {
        int width = Width(task.Text);
        if (task.State == 1)
        {
            task.X = ((320 - width) >> 1) << 8;
            task.Y = 0xE000;
            task.State = 2;
        }
        task.Y += _speed;
        if (task.Y < -3072) { task.State = -1; return; }
        int y = (short)(task.Y >> 8), x = task.X >> 8, letters = 0, line = 0, shade = _master & 255;
        for (int i = 0; i < _program[task.Text]; i++)
        {
            int c = _program[task.Text + 1 + i];
            if (c < 32)
            {
                if (c == 1) letters = 0;
                else if (c == 2) letters = 112;
                else if (c == 3) line = letters == 0 ? 17 : 18;
                else if (c == 31) x--;
                continue;
            }
            int glyph = (letters + c - 32) & 255, w = _program[Widths - Base + glyph];
            Sprite(3, x, y, w, 16, (glyph & 15) << 4, glyph & 0xF0, 30780, shade, false);
            x += w - 1;
        }
        if (line != 0)
        {
            int left = 160 - ((width + 32) >> 1), at = y + line;
            Sprite(3, left, at, 16, 3, 0, 208, 30780, shade, false);
            left += 16;
            int end = left + width;
            _canvas.Order(3, () => _canvas.Polygon(new Ps1Corner[] { new(left, at, 8, 208, shade, shade, shade), new(end, at, 16, 208, shade, shade, shade), new(left, at + 3, 8, 211, shade, shade, shade), new(end, at + 3, 16, 211, shade, shade, shade) }, 31, 30780, false, false));
            Sprite(3, end, at, 16, 3, 168, 208, 30780, shade, false);
        }
        Mode(3, 31);
    }

    private void Illustrations(Task task)
    {
        switch (task.State)
        {
            case 1:
                if (task.Index >= 4 && task.Index != 15) _unpacked = EndingConversion.Decompress(_files[task.Index + 1]!);
                task.State = 2;
                task.Count = 0;
                _pictureX = task.Index % 5 * 192;
                _pictureClut = task.Index % 5 + 480;
                goto case 2;
            case 2:
                _shade = _master * task.Count / 80;
                if (++task.Count == 80)
                {
                    task.Count = 0;
                    task.State = task.Index == 15 ? 5 : 3;
                }
                break;
            case 3:
                _shade = 128;
                if (++task.Count == _holds[task.Index]) { task.State = 4; task.Count = 0; }
                break;
            case 4:
                _shade = _master * (80 - task.Count) / 80;
                if (++task.Count == 80)
                {
                    if (++task.Index >= 5) _canvas.LoadTim(_unpacked!, 0);
                    task.State = 1;
                }
                break;
            case 5:
                _shade = 128;
                break;
        }
        int shade = _shade & 255, clut = _pictureClut << 6, page = _pictureX;
        Sprite(4, 0, 0, 160, 224, 0, 0, clut, shade, true);
        Mode(4, ((page & 0x3FF) >> 6) | 0xD0);
        Sprite(4, 160, 0, 160, 224, 32, 0, clut, shade, true);
        Mode(4, (((short)page + 64) & 0x3FF) >> 6 | 0xD0);
    }

    private void Ripple(Task task)
    {
        int shade = 0;
        switch (task.State)
        {
            case 1:
                _phase = 0;
                task.Count = 0;
                task.State = 2;
                _rippleCount = 0;
                for (int row = 0; row < 4; row++)
                    for (int column = 0; column < 16; column++)
                    {
                        int across = Math.Abs(2 - row) << 2, down = Math.Abs(8 - column) * 18;
                        _distances[row * 16 + column] = (byte)(int)Math.Sqrt(across * across + down * down);
                    }
                goto case 2;
            case 2:
                shade = task.Count * 128 / 90;
                task.Count++;
                _rippleCount++;
                if (task.Count == 90) { task.State = 3; task.Count = 0; }
                break;
            case 3:
                shade = 128;
                if (++task.Count == 120) { task.State = 4; task.Count = 0; }
                break;
            case 4:
                shade = (90 - task.Count) * 128 / 90;
                if (++task.Count == 90) task.State = -1;
                break;
        }
        _phase += 200;
        int height = (int)((uint)(Ease(3, (short)(90 - _rippleCount), 90) * 65) >> 10) & 0xFFFF;
        shade &= 255;
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 16; column++)
            {
                int Depth(int index) => Sine(_phase + _distances[index] * 400) * height >> 12;
                var a = Project(column * 9 - 72, row * 4 - 8, Depth(row * 16 + column));
                var b = Project((column + 1) * 9 - 72, row * 4 - 8, Depth(row * 16 + column + 1));
                var c = Project(column * 9 - 72, (row + 1) * 4 - 8, Depth((row + 1) * 16 + column));
                var d = Project((column + 1) * 9 - 72, (row + 1) * 4 - 8, Depth((row + 1) * 16 + column + 1));
                int u0 = column * 9, u1 = (column + 1) * 9, v0 = (row * 4 - 76) & 255, v1 = ((row + 1) * 4 - 76) & 255;
                var corners = new Ps1Corner[] { new(a.X, a.Y, u0, v0, shade, shade, shade), new(b.X, b.Y, u1, v0, shade, shade, shade), new(c.X, c.Y, u0, v1, shade, shade, shade), new(d.X, d.Y, u1, v1, shade, shade, shade) };
                _canvas.Order(3, () => _canvas.Polygon(corners, 46, 5368, false, true));
            }
    }

    public static (int X, int Y) Project(int x, int y, int z)
    {
        int depth = Math.Clamp(512 + z, 0, 0xFFFF);
        long n = Divide(512, depth);
        return ((int)Math.Clamp((n * x + (160L << 16)) >> 16, -1024, 1023), (int)Math.Clamp((n * y + (112L << 16)) >> 16, -1024, 1023));
    }

    public static long Divide(int distance, int depth)
    {
        if (distance >= depth * 2) return 0x1FFFF;
        int shift = BitOperations.LeadingZeroCount((uint)depth) - 16;
        long n = (long)distance << shift;
        long d = (long)depth << shift;
        long u = Math.Max(0, (0x40000 / ((d - 0x7FC0 >> 7) + 0x100) + 1) / 2 - 0x101) + 0x101;
        d = (0x2000080 - d * u) >> 8;
        d = (0x0000080 + d * u) >> 8;
        return Math.Min(0x1FFFF, (n * d + 0x8000) >> 16);
    }

    private void Title(Task task)
    {
        int shade = 0;
        switch (task.State)
        {
            case 1:
                task.X = 15616;
                task.Y = 20480;
                task.Count = 0;
                task.State = 2;
                goto case 2;
            case 2:
                shade = _master * ++task.Count / 60;
                if (task.Count == 60) { task.State = 3; task.Count = 0; }
                break;
            case 3:
                shade = _master;
                if (++task.Count == 60) task.State = 4;
                break;
            case 4:
                task.Y += _speed;
                shade = _master;
                if (task.Y < -15360) { task.State = -1; return; }
                break;
        }
        shade &= 255;
        Sprite(3, task.X >> 8, task.Y >> 8, 208, 48, 0, 96, 5176, shade, true);
        Mode(3, 46);
        Sprite(3, task.X >> 8, task.Y >> 8, 208, 48, 0, 96, 5240, shade, true);
        Mode(3, 78);
    }

    private void Mark(Task task)
    {
        int shade = 0;
        switch (task.State)
        {
            case 1:
                task.Count = 0;
                task.State = 2;
                goto case 2;
            case 2:
                shade = task.Count * 128 / 60;
                if (++task.Count == 60) { task.State = 3; task.Count = 0; }
                break;
            case 3:
                shade = 128;
                if (++task.Count == 240) { task.State = 4; task.Count = 0; }
                break;
            case 4:
                shade = (60 - task.Count) * 128 / 60;
                if (++task.Count == 60) task.State = -1;
                break;
        }
        Sprite(1, 248, 184, 36, 17, 0, 160, 5304, shade & 255, false);
        Mode(1, 46);
    }

    private void Logo(Task task)
    {
        if (task.State == 1)
        {
            task.X = 25600;
            task.Y = 0xE000;
            task.State = 2;
        }
        task.Y += _speed;
        if (task.Y < -3072) { task.State = -1; return; }
        Sprite(3, task.X >> 8, task.Y >> 8, 120, 16, 0, 48, 4156, _master & 255, false);
        Mode(3, 47);
    }

    private void Skip(Task task)
    {
        if (task.State == 1) { task.Count = 0; task.State = 2; }
        if (++task.Count == 128) _done = true;
        int level = (Ease(1, task.Count, 128) * 255) >> 12;
        _canvas.Order(0, () => _canvas.Tile(0, 0, 320, 240, level, level, level, true));
        Mode(0, 64);
    }
}
