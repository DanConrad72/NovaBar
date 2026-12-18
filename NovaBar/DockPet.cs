using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NovaBar;

/// <summary>
/// A tiny pixel-art wizard that lives on top of the dock: walks along it, looks around, blinks, casts sparkle
/// spells and naps. Click it to make it hop and cast, drag it anywhere, or throw it (it falls back onto the dock).
/// Right-click for its menu. Turn it off in Customize → Behavior or the dock's menu.
///
/// Cheap by design: one small window, frames drawn once at startup (40×56 pixels each), a timer that ticks
/// ~8×/s while walking and much slower while standing or napping, 60 fps only during a throw or hop,
/// hidden with the dock during full-screen apps and fully stopped while the screen is off.
/// </summary>
internal sealed partial class DockPet : Window
{
    // ── the sprite ── a chibi apprentice wizard, facing right. Laid out in 20×28 "cells" of 2 DIPs (Px), drawn at
    // twice that detail (Res): 40×56 art pixels, one per DIP, so he stays the same size with four times the pixels.
    const int Px = 2, Res = 2, SpriteW = 20, SpriteH = 28;
    const double WinW = 72, WinH = 84;            // room above the head for sparkles and z's
    const double ImgLeft = (WinW - SpriteW * Px) / 2, ImgTop = WinH - SpriteH * Px;

    // Colour ramps, lit from the top-left: a highlight, the base colour and one or two shades for each material.
    static readonly Dictionary<char, Color> Palette = new()
    {
        ['K'] = Color.FromRgb(0x1E, 0x1A, 0x2E), // outline (tinted per material when drawn, see Draw)
        ['E'] = Color.FromRgb(0x1E, 0x1A, 0x2E), // eyes and lashes
        ['A'] = Color.FromRgb(0x62, 0xD6, 0xC0), // hat highlight
        ['H'] = Color.FromRgb(0x2F, 0xA8, 0x97), // hat
        ['h'] = Color.FromRgb(0x1F, 0x7A, 0x6E), // hat shade
        ['d'] = Color.FromRgb(0x15, 0x58, 0x50), // hat deep shade
        ['Y'] = Color.FromRgb(0xFF, 0xD4, 0x3B), // star
        ['y'] = Color.FromRgb(0xFF, 0xF6, 0xC4), // star shine
        ['v'] = Color.FromRgb(0xE0, 0x96, 0x1C), // star shade
        ['B'] = Color.FromRgb(0x2C, 0x29, 0x38), // black hair
        ['b'] = Color.FromRgb(0x46, 0x47, 0x63), // hair sheen
        ['Q'] = Color.FromRgb(0x6C, 0x70, 0x96), // hair shine
        ['S'] = Color.FromRgb(0xFF, 0xDB, 0xBC), // skin
        ['s'] = Color.FromRgb(0xF0, 0xB4, 0x92), // skin shade
        ['c'] = Color.FromRgb(0xD4, 0x92, 0x74), // skin, deep shade (under the chin)
        ['C'] = Color.FromRgb(0xFF, 0x9C, 0xAE), // rosy cheeks
        ['I'] = Color.FromRgb(0xF0, 0xA8, 0x36), // amber eyes
        ['i'] = Color.FromRgb(0xB8, 0x6A, 0x1A), // amber eyes, lower half
        ['t'] = Color.FromRgb(0xFF, 0xE2, 0x8A), // eyes, glow at the bottom
        ['w'] = Color.FromRgb(0xFF, 0xFF, 0xFF), // eye shine
        ['M'] = Color.FromRgb(0xC2, 0x54, 0x6A), // mouth
        ['m'] = Color.FromRgb(0x7E, 0x2A, 0x40), // inside the mouth
        ['P'] = Color.FromRgb(0x8E, 0x6E, 0xF0), // cloak highlight
        ['R'] = Color.FromRgb(0x6A, 0x45, 0xD6), // cloak
        ['r'] = Color.FromRgb(0x4B, 0x2F, 0xA6), // cloak shade
        ['D'] = Color.FromRgb(0x36, 0x20, 0x80), // cloak deep shade
        ['Z'] = Color.FromRgb(0x82, 0xE6, 0xD2), // scarf highlight
        ['X'] = Color.FromRgb(0x3C, 0xC2, 0xAC), // teal scarf (matches the hat)
        ['x'] = Color.FromRgb(0x22, 0x90, 0x7F), // scarf shade and knit ribs
        ['U'] = Color.FromRgb(0xF6, 0xEF, 0xDD), // cream shirt
        ['u'] = Color.FromRgb(0xD9, 0xCC, 0xB0), // shirt shade
        ['G'] = Color.FromRgb(0xFC, 0xC4, 0x19), // gold clasps, buckle and hem
        ['g'] = Color.FromRgb(0xC9, 0x8C, 0x0C), // gold shade
        ['J'] = Color.FromRgb(0x7A, 0x4A, 0x2A), // leather belt
        ['j'] = Color.FromRgb(0x55, 0x31, 0x1E), // belt shade
        ['N'] = Color.FromRgb(0x2E, 0x2F, 0x55), // trousers; book spine
        ['f'] = Color.FromRgb(0x8A, 0x5C, 0x3D), // boot highlight
        ['F'] = Color.FromRgb(0x5C, 0x3B, 0x28), // boots
        ['z'] = Color.FromRgb(0x3A, 0x25, 0x19), // boot soles
        ['O'] = Color.FromRgb(0x3B, 0x6F, 0xD8), // book cover
        ['o'] = Color.FromRgb(0x8A, 0x5A, 0x33), // owl feathers (tawny brown)
        ['q'] = Color.FromRgb(0x5E, 0x3A, 0x1F), // owl wing shade
        ['V'] = Color.FromRgb(0xD8, 0xB5, 0x8A), // owl face disc
        ['l'] = Color.FromRgb(0xEB, 0xD1, 0xA8), // owl belly
        ['L'] = Color.FromRgb(0xB8, 0x8A, 0x5C), // owl belly spots
        ['e'] = Color.FromRgb(0xFF, 0xD8, 0x4D), // owl eyes
        ['n'] = Color.FromRgb(0xF2, 0xA9, 0x3B), // owl beak and feet
        ['1'] = Color.FromRgb(0xF6, 0xDC, 0x8E), // cage brass, highlight
        ['2'] = Color.FromRgb(0xD4, 0xA9, 0x3A), // cage brass
        ['3'] = Color.FromRgb(0x96, 0x70, 0x1F), // cage brass, shade
        ['4'] = Color.FromRgb(0x5A, 0x42, 0x14), // cage back bars and feet
        ['5'] = Color.FromRgb(0x8E, 0x3B, 0x6E), // cushion
        ['6'] = Color.FromRgb(0x63, 0x24, 0x4E), // cushion shade
        ['8'] = Color.FromRgb(0xB8, 0x5C, 0x94), // cushion highlight
        ['9'] = Color.FromRgb(0xFF, 0xF6, 0xD2), // brass glint
        ['W'] = Color.FromRgb(0xA0, 0x70, 0x3C), // wand
        ['T'] = Color.FromRgb(0xFF, 0xF4, 0xB8), // wand tip
    };

    // Big head, big shiny eyes, small body: an original apprentice wizard in a starry teal hat with a purple band,
    // black hair, a knitted teal scarf, a purple cloak with gold clasps and hem, a belt and little brown boots.
    static readonly string[] StandBody =
    {
        "...................KK...................", //  0 hat tip (the owl perches here)
        "..................KAhK..................",
        "..................KAhK..................",
        ".................KAHHhK.................",
        ".................KAHHhK.................",
        "................KAAHHhhK................",
        "................KAHYHhhK................", //  6 star
        "...............KAHYyYHhhK...............",
        "...............KAYyyYvhhK...............",
        "..............KAAHYYvHHhhK..............",
        "..............KAAHYHvHHhdK..............",
        ".............KAAHHHHHHHhhdK.............",
        ".............KPPRRRGgRRRrrK.............", // 12 hat band and buckle
        "............KPPRRRRggRRRrrrK............",
        "............KAAHHHHHHHHHhhdK............",
        "......KKKKKKAAHHHHHHHHHHHhhdKKKKKK......", // 15 brim
        "...KAAAAAAAAHHHHHHHHHHHHHHHHHHhhhhddK...",
        "..KAHHHHHHHHHHHHHHHHHHHHHHHHHHHhhhhddK..",
        "...KKKKKKKKKKKKKKKKKKKKKKKKKKKKKKKKKK...",
        "....KBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBK....", // 19 hair
        "....KBBbBBBBbBBBBBbBBBBBBbBBBBbBBBBK....",
        "....KBbQQbBBbQQbBBBBbQQbBBBBbQbBBBBK....",
        "....KBBBBbBBBBsBBBbBBBsBBBbBBsBBbBBK....", // 22 fringe
        "....KBBBBBBBBssSBBBBBsSSBBBBssSBBBBK....",
        "....KBBBBBBBsSSSSBBBsSSSSBBsSSSSBBBK....",
        "....KBBBBBSSSSSSSSBSSSSSSSBSSSSSSBBK....",
        "....KBBBSSSEEEESSSSSSSSSSEEEESSSssBK....", // 26 eyes
        "....KBBBSEEEEEEESSSSSSSSEEEEEEESssBK....",
        "....KBBSSSEwwiiESSSSSSSSEwwiiESSssBK....",
        "....KBBSSSEwiIIESSSSSSSSEwiIIESsssBK....",
        "....KBSSSSEIItIESSSSSSSSEIItIESSsssK....",
        "....KSSSSSSIIIISSSSSSSSSSIIIISSSsssK....",
        "....KSSSSCCCCSSSSSSSSsSSSCCCCSSSSssK....", // 32 cheeks, nose
        ".....KSSSSCCSSSSSSSMMMMSSSCCSSSSSsK.....", // 33 smile
        ".....KSSSSSSSSSSSSSSmmSSSSSSSSSSssK.....",
        "......KSSSSSSSSSSSSSSSSSSSSSSSsssK......",
        ".......KKsSSSSSSSSSSSSSSSSSSsssKK.......",
        ".........KKKKccccccccccccccKKKK.........",
        "........KZZZZXXXXXXXXXXXXXXXXxxK......T.", // 38 scarf; wand tip
        ".......KZZXXXxXXXXxXXXXxXXXXxxxxK....W..",
        "......KPXXXZZXXXXxXXXXxXXXXxxxxxrK..W...",
        "......KPPRRxZXXxUUUUUUUuGRRRRrrrDK.W....", // 41 cloak, scarf end, shirt, clasp
        "......KPPRRxZXXxUUUGUUUuRRRRRrrGKSSK....", //    hand holding the wand, gold cuff
        "......KPPRRxZXXxUUUUUUUuGRRRRrrgKssK....",
        "......KPPRRxZXXxJJGGGGJJRRRRrrrrDKK.....", // 44 belt and buckle
        "......KPPRRxZXXxjjggggjjRRPrrrrrDK......",
        "......KPPRRZXXXxUUUUUUUuRRPrrrrrDK......",
        "......KPPRRXRXRXuUUUUUuuRRPrrrrrDK......", // 47 scarf fringe
        ".....KPPRRRxRxRxuuuuuuuuRRPrrrrrrDK.....",
        ".....KyGGGGGGGggNNNNNNNNGGGGGgggggK.....", // 49 gold hem
        "......KKKKKKKKFFFFKKKKFFFFKKKKKKKK......",
        ".............KffffK..KffffK.............", // 51 boots
        ".............KfFFFFK.KfFFFFK............",
        ".............KFFFFfK.KFFFFfK............",
        ".............KzzzzzK.KzzzzzK............",
        ".............KKKKKKK.KKKKKKK............",
    };

