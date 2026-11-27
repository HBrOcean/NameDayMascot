using System;
using System.IO;
using Avalonia.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NVorbis;

namespace NameDayMascot.Services;

/// <summary>语音类别：日常台词 / 战斗台词。按源站文件名区分。</summary>
public enum VoiceKind
{
    Any,      // 不分类，全部一起随机
    Daily,    // mainvoc：主线、日常、交互语音
    Battle,   // fightingvoc / skill：技能与战斗语音
}

/// <summary>
/// 语音播放。
///
/// 链路刻意保持最短：
///     .ogg（源站原文件，不转码、不重编码）
///         → NVorbis 解码成 float PCM
///         → NAudio 送声卡
///
/// 源站只有 Ogg Vorbis 一种格式（24kHz mono），没有无损版本可挑。
/// 「无损择优」的落地方式就是：原样保存、运行时解码、全程不做第二次编码。
/// </summary>
public sealed class VoiceService : IDisposable
{
    private WaveOutEvent? _output;
    private MediaFoundationResampler? _resampler;   // 必须自己释放：Init() 不接管所有权
    private VorbisSampleProvider? _provider;
    private readonly Random _rng = new();
    private string? _lastPlayed;

    /// <summary>
    /// 上一次「没有语音」提示的键（角色/语言）。
    /// 用它而不是 bool：换角色或换语言后应该重新提醒一次，
    /// 否则用户切到韩语发现没声音，日志里却一声不响。
    /// </summary>
    private string? _warnedKey;

    private bool _disposed;

    private float _volume = 0.8f;

