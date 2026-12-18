using System.Windows.Media;

namespace NovaBar;

/// <summary>
/// Claude, a fourth pet: a little terracotta critter with a square body, stubby arms, four legs and two square
/// eyes, drawn at the other pets' detail (on the same 40×56 canvas, standing on the same line). It does everything
/// they do (walk, carry, throw, nap, read, the cage), and a double-click opens the Claude desktop app.
/// Its frames are drawn by code from a few parts (body, arms, legs, eyes, mouth) rather than typed out by hand,
/// so every pose stays consistent. Built on first use, like the kids.
/// </summary>
internal sealed partial class DockPet
{
    static Skin? s_claude;

    internal static Skin Claude => s_claude ??= BuildClaude();

    static readonly Dictionary<char, Color> ClaudePalette = Pal(
        ('K', 0x2A1712), ('E', 0x1B1216), ('w', 0xFFFFFF),                                // outline (tinted per neighbour), eyes, shine
        ('y', 0xFFD8C2), ('A', 0xF09A75), ('H', 0xDB7853), ('h', 0xB85A39), ('d', 0x8C4028), // terracotta: shine, light, base, shade, deep
        ('C', 0xF2877F),                                                                  // blush
        ('M', 0x6E2618), ('m', 0x3A120C),                                                 // mouth
        ('U', 0xF7F5EF), ('u', 0xD2CEC4), ('O', 0x3F5BA9), ('N', 0x2E2F55));              // the book: pages, cover, spine

    enum CArm { Side, Mid, Up, Low }
    enum CEye { Open, Up, Down, Blink, Sleep, Joy, Spin }
    enum CMouth { None, Smile, Open, O, Yawn, Wavy, Tiny }

    // the body's inside, the four legs' left columns, and where the face sits (a column to the right of centre, so
    // it looks the way it walks: the frames face right and are mirrored to walk left)
    const int ClBodyL = 7, ClBodyR = 32, ClBodyT = 29, ClBodyB = 47, ClFeet = 54;
    static readonly int[] ClLegX = { 9, 14, 23, 28 };
    const int ClEyeL = 13, ClEyeR = 26, ClEyeTop = 33, ClMouthX = 19, ClMouthY = 39;

    /// <summary>One frame: the parts in the given poses; <paramref name="lift"/> has a bit per leg (left to right) raised off the ground.</summary>
    static string[] ClaudeFrame(CArm left, CArm right, CEye eyes, CMouth mouth = CMouth.None, int lift = 0, bool book = false, bool turn = false)
    {
        const int W = 40, H = 56;
        var g = new char[H][];
        for (int y = 0; y < H; y++) g[y] = new string('.', W).ToCharArray();
        void Fill(int x0, int y0, int x1, int y1, char c)
        {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++) g[y][x] = c;
        }
        void Set(int x, int y, char c) => g[y][x] = c;

        // four legs: lit on the left, shaded on the right, in the belly's shadow at the top
        for (int i = 0; i < 4; i++)
        {
            int x = ClLegX[i], bottom = ClFeet - ((lift >> i & 1) != 0 ? 2 : 0);
            Fill(x, ClBodyB + 1, x + 1, bottom, 'H');
            Fill(x + 2, ClBodyB + 1, x + 2, bottom, 'h');
            Fill(x, ClBodyB + 1, x + 2, ClBodyB + 1, 'd');
            Fill(x, bottom, x + 1, bottom, 'h');
            Set(x + 2, bottom, 'd');
        }

        // two stubby arms, lit on top
        void Arm(CArm pose, bool leftSide)
        {
            var (x0, y0, x1, y1) = pose switch
            {
                CArm.Mid => (3, 31, 6, 35),
                CArm.Up => (4, 24, 6, 31),
                CArm.Low => (3, 38, 6, 42),
                _ => (3, 34, 6, 38),
            };
            if (!leftSide) (x0, x1) = (W - 1 - x1, W - 1 - x0);
            Fill(x0, y0, x1, y1, 'H');
            Fill(x0, y0, x1, y0, 'A');
            Fill(x0, y1, x1, y1, 'h');
            if (!leftSide) Fill(x1, y0 + 1, x1, y1, 'h');
        }
        Arm(left, true);
        Arm(right, false);

