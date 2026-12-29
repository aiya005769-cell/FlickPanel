namespace FlickPanel.Core;

/// <summary>settings.json の内容。プロパティ名は JSON では camelCase。</summary>
public sealed class FlickSettings
{
    /// <summary>通常版（十字が入りやすい）で、タップと判定する最大移動距離（DIP）</summary>
    public double TapDistanceEasy { get; set; } = 10;
    /// <summary>「前の感度」版で、タップと判定する最大移動距離（DIP）</summary>
    public double TapDistanceOld { get; set; } = 16;
    /// <summary>
    /// 実際に使う値。設定ファイルは 2 つの版で共通なので、版ごとの値から起動した版のものを入れる（SettingsStore）。
    /// 以前の版が書いた tapMaxDistance は読まない（片方で変えた値がもう片方にも効いてしまうため）
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double TapMaxDistance { get; set; } = 10;
    /// <summary>1 より大きいほど縦方向（上下）を優先する</summary>
    public double VerticalBias { get; set; } = 1.0;
    /// <summary>長押しポップアップまでの時間（ms）</summary>
    public int LongPressMs { get; set; } = 250;
    public int RepeatDelayMs { get; set; } = 400;
    public int RepeatIntervalMs { get; set; } = 50;
    /// <summary>パネルの幅（画面幅に対する割合）</summary>
    public double PanelWidthRatio { get; set; } = 0.28;
    /// <summary>パネルの幅（DIP）。右下のつまみで変えると保存される。null なら panelWidthRatio から計算</summary>
    public double? PanelWidth { get; set; }
    /// <summary>パネルの高さ（DIP）。null なら幅から自動計算</summary>
    public double? PanelHeight { get; set; }
    /// <summary>パネルの位置（DIP）。null なら画面下中央</summary>
    public double? PanelX { get; set; }
    public double? PanelY { get; set; }
    public double Opacity { get; set; } = 0.95;
    /// <summary>
    /// パネルの周りの「押しても何も起きない」帯の幅（DIP）。キーを打つ手が周りに触れても、
    /// 後ろのタブやボタンが押されないようにする。0 でなし
    /// </summary>
    public double GuardMargin { get; set; } = 40;
    /// <summary>改行キーを長押しすると Shift+Enter（送信せずに行を変える）になるまでの時間（ms）</summary>
    public int EnterLongPressMs { get; set; } = 450;
    /// <summary>
    /// false（既定）：かなをそのまま入れて、パネル上部の候補バーで変換する。
    /// true：かなをローマ字で Microsoft IME に送り、変換は IME に任せる（候補バーは使わない）。
    /// </summary>
    public bool UseImeComposition { get; set; }
    /// <summary>true（既定）：隠れているとき、入力欄を指・ペンでタッチしたらパネルを出す（マウスでは出ない）</summary>
    public bool AutoShowOnTouch { get; set; } = true;
    /// <summary>true（既定）：音声入力に Windows のオンライン音声認識を使う。false：オフラインのエンジン（精度は低い）</summary>
    public bool OnlineVoice { get; set; } = true;
    /// <summary>true（既定）：マイクボタンで Windows の音声入力（Win+H）を呼び出す。false：パネル内の音声入力（onlineVoice に従う）</summary>
    public bool WindowsVoiceTyping { get; set; } = true;
    public bool DebugOverlay { get; set; }
    public bool LogGestures { get; set; }

    /// <summary>おかしな値を安全な範囲に丸める。</summary>
    public FlickSettings Normalize()
    {
        if (!(TapDistanceEasy >= 0)) TapDistanceEasy = 10;
        if (!(TapDistanceOld >= 0)) TapDistanceOld = 16;
        if (!(TapMaxDistance >= 0)) TapMaxDistance = 10;
        if (!(VerticalBias > 0)) VerticalBias = 1.0;
        LongPressMs = Math.Clamp(LongPressMs, 50, 5000);
        RepeatDelayMs = Math.Clamp(RepeatDelayMs, 50, 5000);
        RepeatIntervalMs = Math.Clamp(RepeatIntervalMs, 10, 2000);
        if (!(PanelWidthRatio > 0.1 && PanelWidthRatio <= 1.0)) PanelWidthRatio = 0.28;
        if (PanelWidth is { } w && !(w >= 100)) PanelWidth = null;
        if (PanelHeight is { } h && !(h >= 100)) PanelHeight = null;
        if (!(Opacity >= 0.2 && Opacity <= 1.0)) Opacity = 0.95;
        if (!(GuardMargin >= 0)) GuardMargin = 40;
        GuardMargin = Math.Min(GuardMargin, 200);
        EnterLongPressMs = Math.Clamp(EnterLongPressMs, 150, 3000);
        return this;
    }
}
