using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NovaBar;

/// <summary>
/// The wizard's two friends, a sister and brother who walk the dock together (original characters, drawn at the
/// wizard's detail: 40×56 art pixels). They share his walk, carry, throw, nap and cage, with their own looks and
/// tricks. Each has its own palette, so the same letters mean their own colours; the face sits exactly where the
/// wizard's does, so his eye and mouth poses fit them too and they look out between the cage's bars the same way.
/// Everything here is built on first use (not in static initialisers), so it never depends on the order in which
/// this partial class's files are initialised.
/// </summary>
internal sealed partial class DockPet
{
    /// <summary>One pet's look: its frames, its trick and how the menus name it.</summary>
    internal sealed class Skin
    {
        public string Id = "", Name = "", Them = "", Trick = "";
        public BitmapSource Stand = null!, Step = null!, LiftL = null!, LiftR = null!, Blink = null!, Cast = null!,
            Held = null!, Fly = null!, Nap = null!, Wave1 = null!, Wave2 = null!, Happy = null!, HappyStep = null!,
            Cheer = null!, Read = null!, ReadTurn = null!, Yawn = null!, Dizzy = null!;
        public Point TrickSpark = new(double.NaN, double.NaN); // where the trick's sparkles burst from (cells)
        public bool HasOwl, CanFloat;
        public bool OpensClaude;                               // Claude: a double-click opens the Claude app
        public double StarsTop = 9;                            // the dizzy stars' ring, in cells from the top
        public double GrabRow = 9;                             // held here when dragged out of the cage (cells from the top)

        public BitmapSource[] All => new[] { Stand, Step, LiftL, LiftR, Blink, Cast, Held, Fly, Nap, Wave1, Wave2, Happy,
            HappyStep, Cheer, Read, ReadTurn, Yawn, Dizzy };
    }

    static Skin? s_wizard, s_girl, s_boy;

    internal static Skin Wizard => s_wizard ??= new Skin
    {
        Id = "wizard", Name = "wizard", Them = "him", Trick = "Cast a spell", HasOwl = true, CanFloat = true,
        TrickSpark = new Point(19.5, 14.5), StarsTop = 9,
        Stand = FStand, Step = FStep, LiftL = FLiftL, LiftR = FLiftR, Blink = FBlink, Cast = FCast, Held = FHeld, Fly = FFly,
        Nap = FNap, Wave1 = FWave1, Wave2 = FWave2, Happy = FHappy, HappyStep = FHappyStep, Cheer = FCheer, Read = FRead,
        ReadTurn = FReadTurn, Yawn = FYawn, Dizzy = FDizzy,
    };

    internal static Skin Girl => s_girl ??= BuildKid(GirlPalette, GirlBody, GirlLegs, "girl", "her", "Throw confetti", girl: true);
    internal static Skin Boy => s_boy ??= BuildKid(BoyPalette, BoyBody, BoyLegs, "boy", "him", "Look through the spyglass", girl: false);

    /// <summary>Dev aid (sprite sheets): every frame of a pet, in <see cref="Skin.All"/> order.</summary>
    internal static BitmapSource[] DebugFrames(string id) => (id switch { "girl" => Girl, "boy" => Boy, "claude" => Claude, _ => Wizard }).All;

    static string Row(params (int x, string t)[] segs)
    {
        var r = new string('.', 40).ToCharArray();
        foreach (var (x, t) in segs)
            for (int j = 0; j < t.Length; j++)
                if (t[j] != ' ') r[x + j] = t[j];
        return new string(r);
    }

    static Dictionary<char, Color> Pal(params (char c, uint rgb)[] colors)
    {
        var d = new Dictionary<char, Color>();
        foreach (var (c, rgb) in colors) d[c] = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return d;
    }

    const string Blank = "........................................";

