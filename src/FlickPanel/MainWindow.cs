using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FlickPanel.Core;

namespace FlickPanel;

internal enum KeyKind { Kana, Backspace, Left, Right, Space, Enter, Dakuten, CaseToggle, NumberMode, ModeToggle, Hide }

internal sealed class KeyDef
{
    public KeyKind Kind;
    public KanaKey? Kana;
    public string Label = "";
    public bool Repeat;
    public bool Enabled = true;
    public Border Element = null!;
    public TextBlock Main = null!;
    public TextBlock[] Hints = [];
    public Brush NormalBg = Theme.KanaKey;
}

/// <summary>1 本の指（またはマウス）の操作状態。</summary>
internal sealed class Gesture
{
    public int Id;
    public KeyDef Key = null!;
    public KanaKey? Kana;   // 押した時点のキーの中身（途中で入力面が変わっても変えない）
    public Point Start, Current;
    public Point Peak;      // 起点から最も離れた位置（離す瞬間に指が少し戻っても、払った向きを失わないため）
    public double PeakDistance;
    public Point KeyCenter;
    public Size Cell;
    public DateTime StartTime;
    public bool Flicking;   // tapMaxDistance 以上動いた
    public bool LongPress;  // 長押しポップアップ中
    public DispatcherTimer? Timer;
}

internal sealed class MainWindow : Window
{
    const int Cols = 5, Rows = 4;
    const double TitleBarHeight = 34; // 左上のマイクボタンを指で押せる高さ
    const double CandBarHeight = 40;
    const double HeaderHeight = TitleBarHeight + CandBarHeight;
    const double Pad = 4;
    const int MouseId = -1;

    readonly SettingsStore _store;
    FlickSettings _s;
    readonly Grid _keysHost = new() { Background = Brushes.Transparent };
    readonly KeyDef[,] _keys = new KeyDef[Rows, Cols];
    readonly TextBlock _debugText = new();
    readonly Border _titleBar = new() { Background = Brushes.Transparent, Height = TitleBarHeight };
    readonly TextBlock _closeButton = new();
    readonly CandidatePopup _popup = new();
    readonly Dictionary<int, Gesture> _gestures = new();
    int _popupOwner = int.MinValue;

    // ゛゜小キー・a/A キー用：最後に送った文字と、そのときの前面ウィンドウ
    string? _lastKana;
    string? _lastLetter;
    IntPtr _lastWindow;

    // ウィンドウ移動
    int? _dragId;
    Point _dragStartScreen;
    double _dragStartLeft, _dragStartTop;

    public MainWindow(SettingsStore store, FlickSettings settings)
    {
        _store = store;
        _s = settings;

        Title = "FlickPanel";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;

        // タッチの長押し右クリック表示・フリックジェスチャー・タップの波紋を止める
        Stylus.SetIsPressAndHoldEnabled(this, false);
        Stylus.SetIsFlicksEnabled(this, false);
        Stylus.SetIsTapFeedbackEnabled(this, false);
        Stylus.SetIsTouchFeedbackEnabled(this, false);

        BuildUi();
        ApplySettings(_s, reposition: true);

        SourceInitialized += OnSourceInitialized;
        PreviewTouchDown += (_, _) => { _lastPanelTouch = DateTime.UtcNow; PanelTouched?.Invoke(); };
        PreviewTouchUp += (_, _) => { _lastPanelTouch = DateTime.UtcNow; PanelTouched?.Invoke(); };
        _store.Changed += s => ApplySettings(s, reposition: true); // 再起動なしで反映
    }

    // ------------------------------------------------------------------ ウィンドウ

    void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Native.AddExStyle(hwnd, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        HwndSource.FromHwnd(hwnd)!.AddHook(WndProc);
        _watcher = new InputWatcher(() => hwnd,
            () => Dispatcher.BeginInvoke(OnOutsideInput),
            () => Dispatcher.BeginInvoke(() => TouchSeen?.Invoke()));
    }

    /// <summary>画面のどこかが指・ペンで押された／離された（UI スレッド）</summary>
    public event Action? TouchSeen;

    DateTime _lastPanelTouch = DateTime.MinValue;
    DispatcherTimer? _outsideTouchCheck;

    /// <summary>
    /// タッチスクリーンの生データで、どこかが指で触られた（物理ピクセル）。
    /// Chrome・Electron などは指で触ってもマウス操作が作られず、入力欄を指で触ってカーソルを動かしても
    /// 気づけなかった（読みの続き・濁点が違う所に入る）。パネルの外を触ったら、読みの追跡をやめる
    /// </summary>
    public void OnRawTouch(Native.POINT p)
    {
        if (_comp.IsEmpty && _lastKana == null && _lastLetter == null) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (IsVisible && Native.GetWindowRect(hwnd, out var r) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom)
            return;
        // 生データの位置がずれていてもパネルのキー操作を外のタッチと間違えないよう、少し待って
        // その間にパネルが触られていなければ外のタッチとみなす
        if (_outsideTouchCheck == null)
        {
            _outsideTouchCheck = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _outsideTouchCheck.Tick += (_, _) =>
            {
                _outsideTouchCheck!.Stop();
                if (DateTime.UtcNow - _lastPanelTouch < TimeSpan.FromMilliseconds(500) || _gestures.Count > 0) return;
                Trace("outside touch");
                OnOutsideInput();
            };
        }
        if (!_outsideTouchCheck.IsEnabled) _outsideTouchCheck.Start();
    }

    InputWatcher? _watcher;

