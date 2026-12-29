using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using System.Windows.Threading;
using FlickPanel.Core;

namespace FlickPanel;

/// <summary>%APPDATA%/FlickPanel/settings.json の読み書きと、書き換えの監視。</summary>
internal sealed class SettingsStore : IDisposable
{
    public static string Dir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FlickPanel");
    public string FilePath { get; } = Path.Combine(Dir, "settings.json");
    public string LogPath { get; } = Path.Combine(Dir, "gestures.csv");

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    readonly FileSystemWatcher _watcher;
    readonly DispatcherTimer _debounce;
    DateTime _ignoreUntil = DateTime.MinValue;

    /// <summary>ファイルが書き換えられて読み直したときに呼ばれる（UI スレッド）。</summary>
    public event Action<FlickSettings>? Changed;

    public SettingsStore()
    {
        Directory.CreateDirectory(Dir);
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            if (TryRead(out var s)) Changed?.Invoke(s);
        };
        _watcher = new FileSystemWatcher(Dir, "settings.json")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
        };
        FileSystemEventHandler h = (_, _) =>
        {
            if (DateTime.UtcNow < _ignoreUntil) return; // 自分で保存した直後は無視
            _debounce.Dispatcher.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
        };
        _watcher.Changed += h;
        _watcher.Created += h;
        _watcher.Renamed += (s, e) => h(s, e);
        _watcher.EnableRaisingEvents = true;
    }

    public FlickSettings Load()
    {
        if (!File.Exists(FilePath))
        {
            var d = ForThisVersion(new FlickSettings());
            Save(d);
            return d;
        }
        return TryRead(out var s) ? s : ForThisVersion(new FlickSettings());
    }

    /// <summary>十字と見なす距離を、この版（通常版／「前の感度」版）の値にする</summary>
    static FlickSettings ForThisVersion(FlickSettings s)
    {
#if CLASSIC_FLICK
        s.TapMaxDistance = s.TapDistanceOld;
#else
        s.TapMaxDistance = s.TapDistanceEasy;
#endif
        return s;
    }

    bool TryRead(out FlickSettings settings)
    {
        settings = null!;
        for (int i = 0; i < 3; i++)
        {
            try
            {
                var text = File.ReadAllText(FilePath, Encoding.UTF8);
                settings = ForThisVersion((JsonSerializer.Deserialize<FlickSettings>(text, Json) ?? new FlickSettings()).Normalize());
                return true;
            }
            catch (IOException) { Thread.Sleep(50); }  // エディタが書き込み中
            catch (JsonException) { return false; }    // 書きかけ・書き間違い：前の設定のまま
        }
        return false;
    }

    public void Save(FlickSettings s)
    {
        try
        {
            _ignoreUntil = DateTime.UtcNow.AddMilliseconds(600);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s, Json), new UTF8Encoding(false));
        }
        catch (IOException) { }
    }

    public void Dispose() => _watcher.Dispose();
}
