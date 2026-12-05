using System.Runtime.InteropServices;
using FlickPanel.Core;
using static FlickPanel.Native;

namespace FlickPanel;

/// <summary>SendInput で前面アプリにキーを送る。</summary>
internal static class KeySender
{
    static readonly int InputSize = Marshal.SizeOf<INPUT>();

    public static void Send(KanaOutput o)
    {
        if (o.Kind == OutputKind.Romaji) SendRomaji(o.Data);
        else SendUnicode(o.Data);
    }

    /// <summary>ローマ字をスキャンコード方式で送る。1 文字分を 1 回の SendInput にまとめる。</summary>
    public static void SendRomaji(string romaji)
    {
        var list = new List<INPUT>(romaji.Length * 2);
        foreach (char c in romaji)
        {
            ushort vk = c switch
            {
                >= 'a' and <= 'z' => (ushort)char.ToUpperInvariant(c),
                '-' => VK_OEM_MINUS,
                _ => throw new ArgumentException($"送れない文字: {c}"),
            };
            ushort scan = (ushort)MapVirtualKey(vk, 0);
            list.Add(Key(vk, scan, KEYEVENTF_SCANCODE));
            list.Add(Key(vk, scan, KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP));
        }
        Dispatch(list);
    }

    public static void SendUnicode(string text, int pauseAfterMs = 0)
    {
        var list = new List<INPUT>(text.Length * 2);
        foreach (char c in text)
        {
            list.Add(Key(0, c, KEYEVENTF_UNICODE));
            list.Add(Key(0, c, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
        }
        Dispatch(list, pauseAfterMs);
    }

    /// <summary>Backspace・Enter・矢印など 1 キーを送る。</summary>
    public static void SendKey(ushort vk, int pauseAfterMs = 0)
    {
        ushort scan = (ushort)MapVirtualKey(vk, 0);
        var list = new List<INPUT>(2);
        if (scan == 0)
        {
            // VK_IME_ON など、スキャンコードのないキーは仮想キーで送る
            list.Add(Key(vk, 0, 0));
            list.Add(Key(vk, 0, KEYEVENTF_KEYUP));
        }
        else
        {
            uint ext = vk is VK_LEFT or VK_RIGHT ? KEYEVENTF_EXTENDEDKEY : 0;
            list.Add(Key(vk, scan, KEYEVENTF_SCANCODE | ext));
            list.Add(Key(vk, scan, KEYEVENTF_SCANCODE | ext | KEYEVENTF_KEYUP));
        }
        Dispatch(list, pauseAfterMs);
    }

    /// <summary>Win+H（Windows の音声入力）を押す。</summary>
    public static void SendWinH()
    {
        const ushort VK_LWIN = 0x5B, VK_H = 0x48;
        Dispatch(
        [
            Key(VK_LWIN, 0, KEYEVENTF_EXTENDEDKEY),
            Key(VK_H, 0, 0),
            Key(VK_H, 0, KEYEVENTF_KEYUP),
            Key(VK_LWIN, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP),
        ]);
    }

    /// <summary>Win+Shift+S（範囲を選ぶスクリーンショット）を押す。</summary>
    public static void SendWinShiftS()
    {
        const ushort VK_LWIN = 0x5B, VK_LSHIFT = 0xA0, VK_S = 0x53;
        Dispatch(
        [
            Key(VK_LWIN, 0, KEYEVENTF_EXTENDEDKEY),
            Key(VK_LSHIFT, 0, 0),
            Key(VK_S, 0, 0),
            Key(VK_S, 0, KEYEVENTF_KEYUP),
            Key(VK_LSHIFT, 0, KEYEVENTF_KEYUP),
            Key(VK_LWIN, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP),
        ]);
    }

    /// <summary>Shift+Enter（チャットなどで、送信せずに行を変える）を押す。</summary>
    public static void SendShiftEnter()
    {
        const ushort VK_LSHIFT = 0xA0;
        ushort shift = (ushort)MapVirtualKey(VK_LSHIFT, 0), enter = (ushort)MapVirtualKey(VK_RETURN, 0);
        Dispatch(
        [
            Key(VK_LSHIFT, shift, KEYEVENTF_SCANCODE),
            Key(VK_RETURN, enter, KEYEVENTF_SCANCODE),
            Key(VK_RETURN, enter, KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP),
            Key(VK_LSHIFT, shift, KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP),
        ]);
    }

    /// <summary>Ctrl+C（コピー）を押す。</summary>
    public static void SendCopy() => SendCtrl(0x43);

    /// <summary>Ctrl+V（貼り付け）を押す。</summary>
    public static void SendPaste() => SendCtrl(0x56);

    static void SendCtrl(ushort vk)
    {
        const ushort VK_LCONTROL = 0xA2;
        ushort ctrl = (ushort)MapVirtualKey(VK_LCONTROL, 0), key = (ushort)MapVirtualKey(vk, 0);
        Dispatch(
        [
            Key(VK_LCONTROL, ctrl, 0),
            Key(vk, key, 0),
            Key(vk, key, KEYEVENTF_KEYUP),
            Key(VK_LCONTROL, ctrl, KEYEVENTF_KEYUP),
        ]);
    }

    static INPUT Key(ushort vk, ushort scan, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } },
    };

