namespace FlickPanel.Core;

public enum OutputKind
{
    /// <summary>ローマ字のキー入力として送る（IME がかなに組み立てる）</summary>
    Romaji,
    /// <summary>KEYEVENTF_UNICODE で文字そのものを送る（記号）</summary>
    Unicode,
}

/// <summary>1 方向ぶんの出力。Label は表示とログ用、Data は送る中身。</summary>
public sealed record KanaOutput(string Label, OutputKind Kind, string Data, bool IsKana);

/// <summary>
/// 1 つの文字キー。方向に文字がない場合は null（例：英字の ABC キーは右・下が空き）。
/// Caption があればキーにはそれを表示する（例：「ABC」）。
/// </summary>
public sealed record KanaKey(string Id, KanaOutput Center, KanaOutput? Left, KanaOutput? Up, KanaOutput? Right, KanaOutput? Down,
    string? Caption = null)
{
    public KanaOutput? Get(FlickDirection d) => d switch
    {
        FlickDirection.Left => Left,
        FlickDirection.Up => Up,
        FlickDirection.Right => Right,
        FlickDirection.Down => Down,
        _ => Center,
    };

    public bool Has(FlickDirection d) => Get(d) != null;
}

/// <summary>かな → ローマ字（Microsoft IME のローマ字入力で組み立てられる綴り）</summary>
public static class Romaji
{
    static readonly Dictionary<string, string> Map = Build();

    static Dictionary<string, string> Build()
    {
        var m = new Dictionary<string, string>();
        void Row(string kana, string romaji)
        {
            var r = romaji.Split(' ');
            for (int i = 0; i < kana.Length; i++) m[kana[i].ToString()] = r[i];
        }
        Row("あいうえお", "a i u e o");
        Row("かきくけこ", "ka ki ku ke ko");
        Row("さしすせそ", "sa si su se so");
        Row("たちつてと", "ta ti tu te to");
        Row("なにぬねの", "na ni nu ne no");
        Row("はひふへほ", "ha hi hu he ho");
        Row("まみむめも", "ma mi mu me mo");
        Row("やゆよ", "ya yu yo");
        Row("らりるれろ", "ra ri ru re ro");
        Row("わをん", "wa wo nn");
        Row("がぎぐげご", "ga gi gu ge go");
        Row("ざじずぜぞ", "za zi zu ze zo");
        Row("だぢづでど", "da di du de do");
        Row("ばびぶべぼ", "ba bi bu be bo");
        Row("ぱぴぷぺぽ", "pa pi pu pe po");
        Row("ぁぃぅぇぉ", "xa xi xu xe xo");
        Row("ゃゅょ", "xya xyu xyo");
        Row("っゎゔ", "xtu xwa vu");
        m["ー"] = "-";
        return m;
    }

    public static string Of(string kana) =>
        Map.TryGetValue(kana, out var r) ? r : throw new ArgumentException($"ローマ字表にない文字: {kana}");

    public static bool TryGet(string kana, out string romaji) => Map.TryGetValue(kana, out romaji!);
}

/// <summary>゛゜小キーの循環。</summary>
public static class DakutenCycle
{
    static readonly Dictionary<string, string> Next = Build();

    static Dictionary<string, string> Build()
    {
        var m = new Dictionary<string, string>();
        void Cycle(params string[] c)
        {
            for (int i = 0; i < c.Length; i++) m[c[i]] = c[(i + 1) % c.Length];
        }
        void Pairs(string a, string b)
        {
            for (int i = 0; i < a.Length; i++) Cycle(a[i].ToString(), b[i].ToString());
        }
        Pairs("かきくけこ", "がぎぐげご");
        Pairs("さしすせそ", "ざじずぜぞ");
        Pairs("たちてと", "だぢでど");
        Cycle("つ", "っ", "づ"); // 小書きが先
        for (int i = 0; i < 5; i++)
            Cycle("はひふへほ"[i].ToString(), "ばびぶべぼ"[i].ToString(), "ぱぴぷぺぽ"[i].ToString());
        Pairs("あいえお", "ぁぃぇぉ");
        Cycle("う", "ぅ", "ゔ");
        Pairs("やゆよ", "ゃゅょ");
        Cycle("わ", "ゎ");
        return m;
    }

    /// <summary>次の形。変換できない文字なら null。</summary>
    public static string? NextOf(string? kana) =>
        kana != null && Next.TryGetValue(kana, out var n) ? n : null;
}

/// <summary>12 キーの文字キー定義（仕様書 11 章）</summary>
public static class KanaLayout
{
    static KanaOutput K(string kana) => new(kana, OutputKind.Romaji, Romaji.Of(kana), true);
    static KanaOutput U(string s) => new(s, OutputKind.Unicode, s, false);
    static KanaKey Row(string id, string five) =>
        new(id, K(five[0].ToString()), K(five[1].ToString()), K(five[2].ToString()), K(five[3].ToString()), K(five[4].ToString()));