    // ── the sister ── copper-auburn hair in a high bouncy ponytail with a yellow scrunchie and headband, big green
    // eyes, a chunky mustard knit sweater with a little ringed-planet emblem, a teal pleated skirt, white socks and
    // red sneakers.
    static readonly Dictionary<char, Color> GirlPalette = Pal(
        ('K', 0x1E1A2E), ('E', 0x1E1A2E),
        ('A', 0xF39A5A), ('H', 0xD0642E), ('h', 0xA0471F), ('d', 0x6C2C14),               // hair
        ('Y', 0xFFDB45), ('y', 0xFFF5B5), ('v', 0xD29A12),                                // headband, scrunchie
        ('S', 0xFFDBBC), ('s', 0xF0B492), ('c', 0xD49274), ('C', 0xFF9CAE),               // skin, cheeks
        ('I', 0x4CC38A), ('i', 0x23845A), ('t', 0xB8F5CF), ('w', 0xFFFFFF),               // green eyes
        ('M', 0xC2546A), ('m', 0x7E2A40),                                                 // mouth
        ('P', 0xF2C25A), ('R', 0xDDA034), ('r', 0xB37A1C), ('D', 0x7E5310), ('G', 0xC98C2A), // mustard sweater, cuffs
        ('O', 0xA98CFF), ('o', 0x7352DE), ('Z', 0xFFF3D6), ('z', 0xE8C98E),               // planet emblem; book cover
        ('N', 0x2FB5A2), ('n', 0x1D8273), ('x', 0x57D6C2),                                // teal skirt; book spine
        ('U', 0xF7F5EF), ('u', 0xD2CEC4),                                                 // socks; book pages
        ('F', 0xE2443B), ('f', 0xFF8576), ('j', 0xA3291F), ('W', 0xF4F1EA));              // red sneakers, white soles

    static readonly string[] GirlBody =
    {
        Blank, Blank, Blank, Blank, Blank,
        ".....KKKK...............................", //  5 ponytail
        "...KKAAAHKK.............................",
        "..KAAHHHHhhK............................",
        ".KAHHHHHhhhhK...........................",
        ".KAHHhKKKhhhdK..........................",
        "KAHHhK...KyYvK..........................", // 10 scrunchie
        "KAHHK...KYyYYvKKKKKKKKKKKK..............",
        "KAHhK...KvYYvKAAAAHHHHHHHHKKK...........",
        "KHHhK..KKKvvKAAAHHHHHHHHHHHhhKK.........",
        "KHHhK.KAAKKAAAHHHHHHHHHHHHHHhhhKK.......",
        "KHHhKKAAAAAHHHHHHHHHHHHHHHHHHhhhhK......", // 15
        "KHhhKYYYyyYYYYYYYYYYYYYYYYYYYYYYvvK.....", // 16 headband
        "KHhhKvYYYYYYYYYYYYYYYYYYYYYYYYYvvvK.....",
        "KHhdKHvvHHHHHHHHHHHHHHHHHHHHHHhvhhK.....",
        "KHhdKHHHHAAAAAHHHHHHHHHHHHHHHHhhhhK.....",
        "KhhdKHHAAHHHHHHHHHHHHHHHHHHHHhhhhhK.....", // 20
        "KhhdKHAHHHHHHHHHHHHHHHHHHHHHhhhhhhK.....",
        "KhhdKHHHHHHHHHHHHHHHHHHHHHhhhsShhhK.....", // 22 side-swept fringe
        "KhhdKHHHHHHHHHHHHHHHHHHHhhhsSSSShhK.....",
        "KhdKKHHHHHHHHHHHHHhhhhhhsSSSSSSShhK.....",
        "KhdKKHHHHHHhhhhhhsSSSSSSSSSSSSSShhK.....", // 25
        "KhdKKHHHhhSEEEESSSSSSSSSSEEEESSSshK.....", // 26 eyes
        "KhdKKHHhSEEEEEEESSSSSSSSEEEEEEESshK.....",
        ".KdKKHHSSSEwwiiESSSSSSSSEwwiiESSshK.....",
        ".KdKKHHSSSEwiIIESSSSSSSSEwiIIESsshK.....",
        ".KdKKHhSSSEIItIESSSSSSSSEIItIESSshK.....", // 30
        "..KKKHhSSSSIIIISSSSSSSSSSIIIISSShhK.....",
        "....KHhSSCCCCSSSSSSSSsSSSCCCCSSShhK.....", // 32 cheeks, nose
        "....KHhhSSCCSSSSSSSMMMMSSSCCSSSshhK.....", // 33 smile
        "....KHhhSSSSSSSSSSSSSmmSSSSSSSSshdK.....",
        "....KhhdKSSSSSSSSSSSSSSSSSSSSSsKhdK.....", // 35
        ".....KdK.KKsSSSSSSSSSSSSSSSSssKKKK......",
        "......K....KKKccccccccccccccKK..........",
        Row((12, "KKPRRrRRrRRrRRrRKK")),            // 38 rolled collar
        Row((10, "KKPPRRRRRRRRRRRRrrKK")),          //    shoulders
        Row((10, "KPPRRRRRRRRRRRRRRrrK")),          // 40
        Row((10, "KPRRRRRRRRRRRRRRRrrK"), (15, "   OOO   ")),   // the planet: violet with a cream ring
        Row((10, "KPRRRRRRRRRRRRRRRrrK"), (15, "  OOOOo  ")),
        Row((10, "KPRRRRRRRRRRRRRRRrrK"), (15, "ZZZZZZZZz")),
        Row((10, "KPRRRRRRRRRRRRRRRrrK"), (15, "  Ooooo  ")),
        Row((10, "KPRRRRRRRRRRRRRRRrrK"), (15, "   ooo   ")),   // 45
        Row((10, "KrRrRrRrRrRrRrRrRrrK")),          //    ribbed hem
        Row((9, "KxNNnNNnNNnNNnNNnNNnnK")),         // 47 pleated skirt
        Row((8, "KxNNNnNNNnNNNnNNNnNNnnnK")),
        Row((8, "KKKKKKKSsKKKKKKKSsKKKKKK")),
        Row((14, "KSsK"), (22, "KSsK")),           // 50 legs
        Row((14, "KUuK"), (22, "KUuK")),           //    socks
        Row((13, "KUUuK"), (21, "KUUuK")),
        Row((13, "KfFFFFK"), (21, "KfFFFFK")),     // 53 sneakers
        Row((13, "KFjFFjFK"), (21, "KFjFFjFK")),
        Row((13, "KWWWWWWK"), (21, "KWWWWWWK")),
    };