    static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_MOUSEACTIVATE)
        {
            handled = true;
            return Native.MA_NOACTIVATE;
        }
        if (msg == Native.WM_POINTERACTIVATE)
        {
            handled = true;
            return Native.PA_NOACTIVATE;
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        _watcher?.Dispose();
        _voiceInput?.Dispose();
        _popup.Close();
        base.OnClosed(e);
    }

    // ------------------------------------------------------------------ 盤面

    void BuildUi()
    {
        // 1 行を Units 段に分け、右の列（⌫・隠す・空白・改行）だけ高さを変えられるようにする
        for (int r = 0; r < Rows * Units; r++) _keysHost.RowDefinitions.Add(new RowDefinition());
        for (int c = 0; c < Cols; c++) _keysHost.ColumnDefinitions.Add(new ColumnDefinition());

        for (int r = 0; r < Rows; r++)
        for (int c = 0; c < Cols; c++)
        {
            var def = new KeyDef();
            BuildKey(def);
            var (start, span) = RowUnits(r, c);
            Grid.SetRow(def.Element, start);
            Grid.SetRowSpan(def.Element, span);
            Grid.SetColumn(def.Element, c);
            _keysHost.Children.Add(def.Element);
            _keys[r, c] = def;
        }
        ApplyLayout();

        _keysHost.TouchDown += KeysTouchDown;
        _keysHost.TouchMove += KeysTouchMove;
        _keysHost.TouchUp += KeysTouchUp;
        _keysHost.LostTouchCapture += (_, e) => CancelGesture(e.TouchDevice.Id);
        _keysHost.MouseLeftButtonDown += KeysMouseDown;
        _keysHost.MouseMove += KeysMouseMove;
        _keysHost.MouseLeftButtonUp += KeysMouseUp;
        _keysHost.LostMouseCapture += (_, _) => CancelGesture(MouseId);

        // タイトルバー（ドラッグで移動、デバッグ表示、閉じる）
        _debugText.Foreground = Theme.HintText;
        _debugText.FontFamily = Theme.Font;
        _debugText.FontSize = 12;
        _debugText.VerticalAlignment = VerticalAlignment.Center;
        _debugText.Margin = new Thickness(8, 0, 0, 0);

        _closeButton.Text = "✕";
        _closeButton.Foreground = Theme.HintText;
        _closeButton.FontSize = 14;
        _closeButton.Padding = new Thickness(12, 2, 10, 2);
        _closeButton.Background = Brushes.Transparent;
        _closeButton.HorizontalAlignment = HorizontalAlignment.Right;
        _closeButton.VerticalAlignment = VerticalAlignment.Center;
        _closeButton.ToolTip = "FlickPanel を終了";
        _closeButton.MouseLeftButtonUp += (_, e) => { if (!FromTouch(e)) Close(); };
        _closeButton.TouchUp += (_, e) => { e.Handled = true; Close(); };
        _closeButton.TouchDown += (_, e) => e.Handled = true;
        _closeButton.MouseLeftButtonDown += (_, e) => e.Handled = true;

        var grip = new TextBlock
        {
            Text = "━━━",
            Foreground = Theme.Disabled,
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var titleGrid = new Grid();
        titleGrid.Children.Add(grip);
        // 左上：マイクボタン、聞き取り中の文、デバッグ表示
        BuildMicButton();
        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        left.Children.Add(_micButton);
        left.Children.Add(_snipButton);
        left.Children.Add(_voiceText);
        left.Children.Add(_debugText);
        titleGrid.Children.Add(left);
        // 右上：コピー・貼り付け・終了
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(IconButton(CopyIcon, "コピー（Ctrl+C）", () => { FinishForShortcut(); KeySender.SendCopy(); }));
        right.Children.Add(IconButton(PasteIcon, "貼り付け（Ctrl+V）", () => { FinishForShortcut(); KeySender.SendPaste(); }));
        right.Children.Add(_closeButton);
        titleGrid.Children.Add(right);
        // 移動用の「━━━」は真ん中に置く。細いパネルでボタンと重なるときは、左右のボタンの間に寄せ、
        // それでも狭ければボタンを少し細くし、線も短くする（消さない）
        grip.HorizontalAlignment = HorizontalAlignment.Left;
        var titleButtons = new List<FrameworkElement> { _micButton, _snipButton, (FrameworkElement)right.Children[0], (FrameworkElement)right.Children[1] };
        double TextWidth(string s) => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(grip.FontFamily, grip.FontStyle, grip.FontWeight, grip.FontStretch), grip.FontSize, grip.Foreground,
            VisualTreeHelper.GetDpi(grip).PixelsPerDip).WidthIncludingTrailingWhitespace;
        void FitHandle()
        {
            double w = titleGrid.ActualWidth;
            if (w <= 0) return;
            // 今のボタン幅を基準に、ボタンを標準（44）に戻したときの左右の端を出す
            double cur = _micButton.Width, extra = 2 * (44 - cur);
            double from = left.ActualWidth + extra, to = w - right.ActualWidth - extra;
            double bw = 44;
            if (to - from < TextWidth("━━━") + 16) { bw = 34; from -= 20; to += 20; }
            foreach (var b in titleButtons) b.Width = bw;
            string text = "━";
            foreach (var t in new[] { "━━━", "━━" })
                if (TextWidth(t) + 8 <= to - from) { text = t; break; }
            grip.Text = text;
            double gw = TextWidth(text);
            double x = Math.Clamp(w / 2 - gw / 2, from + 4, Math.Max(from + 4, to - 4 - gw));
            grip.Margin = new Thickness(x, 0, 0, 0);
        }
        titleGrid.SizeChanged += (_, _) => FitHandle();
        left.SizeChanged += (_, _) => FitHandle(); // 聞き取り中の文で左側が伸びたとき
        right.SizeChanged += (_, _) => FitHandle();
        _titleBar.Child = titleGrid;
        _titleBar.TouchDown += TitleTouchDown;
        _titleBar.TouchMove += TitleTouchMove;
        _titleBar.TouchUp += TitleTouchUp;
        _titleBar.MouseLeftButtonDown += TitleMouseDown;
        _titleBar.MouseMove += TitleMouseMove;
        _titleBar.MouseLeftButtonUp += TitleMouseUp;

        var dock = _content;
        dock.Margin = new Thickness(Pad, 0, Pad, Pad);
        DockPanel.SetDock(_titleBar, Dock.Top);
        dock.Children.Add(_titleBar);
        var candBar = BuildCandidateBar();
        DockPanel.SetDock(candBar, Dock.Top);
        dock.Children.Add(candBar);
        var keysArea = new Grid();
        keysArea.Children.Add(_keysHost);
        keysArea.Children.Add(BuildCandidateList()); // 候補一覧は盤面の上に重ねる
        dock.Children.Add(keysArea);

        _panelBorder.Background = Theme.PanelBg;
        _panelBorder.CornerRadius = new CornerRadius(10);
        _panelBorder.Child = dock;
        // パネルの周りに、ほぼ透明な（見えないが触れる）帯を置く。そこを触っても何も起きない
        var outer = new Grid { Background = GuardBrush };
        outer.Children.Add(_panelBorder);
        outer.Children.Add(BuildResizeGrip()); // 右下の角に重ねる（帯の上まで当たり判定を広げる）
        Content = outer;
    }

    readonly Border _panelBorder = new();
    readonly ContentPanel _content = new(); // パネルの中身（候補バー・盤面）

    /// <summary>
    /// パネルの中身。大きさ変更のドラッグ中は、元の大きさのまま縮めて見せるので、
    /// WPF が「枠より大きい」として枠の大きさで切り取る（縮める前に切られて、縮小中に端が欠けて見える）のを止める
    /// </summary>
    sealed class ContentPanel : DockPanel
    {
        public bool NoLayoutClip;
        protected override Geometry? GetLayoutClip(Size layoutSlotSize) =>
            NoLayoutClip ? null : base.GetLayoutClip(layoutSlotSize);
    }
    static readonly Brush GuardBrush = Freeze(new SolidColorBrush(Color.FromArgb(2, 0, 0, 0)));
    static Brush Freeze(Brush b) { b.Freeze(); return b; }
    double _g; // 周りの帯の幅（DIP）

    // 右の列のキーの高さ（段の数）。上から ⌫・隠す・空白・改行。改行を少し長く、隠すを少し短く
    const int Units = 5;
    static readonly int[] RightUnits = [5, 4, 5, 6];

    /// <summary>r 行 c 列のキーが占める段（開始・段数）</summary>
    static (int start, int span) RowUnits(int r, int c)
    {
        if (c != Cols - 1) return (r * Units, Units);
        int start = 0;
        for (int i = 0; i < r; i++) start += RightUnits[i];
        return (start, RightUnits[r]);
    }

    static void BuildKey(KeyDef def)
    {
        var grid = new Grid();
        def.Main = new TextBlock
        {
            FontFamily = Theme.Font,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        grid.Children.Add(def.Main);

        // 四隅に小さくフリック先を表示（左・上・右・下）
        var hints = new List<TextBlock>();
        void Hint(HorizontalAlignment h, VerticalAlignment v)
        {
            var t = new TextBlock
            {
                FontFamily = Theme.Font,
                Foreground = Theme.HintText,
                HorizontalAlignment = h,
                VerticalAlignment = v,
            };
            hints.Add(t);
            grid.Children.Add(t);
        }
        Hint(HorizontalAlignment.Left, VerticalAlignment.Center);
        Hint(HorizontalAlignment.Center, VerticalAlignment.Top);
        Hint(HorizontalAlignment.Right, VerticalAlignment.Center);
        Hint(HorizontalAlignment.Center, VerticalAlignment.Bottom);
        def.Hints = hints.ToArray();

        def.Element = new Border
        {
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(6),
            Child = grid,
            IsHitTestVisible = false, // 当たり判定はセル単位で行う（キー間の隙間を不感帯にしない）
        };
    }

    // ------------------------------------------------------------------ 入力面（かな・英字・数字）

    enum Mode { Kana, Alpha }
    Mode _baseMode = Mode.Kana;
    bool _numberMode;
    double _keyH = 40;

    (KeyKind kind, KanaKey? kana, string label)[,] CurrentLayout()
    {
        string numLabel = _numberMode ? (_baseMode == Mode.Kana ? "あいう" : "abc") : "☆123";
        // 左下は あいう → abc → 数字・記号 → あいう … の順に切り替える（ラベルは次に移る面）
        string modeLabel = _numberMode ? "あいう" : _baseMode == Mode.Kana ? "ABC" : "☆123";
        var c0 = (KeyKind.NumberMode, (KanaKey?)null, numLabel);
        var bs = (KeyKind.Backspace, (KanaKey?)null, "⌫");
        var left = (KeyKind.Left, (KanaKey?)null, "←");
        var space = (KeyKind.Space, (KanaKey?)null, "空白");
        var right = (KeyKind.Right, (KanaKey?)null, "→");
        var enter = (KeyKind.Enter, (KanaKey?)null, "改行");
        var mode = (KeyKind.ModeToggle, (KanaKey?)null, modeLabel);
        var hide = (KeyKind.Hide, (KanaKey?)null, "隠す");
        static (KeyKind, KanaKey?, string) K(KanaKey k) => (KeyKind.Kana, k, "");

        if (_numberMode)
            return new[,]
            {
                { c0, K(NumberLayout.N1), K(NumberLayout.N2), K(NumberLayout.N3), bs },
                { left, K(NumberLayout.N4), K(NumberLayout.N5), K(NumberLayout.N6), hide },
                { right, K(NumberLayout.N7), K(NumberLayout.N8), K(NumberLayout.N9), space },
                { mode, K(NumberLayout.Brackets), K(NumberLayout.N0), K(NumberLayout.Punct), enter },
            };
        if (_baseMode == Mode.Alpha)
            return new[,]
            {
                { c0, K(AlphaLayout.Symbols), K(AlphaLayout.Abc), K(AlphaLayout.Def), bs },
                { left, K(AlphaLayout.Ghi), K(AlphaLayout.Jkl), K(AlphaLayout.Mno), hide },
                { right, K(AlphaLayout.Pqrs), K(AlphaLayout.Tuv), K(AlphaLayout.Wxyz), space },
                { mode, (KeyKind.CaseToggle, null, "a/A"), K(AlphaLayout.Quotes), K(AlphaLayout.Punct), enter },
            };
        return new[,]
        {
            { c0, K(KanaLayout.A), K(KanaLayout.Ka), K(KanaLayout.Sa), bs },
            { left, K(KanaLayout.Ta), K(KanaLayout.Na), K(KanaLayout.Ha), hide },
            { right, K(KanaLayout.Ma), K(KanaLayout.Ya), K(KanaLayout.Ra), space },
            { mode, (KeyKind.Dakuten, null, "゛゜小"), K(KanaLayout.Wa), K(KanaLayout.Punct), enter },
        };
    }

    /// <summary>今の入力面に合わせて全キーの中身と表示を差し替える。</summary>
    void ApplyLayout()
    {
        var layout = CurrentLayout();
        for (int r = 0; r < Rows; r++)
        for (int c = 0; c < Cols; c++)
        {
            var (kind, kana, label) = layout[r, c];
            var def = _keys[r, c];
            def.Kind = kind;
            def.Kana = kana;
            def.Label = kana?.Caption ?? kana?.Center.Label ?? label;
            def.Repeat = kind is KeyKind.Backspace or KeyKind.Left or KeyKind.Right or KeyKind.Space;
            def.Enabled = true;
            def.NormalBg = kind == KeyKind.Kana ? Theme.KanaKey : Theme.FuncKey;
            def.Element.Background = def.NormalBg;
            def.Main.Text = def.Label;
            def.Main.Foreground = !def.Enabled ? Theme.Disabled : kind == KeyKind.Enter ? Theme.EnterKey : Theme.KeyText;

            bool hints = kana != null && kana.Caption == null;
            var dirs = new[] { FlickDirection.Left, FlickDirection.Up, FlickDirection.Right, FlickDirection.Down };
            for (int i = 0; i < 4; i++)
            {
                def.Hints[i].Text = hints ? kana!.Get(dirs[i])?.Label ?? "" : "";
            }
            if (kind == KeyKind.Enter) def.Hints[3].Text = "長押しで改行"; // 下に小さく
        }
        ApplyFonts();
    }

    void ApplyFonts()
    {
        double keyH = _keyH;
        bool showHints = true; // 小さいキーでも上下左右の文字は出す（小さい字でも、どこに払えば何が出るかわかるように）
        bool small = keyH < 44;
        foreach (var def in _keys)
        {
            if (def.Main == null) continue;
            double size;
            if (def.Kind != KeyKind.Kana) size = Math.Max(10, keyH * 0.28);
            else if (def.Label.Length >= 4) size = Math.Max(10, keyH * 0.28);  // 「PQRS」「@#/&_」など
            else if (def.Label.Length >= 2) size = Math.Max(11, keyH * 0.34);  // 「ABC」など
            else size = keyH * (small ? 0.38 : 0.48); // 小さいキーでは上下の小さい文字と重ならないよう少し小さく
            def.Main.FontSize = size;
            foreach (var h in def.Hints)
            {
                h.Visibility = showHints ? Visibility.Visible : Visibility.Collapsed;
                // 小さいキーでは、上の字・真ん中の字・下の字が縦に収まる大きさにする（かなり小さくなる）
                h.FontSize = small ? Math.Max(4, keyH * 0.21) : Math.Max(9, keyH * 0.17);
                // 行の高さを字の大きさぴったりにして、上下の字をキーの端へ寄せる
                h.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                h.LineHeight = small ? h.FontSize : double.NaN;
                h.Margin = small ? new Thickness(keyH * 0.08, 1, keyH * 0.08, 1)
                    : new Thickness(keyH * 0.10, keyH * 0.03, keyH * 0.10, keyH * 0.03);
            }
        }
    }

    // ------------------------------------------------------------------ 設定の反映

    const double MinPanelWidth = 220, MinPanelHeight = 170;

    /// <summary>パネルの大きさを変え、キーの文字サイズを合わせる（width・height はパネル本体。ウィンドウは周りの帯の分だけ大きい）</summary>
    void ApplySize(double width, double height)
    {
        Width = width + _g * 2;
        Height = height + _g * 2;
        double cellW = (width - Pad * 2) / Cols;
        double cellH = (height - HeaderHeight - Pad) / Rows;
        _keyH = Math.Max(16, Math.Min(cellH, cellW * 0.9) - 6);
        ApplyFonts();
    }

    // ------------------------------------------------------------------ 右下のつまみで大きさを変える

    int? _resizeId;
    Point _resizeStartScreen;
    double _resizeStartW, _resizeStartH;
    ScaleTransform? _resizeScale;

    void BeginResize(int id, Point local)
    {
        if (_resizeId != null) return; // 2 本目の指は無視
        _resizeId = id;
        _resizeStartScreen = ScreenDip(local);
        _resizeStartW = Width - _g * 2;
        _resizeStartH = Height - _g * 2;
        // ドラッグ中はキーを並べ直さず、今の中身を拡大・縮小して見せる（100 個近い文字の測り直しが重い）。
        // 離したときに一度だけ本当の大きさで並べ直す
        _content.Width = _content.ActualWidth;
        _content.Height = _content.ActualHeight;
        _content.HorizontalAlignment = HorizontalAlignment.Left;
        _content.VerticalAlignment = VerticalAlignment.Top;
        _content.RenderTransform = _resizeScale = new ScaleTransform(1, 1);
        _content.NoLayoutClip = true;
        // ウィンドウの大きさを変えるのも重い（1 回 10ms 前後）ので、最初に届く範囲いっぱいまで広げておき、
        // ドラッグ中は中のパネルの大きさだけを変える
        _panelBorder.Width = _resizeStartW;
        _panelBorder.Height = _resizeStartH;
        _panelBorder.HorizontalAlignment = HorizontalAlignment.Left;
        _panelBorder.VerticalAlignment = VerticalAlignment.Top;
        _grip.HorizontalAlignment = HorizontalAlignment.Left;
        _grip.VerticalAlignment = VerticalAlignment.Top;
        PlaceGrip(_resizeStartW, _resizeStartH);
        // 広げるのは今の画面の右下まで（物理ピクセルで計算する。ほかの画面にはみ出すと、拡大率の違う画面では
        // Windows がウィンドウを動かしてしまう）
        _resizeMaxW = _resizeStartW; _resizeMaxH = _resizeStartH;
        var hwnd = new WindowInteropHelper(this).Handle;
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (Native.GetWindowRect(hwnd, out var rc)
            && Native.GetMonitorInfo(Native.MonitorFromWindow(hwnd, 2 /* NEAREST */), ref mi))
        {
            double scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            int right = Math.Max(rc.Right, mi.rcWork.Right), bottom = Math.Max(rc.Bottom, mi.rcWork.Bottom);
            Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, right - rc.Left, bottom - rc.Top,
                Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            _resizeMaxW = Math.Max(_resizeStartW, (right - rc.Left) / scale - _g * 2);
            _resizeMaxH = Math.Max(_resizeStartH, (bottom - rc.Top) / scale - _g * 2);
        }
        _dragSize = new Size(_resizeStartW, _resizeStartH);
        if (Perf) _perfClock.Restart();
    }

    Size _dragSize;
    double _resizeMaxW, _resizeMaxH;

    /// <summary>ドラッグ中、つまみをパネルの右下の角に置く（ウィンドウの角ではなく）</summary>
    void PlaceGrip(double w, double h) =>
        _grip.Margin = new Thickness(w + _g * 2 - _grip.Width, h + _g * 2 - _grip.Height, 0, 0);

    void ResizeTo(int id, Point local)
    {
        if (_resizeId != id) return;
        var p = ScreenDip(local);
        double w = Math.Clamp(_resizeStartW + (p.X - _resizeStartScreen.X), MinPanelWidth, Math.Max(MinPanelWidth, _resizeMaxW));
        double h = Math.Clamp(_resizeStartH + (p.Y - _resizeStartScreen.Y), MinPanelHeight, Math.Max(MinPanelHeight, _resizeMaxH));
        _pendingSize = new Size(Math.Round(w), Math.Round(h));
        _perfMoves++;
        RequestFrame();
    }

    // 指の動きは 1 秒に何百回も届くので、大きさ・位置の変更は画面の描画 1 回につき 1 回にまとめる
    Size? _pendingSize;
    Point? _pendingPos;
    bool _frameRequested;

    void RequestFrame()
    {
        if (_frameRequested) return;
        _frameRequested = true;
        CompositionTarget.Rendering += OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnFrame;
        _frameRequested = false;
        FlushPending();
    }

    void FlushPending()
    {
        if (_pendingSize is { } s)
        {
            _pendingSize = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (_resizeScale is { } sc)
            {
                _dragSize = s;
                _panelBorder.Width = s.Width;
                _panelBorder.Height = s.Height;
                PlaceGrip(s.Width, s.Height);
                if (Perf) _perfWinMs += sw.Elapsed.TotalMilliseconds;
                sc.ScaleX = (s.Width - Pad * 2) / Math.Max(1, _resizeStartW - Pad * 2);
                sc.ScaleY = (s.Height - Pad) / Math.Max(1, _resizeStartH - Pad);
            }
            else ApplySize(s.Width, s.Height);
            if (Perf) { UpdateLayout(); _perfApplyMs += sw.Elapsed.TotalMilliseconds; _perfApplies++; _perfMaxApply = Math.Max(_perfMaxApply, sw.Elapsed.TotalMilliseconds); }
        }
        if (_pendingPos is { } p) { _pendingPos = null; Left = p.X; Top = p.Y; }
    }

    // 調査用：環境変数 FLICKPANEL_PERF=1 のとき、サイズ変更の速さを perf.log に記録する
    static readonly bool Perf = Environment.GetEnvironmentVariable("FLICKPANEL_PERF") == "1";
    int _perfMoves, _perfApplies; double _perfApplyMs, _perfMaxApply, _perfWinMs;
    System.Diagnostics.Stopwatch _perfClock = new();

    void PerfReport()
    {
        if (!Perf) return;
        double total = _perfClock.Elapsed.TotalMilliseconds;
        try
        {
            File.AppendAllText(Path.Combine(SettingsStore.Dir, "perf.log"), string.Format(CultureInfo.InvariantCulture,
                "{0:HH:mm:ss} guard={1} pointer={2} moves={3} applied={4} in {5:0}ms ({6:0.0} fps) apply avg={7:0.0}ms max={8:0.0}ms size={9}x{10} win avg={11:0.0}ms\n",
                DateTime.Now, _g, AppContext.TryGetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport", out var ps) && ps,
                _perfMoves, _perfApplies, total, _perfApplies * 1000 / Math.Max(1, total),
                _perfApplyMs / Math.Max(1, _perfApplies), _perfMaxApply, Width, Height, _perfWinMs / Math.Max(1, _perfApplies)));
        }
        catch (IOException) { }
        _perfMoves = _perfApplies = 0; _perfApplyMs = _perfMaxApply = _perfWinMs = 0;
    }

    void EndResize(int id)
    {
        if (_resizeId != id) return;
        FlushPending();
        PerfReport();
        _resizeId = null;
        // 拡大・縮小の見せかけをやめて、本当の大きさで並べ直す
        _resizeScale = null;
        _content.RenderTransform = Transform.Identity;
        _content.NoLayoutClip = false;
        _content.Width = _content.Height = double.NaN;
        _content.HorizontalAlignment = HorizontalAlignment.Stretch;
        _content.VerticalAlignment = VerticalAlignment.Stretch;
        _panelBorder.Width = _panelBorder.Height = double.NaN;
        _panelBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
        _panelBorder.VerticalAlignment = VerticalAlignment.Stretch;
        _grip.HorizontalAlignment = HorizontalAlignment.Right;
        _grip.VerticalAlignment = VerticalAlignment.Bottom;
        _grip.Margin = new Thickness(0);
        ApplySize(_dragSize.Width, _dragSize.Height);
        _s.PanelWidth = Math.Round(Width - _g * 2);
        _s.PanelHeight = Math.Round(Height - _g * 2);
        SavePanelPosition();
    }

    /// <summary>パネル本体の左上（周りの帯を除く）を保存する</summary>
    void SavePanelPosition()
    {
        _s.PanelX = Math.Round(Left + _g);
        _s.PanelY = Math.Round(Top + _g);
        _store.Save(_s);
    }

    readonly Border _grip = new();
    const double GripSize = 24; // パネルの角から内側の当たり判定（DIP）。大きくすると改行キーの角を押したとき大きさが変わってしまう

    FrameworkElement BuildResizeGrip()
    {
        var grip = _grip;
        grip.HorizontalAlignment = HorizontalAlignment.Right;
        grip.VerticalAlignment = VerticalAlignment.Bottom;
        grip.Background = Brushes.Transparent; // 透明でも当たり判定あり
        grip.Cursor = Cursors.SizeNWSE;
        grip.ToolTip = "ドラッグで大きさを変更";
        grip.Child = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 22,6 L 6,22 M 22,12 L 12,22 M 22,18 L 18,22"),
            Stroke = Theme.HintText,
            StrokeThickness = 1.6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 2, 2), // ApplySettings で帯の幅だけ内側にずらす
        };
        Stylus.SetIsPressAndHoldEnabled(grip, false);
        grip.TouchDown += (_, e) => { e.Handled = true; e.TouchDevice.Capture(grip); BeginResize(e.TouchDevice.Id, e.GetTouchPoint(this).Position); };
        grip.TouchMove += (_, e) => { e.Handled = true; ResizeTo(e.TouchDevice.Id, e.GetTouchPoint(this).Position); };
        grip.TouchUp += (_, e) => { e.Handled = true; EndResize(e.TouchDevice.Id); grip.ReleaseTouchCapture(e.TouchDevice); };
        grip.MouseLeftButtonDown += (_, e) => { if (FromTouch(e)) return; e.Handled = true; grip.CaptureMouse(); BeginResize(MouseId, e.GetPosition(this)); };
        grip.MouseMove += (_, e) => { if (FromTouch(e)) return; ResizeTo(MouseId, e.GetPosition(this)); };
        grip.MouseLeftButtonUp += (_, e) => { if (FromTouch(e)) return; e.Handled = true; EndResize(MouseId); grip.ReleaseMouseCapture(); };
        // 指が画面の外に出た・ほかの何かに奪われた、でも途中の見せかけのまま残らないように
        grip.LostTouchCapture += (_, e) => EndResize(e.TouchDevice.Id);
        grip.LostMouseCapture += (_, _) => EndResize(MouseId);
        return grip;
    }

    void ApplySettings(FlickSettings s, bool reposition)
    {
        _s = s;
        // 周りの帯：パネル本体を内側に置き、右下のつまみは帯の上まで広げる（角ぎりぎりを押しても掴めるように）
        _g = s.GuardMargin;
        _panelBorder.Margin = new Thickness(_g);
        _grip.Width = _grip.Height = GripSize + Math.Max(_g, 12);
        if (_grip.Child is FrameworkElement gp) gp.Margin = new Thickness(0, 0, _g + 3, _g + 3);
        Point? hint = s.PanelX is { } px && s.PanelY is { } py ? new Point(px, py) : null;
        var wa = Native.WorkAreaDip(new WindowInteropHelper(this).Handle, hint);
        double width = s.PanelWidth ?? Math.Round(wa.Width * s.PanelWidthRatio);
        width = Math.Clamp(width, MinPanelWidth, wa.Width);
        double cellW = (width - Pad * 2) / Cols;
        double height = s.PanelHeight ?? Math.Round(HeaderHeight + Pad + cellW * 0.8 * Rows);
        height = Math.Clamp(height, MinPanelHeight, wa.Height);
        ApplySize(width, height);
        _panelBorder.Opacity = s.Opacity; // ウィンドウ全体に掛けると周りの帯が透明になりすぎて触れなくなる

        if (reposition)
        {
            double x = s.PanelX ?? wa.Left + (wa.Width - width) / 2;
            double y = s.PanelY ?? wa.Bottom - height - 8;
            // パネル本体が作業領域に収まるようにする（周りの帯ははみ出してよい）
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - width));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - height));
            Left = x - _g;
            Top = y - _g;
        }

        _debugText.Visibility = s.DebugOverlay ? Visibility.Visible : Visibility.Collapsed;
        if (s.DebugOverlay && string.IsNullOrEmpty(_debugText.Text))
            _debugText.Text = $"debug: tapMax={s.TapMaxDistance} verticalBias={s.VerticalBias} longPress={s.LongPressMs}ms";
    }

    // ------------------------------------------------------------------ キー操作（タッチ・マウス共通）

    void KeysTouchDown(object? sender, TouchEventArgs e)
    {
        e.Handled = true; // マウスへの昇格を止める（二重入力防止）
        e.TouchDevice.Capture(_keysHost);
        BeginGesture(e.TouchDevice.Id, e.GetTouchPoint(_keysHost).Position);
    }

    void KeysTouchMove(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        MoveGesture(e.TouchDevice.Id, e.GetTouchPoint(_keysHost).Position);
    }

    void KeysTouchUp(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        EndGesture(e.TouchDevice.Id, e.GetTouchPoint(_keysHost).Position);
        _keysHost.ReleaseTouchCapture(e.TouchDevice);
    }

    void KeysMouseDown(object? sender, MouseButtonEventArgs e)
    {
        if (FromTouch(e)) return; // タッチから昇格したマウスは無視
        e.Handled = true;
        _keysHost.CaptureMouse();
        BeginGesture(MouseId, e.GetPosition(_keysHost));
    }

    void KeysMouseMove(object? sender, MouseEventArgs e)
    {
        if (FromTouch(e)) return;
        MoveGesture(MouseId, e.GetPosition(_keysHost));
    }

    void KeysMouseUp(object? sender, MouseButtonEventArgs e)
    {
        if (FromTouch(e)) return;
        e.Handled = true;
        EndGesture(MouseId, e.GetPosition(_keysHost));
        _keysHost.ReleaseMouseCapture();
    }

    (KeyDef def, Point center, Size cell) KeyAt(Point p)
    {
        double cw = _keysHost.ActualWidth / Cols, ch = _keysHost.ActualHeight / Rows;
        int c = Math.Clamp((int)Math.Floor(p.X / cw), 0, Cols - 1);
        int r = Math.Clamp((int)Math.Floor(p.Y / ch), 0, Rows - 1);
        if (c == Cols - 1)
        {
            // 右の列は高さがキーごとに違う
            double unit = ch / Units;
            for (r = 0; r < Rows - 1; r++)
            {
                var (s, n) = RowUnits(r, c);
                if (p.Y < (s + n) * unit) break;
            }
            var (start, span) = RowUnits(r, c);
            return (_keys[r, c], new Point(cw * (c + 0.5), unit * (start + span / 2.0)), new Size(cw, unit * span));
        }
        return (_keys[r, c], new Point(cw * (c + 0.5), ch * (r + 0.5)), new Size(cw, ch));
    }

    void BeginGesture(int id, Point p)
    {
        CancelGesture(id);
        var (def, center, cell) = KeyAt(p);
        if (!def.Enabled) return;

        var g = new Gesture
        {
            Id = id, Key = def, Kana = def.Kana, Start = p, Current = p,
            KeyCenter = center, Cell = cell, StartTime = DateTime.UtcNow,
        };
        _gestures[id] = g;
        def.Element.Background = Theme.Pressed;

        if (g.Kana != null)
        {
            g.Timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_s.LongPressMs) };
            g.Timer.Tick += (_, _) =>
            {
                g.Timer!.Stop();
                if (!_gestures.ContainsKey(g.Id) || g.Flicking) return;
                g.LongPress = true;
                ShowPopup(g);
            };
            g.Timer.Start();
        }
        else if (def.Kind == KeyKind.Hide)
        {
            // 隠すキーは指を離してから動かす（触れた瞬間に消すと、離したときのタッチが後ろのウィンドウに当たり、
            // そちらにフォーカスが移ってしまう）→ EndGesture
        }
        else if (def.Kind == KeyKind.Enter)
        {
            // 改行キー：すぐ離せば Enter（送信・確定）→ EndGesture。長押しなら Shift+Enter（送信せずに行を変える）
            g.Timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_s.EnterLongPressMs) };
            g.Timer.Tick += (_, _) =>
            {
                g.Timer!.Stop();
                if (!_gestures.ContainsKey(g.Id)) return;
                g.LongPress = true;
                def.Element.Background = Theme.Accent; // 長押しが効いたことを色で知らせる
                InsertNewline();
            };
            g.Timer.Start();
        }
        else
        {
            RunFunctionKey(def.Kind);
            if (def.Repeat)
            {
                g.Timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_s.RepeatDelayMs) };
                g.Timer.Tick += (_, _) =>
                {
                    g.Timer!.Interval = TimeSpan.FromMilliseconds(_s.RepeatIntervalMs);
                    RunFunctionKey(def.Kind);
                };
                g.Timer.Start();
            }
        }
    }

    void MoveGesture(int id, Point p)
    {
        if (!_gestures.TryGetValue(id, out var g) || g.Kana == null) return;
        Track(g, p);
        if (!g.Flicking && !g.LongPress && Distance(g.Start, p) >= _s.TapMaxDistance)
        {
            g.Flicking = true;
            g.Timer?.Stop();
        }
        if (g.Flicking || g.LongPress) ShowPopup(g);
    }

    void EndGesture(int id, Point p)
    {
        if (!_gestures.TryGetValue(id, out var g)) return;
        _gestures.Remove(id);
        g.Timer?.Stop();
        g.Key.Element.Background = g.Key.NormalBg;
        if (_popupOwner == id) { _popup.HidePopup(); _popupOwner = int.MinValue; }

        if (g.Kana == null)
        {
            if (g.Key.Kind == KeyKind.Hide)
            {
                // 指を離したあとのタッチ処理が終わるまで少し待ってから消す
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                t.Tick += (_, _) => { t.Stop(); RunFunctionKey(KeyKind.Hide); };
                t.Start();
            }
            else if (g.Key.Kind == KeyKind.Enter && !g.LongPress)
            {
                RunFunctionKey(KeyKind.Enter);
            }
            return;
        }
        Track(g, p);
        var dir = Select(g);
        var output = g.Kana.Get(dir) ?? g.Kana.Center;
        Commit(output);
        Report(g, dir, output);
    }

    void CancelGesture(int id)
    {
        if (!_gestures.TryGetValue(id, out var g)) return;
        _gestures.Remove(id);
        g.Timer?.Stop();
        g.Key.Element.Background = g.Key.NormalBg;
        if (_popupOwner == id) { _popup.HidePopup(); _popupOwner = int.MinValue; }
    }

    /// <summary>
    /// 今の指の位置で選ばれる方向。表示中の候補と、離したときの入力は必ずこの関数で決める。
    /// 起点からのフリック方向が基本（「前の感度」版は、長押しポップアップ中だけ指に最も近いタイル）。
    /// </summary>
    FlickDirection Select(Gesture g)
    {
        var k = g.Kana!;
        double dx = g.Current.X - g.Start.X, dy = g.Current.Y - g.Start.Y;
#if CLASSIC_FLICK
        // 「前の感度」版（-p:ClassicFlick=true）：長押し中は指に最も近いタイル、それ以外は離した位置だけで決める
        if (g.LongPress)
            return FlickJudge.NearestTile(g.Current.X - g.KeyCenter.X, g.Current.Y - g.KeyCenter.Y,
                g.Cell.Width, g.Cell.Height, k.Has);
#else
        // 一度でも払った（tapMaxDistance 以上動いた）のに、離す瞬間に指が起点の近くへ戻っていたら、
        // いちばん遠くまで払った向きを使う（上下に払ったのに真ん中の文字になる、を防ぐ）。
        // 長押しポップアップ中は、指を戻して真ん中を選び直せるように今の位置だけで決める
        if (!g.LongPress && g.Flicking && Math.Sqrt(dx * dx + dy * dy) < _s.TapMaxDistance)
        {
            dx = g.Peak.X - g.Start.X;
            dy = g.Peak.Y - g.Start.Y;
        }
        // 長押しポップアップ中も、タイルまで指を運ばなくても払った向きで選ぶ（短く払っても上下左右になる）。
#endif
        // 文字のない方向に払ったら、文字のある方向のうち近いものにする（何も入らない、をなくす）
        return FlickJudge.Resolve(FlickJudge.Judge(dx, dy, _s), dx, dy, k.Has);
    }

    static void Track(Gesture g, Point p)
    {
        g.Current = p;
        double d = Distance(g.Start, p);
        if (d > g.PeakDistance) { g.PeakDistance = d; g.Peak = p; }
    }

    void ShowPopup(Gesture g)
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget == null) return;
        var dev = _keysHost.PointToScreen(g.KeyCenter);
        var dip = src.CompositionTarget.TransformFromDevice.Transform(dev);
        double keyH = Math.Min(g.Cell.Height, g.Cell.Width * 0.9);
        _popup.ShowFor(g.Kana!, Select(g), dip, g.Cell, keyH * 0.42);
        _popupOwner = g.Id;
    }

    static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // ------------------------------------------------------------------ 入力

    /// <summary>
    /// true（既定）：かなをひらがなのまま直接入れ、パネルの候補バーで変換する（Gboard と同じ）。
    /// false：かなをローマ字で送り、変換は Microsoft IME に任せる（候補バーは使わない）。
    /// </summary>
    bool OwnConversion => !_s.UseImeComposition;

    static readonly HashSet<string> KanaPunct = ["、", "。", "？", "！", "・"];

    void Commit(KanaOutput o)
    {
        var fg = Native.GetForegroundWindow();
        if (fg != _lastWindow) ForgetLast(); // 別のアプリに移ったら、前のアプリの文字はもう触らない
        _lastKana = null;
        _lastLetter = null;

        // かな面の句読点（、。？！・）も、Gboard と同じく未確定の読みの続きにする（そこで確定しない）
        bool kanaPunct = OwnConversion && !o.IsKana && _baseMode == Mode.Kana && !_numberMode && KanaPunct.Contains(o.Label);
        if (kanaPunct)
        {
            if (_convIndex >= 0) Finish();
            if (_comp.IsEmpty) ImeControl.CloseNow();
            KeySender.SendUnicode(o.Label);
            _comp.Append(o.Label);
            _shown = _comp.Reading; // 読みの途中（← で戻った所）に入ることもある
        }
        else if (o.IsKana && o.Kind == OutputKind.Romaji)
        {
            if (OwnConversion)
            {
                if (_convIndex >= 0) Finish(); // 変換中に次のかな → いまの候補で確定して続ける
                if (_comp.IsEmpty) ImeControl.CloseNow(); // IME に横取りされないように
                KeySender.SendUnicode(o.Label);
                _comp.Append(o.Label);
                _shown = _comp.Reading;
                Trace($"kana {o.Label}");
            }
            else
            {
                KeySender.SendRomaji(o.Data);
            }
            _lastKana = o.Label;
        }
        else
        {
            if (_convIndex >= 0) Finish();
            KeySender.Send(o);
            if (AlphaLayout.ToggleCase(o.Label) != null) _lastLetter = o.Label;
            ClearComposition(); // 記号・英字を入れたら読みの追跡は終わり
        }
        _lastWindow = fg;
        RefreshCandidates();
    }

    /// <summary>直前の文字の記憶と、未確定の読みを忘れる（確定・カーソル移動・面の切り替えなど）</summary>
    void ForgetLast()
    {
        _lastKana = null;
        _lastLetter = null;
        if (!_comp.IsEmpty)
        {
            ClearComposition();
            RefreshCandidates();
        }
    }

    void ClearComposition()
    {
        Trace("clear");
        _comp.Clear();
        _shown = "";
        _convIndex = -1;
    }

    /// <summary>いま表示している文字（読み or 選んだ候補）で確定する。キーは送らない。</summary>
    void Finish()
    {
        ClearComposition();
        RefreshCandidates();
    }

    /// <summary>入力先に入っている _shown を Backspace で消して text に置き換える。</summary>
    void Trace(string what)
    {
        if (!_s.LogGestures) return;
        try
        {
            File.AppendAllText(Path.ChangeExtension(_store.LogPath, ".trace.txt"),
                $"{DateTime.Now:HH:mm:ss.fff} {what} comp=[{_comp.Reading}] shown=[{_shown}] conv={_convIndex}\n");
        }
        catch (IOException) { }
    }

    void ReplaceShown(string text)
    {
        Trace($"replace -> [{text}]");
        // ← で読みの途中に戻っていたら、まず読みの末尾までカーソルを戻す（Backspace で読みを丸ごと消すため）
        for (int i = _comp.AfterCaret; i > 0; i--) KeySender.SendKey(Native.VK_RIGHT, pauseAfterMs: 15);
        _comp.MoveToEnd();
        int n = new System.Globalization.StringInfo(_shown).LengthInTextElements;
        // 一気に送るとメモ帳などが取りこぼすので、1 キーずつ少し間を空ける
        for (int i = 0; i < n; i++) KeySender.SendKey(Native.VK_BACK, pauseAfterMs: 25);
        KeySender.SendUnicode(text, pauseAfterMs: 25);
        _shown = text;
    }

    /// <summary>パネル以外がクリックされた・物理キーボードが打たれた（キャレットが動いたかもしれない）</summary>
    public void OnOutsideInput()
    {
        if (_comp.IsEmpty && _lastKana == null && _lastLetter == null) return;
        Trace("outside input");
        ForgetLast();
    }

    void RunFunctionKey(KeyKind kind)
    {
        switch (kind)
        {
            case KeyKind.Backspace:
                _lastKana = null;
                _lastLetter = null;
                KeySender.SendKey(Native.VK_BACK);
                // 読みの先頭より前を消した（カーソルが読みの先頭にあった）ときも、読みの追跡はやめる
                if (Native.GetForegroundWindow() != _lastWindow || _convIndex >= 0 || !OwnConversion || _comp.Caret == 0)
                {
                    ClearComposition();
                }
                else
                {
                    _comp.Backspace();
                    _shown = _comp.Reading;
                }
                RefreshCandidates();
                break;
            case KeyKind.Hide:
                ForgetLast();
                HidePanel(restoreFocus: true);
                break;
            case KeyKind.Left:
            case KeyKind.Right:
                MoveCaret(kind == KeyKind.Left);
                break;
            case KeyKind.Space:
                // 読みがあれば「変換」：押すたびに次の候補に置き換える
                if (OwnConversion && !_comp.IsEmpty && _cands.Count > 0 && Native.GetForegroundWindow() == _lastWindow)
                {
                    _convIndex = (_convIndex + 1) % _cands.Count;
                    ReplaceShown(_cands[_convIndex]);
                    _lastKana = null;
                    HighlightCandidate();
                    break;
                }
                ForgetLast();
                // かな面は Space キー（IME オンなら全角スペース）。英字・数字面は半角スペース
                if (_baseMode == Mode.Kana && !_numberMode) KeySender.SendKey(Native.VK_SPACE);
                else KeySender.SendUnicode(" ");
                break;
            case KeyKind.Enter:
                // 読みがあれば「確定」：キーは送らず、いま入っている文字で確定する
                if (OwnConversion && !_comp.IsEmpty) { _lastKana = null; Finish(); break; }
                ForgetLast();
                KeySender.SendKey(Native.VK_RETURN);
                break;
            case KeyKind.Dakuten: ApplyDakuten(); break;
            case KeyKind.CaseToggle: ApplyCaseToggle(); break;
            case KeyKind.NumberMode:
                ForgetLast();
                _numberMode = !_numberMode;
                ApplyLayout();
                if (!_numberMode && _baseMode == Mode.Kana && !OwnConversion) _ = EnsureImeOnAsync();
                break;
            case KeyKind.ModeToggle:
                ForgetLast();
                // あいう → abc → 数字・記号 → あいう
                if (_numberMode) { _numberMode = false; _baseMode = Mode.Kana; }
                else if (_baseMode == Mode.Kana) _baseMode = Mode.Alpha;
                else _numberMode = true;
                ApplyLayout();
                if (_baseMode == Mode.Kana && !OwnConversion) _ = EnsureImeOnAsync();
                break;
        }
    }

    /// <summary>
    /// ← →：読みの途中にいる間は確定せず、読みの中でカーソルを動かす（戻った所の文字に ゛゜小 を付けられる）。
    /// 読みの外へ出るとき・変換中・別のアプリに移っていたときは、今までどおり確定して動かす
    /// </summary>
    void MoveCaret(bool left)
    {
        bool inside = OwnConversion && !_comp.IsEmpty && _convIndex < 0
            && Native.GetForegroundWindow() == _lastWindow
            && (left ? _comp.MoveLeft() : _comp.MoveRight());
        if (!inside) ForgetLast();
        KeySender.SendKey(left ? Native.VK_LEFT : Native.VK_RIGHT);
        if (inside)
        {
            _lastKana = _comp.BeforeCaret; // ゛゜小 はカーソルの直前の文字に付く
            _lastLetter = null;
            Trace(left ? "caret left" : "caret right");
        }
    }

    /// <summary>
    /// 改行キーの長押し：送信せずに行を変える（Shift+Enter。チャットやブラウザの入力欄で Enter が送信になる所でも改行できる）。
    /// 打ちかけの読みは今の文字で確定してから。
    /// </summary>
    void InsertNewline()
    {
        Trace("newline (Shift+Enter)");
        if (OwnConversion && !_comp.IsEmpty) Finish();
        ForgetLast();
        KeySender.SendShiftEnter();
    }

    /// <summary>範囲を選ぶスクリーンショット（Win+Shift+S）を起動する</summary>
    void StartScreenSnip()
    {
        FinishForShortcut();
        KeySender.SendWinShiftS();
    }

    /// <summary>ショートカットを送る前に、入力中の読みを確定して、続きの入力（濁点など）の対象から外す</summary>
    void FinishForShortcut()
    {
        if (_convIndex >= 0 || !_comp.IsEmpty) Finish();
        _lastKana = null;
        _lastLetter = null;
    }

    const string CopyIcon = "", PasteIcon = "";

    /// <summary>上の帯に置く丸いアイコンのボタン（マイク・はさみと同じ見た目）</summary>
    Border IconButton(string icon, string tip, Action tap)
    {
        var b = new Border
        {
            Child = new TextBlock
            {
                Text = icon,
                FontFamily = IconFont,
                FontSize = 16,
                Foreground = Theme.KeyText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Width = 44,
            Height = TitleBarHeight - 4,
            CornerRadius = new CornerRadius((TitleBarHeight - 4) / 2),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = tip,
        };
        OnTap(b, tap);
        return b;
    }

    /// <summary>かな面に戻ったとき、IME が OFF ならローマ字のまま入ってしまうので ON にする。</summary>
    static async Task EnsureImeOnAsync()
    {
        if (ImeControl.IsOpen() == false) await ImeControl.ToggleAsync();
    }

    void ApplyCaseToggle()
    {
        if (_lastLetter == null || Native.GetForegroundWindow() != _lastWindow) { ForgetLast(); return; }
        var next = AlphaLayout.ToggleCase(_lastLetter);
        if (next == null) return;
        KeySender.SendKey(Native.VK_BACK);
        KeySender.SendUnicode(next);
        _lastLetter = next;
    }

    void ApplyDakuten()
    {
        // 直前に入れた文字がわからない（入力欄を指で触ってカーソルを動かした・別のアプリに移った など）ときは、
        // 入力先のアプリにカーソル直前の文字を聞いて、それを置き換える
        if (_lastKana == null || Native.GetForegroundWindow() != _lastWindow)
        {
            _lastKana = null;
            if (OwnConversion) _ = ApplyDakutenAtCaretAsync();
            return;
        }
        var next = DakutenCycle.NextOf(_lastKana);
        if (next == null) return;
        if (OwnConversion)
        {
            KeySender.SendKey(Native.VK_BACK);
            KeySender.SendUnicode(next);
            _comp.ReplaceLast(next);
            _shown = _comp.Reading;
            Trace($"dakuten {next}");
        }
        else
        {
            // IME が OFF だと Backspace でローマ字 1 文字しか消えず文字化けするので何もしない
            if (ImeControl.IsOpen() == false) { _lastKana = null; return; }
            KeySender.SendKey(Native.VK_BACK);
            KeySender.SendRomaji(Romaji.Of(next));
        }
        _lastKana = next;
        RefreshCandidates();
        if (_s.DebugOverlay) _debugText.Text = $"゛゜小 → 「{next}」";
    }

    bool _dakutenBusy;

    /// <summary>カーソルの直前の文字をアプリから読み、゛゜小 の次の形に置き換える（読みの追跡の外）</summary>
    async Task ApplyDakutenAtCaretAsync()
    {
        if (_dakutenBusy) return; // 連打で二重に置き換えない
        _dakutenBusy = true;
        try
        {
            var fg = Native.GetForegroundWindow();
            var before = await TextCaret.CharBeforeCaretAsync();
            if (before == null || Native.GetForegroundWindow() != fg) return;
            var next = DakutenCycle.NextOf(before);
            if (next == null) return;
            Trace($"dakuten at caret {before} -> {next}");
            if (!_comp.IsEmpty || _convIndex >= 0) Finish(); // 前の読みはもう触らない
            ImeControl.CloseNow(); // IME に横取りされないように
            KeySender.SendKey(Native.VK_BACK);
            KeySender.SendUnicode(next);
            // 続けて押したときは、いま入れた文字をそのまま次の形にする
            _lastKana = next;
            _lastWindow = fg;
            if (_s.DebugOverlay) _debugText.Text = $"゛゜小 → 「{next}」";
        }
        finally { _dakutenBusy = false; }
    }

    // ------------------------------------------------------------------ 変換候補バー

    readonly Composition _comp = new();
    readonly ConversionService _conversion = new();
    readonly StackPanel _candPanel = new() { Orientation = Orientation.Horizontal };
    readonly ScrollViewer _candScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        PanningMode = PanningMode.None,
        Focusable = false, // フォーカスを取ると入力先アプリから前面を奪ってしまう
        IsTabStop = false,
    };
    readonly TextBlock _candMore = new();
    int _candSeq;
    string _shown = "";            // 入力先に入れてある、まだ置き換えられる文字（読み or 選んだ候補）
    List<string> _cands = [];      // いま候補バーに出ている候補
    int _convIndex = -1;           // 空白キーで選んでいる候補の番号（-1 = 変換していない）

    FrameworkElement BuildCandidateBar()
    {
        _candScroll.Content = _candPanel;

        // 右端のボタン：候補の一覧を開く／閉じる（iPad・Gboard と同じ）
        _candMore.Text = ChevronDown;
        _candMore.FontFamily = IconFont;
        _candMore.FontSize = 16;
        _candMore.Foreground = Theme.KeyText;
        _candMore.Background = Brushes.Transparent;
        _candMore.Padding = new Thickness(14, 0, 10, 0);
        _candMore.VerticalAlignment = VerticalAlignment.Center;
        _candMore.Visibility = Visibility.Collapsed;
        OnTap(_candMore, () => { if (_candListOpen) CloseCandidateList(); else OpenCandidateList(); });
        var grid = new Grid { Height = CandBarHeight };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_candMore, 1);
        grid.Children.Add(_candScroll);
        grid.Children.Add(_candMore);
        return new Border
        {
            Child = grid,
            BorderBrush = Theme.FuncKey,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(0, 0, 0, 2),
        };
    }

    // ------------------------------------------------------------------ 音声入力（左上のマイクボタン）

    const string MicIcon = "";
    VoiceInput? _voiceInput;
    VoiceInput _voice => _voiceInput ??= CreateVoice();
    readonly Border _micButton = new();
    const string SnipIcon = ""; // はさみ（切り取り）
    readonly Border _snipButton = new();
    readonly TextBlock _voiceText = new();

    void BuildMicButton()
    {
        _micButton.Child = new TextBlock
        {
            Text = MicIcon,
            FontFamily = IconFont,
            FontSize = 16,
            Foreground = Theme.KeyText,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _micButton.Width = 44;
        _micButton.Height = TitleBarHeight - 4;
        _micButton.CornerRadius = new CornerRadius((TitleBarHeight - 4) / 2);
        _micButton.Background = Brushes.Transparent;
        _micButton.VerticalAlignment = VerticalAlignment.Center;
        _micButton.ToolTip = "音声入力（Windows の音声入力 Win+H を呼び出します）";
        OnTap(_micButton, () =>
        {
            if (_s.WindowsVoiceTyping) StartWindowsVoiceTyping();
            else _ = _voice.ToggleAsync();
        });

        // マイクの隣：範囲を選ぶスクリーンショット（Win+Shift+S）
        _snipButton.Child = new TextBlock
        {
            Text = SnipIcon,
            FontFamily = IconFont,
            FontSize = 16,
            Foreground = Theme.KeyText,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _snipButton.Width = 44;
        _snipButton.Height = TitleBarHeight - 4;
        _snipButton.CornerRadius = new CornerRadius((TitleBarHeight - 4) / 2);
        _snipButton.Background = Brushes.Transparent;
        _snipButton.VerticalAlignment = VerticalAlignment.Center;
        _snipButton.Margin = new Thickness(4, 0, 0, 0);
        _snipButton.ToolTip = "範囲を選んでスクリーンショット（Win+Shift+S）";
        OnTap(_snipButton, StartScreenSnip);

        _voiceText.Foreground = Theme.HintText;
        _voiceText.FontFamily = Theme.Font;
        _voiceText.FontSize = 13;
        _voiceText.VerticalAlignment = VerticalAlignment.Center;
        _voiceText.Margin = new Thickness(6, 0, 0, 0);
        _voiceText.TextTrimming = TextTrimming.CharacterEllipsis;
        _voiceText.MaxWidth = 220;
    }

    VoiceInput CreateVoice()
    {
        var v = new VoiceInput(Dispatcher, online: () => _s.OnlineVoice);
        v.StateChanged += on =>
        {
            _micButton.Background = on ? Theme.Accent : Brushes.Transparent;
            if (_micButton.Child is TextBlock t) t.Foreground = on ? Theme.SelectedText : Theme.KeyText;
            _voiceText.Foreground = Theme.HintText;
            _voiceText.Text = on ? "話してください…" : "";
            if (on) { _voiceText.ToolTip = null; _micButton.ToolTip = "音声入力（もう一度押すか、3 秒話さないと止まります）"; }
        };
        v.Partial += text => _voiceText.Text = text;
        v.Final += InsertVoiceText;
        v.Error += (msg, detail) =>
        {
            _voiceText.Foreground = Theme.Accent;
            _voiceText.Text = msg; // 詳しい手順はマイクボタン・この文に指を置くと出る
            _voiceText.ToolTip = detail;
            _micButton.ToolTip = detail;
        };
        return v;
    }

    /// <summary>
    /// Windows の音声入力（Win+H）を呼び出す。聞き取りと文字の入力は Windows が行う。
    /// 打ちかけの読みは先に確定しておく（音声で入った文字を置き換え対象にしないため）。
    /// </summary>
    void StartWindowsVoiceTyping()
    {
        if (_convIndex >= 0 || !_comp.IsEmpty) Finish();
        _lastKana = null;
        _lastLetter = null;
        KeySender.SendWinH();
    }

    /// <summary>聞き取った文を入力先にそのまま入れる（変換はしない。音声認識が漢字まで出す）</summary>
    void InsertVoiceText(string text)
    {
        if (_convIndex >= 0 || !_comp.IsEmpty) Finish(); // 打ちかけの読みはそのまま確定
        _lastKana = null;
        _lastLetter = null;
        ImeControl.CloseNow(); // IME に横取りされないように
        KeySender.SendUnicode(text);
        _lastWindow = Native.GetForegroundWindow();
        _voiceText.Text = "話してください…";
    }

    // ------------------------------------------------------------------ 候補の一覧（右上のボタンで開く）

    const string ChevronDown = "", ChevronUp = "";
    static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    readonly ScrollViewer _candListScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        PanningMode = PanningMode.None, // スクロールは自前（指でなぞる）。タップと区別するため
        Focusable = false,
        IsTabStop = false,
        Visibility = Visibility.Collapsed,
        Background = Theme.PanelBg,
    };
    readonly WrapPanel _candListPanel = new();
    bool _candListOpen;
    Point? _listDown;        // 押した位置（null = 押していない）
    double _listDownOffset;  // 押したときのスクロール位置
    bool _listDragged;

    FrameworkElement BuildCandidateList()
    {
        _candListScroll.Content = _candListPanel;
        _candListScroll.TouchDown += (_, e) => { e.Handled = true; e.TouchDevice.Capture(_candListScroll); ListDown(e.GetTouchPoint(_candListScroll).Position); };
        _candListScroll.TouchMove += (_, e) => { e.Handled = true; ListMove(e.GetTouchPoint(_candListScroll).Position); };
        _candListScroll.TouchUp += (_, e) => { e.Handled = true; _candListScroll.ReleaseTouchCapture(e.TouchDevice); ListUp(e.GetTouchPoint(_candListScroll).Position); };
        _candListScroll.MouseLeftButtonDown += (_, e) => { if (FromTouch(e)) return; e.Handled = true; _candListScroll.CaptureMouse(); ListDown(e.GetPosition(_candListScroll)); };
        _candListScroll.MouseMove += (_, e) => { if (FromTouch(e)) return; ListMove(e.GetPosition(_candListScroll)); };
        _candListScroll.MouseLeftButtonUp += (_, e) => { if (FromTouch(e)) return; e.Handled = true; _candListScroll.ReleaseMouseCapture(); ListUp(e.GetPosition(_candListScroll)); };
        return _candListScroll;
    }

    void ListDown(Point p)
    {
        _listDown = p;
        _listDownOffset = _candListScroll.VerticalOffset;
        _listDragged = false;
    }

    void ListMove(Point p)
    {
        if (_listDown is not { } d) return;
        double dy = p.Y - d.Y;
        if (Math.Abs(dy) > 8) _listDragged = true;
        if (_listDragged) _candListScroll.ScrollToVerticalOffset(_listDownOffset - dy);
    }

    void ListUp(Point p)
    {
        if (_listDown == null) return;
        _listDown = null;
        if (_listDragged) return;
        // なぞらずに離した → その位置の候補を選ぶ
        for (var hit = _candListPanel.InputHitTest(_candListScroll.TranslatePoint(p, _candListPanel)) as DependencyObject;
             hit != null; hit = VisualTreeHelper.GetParent(hit))
        {
            if (hit is Border { Tag: string text })
            {
                CloseCandidateList();
                SelectCandidate(text);
                return;
            }
        }
    }

    void OpenCandidateList()
    {
        if (_cands.Count == 0) return;
        _candListOpen = true;
        FillCandidateList();
        _candListScroll.Visibility = Visibility.Visible;
        _candMore.Text = ChevronUp;
    }

    void CloseCandidateList()
    {
        if (!_candListOpen) return;
        _candListOpen = false;
        _candListScroll.Visibility = Visibility.Collapsed;
        _candMore.Text = ChevronDown;
    }

    /// <summary>候補を 1 行 4 つ（長い語は 2 つ分）の表に並べる</summary>
    void FillCandidateList()
    {
        _candListPanel.Children.Clear();
        double width = Math.Max(100, _keysHost.ActualWidth);
        double unit = Math.Floor(width / 4);
        double font = Math.Clamp(_keyH * 0.34, 14, 26);
        foreach (var text in _cands)
        {
            var t = new TextBlock
            {
                Text = text,
                FontFamily = Theme.Font,
                FontSize = font,
                Foreground = Theme.KeyText,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            int span = Math.Min(4, (int)Math.Ceiling((t.DesiredSize.Width + 16) / unit));
            _candListPanel.Children.Add(new Border
            {
                Tag = text,
                Child = t,
                Width = unit * Math.Max(1, span),
                Height = Math.Max(36, _keyH * 0.8),
                Background = Brushes.Transparent,
                BorderBrush = Theme.FuncKey,
                BorderThickness = new Thickness(0, 0, 0, 1),
            });
        }
        _candListScroll.ScrollToVerticalOffset(0);
    }

    /// <summary>
    /// このマウス操作は、指・ペンの操作から Windows が作ったものか（指の操作は Touch イベントで別に処理するので、
    /// これを無視しないと 1 回のタップで 2 回入力される）。
    /// WPF の印（StylusDevice）が付かないことがあるので、Windows がマウスのメッセージに付ける印（0xFF5157xx）も見る
    /// </summary>
    static bool FromTouch(MouseEventArgs e)
    {
        if (e.StylusDevice != null) return true;
        long info = Native.GetMessageExtraInfo().ToInt64();
        return (info & 0xFFFFFF00) == 0xFF515700;
    }

    /// <summary>タップ（指・マウス）で動く要素にする。押した瞬間に入力先のフォーカスは動かない。</summary>
    static void OnTap(UIElement e, Action action)
    {
        e.TouchDown += (_, a) => { a.Handled = true; };
        e.TouchUp += (_, a) => { a.Handled = true; action(); };
        e.MouseLeftButtonDown += (_, a) => { if (!FromTouch(a)) a.Handled = true; };
        e.MouseLeftButtonUp += (_, a) => { if (!FromTouch(a)) { a.Handled = true; action(); } };
    }

    /// <summary>今の読みから候補を作り直す（入力のたびに呼ぶ。古い結果は捨てる）</summary>
    async void RefreshCandidates()
    {
        int seq = ++_candSeq;
        UpdateComposingLabels();
        if (_comp.IsEmpty || !_conversion.Available || !OwnConversion)
        {
            ShowCandidates([]);
            return;
        }
        if (_convIndex >= 0) return; // 変換中は候補を出したまま
        var list = await _conversion.GetCandidatesAsync(_comp.Reading);
        if (seq != _candSeq) return; // その間に次の文字が入った
        ShowCandidates(list);
    }

    void HighlightCandidate()
    {
        for (int i = 0; i < _candPanel.Children.Count; i++)
        {
            if (_candPanel.Children[i] is not Border b) continue;
            bool sel = i == _convIndex;
            b.Background = sel ? Theme.Accent : Brushes.Transparent;
            if (b.Child is TextBlock t) t.Foreground = sel ? Theme.SelectedText : Theme.KeyText;
            if (sel) b.BringIntoView();
        }
    }

    void ShowCandidates(List<string> list)
    {
        _cands = list;
        _candPanel.Children.Clear();
        double font = Math.Clamp(_keyH * 0.34, 14, 26);
        foreach (var text in list)
        {
            var t = new TextBlock
            {
                Text = text,
                FontFamily = Theme.Font,
                FontSize = font,
                Foreground = Theme.KeyText,
                Background = Brushes.Transparent,
                Padding = new Thickness(12, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var cell = new Border
            {
                Child = t,
                Background = Brushes.Transparent,
                BorderBrush = Theme.FuncKey,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Height = CandBarHeight - 6,
            };
            OnTap(cell, () => SelectCandidate(text));
            _candPanel.Children.Add(cell);
        }
        _candScroll.ScrollToHorizontalOffset(0);
        _candScroll.UpdateLayout();
        _candMore.Visibility = list.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_candListOpen) { if (list.Count == 0) CloseCandidateList(); else FillCandidateList(); }
    }

    /// <summary>
    /// 候補を選んだ：入力先に入れてある読み（または変換中の候補）を Backspace で消し、候補に置き換えて確定する。
    /// </summary>
    void SelectCandidate(string text)
    {
        if (_comp.IsEmpty) return;
        if (Native.GetForegroundWindow() != _lastWindow) { ForgetLast(); return; } // 別のアプリの文字は消さない
        ReplaceShown(text);
        _lastKana = null;
        _lastLetter = null;
        Finish();
        if (_s.DebugOverlay) _debugText.Text = $"候補 → 「{text}」";
    }

    /// <summary>読みがあるあいだは 空白→変換、改行→確定 と表示する（Gboard・iPad と同じ）</summary>
    void UpdateComposingLabels()
    {
        bool composing = !_comp.IsEmpty;
        foreach (var def in _keys)
        {
            if (def?.Main == null) continue;
            if (def.Kind == KeyKind.Space) def.Main.Text = composing ? "変換" : "空白";
            else if (def.Kind == KeyKind.Enter) def.Main.Text = composing ? "確定" : "改行";
        }
    }

    // ------------------------------------------------------------------ 隠す（タスクトレイから再表示）

    /// <summary>
    /// 入力欄（pt：物理ピクセル）と別の画面にパネルがあったら、その画面の下中央に移す。
    /// タッチモニターを 2 台目の画面としてつないだときに、触った側の画面に出すため。
    /// 同じ画面なら、ユーザーが置いた位置のまま動かさない。
    /// </summary>
    public void MoveToMonitorOf(Native.POINT pt)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var target = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
        if (target == IntPtr.Zero) return;
        if (target == Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST))
        {
            EnsureOnScreen(); // 同じ画面：置いた位置のまま。ただし画面からはみ出していたら中に戻す
            return;
        }
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(target, ref mi)) return;
        var work = mi.rcWork;
        void Place()
        {
            if (!PanelRect(hwnd, out var r, out int g)) return;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            int x = work.Left + (work.Right - work.Left - w) / 2;
            int y = work.Bottom - h - 8;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x - g, y - g, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        Place();
        // 画面の拡大率が違うと移ったあとに大きさが変わるので、落ち着いてからもう一度真ん中に合わせる
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Place);
    }

    /// <summary>
    /// パネルが画面の外（またははみ出した位置）にあったら、いちばん近い画面の中に戻す。
    /// モニターを外したとき、そのモニターの上にあったパネルが見えない場所に残らないようにする。
    /// </summary>
    public void EnsureOnScreen()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !PanelRect(hwnd, out var r, out int g)) return;
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (mon == IntPtr.Zero || !Native.GetMonitorInfo(mon, ref mi)) return;
        var wa = mi.rcWork;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        bool inside = r.Left >= wa.Left && r.Top >= wa.Top && r.Right <= wa.Right && r.Bottom <= wa.Bottom;
        if (inside) return;
        // ほとんど見えていない → 下中央へ。少しはみ出しているだけ → 中に押し戻す
        int visW = Math.Max(0, Math.Min(r.Right, wa.Right) - Math.Max(r.Left, wa.Left));
        int visH = Math.Max(0, Math.Min(r.Bottom, wa.Bottom) - Math.Max(r.Top, wa.Top));
        int x, y;
        if (visW * visH < w * h / 2)
        {
            x = wa.Left + (wa.Right - wa.Left - w) / 2;
            y = wa.Bottom - h - 8;
        }
        else
        {
            x = Math.Max(wa.Left, Math.Min(r.Left, wa.Right - w));
            y = Math.Max(wa.Top, Math.Min(r.Top, wa.Bottom - h));
        }
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x - g, y - g, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    /// <summary>パネル本体（周りの帯を除く）の画面上の位置（物理ピクセル）と、帯の幅（物理ピクセル）</summary>
    bool PanelRect(IntPtr hwnd, out Native.RECT r, out int g)
    {
        g = 0;
        if (!Native.GetWindowRect(hwnd, out r)) return false;
        double scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        g = (int)Math.Round(_g * scale);
        r.Left += g; r.Top += g; r.Right -= g; r.Bottom -= g;
        return true;
    }

    /// <summary>パネルの上が指・ペンで触られた（入力欄のタッチと区別するため）</summary>
    public event Action? PanelTouched;

    /// <summary>
    /// パネルを隠す。restoreFocus が true（隠すキー）のときは、入力していたアプリを前面のままにする
    /// （パネルが消えた拍子に別のウィンドウが前に出てこないように）。
    /// </summary>
    public void HidePanel(bool restoreFocus)
    {
        var fg = Native.GetForegroundWindow();
        var self = new WindowInteropHelper(this).Handle;
        var target = fg == self ? _lastWindow : fg;
        foreach (var id in _gestures.Keys.ToList()) CancelGesture(id);
        _popup.HidePopup();
        CloseCandidateList();
        _ = _voiceInput?.StopAsync(); // 隠れたらマイクも止める
        ForgetLast();
        Hide();
        if (!restoreFocus || target == IntPtr.Zero || target == self) return;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (Native.GetForegroundWindow() != target) Native.SetForegroundWindow(target);
        });
    }

    // ------------------------------------------------------------------ デバッグ表示・ログ

    void Report(Gesture g, FlickDirection dir, KanaOutput output)
    {
        double dx = g.Current.X - g.Start.X, dy = g.Current.Y - g.Start.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double angle = Math.Atan2(dy, dx) * 180 / Math.PI; // 右=0° 下=90° 左=180° 上=-90°
        double ms = (DateTime.UtcNow - g.StartTime).TotalMilliseconds;
        string mode = g.LongPress ? "長押し" : g.Flicking ? "フリック" : "タップ";

        if (_s.DebugOverlay)
        {
            _debugText.Text = string.Format(CultureInfo.InvariantCulture,
                "dx={0:0} dy={1:0} 角度={2:0}° 距離={3:0} {4:0}ms {5} → {6}「{7}」",
                dx, dy, angle, dist, ms, mode, DirName(dir), output.Label);
        }

        if (_s.LogGestures)
        {
            try
            {
                bool header = !File.Exists(_store.LogPath);
                var sb = new StringBuilder();
                if (header) sb.AppendLine("time,key,startX,startY,endX,endY,dx,dy,angle,distance,durationMs,mode,direction,output");
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0:yyyy-MM-dd HH:mm:ss.fff},{1},{2:0.0},{3:0.0},{4:0.0},{5:0.0},{6:0.0},{7:0.0},{8:0.0},{9:0.0},{10:0},{11},{12},{13}",
                    DateTime.Now, g.Kana!.Id, g.Start.X, g.Start.Y, g.Current.X, g.Current.Y,
                    dx, dy, angle, dist, ms, mode, dir, output.Label));
                File.AppendAllText(_store.LogPath, sb.ToString(), new UTF8Encoding(header));
            }
            catch (IOException) { }
        }
    }

    static string DirName(FlickDirection d) => d switch
    {
        FlickDirection.Left => "左",
        FlickDirection.Up => "上",
        FlickDirection.Right => "右",
        FlickDirection.Down => "下",
        _ => "中央",
    };

    // ------------------------------------------------------------------ タイトルバーでの移動

    Point ScreenDip(Point local)
    {
        var src = PresentationSource.FromVisual(this);
        var dev = PointToScreen(local);
        return src?.CompositionTarget?.TransformFromDevice.Transform(dev) ?? dev;
    }

    void BeginDrag(int id, Point local)
    {
        _dragId = id;
        _dragStartScreen = ScreenDip(local);
        _dragStartLeft = Left;
        _dragStartTop = Top;
    }

    void DragTo(int id, Point local)
    {
        if (_dragId != id) return;
        var p = ScreenDip(local);
        _pendingPos = new Point(_dragStartLeft + (p.X - _dragStartScreen.X), _dragStartTop + (p.Y - _dragStartScreen.Y));
        RequestFrame();
    }

    void EndDrag(int id)
    {
        if (_dragId != id) return;
        FlushPending();
        _dragId = null;
        SavePanelPosition();
    }

    void TitleTouchDown(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        e.TouchDevice.Capture(_titleBar);
        BeginDrag(e.TouchDevice.Id, e.GetTouchPoint(this).Position);
    }

    void TitleTouchMove(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        DragTo(e.TouchDevice.Id, e.GetTouchPoint(this).Position);
    }

    void TitleTouchUp(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        EndDrag(e.TouchDevice.Id);
        _titleBar.ReleaseTouchCapture(e.TouchDevice);
    }

    void TitleMouseDown(object? sender, MouseButtonEventArgs e)
    {
        if (FromTouch(e)) return;
        _titleBar.CaptureMouse();
        BeginDrag(MouseId, e.GetPosition(this));
    }

    void TitleMouseMove(object? sender, MouseEventArgs e)
    {
        if (FromTouch(e)) return;
        DragTo(MouseId, e.GetPosition(this));
    }

    void TitleMouseUp(object? sender, MouseButtonEventArgs e)
    {
        if (FromTouch(e)) return;
        EndDrag(MouseId);
        _titleBar.ReleaseMouseCapture();
    }
}