        // the body: light from the top-left, a soft shine, shade down the right and underneath
        Fill(ClBodyL, ClBodyT, ClBodyR, ClBodyB, 'H');
        Fill(ClBodyL, ClBodyT, ClBodyR - 2, ClBodyT, 'A');
        Fill(ClBodyL, ClBodyT, ClBodyL, ClBodyB - 3, 'A');
        Fill(ClBodyR, ClBodyT + 1, ClBodyR, ClBodyB, 'h');
        Fill(ClBodyL + 1, ClBodyB - 1, ClBodyR, ClBodyB, 'h');
        Set(ClBodyR, ClBodyB, 'd'); Set(ClBodyR - 1, ClBodyB, 'd'); Set(ClBodyR, ClBodyB - 1, 'd');
        Fill(ClBodyL + 2, ClBodyT + 1, ClBodyL + 4, ClBodyT + 1, 'y');
        Set(ClBodyL + 2, ClBodyT + 2, 'y');

        // outline: every empty pixel touching the shape (sides only, so the corners come out softly rounded)
        var shape = g.Select(r => (char[])r.Clone()).ToArray();
        bool Solid(int x, int y) => x >= 0 && y >= 0 && x < W && y < H && shape[y][x] != '.';
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                if (shape[y][x] == '.' && (Solid(x - 1, y) || Solid(x + 1, y) || Solid(x, y - 1) || Solid(x, y + 1))) g[y][x] = 'K';

        // the face
        Fill(ClEyeL - 1, 38, ClEyeL, 38, 'C');
        Fill(ClEyeR + 2, 38, ClEyeR + 3, 38, 'C');
        foreach (int x in new[] { ClEyeL, ClEyeR })
        {
            int t = ClEyeTop;
            switch (eyes)
            {
                case CEye.Open: Fill(x, t, x + 2, t + 3, 'E'); Set(x, t, 'w'); break;
                case CEye.Up: Fill(x, t - 1, x + 2, t + 2, 'E'); Set(x + 1, t - 1, 'w'); break;     // looking up
                case CEye.Down: Fill(x, t + 2, x + 2, t + 3, 'E'); break;                           // looking down at a book
                case CEye.Blink: Fill(x, t + 2, x + 2, t + 2, 'E'); break;
                case CEye.Sleep: Set(x, t + 2, 'E'); Set(x + 2, t + 2, 'E'); Set(x + 1, t + 3, 'E'); break; // ‿
                case CEye.Joy: Set(x + 1, t + 1, 'E'); Set(x, t + 2, 'E'); Set(x + 2, t + 2, 'E'); break;   // ^
                case CEye.Spin:                                                                       // x
                    Set(x, t, 'E'); Set(x + 2, t, 'E'); Set(x + 1, t + 1, 'E'); Set(x, t + 2, 'E'); Set(x + 2, t + 2, 'E');
                    break;
            }
        }
        int mx = ClMouthX, my = ClMouthY;
        switch (mouth)
        {
            case CMouth.Smile: Set(mx, my, 'M'); Set(mx + 3, my, 'M'); Fill(mx + 1, my + 1, mx + 2, my + 1, 'M'); break;
            case CMouth.Open: Fill(mx, my, mx + 3, my + 1, 'M'); Fill(mx + 1, my + 1, mx + 2, my + 1, 'm'); Fill(mx + 1, my + 2, mx + 2, my + 2, 'M'); break;
            case CMouth.O: Fill(mx + 1, my, mx + 2, my + 1, 'M'); break;
            case CMouth.Yawn:
                Fill(mx + 1, my - 1, mx + 2, my - 1, 'M'); Fill(mx, my, mx + 3, my + 1, 'M');
                Fill(mx + 1, my, mx + 2, my + 1, 'm'); Fill(mx + 1, my + 2, mx + 2, my + 2, 'M');
                break;
            case CMouth.Wavy: Set(mx, my + 1, 'M'); Set(mx + 1, my, 'M'); Set(mx + 2, my + 1, 'M'); Set(mx + 3, my, 'M'); break;
            case CMouth.Tiny: Fill(mx + 1, my + 1, mx + 2, my + 1, 'M'); break;
        }

