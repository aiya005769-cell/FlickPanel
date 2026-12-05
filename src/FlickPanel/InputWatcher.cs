using System.Runtime.InteropServices;

namespace FlickPanel;

/// <summary>
/// パネルの外で起きた「キャレットが動いたかもしれない」操作を見張る。
/// ・パネル以外の場所でのマウス／タッチのボタン押下
/// ・物理キーボードのキー（SendInput で自分が送ったキーは除く）
/// これが起きたら、入力先に入れた読みはもう置き換え対象にしない（関係ない文字を消さないため）。
/// </summary>
/// <remarks>
/// 低レベルフックは専用スレッドで動かす。UI スレッドで SendInput しながら同じスレッドで
/// フックを受けると、フックの応答待ちで入力が遅れることがあるため。
/// </remarks>
internal sealed class InputWatcher : IDisposable
{
    const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    const int WM_LBUTTONUP = 0x0202;
    const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207;
    const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    const uint LLKHF_INJECTED = 0x10;
    const uint WM_QUIT = 0x0012;
    const uint GA_ROOT = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT { public Native.POINT pt; public uint mouseData, flags, time; public IntPtr extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public Native.POINT pt; }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT pt);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);

    readonly Func<IntPtr> _panelHwnd;
    readonly Action _onOutside;
    readonly Action? _onTouch;
    readonly HookProc _kbProc, _msProc; // GC に回収されないよう保持
    readonly Thread _thread;
    uint _threadId;

    /// <param name="panelHwnd">パネルのウィンドウ（ここでのクリックは無視する）</param>
    /// <param name="onOutside">外部操作があったとき（フックのスレッドから呼ばれる）</param>
    /// <param name="onTouch">指・ペンで押した／離したとき（フックのスレッドから呼ばれる）</param>
    public InputWatcher(Func<IntPtr> panelHwnd, Action onOutside, Action? onTouch = null)
    {
        _panelHwnd = panelHwnd;
        _onOutside = onOutside;
        _onTouch = onTouch;
        _kbProc = KeyboardProc;
        _msProc = MouseProc;
        _thread = new Thread(Run) { IsBackground = true, Name = "FlickPanel.InputWatcher" };
        _thread.Start();
    }

    void Run()
    {
        _threadId = GetCurrentThreadId();
        var mod = GetModuleHandle(null);
        var kb = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, mod, 0);
        var ms = SetWindowsHookEx(WH_MOUSE_LL, _msProc, mod, 0);
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        if (kb != IntPtr.Zero) UnhookWindowsHookEx(kb);
        if (ms != IntPtr.Zero) UnhookWindowsHookEx(ms);
    }

    IntPtr KeyboardProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN))
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if ((k.flags & LLKHF_INJECTED) == 0) _onOutside();
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (wParam == WM_LBUTTONUP || wParam == WM_LBUTTONDOWN) && _onTouch != null)
        {
            // タッチ・ペンから作られたマウス操作には目印（0xFF5157xx）が付いている
            var t = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if (((ulong)t.extra & 0xFFFFFF00) == 0xFF515700) _onTouch();
        }
        if (code >= 0 && (wParam == WM_LBUTTONDOWN || wParam == WM_RBUTTONDOWN || wParam == WM_MBUTTONDOWN))
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            var root = GetAncestor(WindowFromPoint(m.pt), GA_ROOT);
            if (root != _panelHwnd()) _onOutside();
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }
}