    // her feet: standing, apart (walking), each foot lifted in turn, and dangling (picked up)
    static readonly (int, string)[][] GirlLegs =
    {
        new[] { (49, Row((8, "KKKKKKKSsKKKKKKKSsKKKKKK"))), (50, Row((13, "KSsK"), (23, "KSsK"))), (51, Row((12, "KUuK"), (24, "KUuK"))),
            (52, Row((11, "KUUuK"), (24, "KUUuK"))), (53, Row((10, "KfFFFFK"), (24, "KfFFFFK"))),
            (54, Row((10, "KFjFFjFK"), (24, "KFjFFjFK"))), (55, Row((10, "KWWWWWWK"), (24, "KWWWWWWK"))) },
        new[] { (51, Row((13, "KUUuK"), (22, "KUuK"))), (52, Row((12, "KfFFFFK"), (21, "KUUuK"))),
            (53, Row((12, "KFjFFjFK"), (21, "KfFFFFK"))), (54, Row((12, "KWWWWWWK"), (21, "KFjFFjFK"))), (55, Row((21, "KWWWWWWK"))) },
        new[] { (51, Row((14, "KUuK"), (21, "KUUuK"))), (52, Row((13, "KUUuK"), (21, "KfFFFFK"))),
            (53, Row((13, "KfFFFFK"), (21, "KFjFFjFK"))), (54, Row((13, "KFjFFjFK"), (21, "KWWWWWWK"))), (55, Row((13, "KWWWWWWK"))) },
        new[] { (52, Row((14, "KUuK"), (22, "KUuK"))), (53, Row((14, "KfFK"), (22, "KfFK"))), (54, Row((14, "KFjK"), (22, "KFjK"))),
            (55, Row((14, "KWWK"), (22, "KWWK"))) },
    };

