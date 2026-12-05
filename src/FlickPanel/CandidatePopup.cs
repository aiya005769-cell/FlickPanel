using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using FlickPanel.Core;

namespace FlickPanel;

/// <summary>
/// 押しているキーの 5 文字を十字に並べて表示するポップアップ。
/// クリック透過・非アクティブなので、入力先アプリのフォーカスを奪わない。
/// </summary>
internal sealed class CandidatePopup : Window
{
    readonly Dictionary<FlickDirection, Border> _tiles = new();
    readonly Dictionary<FlickDirection, TextBlock> _texts = new();
    readonly Grid _grid = new();
    bool _created;

    public CandidatePopup()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;

        for (int i = 0; i < 3; i++)
        {
            _grid.RowDefinitions.Add(new RowDefinition());
            _grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        Add(FlickDirection.Center, 1, 1);
        Add(FlickDirection.Left, 1, 0);
        Add(FlickDirection.Up, 0, 1);
        Add(FlickDirection.Right, 1, 2);
        Add(FlickDirection.Down, 2, 1);
        Content = _grid;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.AddExStyle(hwnd, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT);
        };
    }

    void Add(FlickDirection d, int row, int col)
    {
        var text = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = Theme.Font,
            Foreground = Theme.KeyText,
        };
        var tile = new Border
        {
            Margin = new Thickness(2),
            CornerRadius = new CornerRadius(8),
            Child = text,
        };
        Grid.SetRow(tile, row);
        Grid.SetColumn(tile, col);
        _grid.Children.Add(tile);
        _tiles[d] = tile;
        _texts[d] = text;
    }

    /// <summary>centerDip を中心に、cell の大きさのタイルを十字に表示する。</summary>
    public void ShowFor(KanaKey key, FlickDirection selected, Point centerDip, Size cell, double fontSize)
    {
        Width = cell.Width * 3;
        Height = cell.Height * 3;
        Left = centerDip.X - Width / 2;
        Top = centerDip.Y - Height / 2;

        foreach (var (d, tile) in _tiles)
        {
            bool sel = d == selected;
            var o = key.Get(d);
            tile.Visibility = o == null ? Visibility.Hidden : Visibility.Visible; // 文字のない方向は出さない
            _texts[d].Text = o?.Label ?? "";
            _texts[d].FontSize = sel ? fontSize * 1.15 : fontSize;
            _texts[d].Foreground = sel ? Theme.SelectedText : Theme.KeyText;
            tile.Background = sel ? Theme.Accent : Theme.PopupTile;
        }

        if (!_created) { Show(); _created = true; }
        else if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;

        var hwnd = new WindowInteropHelper(this).Handle;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    public void HidePopup()
    {
        if (_created) Visibility = Visibility.Hidden;
    }
}

internal static class Theme
{
    static SolidColorBrush B(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    public static readonly FontFamily Font = new("Yu Gothic UI, Meiryo UI, Segoe UI");
    public static readonly SolidColorBrush PanelBg = B(0xFF202124);
    public static readonly SolidColorBrush KanaKey = B(0xFF3C4043);
    public static readonly SolidColorBrush FuncKey = B(0xFF2D2F33);
    public static readonly SolidColorBrush Pressed = B(0xFF5F6368);
    public static readonly SolidColorBrush KeyText = B(0xFFE8EAED);
    public static readonly SolidColorBrush HintText = B(0xFF9AA0A6);
    public static readonly SolidColorBrush Disabled = B(0xFF5F6368);
    public static readonly SolidColorBrush Accent = B(0xFF8AB4F8);
    public static readonly SolidColorBrush SelectedText = B(0xFF202124);
    public static readonly SolidColorBrush PopupTile = B(0xF0484C52);
    public static readonly SolidColorBrush EnterKey = B(0xFF8AB4F8);
}