    /// <summary>
    /// 音量 0~1。设置时立刻作用到正在播放的那一句，不必等下一句。
    /// </summary>
    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            if (_output != null)
            {
                try { _output.Volume = _volume; }
                catch { /* 设备已释放，忽略 */ }
            }
        }
    }

    /// <summary>总开关。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>当前语言（en/zh/jp/kr）。</summary>
    public string Language { get; set; } = "en";

    /// <summary>当前皮肤对应的角色 ID，语音目录按它定位。</summary>
    public string? CharacterId { get; set; }

    /// <summary>说了一句台词时触发，参数是从同名 .txt 读到的文本（可能为空）。</summary>
    public event Action<string>? Speaking;

    public bool IsPlaying => _output != null && _output.PlaybackState == PlaybackState.Playing;

    /// <summary>该角色该语言下有几条语音（设置面板用来提示）。</summary>
    public int AvailableCount =>
        string.IsNullOrEmpty(CharacterId) ? 0 : VoiceCatalog.FilesOf(CharacterId, Language).Count;

    /// <summary>
    /// 随机说一句。同一句不会连着播两次。
    /// kind 不传时全池随机；传 Daily / Battle 则只在对应类别里挑。
    /// 类别池为空时回退到全池，避免"设了动作语音却一声不吭"。
    /// </summary>
    public void PlayRandom(VoiceKind kind = VoiceKind.Any)
    {
        if (!Enabled || _disposed) return;
        if (string.IsNullOrEmpty(CharacterId)) return;

        var pool = VoiceCatalog.FilesOf(CharacterId, Language, kind);
        if (pool.Count == 0 && kind != VoiceKind.Any)
            pool = VoiceCatalog.FilesOf(CharacterId, Language, VoiceKind.Any);

        if (pool.Count == 0)
        {
            string key = CharacterId + "/" + Language;
            if (_warnedKey != key)
            {
                _warnedKey = key;
                Logger.Log($"[Voice] {key} 没有语音文件，静默跳过"
                           + "（可用 tools/fetch_voice.py 下载）");
            }
            return;
        }

        string pick;
        if (pool.Count == 1)
        {
            pick = pool[0];
        }
        else
        {
            do { pick = pool[_rng.Next(pool.Count)]; }
            while (pick == _lastPlayed);
        }

        PlayFile(pick);
    }

    /// <summary>播放指定文件；新的会打断上一句。</summary>
    public void PlayFile(string path)
    {
        if (!Enabled || _disposed || string.IsNullOrEmpty(path)) return;

        // NAudio 的波形输出是 Windows 专有。其它平台安静跳过，不影响桌宠本体。
        if (!OperatingSystem.IsWindows())
        {
            Logger.Log("[Voice] 当前平台不支持语音输出，已跳过");
            return;
        }

        CleanupOutput();

        try
        {
            var reader = new VorbisReader(path);
            _provider = new VorbisSampleProvider(reader);

            _output = new WaveOutEvent { DesiredLatency = 200, NumberOfBuffers = 3 };
            _output.PlaybackStopped += OnPlaybackStopped;   // 播完自动收拾，不握着资源

            // 24kHz mono float → 44100/16bit，只是采样率转换，不做有损编码。
            // 失败就退回直接喂 float。
            try
            {
                _resampler = new MediaFoundationResampler(
                    _provider.ToWaveProvider(),
                    new WaveFormat(44100, 16, _provider.WaveFormat.Channels));
                _output.Init(_resampler);
            }
            catch (Exception ex)
            {
                Logger.Error("[Voice] 重采样不可用，改为直接输出原始格式", ex);
                try { _resampler?.Dispose(); } catch { }
                _resampler = null;
                _output.Init(_provider);
            }

            _output.Volume = _volume;
            _output.Play();

            _lastPlayed = path;
            _warnedKey = null;
            Logger.Log($"[Voice] 播放 {Path.GetFileName(path)}"
                       + $"（{_provider.WaveFormat.SampleRate}Hz {_provider.WaveFormat.Channels}ch）");

            // 台词气泡：同名 .txt（由 fetch_voice.py 顺带下载），没有就传空串
            string line = VoiceCatalog.LineOf(path);
            Speaking?.Invoke(line);
        }
        catch (Exception ex)
        {
            Logger.Error("[Voice] 播放失败", ex);
            CleanupOutput();
        }
    }

    /// <summary>
    /// 播放自然结束时释放资源。
    ///
    /// ⚠ 这个回调在 NAudio 的音频线程上触发，不是 UI 线程。
    /// 如果直接在这里 Dispose，会和 UI 线程的 PlayFile / Stop 抢同一批字段
    /// （双重释放、偶发播不出声）。所以只把「清理」这个动作 Post 回 UI 线程，
    /// 由 UI 线程统一处理 —— 和所有其它调用处在同一个线程上，天然没有竞态。
    /// </summary>
    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        var finished = sender;

        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;

            // 还是当前这个输出 → 正常收尾；
            // 已经被换掉（说明 PlayFile/Stop 已经清理过）→ 什么都不做
            if (ReferenceEquals(_output, finished)) CleanupOutput();
        });
    }

    /// <summary>
    /// 统一收拾播放链上的三样东西，顺序：先摘事件并停输出，再释放重采样器和解码器。
    /// 先摘事件是为了避免 Dispose 再次触发 PlaybackStopped 造成重入。
    /// </summary>
    private void CleanupOutput()
    {
        var output = _output;
        _output = null;
        if (output != null)
        {
            try { output.PlaybackStopped -= OnPlaybackStopped; } catch { }
            try { output.Stop(); } catch { }
            try { output.Dispose(); } catch { }
        }

        var resampler = _resampler;
        _resampler = null;
        try { resampler?.Dispose(); } catch { }

        var provider = _provider;
        _provider = null;
        try { provider?.Dispose(); } catch { }
    }

    public void Stop()
    {
        if (_disposed) return;
        CleanupOutput();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Speaking = null;
        CleanupOutput();
    }

    /// <summary>把 NVorbis 的 float 输出包装成 NAudio 的采样源。</summary>
    private sealed class VorbisSampleProvider : ISampleProvider
    {
        private readonly VorbisReader _reader;

        public WaveFormat WaveFormat { get; }

        public VorbisSampleProvider(VorbisReader reader)
        {
            _reader = reader;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(reader.SampleRate, reader.Channels);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _reader.ReadSamples(buffer, offset, count);
            return read < 0 ? 0 : read;   // 0 表示这段播完了
        }

        public void Dispose()
        {
            try { _reader.Dispose(); } catch { }
        }
    }
}
