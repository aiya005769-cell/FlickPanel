using FlickPanel.Core;

namespace FlickPanel.Tests;

public class CompositionTests
{
    [Fact]
    public void かな_濁点_バックスペースを追いかける()
    {
        var c = new Composition();
        c.Append("か"); c.Append("ん"); c.Append("し");
        c.ReplaceLast("じ");
        Assert.Equal("かんじ", c.Reading);
        c.Backspace();
        Assert.Equal("かん", c.Reading);
        c.Backspace(); c.Backspace(); c.Backspace();
        Assert.True(c.IsEmpty);
        c.ReplaceLast("が"); // 空のときは何もしない
        Assert.True(c.IsEmpty);
    }

    [Fact]
    public void 候補は変換_予測_ひらがな_カタカナの順()
    {
        var l = Candidates.Merge("へんかん", ["変換", "返還"], ["変換", "変換する"]);
        Assert.Equal(["変換", "返還", "変換する", "へんかん", "ヘンカン"], l);
    }

    [Fact]
    public void 多すぎるときもかなは残す()
    {
        var many = Enumerable.Range(0, 50).Select(i => "候補" + i);
        var l = Candidates.Merge("こう", many, [], max: 6);
        Assert.Equal(6, l.Count);
        Assert.Equal("こう", l[^2]);
        Assert.Equal("コウ", l[^1]);
    }

    [Fact]
    public void カタカナ変換() => Assert.Equal("ヴァイオリン ー", Candidates.ToKatakana("ゔぁいおりん ー"));
}