    /// <summary>
    /// 送信はすべてこの順番待ちを通す。間を空けたい送信（候補の置き換え）があっても、
    /// 後から送る文字が追い越さないようにするため。待ちがなければその場で送る。
    /// </summary>
    static Task _tail = Task.CompletedTask;

    static void Dispatch(List<INPUT> list, int pauseAfterMs = 0)
    {
        if (list.Count == 0) return;
        _tail = Run(_tail, list.ToArray(), pauseAfterMs);
    }

    static async Task Run(Task prev, INPUT[] arr, int pauseAfterMs)
    {
        await prev;
        SendInput((uint)arr.Length, arr, InputSize);
        if (pauseAfterMs > 0) await Task.Delay(pauseAfterMs);
    }
}

/// <summary>前面アプリの IME の ON / OFF。</summary>
internal static class ImeControl
{
    static IntPtr TargetImeWindow()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return IntPtr.Zero;
        uint tid = GetWindowThreadProcessId(fg, out _);
        var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        IntPtr target = GetGUIThreadInfo(tid, ref gti) && gti.hwndFocus != IntPtr.Zero ? gti.hwndFocus : fg;
        return ImmGetDefaultIMEWnd(target);
    }

    /// <summary>IME が ON なら true、OFF なら false、分からなければ null。</summary>
    public static bool? IsOpen()
    {
        IntPtr ime = TargetImeWindow();
        if (ime == IntPtr.Zero) return null;
        if (SendMessageTimeout(ime, WM_IME_CONTROL, IMC_GETOPENSTATUS, IntPtr.Zero,
                SMTO_ABORTIFHUNG, 100, out var r) == IntPtr.Zero) return null;
        return r != IntPtr.Zero;
    }

    static void SetOpenByMessage(bool open)
    {
        IntPtr ime = TargetImeWindow();
        if (ime == IntPtr.Zero) return;
        SendMessageTimeout(ime, WM_IME_CONTROL, IMC_SETOPENSTATUS, open ? 1 : 0,
            SMTO_ABORTIFHUNG, 100, out _);
    }

    /// <summary>VK_IME_ON/OFF → IMC_SETOPENSTATUS → 半角/全角キー の順に試す。</summary>
    /// <summary>
    /// 入力先の IME をすぐ OFF にする（パネルの候補バーで変換するとき用）。
    /// IME が ON のままだと、直接入れたかなまで IME の未確定文字になって二重に変換されてしまう。
    /// </summary>
    public static void CloseNow()
    {
        if (IsOpen() != true) return;
        SetOpenByMessage(false);
        if (IsOpen() == true) KeySender.SendKey(VK_IME_OFF); // キュー順に処理されるので後に送る文字より先に効く
    }

    public static async Task ToggleAsync()
    {
        bool target = !(IsOpen() ?? false);
        KeySender.SendKey(target ? VK_IME_ON : VK_IME_OFF);
        await Task.Delay(80);
        if (IsOpen() == target) return;

        SetOpenByMessage(target);
        await Task.Delay(80);
        if (IsOpen() == target) return;

        KeySender.SendKey(VK_KANJI);
    }
}
