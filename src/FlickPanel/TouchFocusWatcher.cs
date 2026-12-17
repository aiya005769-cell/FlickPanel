using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;

namespace FlickPanel;

/// <summary>
/// Windows のタッチキーボードと同じように、パネルを自動で出し入れする。
/// ・入力欄（検索バー・メモ帳の本文など）を指・ペンでタッチした → 出す（マウス・タッチパッドでは出さない）
/// ・入力欄以外にフォーカスが移った（検索を実行した・ボタンを押した・別のアプリに移った）→ 隠す
/// </summary>
/// <remarks>
/// タッチの検出は 2 通り：
/// ・Raw Input（タッチスクリーン／ペンの HID デバイス）… 本物の指の操作はこちらで必ず拾える
/// ・低レベルマウスフックで見える「タッチから作られたマウス操作」（<see cref="Touched"/> を外から呼ぶ）
/// フォーカスの移動は UI Automation のフォーカス変更イベントで知る。
/// </remarks>
internal sealed class TouchFocusWatcher : IDisposable
{
    const int WM_INPUT = 0x00FF;
    const uint RIDEV_INPUTSINK = 0x00000100;
    static readonly TimeSpan TouchValid = TimeSpan.FromMilliseconds(1500); // タッチから何秒以内のフォーカス移動で出すか
    static readonly TimeSpan PanelGrace = TimeSpan.FromMilliseconds(600);  // パネル自身へのタッチは数えない

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);

    readonly HwndSource _sink;
    readonly DispatcherTimer _touchQuiet;  // 指を離して少し経ったら調べる
    readonly DispatcherTimer _focusQuiet;  // フォーカスが落ち着いたら調べる
    readonly Func<bool> _enabled;
    readonly Action<Native.POINT?> _show; // 引数：タッチした入力欄の中心（物理ピクセル）
    readonly Action _hide;
    readonly int _ownPid = Environment.ProcessId;
    readonly AutomationFocusChangedEventHandler _focusHandler;
    DateTime _lastTouch = DateTime.MinValue, _lastPanelTouch = DateTime.MinValue;
    bool _checking, _again;

    public TouchFocusWatcher(Func<bool> enabled, Action<Native.POINT?> show, Action hide)
    {
        _enabled = enabled;
        _show = show;
        _hide = hide;
        _touchQuiet = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _touchQuiet.Tick += (_, _) => { _touchQuiet.Stop(); Evaluate(); };
        _focusQuiet = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _focusQuiet.Tick += (_, _) => { _focusQuiet.Stop(); Evaluate(); };

        // Raw Input を受けるための見えないウィンドウ（メッセージ専用）
        _sink = new HwndSource(new HwndSourceParameters("FlickPanel.TouchSink")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            WindowStyle = 0,
        });
        _sink.AddHook(WndProc);
        var devices = new[]
        {
            // 0x0D = デジタイザー。0x04 = タッチスクリーン、0x02 = ペン（0x05 のタッチパッドは対象外）
            new RAWINPUTDEVICE { UsagePage = 0x0D, Usage = 0x04, Flags = RIDEV_INPUTSINK, Target = _sink.Handle },
            new RAWINPUTDEVICE { UsagePage = 0x0D, Usage = 0x02, Flags = RIDEV_INPUTSINK, Target = _sink.Handle },
        };
        RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());

        // フォーカスの移動（UI Automation のイベントは別スレッドで登録する決まり）
        var dispatcher = _touchQuiet.Dispatcher;
        _focusHandler = (_, _) => dispatcher.BeginInvoke(() =>
        {
            if (!_enabled()) return;
            _focusQuiet.Stop();
            _focusQuiet.Start();
        });
        Task.Run(() =>
        {
            try { Automation.AddAutomationFocusChangedEventHandler(_focusHandler); }
            catch (Exception) { } // UI Automation が使えない環境：タッチでの表示だけ動く
        });
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_INPUT)
        {
            if (TouchPoint.Read(lParam) is { } p)
            {
                if (_enabled()) { _rawPt = p; _rawPtTime = DateTime.UtcNow; }
                RawTouch?.Invoke(p);
            }
            TouchedFrom("raw");
        }
        return IntPtr.Zero;
    }

    // タッチスクリーンの生データから読んだ、最後に指が触れていた位置（物理ピクセル）
    Native.POINT _rawPt;
    DateTime _rawPtTime = DateTime.MinValue;
    // 前回調べたときにフォーカスがあった要素（フォーカスが新しい入力欄に移ったかを見る）
    int[]? _lastFocusId;

    /// <summary>タッチスクリーンの生データで触った位置（物理ピクセル。UI スレッド）</summary>
    public event Action<Native.POINT>? RawTouch;

    /// <summary>画面のどこかがタッチされた（UI スレッドで呼ぶ）</summary>
    public void Touched() => TouchedFrom("hook");

    void TouchedFrom(string source)
    {
        if (!_enabled()) return;
        var now = DateTime.UtcNow;
        if (now - _lastTouch > TimeSpan.FromSeconds(1)) Log($"touch ({source})"); // 1 回のタッチで何十回も来るので最初だけ
        _lastTouch = now;
        _touchQuiet.Stop();
        _touchQuiet.Start();
    }

    /// <summary>パネル自身がタッチされた（キーを打った・隠すキーを押した）。入力欄のタッチとは数えない。</summary>
    public void PanelTouched() => _lastPanelTouch = DateTime.UtcNow;

    /// <summary>
    /// タッチ・フォーカスの判定の記録（%APPDATA%\FlickPanel\touch.log）。パネルが出ない／隠れるときの調査用。
    /// 記録するのは欄の種類だけで、入力した文字は記録しない。大きくなったら古いものを捨てる。
    /// </summary>
    static void Log(string what)
    {
        try
        {
            var path = System.IO.Path.Combine(SettingsStore.Dir, "touch.log");
            var fi = new System.IO.FileInfo(path);
            if (fi.Exists && fi.Length > 256 * 1024)
                System.IO.File.Move(path, path + ".old", overwrite: true);
            System.IO.File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {what}\n");
        }
        catch (Exception) { }
    }

    void Evaluate()
    {
        if (!_enabled()) return;
        if (_checking) { _again = true; return; }
        _checking = true;
        var dispatcher = _touchQuiet.Dispatcher;
        // 最後にタッチした位置。タッチスクリーンの生データから読めていればそれ、
        // なければカーソル位置（メモ帳などは指で触るとカーソルもそこへ動く。Chrome などは動かない）
        Native.POINT? touchPt = DateTime.UtcNow - _rawPtTime < TouchValid ? _rawPt
            : Native.GetCursorPos(out var cp) ? cp : null;
        string ptSource = DateTime.UtcNow - _rawPtTime < TouchValid ? "raw" : "cursor";
        var lastFocus = _lastFocusId;
        // UI Automation は他のプロセスに問い合わせるので、UI スレッドを止めないよう別スレッドで
        Task.Run(() =>
        {
            bool? text = null; // null = わからない（何もしない）
            bool inside = false; // タッチした位置がその入力欄の上か
            Native.POINT? at = null;
            string info = "focus=null";
            int[]? focusId = null;
            bool changed = false; // 前回からフォーカスが別の要素に移ったか
            bool near = false; // タッチした位置がその入力欄の近くか
            try
            {
                var e = AutomationElement.FocusedElement;
                if (e != null)
                {
                    try { focusId = e.GetRuntimeId(); } catch (Exception) { }
                    changed = focusId != null && (lastFocus == null || !focusId.SequenceEqual(lastFocus));
                    string proc;
                    try { proc = System.Diagnostics.Process.GetProcessById(e.Current.ProcessId).ProcessName; } catch (Exception) { proc = e.Current.ProcessId.ToString(); }
                    info = $"focus={e.Current.ControlType.ProgrammaticName.Replace("ControlType.", "")} class={e.Current.ClassName} proc={proc}";
                }
                if (e != null && e.Current.ProcessId != _ownPid)
                {
                    text = IsTextInput(e);
                    var b = e.Current.BoundingRectangle;
                    if (text == true && !b.IsEmpty && b.Width > 0)
                    {
                        at = new Native.POINT { X = (int)(b.Left + b.Width / 2), Y = (int)(b.Top + b.Height / 2) };
                        inside = touchPt is { } t && IsTouchOnField(t, b, e.Current.ProcessId);
                        near = touchPt is { } t2 && IsNear(t2, b, NearSlack);
                    }
                }
            }
            catch (Exception ex) { info += " error=" + ex.GetType().Name; } // 要素が消えた・応答がないなど
            if (text == true) info += $" touch={ptSource}{(inside ? ":on-field" : near ? ":near-field" : ":off-field")}{(changed ? " new-focus" : "")}";
            // 新しくフォーカスが来た欄でも、タッチがその近く（欄の飾り枠・余白を押した）でなければ出さない。
            // Discord などはチャンネルやボタンを押すと、アプリが自分でメッセージ欄にフォーカスを移すため。
            // タッチ位置が生データで読めないとき（カーソル位置で代用）は位置が当てにならないので、従来どおりフォーカスの移動だけで判断
            bool byTouch = inside || (changed && (near || ptSource == "cursor"));
            dispatcher.BeginInvoke(() =>
            {
                _checking = false;
                if (focusId != null) _lastFocusId = focusId;
                Apply(text, byTouch, at, info);
                if (_again) { _again = false; Evaluate(); }
            });
        });
    }

    /// <param name="byTouch">その入力欄を指でタッチした（触った位置が欄の上、またはタッチの直後にフォーカスがその欄へ移った）</param>
    void Apply(bool? text, bool byTouch, Native.POINT? at, string info)
    {
        var now = DateTime.UtcNow;
        bool touchedPanel = now - _lastPanelTouch < PanelGrace;
        bool recentTouch = now - _lastTouch < TouchValid;
        string action;
        if (text == true)
        {
            // 入力欄：直前にその入力欄を指でタッチしていたときだけ出す
            // （入力欄にフォーカスが残ったまま、ページをスクロールした・別の所を触った、では出さない）
            if (recentTouch && !touchedPanel && byTouch) { _show(at); action = "show"; }
            else action = touchedPanel ? "keep (panel touched)"
                : !recentTouch ? "keep (no recent touch)"
                : "keep (touched outside the field)";
        }
        else if (text == false) { _hide(); action = "hide"; }
        else action = "unknown";
        if (!touchedPanel) Log($"{info} text={text?.ToString() ?? "?"} -> {action}"); // パネルのキーを打つたびの記録は省く
    }

    /// <summary>
    /// タッチした位置が入力欄の上か（指の太さの分、少し広めに見る）。
    /// タスクバーの検索だけは、押した所（タスクバー）と入力欄（開いた検索画面）が離れているので例外にする。
    /// </summary>
    static bool IsTouchOnField(Native.POINT t, System.Windows.Rect b, int pid)
    {
        if (IsNear(t, b, 16)) return true; // 16 物理ピクセル
        try { return System.Diagnostics.Process.GetProcessById(pid).ProcessName == "SearchHost"; }
        catch (Exception) { return false; }
    }

    /// <summary>「近く」の幅（物理ピクセル）。入力欄の枠や余白（Claude・Discord の入力欄は文字の行より枠が大きい）を押した分</summary>
    const double NearSlack = 100;

    static bool IsNear(Native.POINT t, System.Windows.Rect b, double slack) =>
        t.X >= b.Left - slack && t.X <= b.Right + slack && t.Y >= b.Top - slack && t.Y <= b.Bottom + slack;

    /// <summary>文字を入力できる欄か。読み取り専用の欄・ボタン・Web ページ本体などは除く。</summary>
    internal static bool IsTextInput(AutomationElement e)
    {
        var c = e.Current;
        if (!c.IsEnabled) return false;
        bool? readOnly = e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp)
            ? ((ValuePattern)vp).Current.IsReadOnly
            : null;
        if (c.ControlType == ControlType.Edit) return readOnly != true;
        if (c.ControlType == ControlType.Document)
        {
            if (readOnly is { } ro) return !ro;
            // ValuePattern のない文書：メモ帳・ワードパッド・Word などの編集画面だけ
            var cls = c.ClassName ?? "";
            return cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
                || cls.Contains("RICHEDIT", StringComparison.OrdinalIgnoreCase)
                || cls == "_WwG" || cls == "Scintilla";
        }
        // 文字を打てるコンボボックス（Google の検索欄など）だけ。
        // ラジオボタン・チェックボックス・一覧の項目（デスクトップのアイコンなど）も書き換え可能な値を持つことがあるが、入力欄ではない
        return c.ControlType == ControlType.ComboBox && readOnly == false;
    }

    public void Dispose()
    {
        _touchQuiet.Stop();
        _focusQuiet.Stop();
        // UI Automation のイベント解除は UI スレッドで呼ぶと止まることがあるので、別スレッドで少しだけ待つ
        var t = Task.Run(() =>
        {
            try { Automation.RemoveAutomationFocusChangedEventHandler(_focusHandler); } catch (Exception) { }
        });
        t.Wait(TimeSpan.FromSeconds(1));
        _sink.Dispose();
    }
}
