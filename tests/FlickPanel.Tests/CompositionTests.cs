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
    public void 読みの途中に戻って濁点を付け_文字を足し_消せる()
    {
        var c = new Composition();
        c.Append("か"); c.Append("た"); c.Append("な");
        Assert.True(c.MoveLeft()); Assert.True(c.MoveLeft()); // か|たな
        Assert.Equal("か", c.BeforeCaret);
        c.ReplaceLast("が");
        Assert.Equal("がたな", c.Reading);
        Assert.Equal(1, c.Caret);
        c.Append("っ"); // が っ|たな
        Assert.Equal("がったな", c.Reading);
        Assert.Equal(2, c.AfterCaret);
        c.Backspace();
        Assert.Equal("がたな", c.Reading);
        Assert.True(c.MoveRight()); Assert.True(c.MoveRight());
        Assert.False(c.MoveRight()); // 末尾より後ろへは行かない
        c.MoveLeft(); c.MoveLeft(); c.MoveLeft();
        Assert.False(c.MoveLeft()); // 先頭より前へは行かない
        Assert.Null(c.BeforeCaret);
        c.MoveToEnd();
        Assert.Equal(0, c.AfterCaret);
        c.Clear();
        Assert.Equal(0, c.Caret);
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
