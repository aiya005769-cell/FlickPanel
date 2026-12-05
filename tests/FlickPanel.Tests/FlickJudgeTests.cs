using FlickPanel.Core;

namespace FlickPanel.Tests;

public class FlickJudgeTests
{
    static readonly FlickSettings Defaults = new();

    /// <summary>真下から右（+）または左（−）に deg 度ずらした方向へ len だけ動かしたときの dx, dy。</summary>
    static (double dx, double dy) DownRotated(double deg, double len = 40)
    {
        double r = deg * Math.PI / 180;
        return (Math.Sin(r) * len, Math.Cos(r) * len);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]   // 右下に 30°
    [InlineData(40)]   // 右下に 40°
    [InlineData(-30)]  // 左下に 30°
    [InlineData(-40)]  // 左下に 40°
    [InlineData(44)]
    public void ほ_は斜めに払っても下と判定される(double deg)
    {
        var (dx, dy) = DownRotated(deg);
        Assert.Equal(FlickDirection.Down, FlickJudge.Judge(dx, dy, Defaults));
        Assert.Equal("ほ", KanaLayout.Ha.Get(FlickJudge.Judge(dx, dy, Defaults))!.Label);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(40)]
    [InlineData(50)]
    public void 斜めは_何も入らない_やタップ扱いにならない(double deg)
    {
        for (double len = 10; len <= 200; len += 7)
        {
            var (dx, dy) = DownRotated(deg, len);
            Assert.NotEqual(FlickDirection.Center, FlickJudge.Judge(dx, dy, Defaults));
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(-9.9, 0)]
    [InlineData(0, 9.9)]
    public void 小さな動きはタップ(double dx, double dy)
    {
        Assert.Equal(FlickDirection.Center, FlickJudge.Judge(dx, dy, Defaults));
    }

    [Theory]
    [InlineData(30, 0, FlickDirection.Right)]
    [InlineData(-30, 0, FlickDirection.Left)]
    [InlineData(0, -30, FlickDirection.Up)]
    [InlineData(0, 30, FlickDirection.Down)]
    [InlineData(30, -20, FlickDirection.Right)]
    [InlineData(-20, -30, FlickDirection.Up)]
    public void 四方向(double dx, double dy, FlickDirection expected)
    {
        Assert.Equal(expected, FlickJudge.Judge(dx, dy, Defaults));
    }

    [Fact]
    public void 境界の45度は横()
    {
        // verticalBias = 1.0 では 45° ちょうどは横扱い
        Assert.Equal(FlickDirection.Right, FlickJudge.Judge(30, 30, Defaults));
    }

    [Fact]
    public void verticalBiasを上げると縦が優先される()
    {
        var (dx, dy) = DownRotated(50); // 右下に 50°（横寄り）
        Assert.Equal(FlickDirection.Right, FlickJudge.Judge(dx, dy, 10, 1.0));
        Assert.Equal(FlickDirection.Down, FlickJudge.Judge(dx, dy, 10, 1.4));
    }

    [Fact]
    public void 盤面の外まで払っても判定できる()
    {
        Assert.Equal(FlickDirection.Down, FlickJudge.Judge(80, 900, Defaults));
    }

    [Theory]
    [InlineData(0, 0, FlickDirection.Center)]
    [InlineData(40, 0, FlickDirection.Center)]
    [InlineData(60, 0, FlickDirection.Right)]
    [InlineData(0, 70, FlickDirection.Down)]
    [InlineData(20, 75, FlickDirection.Down)]   // 下タイルの右寄り
    [InlineData(300, 10, FlickDirection.Right)] // タイルのずっと外でも不感帯なし
    [InlineData(-60, -10, FlickDirection.Left)]
    [InlineData(0, -400, FlickDirection.Up)]
    public void 長押しは指に最も近いタイル(double x, double y, FlickDirection expected)
    {
        Assert.Equal(expected, FlickJudge.NearestTile(x, y, 100, 100));
    }
}

public class KanaTests
{
    [Fact]
    public void んはnnで送る() => Assert.Equal("nn", KanaLayout.Wa.Up.Data);

