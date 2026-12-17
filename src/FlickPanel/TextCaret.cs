using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace FlickPanel;

/// <summary>
/// 入力先のアプリから、カーソルの直前の文字を読む（UI Automation の TextPattern）。
/// 指で入力欄を触ってカーソルを動かした後でも、゛゜小キーで直前の文字を置き換えられるようにするため。
/// 文字を選んでいるとき・読めないアプリでは null。
/// </summary>
internal static class TextCaret
{
    public static async Task<string?> CharBeforeCaretAsync(int timeoutMs = 400)
    {
        // 他のプロセスへの問い合わせなので UI スレッドを止めない。応答がなければあきらめる
        var task = Task.Run(Read);
        var done = await Task.WhenAny(task, Task.Delay(timeoutMs));
        return done == task ? task.Result : null;
    }

    static string? Read()
    {
        try
        {
            var e = AutomationElement.FocusedElement;
            if (e == null || e.Current.ProcessId == Environment.ProcessId) return null;
            if (!e.TryGetCurrentPattern(TextPattern.Pattern, out var p)) return null;
            var sel = ((TextPattern)p).GetSelection();
            if (sel.Length != 1) return null;
            var caret = sel[0];
            // 文字を選んでいるときは対象がはっきりしないので何もしない
            if (caret.CompareEndpoints(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End) != 0) return null;
            var before = caret.Clone();
            if (before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1) != -1) return null;
            var s = before.GetText(4);
            return s.Length == 1 ? s : null;
        }
        catch (Exception) { return null; } // 要素が消えた・対応していない など
    }
}
