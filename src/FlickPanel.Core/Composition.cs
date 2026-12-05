using System.Text;

namespace FlickPanel.Core;

/// <summary>
/// パネルから送った「まだ確定していない読み」を追いかける。
/// Microsoft IME の未確定文字列と同じ内容になるように、送ったかな・゛・⌫ を反映する。
/// 変換候補を選んだときは、この文字数だけ Backspace を送って読みを消してから候補を入れる。
/// 少なく数える分には安全（消し残すだけ）なので、迷ったら Clear する。
/// </summary>
public sealed class Composition
{
    readonly StringBuilder _reading = new();

    public string Reading => _reading.ToString();
    public int Length => _reading.Length;
    public bool IsEmpty => _reading.Length == 0;

    public void Append(string kana) => _reading.Append(kana);

    /// <summary>゛゜小キーで最後の 1 文字を置き換えた</summary>
    public void ReplaceLast(string kana)
    {
        if (_reading.Length == 0) return;
        _reading.Length--;
        _reading.Append(kana);
    }

    /// <summary>⌫ を送った（未確定文字列が 1 文字減る）</summary>
    public void Backspace()
    {
        if (_reading.Length > 0) _reading.Length--;
    }

    public void Clear() => _reading.Clear();
}

public static class Candidates
{
    /// <summary>ひらがな → カタカナ</summary>
    public static string ToKatakana(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            sb.Append(c is >= 'ぁ' and <= 'ゖ' ? (char)(c + 0x60) : c);
        return sb.ToString();
    }

    /// <summary>
    /// 変換候補と予測候補をまとめる。変換候補を先に、重複は除き、
    /// ひらがな（読みそのまま）とカタカナは必ず入れる。
    /// </summary>
    public static List<string> Merge(string reading, IEnumerable<string> conversion, IEnumerable<string> prediction, int max = 20)
    {
        var list = new List<string>();
        void Add(string? s)
        {
            if (string.IsNullOrEmpty(s) || list.Contains(s) || list.Count >= max) return;
            list.Add(s);
        }
        foreach (var c in conversion) Add(c);
        foreach (var p in prediction) Add(p);
        if (list.Count >= max) list.RemoveRange(max - 2, list.Count - (max - 2)); // 末尾 2 つはかな用に空ける
        if (!list.Contains(reading)) list.Add(reading);
        var kata = ToKatakana(reading);
        if (!list.Contains(kata)) list.Add(kata);
        return list;
    }
}