    // his free arm hanging at his side, with a gold cuff
    static string[] LeftArm(string[] rows) => Patch(rows, 4, 41, " KPPK", " KPPK", " KPRK", " KPRK", " KPRK", " KGgK", " KSSK", " KssK");
    static readonly string[] Stand = LeftArm(StandBody);

    static string[] With(string[] baseRows, params (int row, string text)[] changes)
    {
        var rows = (string[])baseRows.Clone();
        foreach (var (row, text) in changes) rows[row] = text;
        return rows;
    }

    /// <summary>Paints <paramref name="patch"/> over a copy of the frame with its top-left at (x, y); a space keeps the pixel under it.</summary>
    static string[] Patch(string[] baseRows, int x, int y, params string[] patch)
    {
        var rows = (string[])baseRows.Clone();
        for (int i = 0; i < patch.Length; i++)
        {
            var line = rows[y + i].ToCharArray();
            for (int j = 0; j < patch[i].Length; j++)
                if (patch[i][j] != ' ') line[x + j] = patch[i][j];
            rows[y + i] = new string(line);
        }
        return rows;
    }

    // both eyes (6×6, at columns 10 and 24 of rows 26–31) swapped for another pair
    static string[] Eyes(string[] rows, params string[] eye) =>
        Patch(Patch(Patch(Patch(rows, 10, 26, eye), 24, 26, eye), 9, 27, eye[1][..1]), 30, 27, eye[1][..1]); // and the lash flicks
    static readonly string[] ShutEyes = { "SSSSSS", "SSSSSS", "SSSSSS", "ESSSSE", "SEEEES", "SSSSSS" };
    static readonly string[] JoyEyes = { "SSSSSS", "SSSSSS", "SEEEES", "ESSSSE", "SSSSSS", "SSSSSS" };   // ^ ^
    static readonly string[] DownEyes = { "SSSSSS", "SSSSSS", "EEEEEE", "EwiIIE", "EIItIE", "SIIIIS" }; // reading
    static readonly string[] SpinEyes = { "SSSSSS", "SESSES", "SSEESS", "SSEESS", "SESSES", "SSSSSS" }; // x x

    static readonly (int, string)[] StepLegs =
    {
        (50, "......KKKKKKFFFFKKKKKKKKFFFFKKKKKK......"),
        (51, "...........KffffK......KffffK..........."),
        (52, "..........KfFFFFK......KfFFFFK.........."),
        (53, "..........KFFFFfK......KFFFFfK.........."),
        (54, "..........KzzzzzK......KzzzzzK.........."),
        (55, "..........KKKKKKK......KKKKKKK.........."),
    };
    // the walk cycle's passing poses: one boot lifted off the ground, the other planted
    static readonly (int, string)[] LiftLeftLegs =
    {
        (52, ".............KFFFFfK.KfFFFFK............"),
        (53, ".............KzzzzzK.KFFFFfK............"),
        (54, ".............KKKKKKK.KzzzzzK............"),
        (55, ".....................KKKKKKK............"),
    };
    static readonly (int, string)[] LiftRightLegs =
    {
        (52, ".............KfFFFFK.KFFFFfK............"),
        (53, ".............KFFFFfK.KzzzzzK............"),
        (54, ".............KzzzzzK.KKKKKKK............"),
        (55, ".............KKKKKKK...................."),
    };
    // picked up: feet dangling, toes down
    static readonly (int, string)[] DangleLegs =
    {
        (51, "..............KfffK..KfffK.............."),
        (52, "..............KfffK..KfffK.............."),
        (53, "..............KFFFK..KFFFK.............."),
        (54, "..............KzzzK..KzzzK.............."),
        (55, "...............KKK....KKK..............."),
    };

    // the wand hand tucked into the cloak
    static string[] NoWand(string[] rows) => Patch(rows, 32, 38,
        "      . ", "     .  ", "    .   ", "   .    ", "DK..    ", "DK..    ", " K.     ");
    // both arms up (picked up, cheering)
    static string[] ArmsUp(string[] rows) => Patch(Patch(NoWand(rows), 0, 31,
            " KKK     ", "KSSSK    ", "KSSsK    ", " KPRK    ", "  KPRK   ", "  KPRK   ", "   KPRK  ", "    KPRK ", "     KPR "),
        31, 31,
            "     KKK ", "    KSSSK", "    KsssK", "    KRrK ", "   KRrK  ", "   KRrK  ", "  KRrK   ", " KRrK    ", " RrK     ");

    static readonly string[] Step = With(Stand, StepLegs);
    static readonly string[] LiftL = With(Stand, LiftLeftLegs);
    static readonly string[] LiftR = With(Stand, LiftRightLegs);
    static readonly string[] Blink = Eyes(Stand, ShutEyes);
    // wand raised up beside the head; the glowing tip is at cell (19.5, 14.5)
    static readonly string[] Cast = Patch(NoWand(Stand), 32, 28,
        "      TT", "      TT", "     W  ", "   KWK  ", "  KSSK  ", "  KssK  ",
        "  KPRK  ", "  KPRK  ", " KPRK   ", " KPrK   ", " KPrK   ", "RPrK    ");
    static readonly string[] Held = With(ArmsUp(StandBody), DangleLegs);
    static readonly string[] Flying = With(ArmsUp(StandBody), StepLegs);
    static readonly string[] Nap = Patch(Eyes(NoWand(Stand), ShutEyes), 19, 33, "SMMS", "SSSS");

    // waving with the free hand: tilted out, then straight up
    static readonly string[] Wave1 = Patch(StandBody, 0, 29,
        " KK      ", "KSSK     ", "KSsK     ", " KPRK    ", " KPRK    ", "  KPRK   ", "   KPRK  ", "    KPRK ", "     KPRK", "      KPR");
    static readonly string[] Wave2 = Patch(StandBody, 0, 23,
        " KKK     ", "KSSSK    ", "KSSsK    ", "KPRK     ", "KPRK     ", "KPRK     ", "KPRK     ", "KPRK     ",
        "KPRK     ", "KPRK     ", "KPRK     ", "KPRK     ", "KPRK     ", " KPRK    ", "  KPRK   ", "   KPRK  ", "    KPRK ");
    // happy ^ ^ eyes, for dancing and floating
    static readonly string[] Happy = Eyes(Stand, JoyEyes);
    static readonly string[] HappyStep = With(Happy, StepLegs);
    static readonly string[] Cheer = Eyes(ArmsUp(StandBody), JoyEyes);
    // reading a little book held at his chest, eyes looking down; the turning page pops up above it
    static readonly string[] Read = Patch(Eyes(NoWand(StandBody), DownEyes), 10, 40,
        "  KKKKKKK  KKKKKKK  ",
        " KUUUUUUUKKUUUUUUuK ",
        " KUuuuuUUKKUuuuuUuK ",
        "SKUUUUUUUKKUUUUUUuKS",
        "sKUuuuuUUKKUuuUUUuKs",
        " KOOOOOOONNOOOOOOOK ",
        "  KKKKKKKKKKKKKKKK  ");
    static readonly string[] ReadTurn = Patch(Read, 19, 37,
        "    KK ",
        "   KUuK",
        "  KUUuK",
        " KUUuK ",
        "KKUuK  ");
    static readonly string[] Yawn = Patch(Eyes(Stand, ShutEyes), 19, 32, "SMMS", "MmmM", "MmmM", "SMMS");
    // x x eyes after a hard landing
    static readonly string[] Dizzy = Patch(Eyes(Stand, SpinEyes), 19, 33, "SMSM", "SSSS");

