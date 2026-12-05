using System.Windows.Threading;
using Windows.Globalization;
using Windows.Media.SpeechRecognition;

namespace FlickPanel;

/// <summary>
/// マイクボタンを押したときだけ動く音声入力。声が 3 秒聞こえなかったら自動で止まる（Gboard と同じ）。
/// ・オフライン（既定）：Windows に入っている日本語の音声認識エンジン（SAPI）。ネット不要
/// ・オンライン：Windows のオンライン音声認識（「オンライン音声認識」をオンにする必要あり）
/// </summary>
internal sealed class VoiceInput : IDisposable
{
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(3);

    readonly Dispatcher _ui;
    readonly DispatcherTimer _silence;
    readonly Func<bool> _online;
    System.Speech.Recognition.SpeechRecognitionEngine? _sapi;
    SpeechRecognizer? _rec;
    bool _starting;
    bool _soundActive;    // 音を検知中
    bool _awaitingResult; // 声を検知したが、まだ結果が届いていない
    bool _extended;       // 結果待ちで 1 回延長した

    public bool IsListening { get; private set; }

    /// <summary>確定した文（UI スレッド）</summary>
    public event Action<string>? Final;
    /// <summary>話している途中の文（UI スレッド）</summary>
    public event Action<string>? Partial;
    /// <summary>聞き取り中かどうかが変わった（UI スレッド）</summary>
    public event Action<bool>? StateChanged;
    /// <summary>使えなかった理由（短い文, 詳しい手順）（UI スレッド）</summary>
    public event Action<string, string>? Error;

    public VoiceInput(Dispatcher ui, Func<bool> online)
    {
        _ui = ui;
        _online = online;
        _silence = new DispatcherTimer { Interval = Silence };
        _silence.Tick += async (_, _) =>
        {
            _silence.Stop();
            // 話したのに結果がまだ届いていない（オンラインは少し遅れる）→ もう 3 秒だけ待つ
            if (_awaitingResult && !_extended)
            {
                _extended = true;
                Log("waiting for result");
                _silence.Start();
                return;
            }
            await StopAsync();
        };
    }

    public async Task ToggleAsync()
    {
        if (IsListening) await StopAsync();
        else await StartAsync();
    }

    public async Task StartAsync()
    {
        if (IsListening || _starting) return;
        _starting = true;
        try
        {
            if (!_online()) { StartOffline(); return; }
            _rec ??= await CreateAsync();
            if (_rec == null) return;
            await _rec.ContinuousRecognitionSession.StartAsync();
            Log("started");
            _soundActive = false;
            _awaitingResult = false;
            _extended = false;
            IsListening = true;
            StateChanged?.Invoke(true);
            Heard(); // 話し始めるまでの 3 秒も数える
        }
        catch (Exception ex)
        {
            Log($"start error 0x{ex.HResult:X8} {ex.Message}");
            { var (s, d) = Describe(ex); Error?.Invoke(s, d); }
        }
        finally
        {
            _starting = false;
        }
    }

    public async Task StopAsync()
    {
        _silence.Stop();
        if (IsListening && _sapi != null && _sapiRunning)
        {
            SetStopped();
            Log("offline stop");
            try { _sapi.RecognizeAsyncCancel(); } catch (Exception) { }
            return;
        }
        if (!IsListening || _rec == null) return;
        SetStopped(); // 見た目はすぐ止める（止める処理が返ってこないことがあるため）
        Log("stop requested");
        try
        {
            var stop = _rec.ContinuousRecognitionSession.StopAsync().AsTask();
            if (await Task.WhenAny(stop, Task.Delay(2000)) != stop)
            {
                Log("stop timed out -> cancel");
                await _rec.ContinuousRecognitionSession.CancelAsync();
            }
            Log("stop done");
        }
        catch (Exception ex) { Log("stop error " + ex.Message); }
    }

