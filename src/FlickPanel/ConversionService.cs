using FlickPanel.Core;
using Windows.Data.Text;

namespace FlickPanel;

/// <summary>
/// Windows 組み込みの日本語変換（Windows.Data.Text）で、読みから変換候補と予測候補を作る。
/// オフラインで動き、文字はどこにも送らない。
/// </summary>
internal sealed class ConversionService
{
    readonly TextConversionGenerator? _conv;
    readonly TextPredictionGenerator? _pred;

    public bool Available => _conv != null;

    public ConversionService()
    {
        try
        {
            var conv = new TextConversionGenerator("ja");
            if (!conv.LanguageAvailableButNotInstalled) _conv = conv;
            var pred = new TextPredictionGenerator("ja");
            if (!pred.LanguageAvailableButNotInstalled) _pred = pred;
        }
        catch
        {
            // 日本語の変換が使えない環境では候補バーを空のままにする
        }
    }

    public async Task<List<string>> GetCandidatesAsync(string reading)
    {
        IReadOnlyList<string> conv = [];
        IReadOnlyList<string> pred = [];
        try
        {
            if (_conv != null)
            {
                // 多めに頼むと並び順が変わって 1 番目が不自然になる（例：きょうは → 京は）ので、
                // 先頭は少なめに頼んだときの順、そのあとに多めに頼んだときの残りを並べる
                var top = await _conv.GetCandidatesAsync(reading, 5);
                var more = await _conv.GetCandidatesAsync(reading, 30);
                conv = top.Concat(more).Distinct().ToList();
            }
            if (_pred != null && reading.Length >= 2) pred = await _pred.GetCandidatesAsync(reading, 10);
        }
        catch
        {
        }
        return Candidates.Merge(reading, conv, pred, max: 40); // 一覧で見られるよう多めに
    }
}