    // ── his owl ── a little tawny owl with big yellow eyes, 14×9 cells (28×18 art pixels), perched on the hat tip.
    const int OwlW = 14, OwlH = 9;
    const double OwlSpace = OwlH * Px - 2;           // room above the hat (the owl's feet overlap the tip)
    static string O(string body20) => "...." + body20 + "....";  // 4 spare columns each side for the wings
    static readonly string[] Owl =
    {
        O(".KK..............KK."),  // ear tufts
        O(".KoK............KoK."),
        O(".KoooKKKKKKKKKKoooK."),
        O("KoooooooooooooooooqK"),
        O("KoVVVVVVooooVVVVVVqK"),  // face discs
        O("KoVVeeVVooooVVeeVVqK"),
        O("KoVewKeVonnoVewKeVqK"),
        O("KoVeKKeVonnoVeKKeVqK"),
        O("KoVVeeVVoonoVVeeVVqK"),
        O("KoVVVVVVooooVVVVVVqK"),
        O("KoolllllllllllllooqK"),  // belly
        O("KoollLlllLlllLllooqK"),
        O("KoqlllllllllllllqqqK"),
        O("KoqllLlllLlllLllqqqK"),
        O(".KoqllllllllllllqqK."),
        O("..KoqllllllllllqqK.."),
        O("...KKnnKKKKKKnnKK..."),  // feet
        O("....KnnK....KnnK...."),
    };
    static readonly string[] OwlLook = With(Owl, (6, O("KoVeewKVonnoVeewKVqK")), (7, O("KoVeeKKVonnoVeeKKVqK")));
    static readonly string[] OwlBlink = With(Owl, (5, O("KoVVVVVVooooVVVVVVqK")), (6, O("KoVVVVVVonnoVVVVVVqK")),
        (7, O("KoVKKKKVonnoVKKKKVqK")), (8, O("KoVVVVVVoonoVVVVVVqK")));
    // wings up, then down (they spread into the spare columns)
    static readonly string[] OwlFlapUp = Patch(Patch(Owl, 0, 2,
            "K   ", "KK  ", "KoK ", "KooK", "KqoK", " Kqo", "  Kq", "   K"),
        24, 2,
            "   K", "  KK", " KoK", "KooK", "KoqK", "oqK ", "qK  ", "K   ");
    static readonly string[] OwlFlapDown = Patch(Patch(Owl, 0, 9,
            "   K", "  Ko", " Koo", "Kooq", "KqK ", "K   "),
        24, 9,
            "K   ", "oK  ", "ooK ", "qooK", " KqK", "   K");