    /// <summary>何が起きたかの記録（%APPDATA%\FlickPanel\voice.log）。うまく動かないときの調査用</summary>
    static void Log(string what)
    {
        try
        {
            System.IO.File.AppendAllText(System.IO.Path.Combine(SettingsStore.Dir, "voice.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {what}\n");
        }
        catch (Exception) { }
    }

    async Task<SpeechRecognizer?> CreateAsync()
    {
        var rec = new SpeechRecognizer(new Language("ja-JP"));
        rec.Constraints.Add(new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "dictation"));
        var compiled = await rec.CompileConstraintsAsync();
        Log($"compiled {compiled.Status}");
        if (compiled.Status != SpeechRecognitionResultStatus.Success)
        {
            rec.Dispose();
            { var (s, d) = Describe(compiled.Status); Error?.Invoke(s, d); }
            return null;
        }
        // 止めるのはこちらで判断する（エンジン側で先に止まると、届く途中の結果が失われる）
        rec.ContinuousRecognitionSession.AutoStopSilenceTimeout = TimeSpan.FromSeconds(20);
        // 音が聞こえているあいだは止めない。音が途切れてから 3 秒数える
        rec.StateChanged += (_, a) => _ui.BeginInvoke(() =>
        {
            Log("state " + a.State);
            if (!IsListening) return;
            switch (a.State)
            {
                case SpeechRecognizerState.SoundStarted:
                case SpeechRecognizerState.SpeechDetected:
                    _soundActive = true;
                    _awaitingResult = true;
                    _silence.Stop();
                    break;
                case SpeechRecognizerState.SoundEnded:
                    _soundActive = false;
                    Heard();
                    break;
            }
        });
        rec.HypothesisGenerated += (_, a) => _ui.BeginInvoke(() =>
        {
            Log("hypothesis " + a.Hypothesis.Text);
            if (!IsListening) return;
            Heard();
            Partial?.Invoke(a.Hypothesis.Text);
        });
        rec.ContinuousRecognitionSession.ResultGenerated += (_, a) => _ui.BeginInvoke(() =>
        {
            if (!IsListening) return;
            Heard();
            var r = a.Result;
            Log($"result {r.Status} {r.Confidence} [{r.Text}]");
            _awaitingResult = false;
            _extended = false;
            if (r.Status == SpeechRecognitionResultStatus.Success
                && r.Confidence != SpeechRecognitionConfidence.Rejected
                && !string.IsNullOrWhiteSpace(r.Text))
                Final?.Invoke(r.Text);
        });
        rec.ContinuousRecognitionSession.Completed += (_, a) => _ui.BeginInvoke(() =>
        {
            Log("completed " + a.Status);
            bool wasListening = IsListening;
            SetStopped();
            if (wasListening && a.Status is not (SpeechRecognitionResultStatus.Success
                    or SpeechRecognitionResultStatus.TimeoutExceeded
                    or SpeechRecognitionResultStatus.UserCanceled))
            { var (s, d) = Describe(a.Status); Error?.Invoke(s, d); }
        });
        return rec;
    }

    /// <summary>声が聞こえた：3 秒の数え直し</summary>
    void Heard()
    {
        if (!IsListening || _soundActive) return;
        _silence.Stop();
        _silence.Start();
    }

    void SetStopped()
    {
        _silence.Stop();
        if (!IsListening) return;
        IsListening = false;
        StateChanged?.Invoke(false);
    }

    static (string Short, string Detail) Describe(SpeechRecognitionResultStatus s) => s switch
    {
        SpeechRecognitionResultStatus.MicrophoneUnavailable => ("マイクが見つかりません", "マイクがつながっているか確認してください"),
        SpeechRecognitionResultStatus.NetworkFailure => ("ネットに接続できません", "音声入力はインターネット接続が必要です"),
        SpeechRecognitionResultStatus.TopicLanguageNotSupported => ("日本語の音声認識がありません",
            "設定 → 時刻と言語 → 言語と地域 → 日本語 の「…」→ 言語のオプション → 音声認識 を追加"),
        SpeechRecognitionResultStatus.AudioQualityFailure => ("うまく聞き取れませんでした", "マイクに近づいて話してください"),
        _ => ("音声入力が止まりました", s.ToString()),
    };