    [Fact]
    public void ーはハイフン() => Assert.Equal("-", KanaLayout.Wa.Right.Data);

    [Fact]
    public void 全かなキーのローマ字が引ける()
    {
        foreach (var k in new[] { KanaLayout.A, KanaLayout.Ka, KanaLayout.Sa, KanaLayout.Ta, KanaLayout.Na,
                                   KanaLayout.Ha, KanaLayout.Ma, KanaLayout.Ya, KanaLayout.Ra, KanaLayout.Wa })
        foreach (var d in Enum.GetValues<FlickDirection>())
        {
            var o = k.Get(d)!;
            if (o.Kind == OutputKind.Romaji)
                Assert.Matches("^[a-z-]+$", o.Data);
        }
    }

    [Theory]
    [InlineData("は", "ば", "ぱ", "は")]
    [InlineData("つ", "っ", "づ", "つ")]
    [InlineData("う", "ぅ", "ゔ", "う")]
    [InlineData("か", "が", "か", null)]
    [InlineData("や", "ゃ", "や", null)]
    [InlineData("わ", "ゎ", "わ", null)]
    public void 濁点は循環する(string a, string b, string c, string? d)
    {
        Assert.Equal(b, DakutenCycle.NextOf(a));
        Assert.Equal(c, DakutenCycle.NextOf(b));
        if (d != null) Assert.Equal(d, DakutenCycle.NextOf(c));
        Assert.True(Romaji.TryGet(b, out _));
    }

    [Theory]
    [InlineData("な")]
    [InlineData("ま")]
    [InlineData("ん")]
    [InlineData("ー")]
    [InlineData(null)]
    public void 変換できない文字はnull(string? kana) => Assert.Null(DakutenCycle.NextOf(kana));
}

public class AlphaNumberTests
{
    static readonly FlickSettings Defaults = new();

    static FlickDirection Pick(KanaKey k, double dx, double dy) =>
        FlickJudge.Resolve(FlickJudge.Judge(dx, dy, Defaults), dx, dy, k.Has);

    [Fact]
    public void 文字のある方向はそのまま()
    {
        Assert.Equal("c", AlphaLayout.Abc.Get(Pick(AlphaLayout.Abc, 5, -40))!.Label);
        Assert.Equal("s", AlphaLayout.Pqrs.Get(Pick(AlphaLayout.Pqrs, 40, 5))!.Label);
        Assert.Equal("z", AlphaLayout.Wxyz.Get(Pick(AlphaLayout.Wxyz, 40, 0))!.Label);
    }

    [Fact]
    public void 空きの方向に払っても何か入る()
    {
        // ABC は右・下が空き。右下に払ったら、文字のある方向のうち近いもの
        var d = Pick(AlphaLayout.Abc, 30, 40);
        Assert.NotEqual(FlickDirection.Center, d);
        Assert.True(AlphaLayout.Abc.Has(d));
    }

    [Fact]
    public void 長押しは文字のないタイルを選ばない()
    {
        var d = FlickJudge.NearestTile(0, 120, 100, 100, AlphaLayout.Abc.Has); // 下（空き）
        Assert.True(AlphaLayout.Abc.Has(d));
    }

    [Theory]
    [InlineData("a", "A")]
    [InlineData("Z", "z")]
    [InlineData("@", null)]
    [InlineData("あ", null)]
    [InlineData(null, null)]
    public void 大文字小文字の入れ替え(string? s, string? expected) => Assert.Equal(expected, AlphaLayout.ToggleCase(s));

    [Fact]
    public void 数字キー()
    {
        Assert.Equal("5", NumberLayout.N5.Center.Label);
        Assert.Equal("×", NumberLayout.N5.Get(Pick(NumberLayout.N5, 0, -40))!.Label);
        Assert.Equal("…", NumberLayout.N0.Get(Pick(NumberLayout.N0, 0, -40))!.Label);
    }
}