    // ── the brother ── messy black hair under a green cap (brim to the side) with a gold compass badge, warm brown
    // eyes, freckles, an orange zip-up vest over a grey long-sleeve tee, khaki cargo shorts and blue high-tops.
    static readonly Dictionary<char, Color> BoyPalette = Pal(
        ('K', 0x1E1A2E), ('E', 0x1E1A2E),
        ('B', 0x2A2633), ('b', 0x46405C), ('Q', 0x6C6790),                                // black hair
        ('A', 0x9BE27E), ('H', 0x4DB052), ('h', 0x2E8A37), ('d', 0x1C5E24),               // green cap
        ('G', 0xFCC419), ('g', 0xC98C0C), ('U', 0xF7F5EF), ('u', 0xD2CEC4), ('n', 0xE2453C), // badge, spyglass; laces; book pages
        ('S', 0xFFDBBC), ('s', 0xF0B492), ('c', 0xD49274), ('C', 0xF7A48E), ('k', 0xC9805E), // skin, cheeks, freckles
        ('I', 0xC3843F), ('i', 0x7A4A1E), ('t', 0xF2CB8C), ('w', 0xFFFFFF),               // brown eyes
        ('M', 0xC2546A), ('m', 0x7E2A40),                                                 // mouth
        ('P', 0xE4E7EE), ('R', 0xBCC1CC), ('r', 0x8F95A4), ('D', 0x6A7080),               // grey tee (his sleeves)
        ('V', 0xFFB866), ('X', 0xF2821F), ('x', 0xC45C0E), ('z', 0x8A3E06),               // orange vest
        ('N', 0xC2A673), ('j', 0x8E7448), ('J', 0x6E5734), ('O', 0x24478F),               // khaki shorts; book cover
        ('F', 0x3A6FD8), ('f', 0x86AAF4), ('W', 0xF4F1EA));                               // blue high-tops, white toes and soles

    static readonly string[] BoyBody =
    {
        Blank, Blank, Blank, Blank, Blank, Blank, Blank, Blank,
        Row((17, "KKKK")),                                   //  8 the cap's button
        Row((16, "KGggK")),
        Row((14, "KKKKKKKKKKKK")),                           // 10 cap crown
        Row((11, "KKKAAAHHHhHHHHHKKK")),
        Row((9, "KKAAAHHHHHhHHHHHHhhKK")),
        Row((8, "KAAHHHHHHHHhHHHHHHhhhK")),
        Row((7, "KAAHHHHKKKKKKKHHHHHhhhK")),                 // 14 the compass badge
        Row((6, "KAHHHHHKGGGGGGGKHHHHhhhK")),
        Row((6, "KAHHHHKGUUnUUUgKHHHHhhhdK")),
        Row((5, "KAHHHHHKGUUnUUUgKHHHHHhhhdK")),
        Row((5, "KAHHHHHKGUUUUUgKHHHHHhhhhdKKKKK")),         // 18
        Row((4, "KHHHHHHHKgggggKHHHHHHhhhhdhhhhhhhK")),      //    the brim, reaching out in front
        Row((3, "KBKddddddddddddddddddddddddAAAHHHHhK")),    // 20 the cap's band
        Row((3, "KBBKKKKKKKKKKKKKKKKKKKKKKhhhhhhhhhhK")),
        Row((3, "KBbBBBbBBQBBbBBBBbBBBBBBBBKKKKKKKKK")),     // 22 messy fringe under the cap
        Row((3, "KBBbBBsBBBBsBBBsBBBBsBBBsBBBbBK")),
        Row((3, "KBBBBsSBBBsSSBBsSSBBBsSSBsSSBBBK")),
        Row((4, "KBBBSSSBBSSSSSSSSSBSSSSSSSSSBBK")),         // 25
        "....KBBBSSSEEEESSSSSSSSSSEEEESSSsBBK....",          // 26 eyes
        "....KBBSSEEEEEEESSSSSSSSEEEEEEESSsBK....",
        "....KBBSSSEwwiiESSSSSSSSEwwiiESSssBK....",
        "....KBSSSSEwiIIESSSSSSSSEwiIIESsssBK....",
        "....KBSSSSEIItIESSSSSSSSEIItIESSssK.....",          // 30
        "....KSSSSSSIIIISSSSSSSSSSIIIISSSssK.....",
        "....KSSSSCkCkCSSSSSSSsSSSCkCkCSSssK.....",          // 32 freckles, nose
        ".....KSSSSCCSSSSSSSMMMMSSSCCSSSSsK......",          // 33 grin
        ".....KSSSSSSSSSSSSSSmmSSSSSSSSSssK......",
        "......KSSSSSSSSSSSSSSSSSSSSSSSssK.......",          // 35
        ".......KKsSSSSSSSSSSSSSSSSSSssKK........",
        ".........KKKKccccccccccccccKKKK.........",
        Row((12, "KKXXKRRRRRRKXXKK")),                       // 38 vest collar over the tee's neck
        Row((10, "KKVXXXgRRRRRRgXXxxKK")),                   //    shoulders
        Row((10, "KVXXXXgPRRRRrgXXXxxK")),                   // 40
        Row((10, "KVXXXXgRRRRRrgXXXxxK")),
        Row((10, "KVXXXXgRRRRRrgXXXxxK")),
        Row((10, "KVxxxXgRRRRRrgXxxxxK")),                   //    pocket flaps
        Row((10, "KVXXXXgRRRRRrgXXXxxK")),
        Row((10, "KVXXXXgRRRRRrgXXXxxK")),                   // 45
        Row((10, "KzzzzzgrrrrrrgzzzzzK")),                   //    vest hem
        Row((10, "KJJJJJJJJJJJJJJJJJJK")),                   // 47 waistband
        Row((10, "KNNNNKNNNNNNNNKNNNjK")),                   //    cargo pockets
        Row((10, "KNNNNNNNKKKKNNNNNjjK")),
        Row((10, "KKKKKSsKKKKKKSsKKKKK")),                   // 50 legs
        Row((14, "KSsK"), (22, "KSsK")),
        Row((13, "KFUFFK"), (21, "KFUFFK")),                 // 52 high-tops, laces
        Row((13, "KfFUFFK"), (21, "KfFUFFK")),
        Row((13, "KFFFFWWK"), (21, "KFFFFWWK")),
        Row((13, "KWWWWWWK"), (21, "KWWWWWWK")),
    };