    public static readonly KanaKey A = Row("a", "あいうえお");
    public static readonly KanaKey Ka = Row("ka", "かきくけこ");
    public static readonly KanaKey Sa = Row("sa", "さしすせそ");
    public static readonly KanaKey Ta = Row("ta", "たちつてと");
    public static readonly KanaKey Na = Row("na", "なにぬねの");
    public static readonly KanaKey Ha = Row("ha", "はひふへほ");
    public static readonly KanaKey Ma = Row("ma", "まみむめも");
    public static readonly KanaKey Ya = new("ya", K("や"), U("「"), K("ゆ"), U("」"), K("よ"));
    public static readonly KanaKey Ra = Row("ra", "らりるれろ");
    public static readonly KanaKey Wa = new("wa", K("わ"), K("を"), K("ん"), K("ー"), U("〜"));
    public static readonly KanaKey Punct = new("punct", U("、"), U("。"), U("？"), U("！"), U("・"));
}

/// <summary>英字の 12 キー（Gboard の英字 12 キーに準拠）。文字はそのまま（KEYEVENTF_UNICODE）送る。</summary>
public static class AlphaLayout
{
    static KanaOutput? U(string? s) => s == null ? null : new(s, OutputKind.Unicode, s, false);
    static KanaKey Key(string id, string caption, string c, string? l, string? u, string? r = null, string? d = null) =>
        new(id, U(c)!, U(l), U(u), U(r), U(d), caption);

    public static readonly KanaKey Symbols = Key("al_sym", "@#/&_", "@", "#", "/", "&", "_");
    public static readonly KanaKey Abc = Key("al_abc", "ABC", "a", "b", "c");
    public static readonly KanaKey Def = Key("al_def", "DEF", "d", "e", "f");
    public static readonly KanaKey Ghi = Key("al_ghi", "GHI", "g", "h", "i");
    public static readonly KanaKey Jkl = Key("al_jkl", "JKL", "j", "k", "l");
    public static readonly KanaKey Mno = Key("al_mno", "MNO", "m", "n", "o");
    public static readonly KanaKey Pqrs = Key("al_pqrs", "PQRS", "p", "q", "r", "s");
    public static readonly KanaKey Tuv = Key("al_tuv", "TUV", "t", "u", "v");
    public static readonly KanaKey Wxyz = Key("al_wxyz", "WXYZ", "w", "x", "y", "z");
    public static readonly KanaKey Quotes = Key("al_quote", "'\"()", "'", "\"", "(", ")");
    public static readonly KanaKey Punct = Key("al_punct", ".,?!", ".", ",", "?", "!");

    /// <summary>a/A キー：英字の大文字・小文字を入れ替える。英字でなければ null。</summary>
    public static string? ToggleCase(string? s)
    {
        if (s is not { Length: 1 } || !char.IsAsciiLetter(s[0])) return null;
        char c = s[0];
        return (char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)).ToString();
    }
}

/// <summary>数字・記号の 12 キー（Gboard の数字 12 キーに準拠）。</summary>
public static class NumberLayout
{
    static KanaOutput? U(string? s) => s == null ? null : new(s, OutputKind.Unicode, s, false);
    static KanaKey Key(string id, string c, string? l, string? u, string? r = null, string? d = null, string? caption = null) =>
        new(id, U(c)!, U(l), U(u), U(r), U(d), caption);

    public static readonly KanaKey N1 = Key("n1", "1", "☆", "♪", "→");
    public static readonly KanaKey N2 = Key("n2", "2", "¥", "$", "€");
    public static readonly KanaKey N3 = Key("n3", "3", "%", "°", "#");
    public static readonly KanaKey N4 = Key("n4", "4", "○", "*", "・");
    public static readonly KanaKey N5 = Key("n5", "5", "+", "×", "÷");
    public static readonly KanaKey N6 = Key("n6", "6", "<", "=", ">");
    public static readonly KanaKey N7 = Key("n7", "7", "「", "」", ":");
    public static readonly KanaKey N8 = Key("n8", "8", "〒", "々", "〆");
    public static readonly KanaKey N9 = Key("n9", "9", "^", "|", "\\");
    public static readonly KanaKey N0 = Key("n0", "0", "〜", "…");
    public static readonly KanaKey Brackets = Key("n_br", "(", ")", "[", "]", null, "()[]");
    public static readonly KanaKey Punct = Key("n_punct", ".", ",", "-", "/", null, ".,-/");
}
