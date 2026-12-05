namespace FlickPanel.Core;

public enum FlickDirection
{
    Center,
    Left,
    Up,
    Right,
    Down,
}

/// <summary>
/// フリック方向の判定。UI に依存しない純粋なロジック。
/// 座標はすべて WPF の論理ピクセル（DIP）、y は下向きが正。
/// </summary>
public static class FlickJudge
{
    /// <summary>
    /// 起点からの移動量 (dx, dy) でフリック方向を決める。
    /// tapMaxDistance 未満ならタップ（中央）。それ以上なら必ず上下左右のどれかになる
    /// （斜めでも「何も入らない」「タップ扱い」にはならない）。
    /// |dy| * verticalBias > |dx| なら縦方向。verticalBias を上げるほど上下が優先される。
    /// </summary>
    public static FlickDirection Judge(double dx, double dy, double tapMaxDistance, double verticalBias)
    {
        if (double.IsNaN(dx) || double.IsNaN(dy)) return FlickDirection.Center;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist == 0 || dist < tapMaxDistance) return FlickDirection.Center;
        if (!(verticalBias > 0)) verticalBias = 1.0;

        if (Math.Abs(dy) * verticalBias > Math.Abs(dx))
            return dy > 0 ? FlickDirection.Down : FlickDirection.Up;
        return dx > 0 ? FlickDirection.Right : FlickDirection.Left;
    }

    public static FlickDirection Judge(double dx, double dy, FlickSettings s)
        => Judge(dx, dy, s.TapMaxDistance, s.VerticalBias);

    /// <summary>
    /// 判定した方向に文字がないキー（英字の ABC など）のとき、文字のある方向のうち
    /// 払った向きに最も近いものを返す。どこにもなければ中央。
    /// </summary>
    public static FlickDirection Resolve(FlickDirection judged, double dx, double dy, Func<FlickDirection, bool> has)
    {
        if (judged == FlickDirection.Center || has(judged)) return judged;
        var best = FlickDirection.Center;
        double bestDot = double.NegativeInfinity;
        foreach (var (d, ux, uy) in Units)
        {
            if (!has(d)) continue;
            double dot = dx * ux + dy * uy;
            if (dot > bestDot) { bestDot = dot; best = d; }
        }
        return best;
    }

    static readonly (FlickDirection d, double ux, double uy)[] Units =
    [
        (FlickDirection.Left, -1, 0),
        (FlickDirection.Up, 0, -1),
        (FlickDirection.Right, 1, 0),
        (FlickDirection.Down, 0, 1),
    ];

    /// <summary>
    /// 長押しポップアップ（十字に並んだ 5 タイル）で、指に最も近いタイルを返す。
    /// (x, y) は中央タイルの中心からの位置。タイルの外側にも不感帯はない。
    /// has を渡すと、文字のないタイルは選ばない。
    /// </summary>
    public static FlickDirection NearestTile(double x, double y, double tileWidth, double tileHeight,
        Func<FlickDirection, bool>? has = null)
    {
        if (double.IsNaN(x) || double.IsNaN(y) || tileWidth <= 0 || tileHeight <= 0)
            return FlickDirection.Center;
        double nx = x / tileWidth, ny = y / tileHeight;

        var best = FlickDirection.Center;
        double bestD = nx * nx + ny * ny;
        void Try(FlickDirection d, double cx, double cy)
        {
            if (has != null && !has(d)) return;
            double ex = nx - cx, ey = ny - cy;
            double dd = ex * ex + ey * ey;
            if (dd < bestD) { bestD = dd; best = d; }
        }
        Try(FlickDirection.Left, -1, 0);
        Try(FlickDirection.Up, 0, -1);
        Try(FlickDirection.Right, 1, 0);
        Try(FlickDirection.Down, 0, 1);
        return best;
    }
}