    static readonly (int, string)[][] BoyLegs =
    {
        new[] { (50, Row((10, "KKKKKSsKKKKKKSsKKKKK"))), (51, Row((13, "KSsK"), (23, "KSsK"))), (52, Row((11, "KFUFFK"), (24, "KFUFFK"))),
            (53, Row((11, "KfFUFFK"), (24, "KfFUFFK"))), (54, Row((11, "KFFFFWWK"), (24, "KFFFFWWK"))), (55, Row((11, "KWWWWWWK"), (24, "KWWWWWWK"))) },
        new[] { (51, Row((13, "KFUFFK"), (22, "KSsK"))), (52, Row((13, "KfFUFFK"), (21, "KFUFFK"))),
            (53, Row((13, "KFFFFWWK"), (21, "KfFUFFK"))), (54, Row((13, "KWWWWWWK"), (21, "KFFFFWWK"))), (55, Row((21, "KWWWWWWK"))) },
        new[] { (51, Row((14, "KSsK"), (21, "KFUFFK"))), (52, Row((13, "KFUFFK"), (21, "KfFUFFK"))),
            (53, Row((13, "KfFUFFK"), (21, "KFFFFWWK"))), (54, Row((13, "KFFFFWWK"), (21, "KWWWWWWK"))), (55, Row((13, "KWWWWWWK"))) },
        new[] { (52, Row((14, "KFUK"), (22, "KFUK"))), (53, Row((14, "KfFK"), (22, "KfFK"))), (54, Row((13, "KFFWK"), (21, "KFFWK"))),
            (55, Row((14, "KWK"), (22, "KWK"))) },
    };

    // ── poses shared by both (P/R/r are each kid's sleeves, S/s their hands) ──
    static string[] KidLeftArm(string[] r) => Patch(r, 6, 38, " KK", "KPRK", "KPRK", "KPRK", "KPRK", "KPRK", "KPrK", "KPrK", "KrrK", "KSSK", " KK ");
    static string[] KidRightArm(string[] r) => Patch(r, 30, 38, " KK ", "KRrK", "KRrK", "KRrK", "KRrK", "KRrK", "KRrK", "KrrK", "KrDK", "KSsK", " KK ");
    // both arms up beside the head (picked up, cheering)
    static string[] KidArmsUp(string[] r) => Patch(Patch(r, 0, 31,
            " KKK      ", "KSSSK     ", "KSSsK     ", " KPRK     ", "  KPRK    ", "  KPRK    ", "   KPRK   ", "    KPRK  ", "     KPRK ", "      KPRK"),
        30, 31,
            "      KKK ", "     KSSSK", "     KsssK", "     KRrK ", "    KRrK  ", "    KRrK  ", "   KRrK   ", "  KRrK    ", " KRrK     ", "KRrK      ");
    // waving with the front hand: tilted out, then straight up
    static string[] KidWaveOut(string[] r) => Patch(r, 29, 29,
        "        KK ", "       KSSK", "       KSsK", "      KRrK ", "      KRrK ", "     KRrK  ", "    KRrK   ", "   KRrK    ", "  KRrK     ", " KRrK      ");
    static string[] KidWaveUp(string[] r) => Patch(r, 29, 23,
        "       KKK ", "      KSSSK", "      KSSsK", "      KRrK ", "      KRrK ", "      KRrK ", "      KRrK ", "      KRrK ",
        "      KRrK ", "      KRrK ", "      KRrK ", "      KRrK ", "     KRrK  ", "    KRrK   ", "   KRrK    ", "  KRrK     ", " KRrK      ");
    // reading a little book held at the chest with both hands; upper arms at the sides
    static string[] KidReading(string[] r) => Patch(Patch(Patch(r, 6, 38, " KK", "KPRK", "KPRK", "KPRK", "KPrK", "KPrK", " KK"),
            30, 38, " KK ", "KRrK", "KRrK", "KRrK", "KrrK", "KrrK", " KK "),
        10, 40,
            "  KKKKKKK  KKKKKKK  ",
            " KUUUUUUUKKUUUUUUuK ",
            " KUuuuuUUKKUuuuuUuK ",
            "SKUUUUUUUKKUUUUUUuKS",
            "sKUuuuuUUKKUuuUUUuKs",
            " KOOOOOOONNOOOOOOOK ",
            "  KKKKKKKKKKKKKKKK  ");