        var rows = g.Select(r => new string(r)).ToArray();
        if (book)
        {
            rows = Patch(rows, 10, 40,
                "  KKKKKKK  KKKKKKK  ",
                " KUUUUUUUKKUUUUUUuK ",
                " KUuuuuUUKKUuuuuUuK ",
                " KUUUUUUUKKUUUUUUuK ",
                " KUuuuuUUKKUuuUUUuK ",
                " KOOOOOOONNOOOOOOOK ",
                "  KKKKKKKKKKKKKKKK  ");
            if (turn) rows = Patch(rows, 19, 37, "    KK ", "   KUuK", "  KUUuK", " KUUuK ", "KKUuK  ");
        }
        return rows;
    }

    static Skin BuildClaude()
    {
        const int LegsA = 0b0101, LegsB = 0b1010; // the walk: legs 1 and 3 up, then 2 and 4
        var f = Frames(ClaudePalette,
            ClaudeFrame(CArm.Side, CArm.Side, CEye.Open),                                  // stand
            ClaudeFrame(CArm.Side, CArm.Side, CEye.Open),                                  // step
            ClaudeFrame(CArm.Side, CArm.Side, CEye.Open, lift: LegsA),                     // lift
            ClaudeFrame(CArm.Side, CArm.Side, CEye.Open, lift: LegsB),                     // lift the others
            ClaudeFrame(CArm.Side, CArm.Side, CEye.Blink),                                 // blink
            ClaudeFrame(CArm.Side, CArm.Up, CEye.Up, CMouth.O),                            // an idea!
            ClaudeFrame(CArm.Up, CArm.Up, CEye.Open, CMouth.O),                            // picked up
            ClaudeFrame(CArm.Up, CArm.Up, CEye.Joy, CMouth.Open),                          // flying: whee
            ClaudeFrame(CArm.Low, CArm.Low, CEye.Sleep, CMouth.Tiny),                      // nap
            ClaudeFrame(CArm.Side, CArm.Mid, CEye.Open, CMouth.Smile),                     // wave
            ClaudeFrame(CArm.Side, CArm.Up, CEye.Open, CMouth.Smile),
            ClaudeFrame(CArm.Side, CArm.Side, CEye.Joy, CMouth.Smile),                     // happy
            ClaudeFrame(CArm.Side, CArm.Side, CEye.Joy, CMouth.Smile, lift: LegsA),
            ClaudeFrame(CArm.Up, CArm.Up, CEye.Joy, CMouth.Open),                          // cheer
            ClaudeFrame(CArm.Low, CArm.Low, CEye.Down, book: true),                        // reading
            ClaudeFrame(CArm.Low, CArm.Low, CEye.Down, book: true, turn: true),
            ClaudeFrame(CArm.Side, CArm.Side, CEye.Sleep, CMouth.Yawn),                    // yawn
            ClaudeFrame(CArm.Side, CArm.Side, CEye.Spin, CMouth.Wavy));                    // dizzy
        return new Skin
        {
            Id = "claude", Name = "Claude", Them = "Claude", Trick = "Have an idea", OpensClaude = true,
            TrickSpark = new System.Windows.Point(17.2, 11.5), StarsTop = 12.5, GrabRow = 15,
            Stand = f[0], Step = f[1], LiftL = f[2], LiftR = f[3], Blink = f[4], Cast = f[5], Held = f[6], Fly = f[7], Nap = f[8],
            Wave1 = f[9], Wave2 = f[10], Happy = f[11], HappyStep = f[12], Cheer = f[13], Read = f[14], ReadTurn = f[15],
            Yawn = f[16], Dizzy = f[17],
        };
    }
}

/// <summary>Opens the Claude desktop app (or brings it to the front if it's already open).</summary>
internal static class ClaudeDesktop
{
    static string? s_appId;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    public static async void Open()
    {
        try
        {
            AllowSetForegroundWindow(-1); // the app may bring its window forward (you just clicked: we're allowed to let it)
            bool opened = await StaThread.Run(() =>
            {
                // the Microsoft Store / MSIX install, found by its name in the Start menu's app list
                s_appId ??= PackagedApps.FindByName("Claude");
                if (s_appId != null)
                {
                    try { PackagedApps.Activate(s_appId); return true; }
                    catch (Exception ex) { App.Log("open Claude: " + ex.Message); s_appId = null; }
                }
                // the older installer's copy
                string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnthropicClaude", "claude.exe");
                if (!File.Exists(exe)) return false;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
                return true;
            });
            // not installed: the download page
            if (!opened)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://claude.ai/download") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { App.Log("open Claude: " + ex.Message); }
    }
}