    static (string Short, string Detail) Describe(Exception ex) => (uint)ex.HResult switch
    {
        0x80045509 => ("オンライン音声認識をオンに",
            "Windows の設定 → プライバシーとセキュリティ → 音声認識 →「オンライン音声認識」をオンにしてください"),
        0x80070005 => ("マイクが許可されていません",
            "Windows の設定 → プライバシーとセキュリティ → マイク →「デスクトップ アプリがマイクにアクセスできるようにする」をオンにしてください"),
        _ => ("音声入力を開始できません", ex.Message.Trim()),
    };
    // ------------------------------------------------------------------ オフライン（SAPI）

    bool _sapiRunning;

    void StartOffline()
    {
        if (_sapi == null)
        {
            var info = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers()
                .FirstOrDefault(r => r.Culture.Name == "ja-JP");
            if (info == null)
            {
                Error?.Invoke("日本語の音声認識がありません",
                    "設定 → 時刻と言語 → 言語と地域 → 日本語 の「…」→ 言語のオプション → 音声認識 を追加してください");
                return;
            }
            var eng = new System.Speech.Recognition.SpeechRecognitionEngine(info);
            eng.LoadGrammar(new System.Speech.Recognition.DictationGrammar());
            eng.SpeechHypothesized += (_, a) => _ui.BeginInvoke(() =>
            {
                if (!IsListening) return;
                Log("hypothesis " + a.Result.Text);
                Partial?.Invoke(a.Result.Text);
            });
            eng.SpeechRecognized += (_, a) => _ui.BeginInvoke(() =>
            {
                Log($"result {a.Result.Confidence:0.00} [{a.Result.Text}]");
                if (!IsListening) return;
                if (a.Result.Confidence >= 0.1 && !string.IsNullOrWhiteSpace(a.Result.Text)) Final?.Invoke(a.Result.Text);
                Heard();
            });
            eng.SpeechRecognitionRejected += (_, _) => _ui.BeginInvoke(() => { Log("rejected"); Heard(); });
            // 音が聞こえているあいだは止めない。静かになってから 3 秒数える
            eng.AudioStateChanged += (_, a) => _ui.BeginInvoke(() =>
            {
                Log("audio " + a.AudioState);
                if (!IsListening) return;
                if (a.AudioState == System.Speech.Recognition.AudioState.Speech) { _soundActive = true; _silence.Stop(); }
                else if (a.AudioState == System.Speech.Recognition.AudioState.Silence) { _soundActive = false; Heard(); }
            });
            eng.RecognizeCompleted += (_, a) => _ui.BeginInvoke(() =>
            {
                Log("offline completed " + (a.Error?.Message ?? "ok"));
                _sapiRunning = false;
                SetStopped();
                if (a.Error != null) Error?.Invoke("マイクを使えません", a.Error.Message);
            });
            _sapi = eng;
        }
        try
        {
            _sapi.SetInputToDefaultAudioDevice();
        }
        catch (Exception ex)
        {
            Log("offline input error " + ex.Message);
            Error?.Invoke("マイクが見つかりません", "マイクがつながっているか、設定 → プライバシーとセキュリティ → マイク で許可されているか確認してください");
            return;
        }
        _sapi.RecognizeAsync(System.Speech.Recognition.RecognizeMode.Multiple);
        _sapiRunning = true;
        Log("offline started");
        _soundActive = false;
        IsListening = true;
        StateChanged?.Invoke(true);
        Heard();
    }

    public void Dispose()    {
        _silence.Stop();
        _rec?.Dispose();
        try { _sapi?.RecognizeAsyncCancel(); } catch (Exception) { }
        _sapi?.Dispose();
    }
}
