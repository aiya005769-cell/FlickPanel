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

    /// <summary>読みの中のカーソル位置（0 = 先頭の前、Length = 末尾）。← → で読みの途中に戻れる</summary>
    public int Caret { get; private set; }

    /// <summary>カーソルの直前の 1 文字（゛゜小キーの対象）。なければ null</summary>
    public string? BeforeCaret => Caret > 0 ? _reading[Caret - 1].ToString() : null;

    /// <summary>カーソルの位置にかなを入れた</summary>
    public void Append(string kana)
    {
        _reading.Insert(Caret, kana);
        Caret += kana.Length;
    }

    /// <summary>゛゜小キーでカーソル直前の 1 文字を置き換えた</summary>
    public void ReplaceLast(string kana)
    {
        if (Caret == 0) return;
        _reading.Remove(Caret - 1, 1);
        _reading.Insert(Caret - 1, kana);
        Caret += kana.Length - 1;
    }

    /// <summary>⌫ を送った（カーソル直前の 1 文字が消える）</summary>
    public void Backspace()
    {
        if (Caret == 0) return;
        _reading.Remove(Caret - 1, 1);
        Caret--;
    }

    /// <summary>カーソルを 1 文字左へ。読みの先頭より前には行かない（false を返す）</summary>
    public bool MoveLeft()
    {
        if (Caret == 0) return false;
        Caret--;
        return true;
    }

    /// <summary>カーソルを 1 文字右へ。読みの末尾より後ろには行かない（false を返す）</summary>
    public bool MoveRight()
    {
        if (Caret >= _reading.Length) return false;
        Caret++;
        return true;
    }

    /// <summary>カーソルが末尾に来るまでに必要な → の数</summary>
    public int AfterCaret => _reading.Length - Caret;

    public void MoveToEnd() => Caret = _reading.Length;

    public void Clear()
    {
        _reading.Clear();
        Caret = 0;
    }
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