    static BitmapSource[] Frames(Dictionary<char, Color> pal, params string[][] frames) => Array.ConvertAll(frames, f => Draw(f, pal));

    static Skin BuildKid(Dictionary<char, Color> pal, string[] body, (int, string)[][] legs, string id, string them, string trick, bool girl)
    {
        var stand = KidRightArm(KidLeftArm(body));
        var happy = Eyes(stand, JoyEyes);
        var armsUp = KidArmsUp(body);
        var read = Eyes(KidReading(body), DownEyes);
        var readTurn = Patch(read, 19, 37, "    KK ", "   KUuK", "  KUUuK", " KUUuK ", "KKUuK  ");
        string[] cast;
        Point spark;
        if (girl)
        {
            // confetti: the front hand flung up high, eyes squeezed happy; the sparkles burst from her hand
            cast = Eyes(KidWaveUp(KidLeftArm(body)), JoyEyes);
            spark = new Point(18.5, 12);
        }
        else
        {
            // a brass spyglass up to his right eye, the left one shut tight, a glint at the far end
            cast = Patch(Patch(KidLeftArm(body), 10, 26, ShutEyes), 24, 24,
                "             KK ",
                "  KKKKKKKKKKKgGK",
                " KGGGGGKGGGGGGGK",
                "KGgGGGgKgGGGGGgK",
                "KgggggKKgggggggK",
                " KKKKKSSKKKKKKgK",
                "      KSSsK  KK ",
                "      KSssK     ",
                "      KRrK      ",
                "     KRrK       ",
                "     KRrK       ",
                "    KRrK        ",
                "   KRrK         ",
                "  KRrK          ",
                " KRrK           ",
                " KRK            ");
            spark = new Point(19.5, 13);
        }
        var f = Frames(pal,
            stand, With(stand, legs[0]), With(stand, legs[1]), With(stand, legs[2]), Eyes(stand, ShutEyes), cast,
            With(armsUp, legs[3]), With(armsUp, legs[0]), Patch(Eyes(stand, ShutEyes), 19, 33, "SMMS", "SSSS"),
            KidWaveOut(KidLeftArm(body)), KidWaveUp(KidLeftArm(body)), happy, With(happy, legs[0]), Eyes(armsUp, JoyEyes),
            read, readTurn, Patch(Eyes(stand, ShutEyes), 19, 32, "SMMS", "MmmM", "MmmM", "SMMS"),
            Patch(Eyes(stand, SpinEyes), 19, 33, "SMSM", "SSSS"));
        return new Skin
        {
            Id = id, Name = id, Them = them, Trick = trick, TrickSpark = spark, StarsTop = girl ? 7 : 6,
            Stand = f[0], Step = f[1], LiftL = f[2], LiftR = f[3], Blink = f[4], Cast = f[5], Held = f[6], Fly = f[7], Nap = f[8],
            Wave1 = f[9], Wave2 = f[10], Happy = f[11], HappyStep = f[12], Cheer = f[13], Read = f[14], ReadTurn = f[15],
            Yawn = f[16], Dizzy = f[17],
        };
    }
}