    /// <summary>
    /// Pixel-art "selective outline": an outline pixel takes a deep shade of the colour it borders (dark teal around
    /// the hat, dark purple around the cloak, warm brown around the face) instead of flat black, which reads softer.
    /// </summary>
    static Color OutlineFor(string[] rows, int x, int y, Color ink, Dictionary<char, Color> pal)
    {
        Span<int> counts = stackalloc int[128];
        char best = '\0';
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if ((dx == 0 && dy == 0) || ny < 0 || ny >= rows.Length || nx < 0 || nx >= rows[ny].Length) continue;
                char n = rows[ny][nx];
                if (n is '.' or 'K' or 'E' || n >= 128) continue;
                int weight = dx == 0 || dy == 0 ? 2 : 1; // edge neighbours count more than corners
                if ((counts[n] += weight) > (best == '\0' ? 0 : counts[best])) best = n;
            }
        if (best == '\0' || !pal.TryGetValue(best, out var near)) return ink;
        // mostly the dark ink, a third of the neighbour's hue
        return Color.FromRgb((byte)(ink.R * 0.66 + near.R * 0.34 * 0.55), (byte)(ink.G * 0.66 + near.G * 0.34 * 0.55),
            (byte)(ink.B * 0.66 + near.B * 0.34 * 0.55));
    }

    static BitmapSource Draw(string[] rows, Dictionary<char, Color>? pal = null)
    {
        pal ??= Palette;
        int h = rows.Length, w = rows[0].Length;
        for (int y = 1; y < h; y++)
            if (rows[y].Length != w) throw new InvalidOperationException($"sprite row {y} is {rows[y].Length} pixels wide, not {w}: {rows[y]}");
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!pal.TryGetValue(rows[y][x], out var c)) continue;
                if (rows[y][x] == 'K') c = OutlineFor(rows, x, y, c, pal);
                int i = (y * w + x) * 4;
                pixels[i] = c.B; pixels[i + 1] = c.G; pixels[i + 2] = c.R; pixels[i + 3] = 0xFF;
            }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        bmp.Freeze();
        return bmp;
    }

    static readonly BitmapSource OStand = Draw(Owl), OLook = Draw(OwlLook), OBlink = Draw(OwlBlink),
        OFlapUp = Draw(OwlFlapUp), OFlapDown = Draw(OwlFlapDown);

    static readonly BitmapSource FStand = Draw(Stand), FStep = Draw(Step), FLiftL = Draw(LiftL), FLiftR = Draw(LiftR), FBlink = Draw(Blink), FCast = Draw(Cast),
        FHeld = Draw(Held), FFly = Draw(Flying), FNap = Draw(Nap),
        FWave1 = Draw(Wave1), FWave2 = Draw(Wave2), FHappy = Draw(Happy), FHappyStep = Draw(HappyStep), FCheer = Draw(Cheer),
        FRead = Draw(Read), FReadTurn = Draw(ReadTurn), FYawn = Draw(Yawn), FDizzy = Draw(Dizzy);

    // ── state ──
    enum Mode { Walk, Stand, Cast, Nap, Held, Fall, Hop, Wave, Dance, Float, Read, Yawn, Dizzy, Spin }

    readonly MainWindow _main;
    readonly Skin _s;                // what this pet looks like: the wizard, or one of the two kids
    readonly Canvas _root = new() { Width = WinW, Height = WinH, Background = Brushes.Transparent };
    readonly Image _img = new() { Width = SpriteW * Px, Height = SpriteH * Px, IsHitTestVisible = true };
    // the wizard and his owl move, flip and squash together as one "body"
    readonly Canvas _body = new() { Width = SpriteW * Px, Height = OwlSpace + SpriteH * Px };
    readonly Image _owl = new() { Width = OwlW * Px, Height = OwlH * Px, Source = OStand, Cursor = Cursors.Hand };
    readonly TranslateTransform _owlLift = new();
    readonly Ellipse _shadow = new() { Width = 30, Height = 5, IsHitTestVisible = false, Fill = new SolidColorBrush(Color.FromArgb(0x55, 0x00, 0x00, 0x00)) };
    readonly ScaleTransform _face = new(1, 1, SpriteW * Px / 2.0, 0);
    readonly ScaleTransform _squash = new(1, 1, SpriteW * Px / 2.0, OwlSpace + SpriteH * Px);
    DispatcherTimer? _owlTimer;  // only while the owl flutters
    long _owlFlapUntil;
    TextBlock? _hoot;
    readonly TextBlock _z = new() { Text = "z", FontWeight = FontWeights.Bold, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xD6, 0xFF)), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly DispatcherTimer _timer;
    readonly Random _rng = new();
    IntPtr _hwnd;
    double _dpi = 1;

    Mode _mode = Mode.Stand;
    long _until, _modeStart;     // when the current mode ends / began (ms)
    long _lastWave;              // hover waves at most every few seconds
    double _lift;                // floating: how high above the dock (DIPs)
    Canvas? _stars;              // dizzy: stars circling his head
    RotateTransform? _starSpin;
    double _x, _y;               // feet position, screen DIPs (x = centre)
    int _dir = 1, _frame, _zStep;
    bool _paused, _hidden;

    // dragging / flying
    Point _grab;                 // where in the window the mouse grabbed it
    Point _downAt;
    bool _dragged;
    readonly Queue<(Point p, long t)> _trail = new();
    double _vx, _vy;
    readonly Stopwatch _clock = new();
    double _lastFrameMs;
    Point _hopFrom, _hopTo;

    static long Now => Environment.TickCount64;
    const double WalkSpeed = 20; // DIPs per second

    public DockPet(MainWindow main, Skin skin)
    {
        _main = main;
        _s = skin;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = WinW;
        Height = WinH;
        Title = "NovaBar " + skin.Name;
        // owned by the dock, so Windows always keeps the pet above it: both are always-on-top windows, and the dock
        // (which resizes as icons grow under the mouse) could otherwise end up over a pet and take its clicks
        new WindowInteropHelper(this).Owner = new WindowInteropHelper(main).Handle;

        RenderOptions.SetBitmapScalingMode(_body, BitmapScalingMode.NearestNeighbor); // crisp pixels
        var transforms = new TransformGroup();
        transforms.Children.Add(_face);
        transforms.Children.Add(_squash);
        _body.RenderTransform = transforms;
        _img.Cursor = Cursors.Hand;
        Canvas.SetTop(_img, OwlSpace);
        _body.Children.Add(_img);
        Canvas.SetLeft(_owl, (SpriteW - OwlW) * Px / 2.0);
        _owl.RenderTransform = _owlLift;
        _owl.Visibility = OwlOn ? Visibility.Visible : Visibility.Collapsed;
        _owl.MouseLeftButtonDown += (_, e) => { e.Handled = true; Hoot(); };
        _owl.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowMenu(); };
        _body.Children.Add(_owl);
        Canvas.SetLeft(_body, ImgLeft);
        SetBodyTop(ImgTop);
        // a soft shadow where his feet meet the dock
        Canvas.SetLeft(_shadow, WinW / 2 - _shadow.Width / 2);
        Canvas.SetTop(_shadow, WinH - _shadow.Height + 1);
        _root.Children.Add(_shadow);
        _root.Children.Add(_body);
        _root.Children.Add(_z);
        // only the wizard's own pixels catch the mouse; the rest of the window is click-through
        _root.Background = null;
        Content = _root;

        _img.MouseLeftButtonDown += Pet_Down;
        _img.MouseMove += Pet_Move;
        _img.MouseLeftButtonUp += Pet_Up;
        _img.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowMenu(); };
        // say hi when the mouse comes by
        _img.MouseEnter += (_, _) =>
        {
            if (_mode is not (Mode.Walk or Mode.Stand) || _img.IsMouseCaptured || Now - _lastWave < 8000) return;
            _lastWave = Now;
            FaceCursor();
            SetMode(Mode.Wave);
        };

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick += (_, _) => Tick();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | 0x08000000 /* WS_EX_NOACTIVATE */));
            // never steal focus from your app when clicked or dragged
            HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg != 0x0021 /* WM_MOUSEACTIVATE */) return IntPtr.Zero;
                handled = true;
                return (IntPtr)3; // MA_NOACTIVATE
            });
        };
    }

    /// <summary>Appears somewhere on the dock and starts wandering.</summary>
    public void Start()
    {
        s_pets.Add(this);
        if (_main.Cfg.PetCage) _cage = s_cage ??= new Cage(this);
        _caged = SavedCaged && _cage is { Who: null }; // still locked in from last time
        if (_main.DockRectDip is not { } dock) { _hidden = true; _timer.Start(); return; }
        _cage?.PlaceBy(dock);
        if (_caged) _cage!.SetOccupied(this);
        _cage?.Show();
        if (_caged) { _mode = Mode.Stand; _timer.Interval = TimeSpan.FromSeconds(1); _timer.Start(); return; }
        _x = dock.Left + dock.Width * (0.2 + 0.6 * _rng.NextDouble());
        // the kids come out together, side by side
        if (Sibling is { _caged: false, _hidden: false } sib && sib.IsVisible)
            _x = Math.Clamp(sib._x + (sib._x > dock.Left + dock.Width / 2 ? -44 : 44), dock.Left + 18, dock.Right - 18);
        _y = dock.Top;
        Show();
        Place();
        SetMode(Mode.Walk);
        _timer.Start();
    }

    /// <summary>Screen off / PC locked: completely still, no timer at all.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused) { _timer.Stop(); _owlTimer?.Stop(); StopFlight(); StopFrames(); }
        else _timer.Start();
        _cage?.SetPaused(paused);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _clickTimer?.Stop();
        _owlTimer?.Stop();
        StopFlight();
        _flyer?.Close();
        StopFrames();
        // the cage is shared: it goes when the last pet does (and lets this one go if it was inside)
        s_pets.Remove(this);
        if (Sibling?.Sibling == this) Sibling.Sibling = null;
        if (_cage != null)
        {
            if (_cage.Who == this) _cage.SetOccupied(null);
            if (s_pets.Count == 0) { _cage.Close(); s_cage = null; }
            else if (_cage.Host == this) _cage.Host = s_pets[0];
        }
        base.OnClosed(e);
    }

    // one cage for all the pets, holding one of them at a time
    static Cage? s_cage;
    static readonly List<DockPet> s_pets = new();

    /// <summary>
    /// Customize → Behavior's cage switch. Off: whoever is locked in jumps out onto the dock and the cage goes.
    /// On: the cage is back in the bottom-left corner (empty).
    /// </summary>
    internal static void SetCage(bool on)
    {
        if (on == (s_cage != null) || s_pets.Count == 0) return;
        if (on)
        {
            var host = s_pets[0];
            var cage = s_cage = new Cage(host);
            foreach (var p in s_pets) p._cage = cage;
            if (host._main.DockRectDip is { } d && !host._hidden) { cage.PlaceBy(d); cage.Show(); }
            return;
        }
        foreach (var p in s_pets.ToList()) if (p._caged) p.LetOut();
        var old = s_cage!;
        foreach (var p in s_pets) p._cage = null;
        s_cage = null;
        old.Close();
    }

    /// <summary>The other kid (the sister for the brother and the other way round); null for the wizard.</summary>
    internal DockPet? Sibling;

    // ───────────────────────────── wandering ─────────────────────────────

    void SetMode(Mode mode, int minMs = 0, int maxMs = 0)
    {
        if (mode == Mode.Float && !_s.CanFloat) mode = Mode.Dance; // only the wizard can float; the kids jump about instead
        _mode = mode;
        _modeStart = Now;
        _until = Now + (maxMs > 0 ? _rng.Next(minMs, maxMs) : minMs);
        _z.Visibility = mode == Mode.Nap ? Visibility.Visible : Visibility.Collapsed;
        _zStep = 0;
        _frame = 0;
        if (mode != Mode.Float && _lift != 0) { _lift = 0; Place(); }
        if (mode != Mode.Dizzy) HideStars();
        SetBodyTop(ImgTop);
        // slower ticks when little is happening: standing, reading and napping barely cost anything
        _timer.Interval = TimeSpan.FromMilliseconds(mode switch
        {
            Mode.Walk => 1000 / (WalkSpeed / Px), Mode.Cast => 150, Mode.Nap => 700, Mode.Wave => 250, Mode.Dance => 220,
            Mode.Float => 60, Mode.Spin => 90, Mode.Yawn => 1300, _ => 400,
        });
        switch (mode)
        {
            case Mode.Walk: if (maxMs == 0) _until = Now + _rng.Next(3000, 9000); break;
            case Mode.Stand: SetFrame(_s.Stand); if (maxMs == 0 && minMs == 0) _until = Now + _rng.Next(1500, 5000); break;
            case Mode.Cast: SetFrame(_s.Cast); if (!double.IsNaN(_s.TrickSpark.X)) Sparkle(_s.TrickSpark.X, _s.TrickSpark.Y); _until = Now + 1100; break;
            case Mode.Nap: SetFrame(_s.Nap); if (maxMs == 0) _until = Now + _rng.Next(8000, 16000); break;
            case Mode.Wave: SetFrame(_s.Wave1); _until = Now + 1700; break;
            case Mode.Dance: SetFrame(_s.Cheer); _until = Now + _rng.Next(3000, 5000); break;
            case Mode.Float: SetFrame(_s.Happy); Sparkle(10, 27.5, 5); _until = Now + 3600; break;
            case Mode.Read: SetFrame(_s.Read); _until = Now + _rng.Next(6000, 12000); break;
            case Mode.Yawn: SetFrame(_s.Yawn); _until = Now + 1200; break;
            case Mode.Dizzy: SetFrame(_s.Dizzy); ShowStars(); _until = Now + 2400; break;
            case Mode.Spin: SetFrame(_s.Happy); _until = Now + 820; break;
        }
    }

    void Tick()
    {
        if (_paused || _mode is Mode.Held or Mode.Fall or Mode.Hop) return;
        var dock = _main.DockRectDip;
        if (dock == null)
        {
            // dock hidden (full-screen game or video): hide too, and just check back once a second
            if (!_hidden) { _hidden = true; StopFlight(); Hide(); _cage?.Hide(); }
            _timer.Interval = TimeSpan.FromSeconds(1);
            return;
        }
        var d = dock.Value;
        if (_hidden)
        {
            _hidden = false;
            _cage?.PlaceBy(d);
            if (_caged) _cage?.SetOccupied(this);
            _cage?.Show();
            if (!_caged) { Show(); SetMode(Mode.Stand); }
        }
        _cage?.PlaceBy(d); // stays in the bottom-left corner, level with the dock
        if (_caged) { _timer.Interval = TimeSpan.FromSeconds(1); return; } // the cage animates him while he's inside
        double minX = d.Left + 18, maxX = d.Right - 18;
        _y = d.Top; // follow the dock if it moves or resizes

        switch (_mode)
        {
            case Mode.Walk:
                // even steps of exactly one art pixel, 10 a second (20 DIP/s): no uneven 2-2-3 jitter, and few window moves
                _x += _dir * Px;
                if (_x <= minX) { _x = minX; _dir = 1; }
                if (_x >= maxX) { _x = maxX; _dir = -1; }
                // a 4-pose walk cycle in step with the feet, one pose every 2 steps: apart, left boot up, apart, right boot up
                _frame = (_frame + 1) % 8;
                if ((_frame & 1) == 0)
                    SetFrame((_frame / 2) switch { 0 => _s.Step, 1 => _s.LiftL, 2 => _s.Step, _ => _s.LiftR });
                if (Now < _seekUntil)
                {
                    // walking over to the other kid: keep going until they're side by side
                    _until = Now + 1000;
                    if (Sibling is not { } sib || Math.Abs(sib._x - _x) < 40) { _seekUntil = 0; SeekSibling(force: true); }
                    else _dir = sib._x >= _x ? 1 : -1;
                }
                else if (Now > _until) Next();
                break;
            case Mode.Stand:
                // blink now and then; watch the mouse when it's close, otherwise glance around
                SetFrame(_rng.NextDouble() < 0.12 ? _s.Blink : _s.Stand);
                if (!FaceCursor(near: true) && _rng.NextDouble() < 0.05) _dir = -_dir;
                if (Now > _until) Next();
                break;
            case Mode.Wave:
                _frame++;
                SetFrame((_frame & 1) == 0 ? _s.Wave1 : _s.Wave2);
                if (Now > _until) SetMode(Mode.Stand);
                break;
            case Mode.Dance:
                // arms up, step, turn around, repeat, with a little bounce
                _frame = (_frame + 1) & 3;
                SetFrame((_frame & 1) == 0 ? _s.Cheer : _s.HappyStep);
                SetBodyTop(ImgTop - ((_frame & 1) == 0 ? 2 * Px : 0));
                if (_frame == 0) _dir = -_dir;
                if (Now > _until) { Sparkle(10, 9, 6); SetMode(Mode.Stand); }
                break;
            case Mode.Float:
            {
                // rise, bob gently, come back down: only the window moves, nothing is redrawn
                double e = Now - _modeStart, total = _until - _modeStart;
                double ramp = Math.Clamp(Math.Min(e, total - e) / 500.0, 0, 1);
                _lift = ramp * (14 + Math.Sin(e / 260.0) * 3);
                if (++_frame % 18 == 0) Sparkle(10, 27.5, 3);
                if (Now > _until) SetMode(Mode.Stand);
                break;
            }
            case Mode.Read:
                // turn a page now and then
                SetFrame(ReferenceEquals(_img.Source, _s.ReadTurn) || _rng.NextDouble() > 0.08 ? _s.Read : _s.ReadTurn);
                if (Now > _until) Next();
                break;
            case Mode.Yawn:
                if (Now > _until) SetMode(Mode.Nap);
                break;
            case Mode.Dizzy:
                if (Now > _until) SetMode(Mode.Stand);
                break;
            case Mode.Spin:
                _dir = -_dir;
                if (Now > _until) { Sparkle(10, 12, 9); SetMode(Mode.Stand); }
                break;
            case Mode.Cast:
                if (Now > _until) SetMode(Mode.Stand);
                break;
            case Mode.Nap:
                _zStep = (_zStep + 1) % 6;
                Canvas.SetLeft(_z, WinW / 2 + 6 + _zStep * 2);
                Canvas.SetTop(_z, ImgTop - 8 - _zStep * 4);
                _z.Opacity = 1 - _zStep / 6.0;
                _z.FontSize = 9 + _zStep;
                if (Now > _until) { SetMode(Mode.Walk); }
                break;
        }
        if (_x < minX - 1 || _x > maxX + 1) _x = Math.Clamp(_x, minX, maxX);
        if (_face.ScaleX != _dir) _face.ScaleX = _dir;
        if (_mode != Mode.Walk || (_frame & 1) == 0) UpdateOwl(); // walking ticks fast: keep the owl at its usual pace
        if (_mode != Mode.Nap || _zStep == 1) Place(); // napping: it stays put, only the z drifts
    }

    void Next()
    {
        double r = _rng.NextDouble();
        if (Sibling != null && SeekSibling(force: false)) return;
        if (_mode == Mode.Walk)
        {
            if (r < 0.38) SetMode(Mode.Stand);
            else if (r < 0.50) SetMode(Mode.Cast);
            else if (r < 0.57) SetMode(Mode.Yawn); // then a nap
            else if (r < 0.65) SetMode(Mode.Dance);
            else if (r < 0.73) SetMode(Mode.Read);
            else if (r < 0.80) SetMode(Mode.Float);
            else if (r < 0.85) SetMode(Mode.Wave);
            else if (r < 0.90) SetMode(Mode.Spin);
            else { _dir = -_dir; SetMode(Mode.Walk); }
        }
        else if (r < 0.75) SetMode(Mode.Walk);
        else if (r < 0.85) SetMode(Mode.Cast);
        else if (r < 0.90) SetMode(Mode.Read);
        else if (r < 0.95) SetMode(Mode.Dance);
        else SetMode(Mode.Spin);
    }

    // ───────────────────────────── the two kids together ─────────────────────────────

    long _seekUntil; // walking over to the other kid until then

    /// <summary>
    /// The kids keep finding each other: when they're far apart one walks over; when they meet, they wave and
    /// then dance together. <paramref name="force"/>: asked from the menu. Returns whether it started something.
    /// </summary>
    bool SeekSibling(bool force)
    {
        if (Sibling is not { } sib || sib._caged || sib._hidden || _caged || !sib.IsVisible) return false;
        double gap = sib._x - _x;
        bool sibFree = sib._mode is Mode.Walk or Mode.Stand;
        if (Math.Abs(gap) < 52)
        {
            // together: say hi, and sometimes both break into a dance
            if (!force && _rng.NextDouble() > 0.35) return false;
            _dir = gap >= 0 ? 1 : -1;
            if (sibFree) { sib._dir = -_dir; sib.SetMode(Mode.Wave); }
            if (_rng.NextDouble() < 0.5 && sibFree) { SetMode(Mode.Dance); sib.SetMode(Mode.Dance); }
            else SetMode(Mode.Wave);
            return true;
        }
        if (!force && (_mode != Mode.Walk || Math.Abs(gap) < 200 || _rng.NextDouble() > 0.45)) return false;
        // far apart: walk over (stopping in Tick once they're side by side)
        _dir = gap >= 0 ? 1 : -1;
        SetMode(Mode.Walk);
        _seekUntil = Now + 20_000;
        return true;
    }

    /// <summary>Places the wizard's sprite (and the owl on his hat) with its top at <paramref name="imgTop"/>.</summary>
    void SetBodyTop(double imgTop) => Canvas.SetTop(_body, imgTop - OwlSpace);

    // ───────────────────────────── the owl ─────────────────────────────

    bool OwlHere => _owl.Visibility == Visibility.Visible;

    void SetOwl(BitmapSource frame)
    {
        if (!ReferenceEquals(_owl.Source, frame)) _owl.Source = frame;
    }

    /// <summary>Called on the wizard's own tick: the owl blinks, looks around, sleeps when he naps, cheers when he dances.</summary>
    void UpdateOwl()
    {
        if (_owlFlying) return;
        // now and then he takes off for a flight around the dock
        if (OwlHere && Now > _nextFlight && _owlTimer is not { IsEnabled: true } && _mode is Mode.Stand or Mode.Walk or Mode.Read or Mode.Cast)
        {
            StartFlight();
            return;
        }
        if (!OwlHere || _owlTimer is { IsEnabled: true }) return;
        switch (_mode)
        {
            case Mode.Nap or Mode.Yawn: SetOwl(OBlink); return;
            case Mode.Dance or Mode.Spin: FlapOwl(); return;
            case Mode.Dizzy: SetOwl(_rng.NextDouble() < 0.5 ? OStand : OLook); return;
        }
        if (ReferenceEquals(_owl.Source, OBlink) || ReferenceEquals(_owl.Source, OFlapUp) || ReferenceEquals(_owl.Source, OFlapDown)) { SetOwl(OStand); return; }
        double r = _rng.NextDouble();
        if (r < 0.06) SetOwl(OBlink);
        else if (r < 0.10) SetOwl(ReferenceEquals(_owl.Source, OLook) ? OStand : OLook);
        else if (r < 0.112 && _mode is Mode.Stand or Mode.Read) Flutter();
    }

    /// <summary>Flapping while the wizard is carried, thrown or hopping (driven by those frames, no timer of its own).</summary>
    void FlapOwl()
    {
        if (OwlHere) SetOwl((Now / 90 & 1) == 0 ? OFlapUp : OFlapDown);
    }

    /// <summary>The owl hops up off the hat, flaps for a moment and settles back down.</summary>
    void Flutter()
    {
        if (!OwlHere || _owlTimer is { IsEnabled: true }) return;
        _owlFlapUntil = Now + 900;
        _owlLift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, -9, TimeSpan.FromMilliseconds(450)) { AutoReverse = true, EasingFunction = new SineEase() });
        if (_owlTimer == null)
        {
            _owlTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(90) };
            _owlTimer.Tick += (_, _) =>
            {
                if (Now < _owlFlapUntil) { FlapOwl(); return; }
                _owlTimer!.Stop();
                SetOwl(OStand);
            };
        }
        _owlTimer.Start();
    }

    /// <summary>Click the owl: a flutter and a little "hoo!".</summary>
    void Hoot()
    {
        Flutter();
        Say("hoo!", Color.FromRgb(0xFF, 0xE8, 0xA8), 2);
    }

    /// <summary>Claude, double-clicked or asked from its menu: opens the Claude app, with a little "on it!".</summary>
    void OpenClaude()
    {
        ClaudeDesktop.Open();
        FaceCursor();
        Say("on it!", Color.FromRgb(0xFF, 0xD8, 0xC2), ImgTop + _s.StarsTop * Px - 16);
        if (_mode is Mode.Hop) _castAfterHop = true;
        else if (_mode is not (Mode.Fall or Mode.Held)) SetMode(Mode.Cast);
    }

    /// <summary>A word or two beside the pet's head that floats for a moment and fades.</summary>
    void Say(string text, Color color, double top)
    {
        if (_hoot != null) _root.Children.Remove(_hoot);
        var hoot = _hoot = new TextBlock
        {
            Text = text, FontSize = 10, FontWeight = FontWeights.Bold, IsHitTestVisible = false,
            Foreground = new SolidColorBrush(color),
        };
        Canvas.SetLeft(hoot, WinW / 2 + (_dir > 0 ? 8 : -30));
        Canvas.SetTop(hoot, top);
        _root.Children.Add(hoot);
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(900)) { BeginTime = TimeSpan.FromMilliseconds(300) };
        fade.Completed += (_, _) => { _root.Children.Remove(hoot); if (_hoot == hoot) _hoot = null; };
        hoot.BeginAnimation(OpacityProperty, fade);
    }

    void SetOwlHere(bool here)
    {
        _main.Cfg.PetOwl = here;
        _main.SaveConfig();
        if (here)
        {
            _owl.Visibility = Visibility.Visible;
            SetOwl(OStand);
            // swoops back in from above
            _owlLift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(-40, 0, TimeSpan.FromMilliseconds(500)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            Flutter();
            return;
        }
        // flies off upwards, flapping, then is gone
        StopFlight();
        _owlTimer?.Stop();
        _owlFlapUntil = Now + 600;
        var away = new DoubleAnimation(0, -60, TimeSpan.FromMilliseconds(600)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
        away.Completed += (_, _) =>
        {
            _owlLift.BeginAnimation(TranslateTransform.YProperty, null);
            _owl.BeginAnimation(OpacityProperty, null);
            if (!_main.Cfg.PetOwl) _owl.Visibility = Visibility.Collapsed;
        };
        _owlLift.BeginAnimation(TranslateTransform.YProperty, away);
        _owl.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(600)));
        if (_owlTimer != null) _owlTimer.Start();
    }

    // ───────────────────────────── the owl's flights ─────────────────────────────
    // The owl leaves the hat, swoops and circles above the dock near the wizard, then flies home and lands.
    // It flies in its own tiny window, so a flight only moves that window (60 fps, a few seconds) and
    // redraws just the wing beats.

    OwlFlyer? _flyer;
    bool _owlFlying;
    long _nextFlight = Environment.TickCount64 + 25_000, _flightEnd;
    Point _op, _otarget;          // owl centre and where it's heading, screen DIPs
    Vector _ov;                   // its velocity, DIPs per second
    readonly Stopwatch _owlClock = new();
    double _owlLastMs;

    /// <summary>Where the owl sits on the hat right now (its centre, screen DIPs).</summary>
    Point OwlHatCenter() => new(
        _x - WinW / 2 + Canvas.GetLeft(_body) + SpriteW * Px / 2.0,
        _y - _lift - WinH + Canvas.GetTop(_body) + OwlH * Px / 2.0);

    void StartFlight()
    {
        if (_owlFlying || !OwlOn || _hidden || _paused || _hwnd == IntPtr.Zero) return;
        _owlTimer?.Stop();
        _owlLift.BeginAnimation(TranslateTransform.YProperty, null);
        _op = OwlHatCenter();
        _ov = new Vector(_dir * 70, -170); // a jump up off the hat
        _flyer ??= new OwlFlyer(this);
        _flyer.Show(_op, _dpi, OFlapUp, _dir);
        _owl.Visibility = Visibility.Hidden;
        _owlFlying = true;
        _flightEnd = Now + _rng.Next(7000, 14000);
        PickOwlTarget();
        _owlClock.Restart();
        _owlLastMs = 0;
        if (_flightTimer == null)
        {
            // 30 moves a second: smooth enough for a little owl, half the work of the 60 fps render loop
            _flightTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            _flightTimer.Tick += OnOwlFrame;
        }
        _flightTimer.Start();
    }

    DispatcherTimer? _flightTimer;

    /// <summary>A new spot to fly to: somewhere above the dock, not too far from the wizard.</summary>
    void PickOwlTarget()
    {
        if (_main.DockRectDip is not { } d) { _otarget = OwlHatCenter(); return; }
        double x = Math.Clamp(_x + (_rng.NextDouble() - 0.5) * 520, d.Left + 20, d.Right - 20);
        double y = d.Top - 40 - _rng.NextDouble() * 140;
        _otarget = new Point(x, y);
    }

    void OnOwlFrame(object? s, EventArgs e)
    {
        double ms = _owlClock.Elapsed.TotalMilliseconds, dt = Math.Min(0.05, (ms - _owlLastMs) / 1000.0);
        _owlLastMs = ms;
        if (_hidden || _paused || _flyer == null) { StopFlight(); return; }

        bool home = Now > _flightEnd;
        var hat = OwlHatCenter();
        var to = (home ? hat : _otarget) - _op;
        double dist = to.Length;
        if (home && (dist < 3 || Now > _flightEnd + 8000)) { LandOwl(); return; }
        if (!home && dist < 22) PickOwlTarget();

        // steer smoothly toward the target, slowing down to land
        double speed = home ? 240 : 170;
        var want = dist > 0.01 ? to / dist * speed * Math.Min(1, dist / (home ? 70 : 40)) : new Vector();
        var steer = want - _ov;
        double maxTurn = (home ? 900 : 480) * dt;
        if (steer.Length > maxTurn) steer = steer / steer.Length * maxTurn;
        _ov += steer;
        _op += _ov * dt;
        if (home && dist < 30) _op += to * Math.Min(1, 6 * dt); // settle right onto the hat

        // flap on the way up, glide with wings out on the way down; a little bob with each beat
        bool gliding = _ov.Y > 60 && !home;
        var frame = gliding ? OFlapDown : ((long)(ms / 110) & 1) == 0 ? OFlapUp : OFlapDown;
        double bob = gliding ? 0 : Math.Sin(ms / 110 * Math.PI) * 1.5;
        int face = Math.Abs(_ov.X) > 15 ? Math.Sign(_ov.X) : 0;
        _flyer.Update(new Point(_op.X, _op.Y + bob), frame, face);
    }

    /// <summary>Back on the hat, with a little settling flutter.</summary>
    void LandOwl()
    {
        StopFlight();
        Flutter();
        _nextFlight = Now + _rng.Next(30_000, 90_000);
    }

    /// <summary>Ends a flight at once (dock hidden, screen off, owl sent away): the owl is simply back on the hat.</summary>
    void StopFlight()
    {
        if (!_owlFlying) return;
        _flightTimer?.Stop();
        _owlFlying = false;
        _flyer?.Hide();
        if (OwlOn) { _owl.Visibility = Visibility.Visible; SetOwl(OStand); }
        _nextFlight = Math.Max(_nextFlight, Now + 30_000);
    }

    /// <summary>Click the flying owl: it comes straight home.</summary>
    void CallOwlHome()
    {
        if (_owlFlying) _flightEnd = Now;
    }

    /// <summary>The owl's own little window while it flies around.</summary>
    sealed class OwlFlyer : Window
    {
        readonly Image _img = new() { Width = OwlW * Px, Height = OwlH * Px, Cursor = Cursors.Hand };
        readonly ScaleTransform _flip = new(1, 1, OwlW * Px / 2.0, 0);
        IntPtr _hwnd;
        double _dpi = 1;

        public OwlFlyer(DockPet pet)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = OwlW * Px;
            Height = OwlH * Px;
            Title = "NovaBar owl";
            new WindowInteropHelper(this).Owner = new WindowInteropHelper(pet._main).Handle; // above the dock, like the pets
            RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.NearestNeighbor);
            _img.RenderTransform = _flip;
            _img.MouseLeftButtonDown += (_, e) => { e.Handled = true; pet.CallOwlHome(); };
            Content = _img;
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | 0x08000000 /* WS_EX_NOACTIVATE */));
                HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg != 0x0021 /* WM_MOUSEACTIVATE */) return IntPtr.Zero;
                    handled = true;
                    return (IntPtr)3; // MA_NOACTIVATE
                });
            };
        }

        int _px = int.MinValue, _py = int.MinValue;

        public void Show(Point center, double dpi, BitmapSource frame, int face)
        {
            _dpi = dpi;
            _px = _py = int.MinValue; // re-assert topmost on each take-off
            Update(center, frame, face);
            Show();
            Update(center, frame, face);
        }

        /// <summary>Moves the owl (its centre to <paramref name="center"/>) and sets its wing pose and facing.</summary>
        public void Update(Point center, BitmapSource frame, int face)
        {
            if (!ReferenceEquals(_img.Source, frame)) _img.Source = frame;
            if (face != 0 && _flip.ScaleX != face) _flip.ScaleX = face;
            double left = center.X - OwlW * Px / 2.0, top = center.Y - OwlH * Px / 2.0;
            if (_hwnd == IntPtr.Zero) { Left = left; Top = top; return; }
            int px = (int)Math.Round(left * _dpi), py = (int)Math.Round(top * _dpi);
            if (px == _px && py == _py) return;
            bool first = _px == int.MinValue; // topmost once when it takes off; after that, plain moves
            _px = px;
            _py = py;
            SetWindowPos(_hwnd, first ? new IntPtr(-1) /* HWND_TOPMOST */ : IntPtr.Zero, px, py, 0, 0,
                0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */ | (first ? 0u : 0x0004u /* NOZORDER */));
        }
    }

    /// <summary>Turns to look at the mouse. With <paramref name="near"/>, only when it's close by.</summary>
    bool FaceCursor(bool near = false)
    {
        var c = MouseDip();
        if (near && (Math.Abs(c.X - _x) > 260 || Math.Abs(c.Y - _y) > 260 || Math.Abs(c.X - _x) < 6)) return false;
        _dir = c.X >= _x ? 1 : -1;
        _face.ScaleX = _dir;
        return true;
    }

    /// <summary>Dizzy: three little stars circling over his head.</summary>
    void ShowStars()
    {
        HideStars();
        _stars = new Canvas { Width = 0, Height = 0, IsHitTestVisible = false };
        for (int i = 0; i < 3; i++)
        {
            double a = i * Math.PI * 2 / 3;
            var star = new Rectangle { Width = 4, Height = 4, Fill = SparkleBrushes[i == 1 ? 2 : 0] };
            Canvas.SetLeft(star, Math.Cos(a) * 13 - 2);
            Canvas.SetTop(star, Math.Sin(a) * 13 - 2);
            _stars.Children.Add(star);
        }
        _starSpin = new RotateTransform();
        var tg = new TransformGroup();
        tg.Children.Add(_starSpin);
        tg.Children.Add(new ScaleTransform(1, 0.35)); // a flat ring, seen from the side
        _stars.RenderTransform = tg;
        Canvas.SetLeft(_stars, WinW / 2);
        Canvas.SetTop(_stars, ImgTop + _s.StarsTop * Px);
        _root.Children.Add(_stars);
        _starSpin.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(800)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    void HideStars()
    {
        if (_stars == null) return;
        _starSpin?.BeginAnimation(RotateTransform.AngleProperty, null); // stop the clock, not just hide it
        _root.Children.Remove(_stars);
        _stars = null;
        _starSpin = null;
    }

    void SetFrame(BitmapSource frame)
    {
        if (!ReferenceEquals(_img.Source, frame)) _img.Source = frame;
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// <summary>Moves the window so the wizard's feet are at (_x, _y), in one call.</summary>
    void Place()
    {
        // the shadow only shows while he stands on the dock (not carried, flying, hopping or floating)
        var shadow = _mode is Mode.Held or Mode.Fall or Mode.Hop or Mode.Float ? Visibility.Hidden : Visibility.Visible;
        if (_shadow.Visibility != shadow) _shadow.Visibility = shadow;
        if (_hwnd == IntPtr.Zero) { Left = _x - WinW / 2; Top = _y - WinH; return; }
        int px = (int)Math.Round((_x - WinW / 2) * _dpi), py = (int)Math.Round((_y - _lift - WinH) * _dpi);
        // moving costs a little CPU each time: skip it when nothing changed, and only re-assert "above the dock"
        // every few seconds rather than on every step
        bool restack = Now - _lastRestack > 3000;
        if (px == _placedX && py == _placedY && !restack) return;
        _placedX = px;
        _placedY = py;
        if (restack) _lastRestack = Now;
        SetWindowPos(_hwnd, restack ? new IntPtr(-1) /* HWND_TOPMOST */ : IntPtr.Zero, px, py, 0, 0,
            0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */ | (restack ? 0u : 0x0004u /* NOZORDER */));
    }

    int _placedX = int.MinValue, _placedY = int.MinValue;
    long _lastRestack;

    // ───────────────────────────── sparkles ─────────────────────────────

    static readonly Brush[] SparkleBrushes =
    {
        Frozen(0xFF, 0xD4, 0x3B), Frozen(0xFF, 0xF4, 0xB8), Frozen(0x8C, 0xE9, 0xFF), Frozen(0xD0, 0xBF, 0xFF),
    };

    static Brush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    /// <summary>A little burst of pixel sparkles from a point on the sprite (a handful of squares, gone in under a second).</summary>
    void Sparkle(double spriteX, double spriteY, int count = 7)
    {
        // sprite pixel coordinates, mirrored when facing left
        double tipX = ImgLeft + (_dir > 0 ? spriteX : SpriteW - spriteX) * Px, tipY = ImgTop + spriteY * Px;
        for (int i = 0; i < count; i++)
        {
            double size = i % 3 == 0 ? 4 : 3;
            var dot = new Rectangle { Width = size, Height = size, Fill = SparkleBrushes[i % SparkleBrushes.Length], IsHitTestVisible = false };
            var move = new TranslateTransform();
            dot.RenderTransform = move;
            Canvas.SetLeft(dot, tipX - size / 2);
            Canvas.SetTop(dot, tipY - size / 2);
            _root.Children.Add(dot);
            double angle = -Math.PI / 2 + (_rng.NextDouble() - 0.5) * 2.4, dist = 12 + _rng.NextDouble() * 16;
            var time = TimeSpan.FromMilliseconds(550 + _rng.Next(300));
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(Math.Cos(angle) * dist, time) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Math.Sin(angle) * dist, time) { EasingFunction = ease });
            var fade = new DoubleAnimation(1, 0, time) { BeginTime = TimeSpan.FromMilliseconds(150) };
            fade.Completed += (_, _) => _root.Children.Remove(dot);
            dot.BeginAnimation(OpacityProperty, fade);
        }
    }

    // ───────────────────────────── click, drag, throw ─────────────────────────────

    Point MouseDip()
    {
        Native.GetCursorPos(out var p);
        return new Point(p.X / _dpi, p.Y / _dpi);
    }

    void Pet_Down(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_s.OpensClaude && _clickTimer is { IsEnabled: true } && (MouseDip() - _lastClickAt).Length < 12)
        {
            // Claude: the second click of a double-click opens the Claude app (the first one's hop never started)
            _clickTimer.Stop();
            OpenClaude();
            return;
        }
        StopFrames();
        _grab = e.GetPosition(this);
        _downAt = MouseDip();
        _dragged = false;
        _trail.Clear();
        _img.CaptureMouse();
    }

    void Pet_Move(object s, MouseEventArgs e)
    {
        if (_img.IsMouseCaptured) DragTo(MouseDip());
    }

    /// <summary>Carrying him: the grabbed point follows the mouse (also used while he's dragged out of the cage).</summary>
    void DragTo(Point c)
    {
        if (!_dragged && (c - _downAt).Length < 4) return;
        if (!_dragged)
        {
            _dragged = true;
            _mode = Mode.Held;
            _z.Visibility = Visibility.Collapsed;
            SetFrame(_s.Held);
            SetBodyTop(ImgTop);
        }
        // the grabbed point follows the mouse
        FlapOwl(); // the owl hangs on, flapping
        _x = c.X - _grab.X + WinW / 2;
        _y = c.Y - _grab.Y + WinH;
        Place();
        _trail.Enqueue((c, Now));
        while (_trail.Count > 5) _trail.Dequeue();
        _cage?.SetGlow(_cage.Catches(c)); // the cage lights up: let go here to lock them in
    }

    void Pet_Up(object s, MouseButtonEventArgs e)
    {
        if (!_img.IsMouseCaptured) return;
        _img.ReleaseMouseCapture();
        e.Handled = true;
        DragRelease();
    }

    /// <summary>Mouse released: a click, a drop into the cage, or a throw.</summary>
    void DragRelease()
    {
        _cage?.SetGlow(false);
        if (_dragged && _cage != null && _cage.Catches(MouseDip())) { EnterCage(); return; }
        if (!_dragged)
        {
            if (_s.OpensClaude)
            {
                // Claude waits out the double-click time before hopping: if it hopped at once, it would jump out from
                // under the cursor and the second click would miss it (or land somewhere else entirely)
                _lastClickAt = MouseDip();
                if (_clickTimer == null)
                {
                    _clickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Clamp(GetDoubleClickTime(), 200, 900)) };
                    _clickTimer.Tick += (_, _) => { _clickTimer!.Stop(); Clicked(); };
                }
                _clickTimer.Stop();
                _clickTimer.Start();
                return;
            }
            Clicked();
            return;
        }
        // let go: it keeps the speed you threw it with, then falls
        _vx = _vy = 0;
        if (_trail.Count >= 2)
        {
            var (p0, t0) = _trail.Peek();
            var (p1, t1) = _trail.Last();
            double dt = Math.Max(16, t1 - t0) / 1000.0;
            _vx = Math.Clamp((p1.X - p0.X) / dt, -1600, 1600);
            _vy = Math.Clamp((p1.Y - p0.Y) / dt, -1600, 1600);
        }
        _mode = Mode.Fall;
        _dizzyNext = false;
        HideStars();
        SetFrame(_s.Fly);
        StartFrames();
    }

    /// <summary>A single click: wake up, or hop and do the trick.</summary>
    void Clicked()
    {
        if (_mode == Mode.Nap) { SetMode(Mode.Stand, 600); return; }
        if (_main.DockRectDip is { } d && _mode is not (Mode.Held or Mode.Fall or Mode.Hop))
            Hop(new Point(_x, d.Top), new Point(_x, d.Top), castAfter: true);
    }

    DispatcherTimer? _clickTimer; // Claude: a click waits this long for a second one
    Point _lastClickAt;
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();

    void Hop(Point from, Point to, bool castAfter)
    {
        _hopFrom = from;
        _hopTo = to;
        _castAfterHop = castAfter;
        _mode = Mode.Hop;
        _z.Visibility = Visibility.Collapsed;
        SetFrame(_s.Fly);
        StartFrames();
    }

    bool _castAfterHop, _dizzyNext;

    // ───────────────────────────── the cage ─────────────────────────────

    Cage? _cage;
    bool _caged, _cageAfterHop;
    long _cageImmuneUntil; // just let out: don't fall straight back in

    /// <summary>Locked in: his own window hides and the cage shows (and animates) him behind its bars.</summary>
    void EnterCage()
    {
        StopFrames();
        StopFlight();
        _owlTimer?.Stop();
        HideStars();
        _vx = _vy = _lift = 0;
        _mode = Mode.Stand;
        _caged = true;
        Hide();
        _cage?.SetGlow(false);
        _cage?.SetOccupied(this, slam: true);
        SaveCaged(true);
        _timer.Interval = TimeSpan.FromSeconds(1);
    }

    /// <summary>Which pet was left in the cage (older versions only knew the wizard: <c>PetCaged</c>).</summary>
    string CagedId => _main.Cfg.PetCagedWho is { Length: > 0 } who ? who : _main.Cfg.PetCaged ? Wizard.Id : "";
    bool SavedCaged => CagedId == _s.Id;

    void SaveCaged(bool caged)
    {
        if (!caged && !SavedCaged) return;
        string who = caged ? _s.Id : "";
        if (_main.Cfg.PetCagedWho == who && !_main.Cfg.PetCaged) return;
        _main.Cfg.PetCagedWho = who;
        _main.Cfg.PetCaged = false;
        _main.SaveConfig();
    }

    /// <summary>Back in his own window, at <paramref name="feet"/> (screen DIPs).</summary>
    void ComeOut(Point feet)
    {
        _caged = false;
        SaveCaged(false);
        if (_cage?.Who == this) _cage.SetOccupied(null);
        _cageImmuneUntil = Now + 700;
        _x = feet.X;
        _y = feet.Y;
        _z.Visibility = Visibility.Collapsed;
        _owl.Visibility = OwlOn ? Visibility.Visible : Visibility.Collapsed;
        _placedX = int.MinValue;
        _lastRestack = 0; // back on top of everything, the cage included
        Show();
    }

    /// <summary>Let out (double-click or the cage's menu): he jumps out of the door and back onto the dock.</summary>
    internal void LetOut()
    {
        if (!_caged || _cage == null) return;
        ComeOut(_cage.FloorPoint);
        _dir = 1;
        _face.ScaleX = 1;
        _vx = 420 + _rng.NextDouble() * 160;
        _vy = -950;
        _mode = Mode.Fall;
        _dizzyNext = false;
        SetFrame(_s.Fly);
        Place();
        StartFrames();
        _timer.Interval = TimeSpan.FromMilliseconds(400);
    }

    /// <summary>Dragged out of the cage: he's in your hand, exactly as if you'd picked him up off the dock.</summary>
    internal void BeginDragFromCage(Point cursor)
    {
        if (!_caged) return;
        _grab = new Point(WinW / 2, ImgTop + _s.GrabRow * Px); // held by the collar (Claude: by the top of its head)
        _downAt = cursor;
        _dragged = true;
        _trail.Clear();
        _mode = Mode.Held;
        SetFrame(_s.Held);
        SetBodyTop(ImgTop);
        ComeOut(new Point(cursor.X - _grab.X + WinW / 2, cursor.Y - _grab.Y + WinH));
        Place();
        _timer.Interval = TimeSpan.FromMilliseconds(400);
    }

    internal void DragFromCage(Point cursor) => DragTo(cursor);
    internal void EndDragFromCage() => DragRelease();
    internal Point CursorDip() => MouseDip();
    internal double Dpi => _dpi;
    internal bool OwlOn => _s.HasOwl && _main.Cfg.PetOwl;
    internal Skin Look => _s;
    internal void HideAllPets() => _main.HidePets();
    internal void PutCageAway() => _main.SetCageOn(false);

    void StartFrames()
    {
        StopFrames();
        _clock.Restart();
        _lastFrameMs = 0;
        CompositionTarget.Rendering += OnFrame;
        _framesOn = true;
    }

    bool _framesOn;

    void StopFrames()
    {
        if (!_framesOn) return;
        CompositionTarget.Rendering -= OnFrame;
        _framesOn = false;
    }

    /// <summary>60 fps, but only while it's flying through the air (a second or two at most).</summary>
    void OnFrame(object? s, EventArgs e)
    {
        double ms = _clock.Elapsed.TotalMilliseconds, dt = Math.Min(0.05, (ms - _lastFrameMs) / 1000.0);
        _lastFrameMs = ms;
        var dockRect = _main.DockRectDip;
        var work = SystemParameters.WorkArea;
        double screenW = SystemParameters.PrimaryScreenWidth;

        FlapOwl();
        if (_mode == Mode.Hop)
        {
            // a longer hop (into the cage, back onto the dock) takes a bit longer and arcs higher
            double span = Math.Abs(_hopTo.X - _hopFrom.X);
            double hopMs = Math.Min(900, 420 + span * 0.6), height = Math.Max(34, span * 0.3);
            double t = Math.Min(1, ms / hopMs);
            _x = _hopFrom.X + (_hopTo.X - _hopFrom.X) * t;
            _y = _hopFrom.Y + (_hopTo.Y - _hopFrom.Y) * t - Math.Sin(t * Math.PI) * height;
            Place();
            if (t >= 1)
            {
                if (_cageAfterHop && _cage?.Who == null) { _cageAfterHop = false; EnterCage(); }
                else { _cageAfterHop = false; Land(castAfter: _castAfterHop); } // (if someone else got into the cage first, just land)
            }
            return;
        }

        // falling: gravity, a little air drag, bounce off the screen sides
        _vy += 2600 * dt;
        _vx *= 1 - 0.8 * dt;
        _x += _vx * dt;
        _y += _vy * dt;
        if (_x < 20) { _x = 20; _vx = Math.Abs(_vx) * 0.6; _dizzyNext |= Math.Abs(_vx) > 300; }
        if (_x > screenW - 20) { _x = screenW - 20; _vx = -Math.Abs(_vx) * 0.6; _dizzyNext |= Math.Abs(_vx) > 300; }
        if (_y < 40) { _y = 40; _vy = Math.Abs(_vy) * 0.3; }
        _dir = _vx >= 0 ? 1 : -1;
        _face.ScaleX = _dir;

        if (dockRect is not { } d) { StopFrames(); SetMode(Mode.Stand); return; }
        // thrown into the cage: caught
        if (_vy > 0 && Now > _cageImmuneUntil && _cage != null && _cage.Catches(new Point(_x, _y - 28))) { EnterCage(); return; }
        bool overDock = _x >= d.Left + 18 && _x <= d.Right - 18;
        double ground = overDock ? d.Top : Math.Max(work.Bottom, d.Top);
        if (_vy > 0 && _y >= ground)
        {
            _dizzyNext |= _vy > 1500; // a long fall or a hard throw: he lands seeing stars
            _y = ground;
            Place();
            if (overDock) Land(castAfter: false);
            else Hop(new Point(_x, _y), new Point(Math.Clamp(_x, d.Left + 30, d.Right - 30), d.Top), castAfter: false); // hop back up onto the dock
            return;
        }
        Place();
    }

    void Land(bool castAfter)
    {
        StopFrames();
        _vx = _vy = 0;
        if (_main.DockRectDip is { } d) _y = d.Top;
        Place();
        SetFrame(_s.Stand);
        // a quick squash on landing
        var squashY = new DoubleAnimation(0.82, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 } };
        var squashX = new DoubleAnimation(1.12, 1, TimeSpan.FromMilliseconds(220));
        _squash.BeginAnimation(ScaleTransform.ScaleYProperty, squashY);
        _squash.BeginAnimation(ScaleTransform.ScaleXProperty, squashX);
        bool dizzy = _dizzyNext;
        _dizzyNext = false;
        if (dizzy) SetMode(Mode.Dizzy);
        else if (castAfter) SetMode(Mode.Cast);
        else SetMode(Mode.Stand, 900);
    }

    // ───────────────────────────── menu ─────────────────────────────

    void ShowMenu()
    {
        var m = new ContextMenu { PlacementTarget = _img, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        void Add(string text, Action act)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, _) => act();
            m.Items.Add(mi);
        }
        if (_s.OpensClaude) { Add("Open Claude", OpenClaude); m.Items.Add(new Separator()); }
        Add(_s.Trick, () => SetMode(Mode.Cast));
        Add("Wave hello", () => { FaceCursor(); SetMode(Mode.Wave); });
        Add("Dance", () => SetMode(Mode.Dance));
        if (_s.CanFloat) Add("Float", () => SetMode(Mode.Float));
        Add("Spin", () => SetMode(Mode.Spin));
        Add("Read a book", () => SetMode(Mode.Read));
        Add(_mode == Mode.Nap ? "Wake up" : "Take a nap", () => SetMode(_mode == Mode.Nap ? Mode.Stand : Mode.Yawn));
        Add("Walk the other way", () => { _dir = -_dir; SetMode(Mode.Walk); });
        if (_cage is { Who: null } cage)
            Add($"Put {_s.Them} in the cage", () => { _cageAfterHop = true; Hop(new Point(_x, _y), cage.FloorPoint, castAfter: false); });
        if (Sibling is { _caged: false, _hidden: false }) Add("Go and find " + (_s.Them == "her" ? "her brother" : "his sister"), () => SeekSibling(force: true));
        if (_s.HasOwl)
        {
            if (_main.Cfg.PetOwl && !_owlFlying) Add("Let the owl fly around", StartFlight);
            if (_owlFlying) Add("Call the owl home", CallOwlHome);
            Add(_main.Cfg.PetOwl ? "Send the owl away" : "Call the owl back", () => SetOwlHere(!_main.Cfg.PetOwl));
        }
        m.Items.Add(new Separator());
        Add(_s.HasOwl ? "Hide the wizard" : $"Hide {_s.Them}", () => _main.SetPetOn(_s.Id, false));
        Action close = () => m.IsOpen = false;
        m.Closed += (_, _) => OutsideClick.Stop(close);
        m.IsOpen = true;
        OutsideClick.Watch(close);
    }
}
