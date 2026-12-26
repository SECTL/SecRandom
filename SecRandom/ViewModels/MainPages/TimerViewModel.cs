using System.ComponentModel;
using System.Diagnostics;
using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Services.Draw;
using SecRandom.Core.Icons;
using R = SecRandom.Langs.MainPages.Timer.Resources;

namespace SecRandom.ViewModels.MainPages;

public sealed partial class TimerViewModel : ObservableObject, IDisposable
{
    private readonly MainConfigHandler _configHandler;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly EventHandler _refreshHandler;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimerMode _mode;
    private bool _isRunning;
    private TimeSpan _remaining = TimeSpan.FromMinutes(5);
    private TimeSpan _elapsed;
    private long _startedAt;
    private long _deadline;
    private bool _finished;
    private double _totalSeconds = TimeSpan.FromMinutes(5).TotalSeconds;
    private bool _disposed;
    private TimeSpan _lastLapTime;
    private int _presetCategoryIndex;
    private bool _showStopwatchMilliseconds;
    private int _attachedViewCount;
    private bool _refreshTimerRunning;
    private bool _autoMiniWindowTriggered;
    private bool _hasStarted;
    private bool _isFullScreen;

    /// <summary>页面上最后一次操作发生在哪一刻（_clock 的毫秒数）；打开页面本身算一次操作。</summary>
    private long _lastActivityAt;

    private readonly DrawAudioService? _audio;

    public TimerViewModel(MainConfigHandler configHandler, DrawAudioService? audio = null)
    {
        _audio = audio;
        _configHandler = configHandler;
        LoadRecentPresets();
        _refreshHandler = (_, _) => Refresh();
        _refreshTimer.Tick += _refreshHandler;
        // 定时器不在这里启动：只有视图可见且计时真的在走时才需要刷新
        Refresh();
    }

    /// <summary>
    ///     计时走过设定时长、该自动缩成小窗时触发一次。窗口怎么切由 <c>TimerViewService</c> 决定：
    ///     这个 ViewModel 只管计时与大窗/小窗共用的状态，不碰窗口。
    /// </summary>
    public event Action? AutoMiniWindowRequested;

    /// <summary>
    ///     计时器视图或迷你窗可见时调用。两者可能同时存在（迷你窗由完整视图打开），因此按引用计数。
    /// </summary>
    /// <remarks>
    ///     从"没有视图"变成"有视图"（打开页面、或从小窗还原大窗）本身算一次操作：无操作计时从这一刻
    ///     起算。少了这一步，页面一打开就会拿"上一次操作到现在"的时长去判定——应用开着一小时才打开
    ///     计时器时，它会在打开的那一瞬间就缩下去。
    /// </remarks>
    public void AttachRefresh()
    {
        if (_attachedViewCount == 0)
            NotifyUserActivity();

        _attachedViewCount++;
        Refresh();
    }

    /// <summary>
    ///     计时器视图或迷你窗从可视树移除时调用。
    /// </summary>
    public void DetachRefresh()
    {
        if (_attachedViewCount > 0)
            _attachedViewCount--;

        UpdateRefreshTimer();
    }

    /// <summary>
    ///     页面上发生了一次操作：把"无操作时间"清零，并重新允许自动缩小。
    /// </summary>
    /// <remarks>
    ///     完整视图打开时也要调用一次——"刚打开页面"本身就是一次操作，无操作计时从这一刻起算。
    ///     指针在窗口里移动也算：鼠标正停在窗口上时把它缩下去，比多等一会儿更让人意外。
    /// </remarks>
    public void NotifyUserActivity()
    {
        _lastActivityAt = _clock.ElapsedMilliseconds;
        _autoMiniWindowTriggered = false;
        UpdateRefreshTimer();
    }

    public bool IsCountdownMode => _mode == TimerMode.Countdown;
    public bool IsStopwatchMode => _mode == TimerMode.Stopwatch;
    public bool IsClockMode => _mode == TimerMode.Clock;
    public bool HasControls => !IsClockMode;
    public bool IsRunning => _isRunning;
    public string PageTitle => R.Page_Title;
    public string CountdownModeText => R.C_Countdown;
    public string StopwatchModeText => R.C_Stopwatch;
    public string ClockModeText => R.C_Clock;
    public string StartPauseText => _isRunning ? R.C_Pause : R.C_Start;
    public string ResetText => R.C_Reset;
    public string PresetsTitle => R.C_Presets;
    public string CommonPresetsText => R.C_CommonPresets;
    public string RecentPresetsText => R.C_RecentPresets;
    public string StopwatchHint => R.C_Stopwatch;
    public string StopwatchDetails => R.M_StopwatchDetails;
    public string ClockHint => R.C_Clock;
    public string ClockDetails => R.M_ClockDetails;
    public string LapText => R.C_Lap;
    public string ClearLapsText => R.C_ClearLaps;
    public string TotalTimeText => R.C_TotalTime;
    public string ShowMillisecondsText => R.C_ShowMilliseconds;
    public string MiniWindowText => R.C_MiniWindow;
    public string FullScreenText => _isFullScreen ? R.C_ExitFullScreen : R.C_FullScreen;
    public string FullScreenHintText => R.C_HoldExitFullScreen;
    public string RestoreText => R.C_Restore;
    public string StartPauseIcon => _isRunning ? FluentIcons.PauseFilled : FluentIcons.PlayFilled;
    public string FullScreenIcon => _isFullScreen
        ? FluentIcons.FullScreenMinimizeFilled
        : FluentIcons.FullScreenMaximizeFilled;
    public bool IsFullScreen => _isFullScreen;
    public ObservableCollection<StopwatchLap> Laps { get; } = [];
    public ObservableCollection<RecentTimerPreset> RecentPresets { get; } = [];
    public bool HasLaps => Laps.Count > 0;
    public bool HasNoRecentPresets => RecentPresets.Count == 0;
    public string NoRecentPresetsText => R.M_NoRecentPresets;
    public bool IsRecentPresetMode => PresetCategoryIndex == 1;
    public int PresetCategoryIndex
    {
        get => _presetCategoryIndex;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (_presetCategoryIndex == value)
                return;
            _presetCategoryIndex = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRecentPresetMode));
        }
    }
    public bool ShowStopwatchMilliseconds
    {
        get => _showStopwatchMilliseconds;
        set
        {
            if (_showStopwatchMilliseconds == value)
                return;

            _showStopwatchMilliseconds = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayTime));
        }
    }
    public string DisplayTime => IsStopwatchMode
        ? FormatStopwatchTime(_elapsed, _showStopwatchMilliseconds)
        : FormatTime(IsCountdownMode ? _remaining : DateTime.Now.TimeOfDay);
    public DateTime ClockTime => DateTime.Now;
    public DateTime StopwatchFaceTime => DateTime.Today.Add(_elapsed);
    public string SecondaryText => IsCountdownMode
        ? $"{Math.Round(Progress * 100):0}%"
        : IsClockMode
            ? DateTime.Now.ToString("yyyy-MM-dd dddd")
            : string.Empty;
    public TimeSpan SelectedTime
    {
        get => _remaining;
        set => SetCountdown(value, remember: true);
    }
    public IBrush RingBrush => _finished || (IsCountdownMode && _remaining <= TimeSpan.FromSeconds(10) && _remaining > TimeSpan.Zero)
        ? Brushes.IndianRed
        : Brushes.DodgerBlue;
    public double Progress => IsCountdownMode && _totalSeconds > 0
        ? Math.Clamp(_remaining.TotalSeconds / _totalSeconds, 0, 1)
        : 0;
    public int ModeIndex
    {
        get => (int)_mode;
        set => SetMode(value);
    }

    public string HoursText
    {
        get => ((int)_remaining.TotalHours).ToString("00");
        set => SetTimePart(value, TimePart.Hours);
    }

    public string MinutesText
    {
        get => _remaining.Minutes.ToString("00");
        set => SetTimePart(value, TimePart.Minutes);
    }

    public string SecondsText
    {
        get => _remaining.Seconds.ToString("00");
        set => SetTimePart(value, TimePart.Seconds);
    }

    [RelayCommand]
    private void ToggleStartPause()
    {
        if (_isRunning)
            Pause();
        else
            Start();
    }

    [RelayCommand]
    private void Reset()
    {
        _isRunning = false;
        _hasStarted = false;
        _finished = false;
        _autoMiniWindowTriggered = false;
        if (IsCountdownMode)
            _remaining = TimeSpan.FromSeconds(_totalSeconds);
        else
        {
            _elapsed = TimeSpan.Zero;
            ClearLaps();
        }
        Refresh();
    }

    [RelayCommand]
    private void SetPreset(object seconds)
    {
        if (seconds is int value)
            SetCountdown(TimeSpan.FromSeconds(Math.Max(0, value)), remember: true);
        
        if (seconds is string preset && int.TryParse(preset, out var parsed))
            SetCountdown(TimeSpan.FromSeconds(Math.Max(0, parsed)), remember: true);
    }

    [RelayCommand]
    private void AddLap()
    {
        if (!IsStopwatchMode)
            return;

        UpdateTime();
        var lapTime = _elapsed - _lastLapTime;
        _lastLapTime = _elapsed;
        Laps.Add(new StopwatchLap(
            Laps.Count + 1,
            FormatStopwatchTime(lapTime),
            FormatStopwatchTime(_elapsed)));
        OnPropertyChanged(nameof(HasLaps));
    }

    [RelayCommand]
    private void ClearLaps()
    {
        Laps.Clear();
        _lastLapTime = TimeSpan.Zero;
        OnPropertyChanged(nameof(HasLaps));
    }

    public void HandleKey(Avalonia.Input.Key key)
    {
        if (key == Avalonia.Input.Key.Space && HasControls)
        {
            ToggleStartPause();
            return;
        }

        if (key == Avalonia.Input.Key.R && HasControls)
        {
            Reset();
            return;
        }

        if (IsCountdownMode && !_isRunning && key is Avalonia.Input.Key.Up or Avalonia.Input.Key.Down)
            SetCountdown(_remaining + TimeSpan.FromSeconds(key == Avalonia.Input.Key.Up ? 10 : -10));
    }

    public void SetFullScreenState(bool value)
    {
        if (_isFullScreen == value)
            return;

        _isFullScreen = value;
        OnPropertyChanged(nameof(IsFullScreen));
        OnPropertyChanged(nameof(FullScreenText));
        OnPropertyChanged(nameof(FullScreenIcon));
    }

    private void SetMode(int value)
    {
        var mode = (TimerMode)Math.Clamp(value, (int)TimerMode.Countdown, (int)TimerMode.Clock);
        if (_mode == mode)
            return;

        _isRunning = false;
        _finished = false;
        _autoMiniWindowTriggered = false;
        _mode = mode;
        _hasStarted = false;
        Refresh();
    }

    private void SetCountdown(TimeSpan value, bool remember = false)
    {
        _isRunning = false;
        _finished = false;
        _hasStarted = false;
        // 重新设定时长＝新的一次计时：自动缩小的"这次已经缩过"要跟着重置
        _autoMiniWindowTriggered = false;
        _remaining = value < TimeSpan.Zero ? TimeSpan.Zero : value;
        _totalSeconds = Math.Max(1, _remaining.TotalSeconds);
        if (remember)
            RememberRecentPreset((int)_remaining.TotalSeconds);
        Refresh();
    }

    private void LoadRecentPresets()
    {
        var values = _configHandler.Data.RecentTimerPresetSeconds
            .Where(seconds => seconds > 0)
            .Distinct()
            .Take(6)
            .ToArray();
        _configHandler.Data.RecentTimerPresetSeconds = values.ToList();
        foreach (var seconds in values)
            RecentPresets.Add(new RecentTimerPreset(seconds, FormatDuration(seconds)));
        OnPropertyChanged(nameof(HasNoRecentPresets));
    }

    private void RememberRecentPreset(int seconds)
    {
        if (seconds <= 0)
            return;

        var values = _configHandler.Data.RecentTimerPresetSeconds;
        values.Remove(seconds);
        values.Insert(0, seconds);
        if (values.Count > 6)
            values.RemoveRange(6, values.Count - 6);

        RecentPresets.Clear();
        foreach (var value in values)
            RecentPresets.Add(new RecentTimerPreset(value, FormatDuration(value)));
        OnPropertyChanged(nameof(HasNoRecentPresets));
        _configHandler.Save();
    }

    private static string FormatDuration(int seconds)
    {
        var value = TimeSpan.FromSeconds(seconds);
        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes:00}:{value.Seconds:00}";
    }

    private void SetTimePart(string? value, TimePart part)
    {
        if (!int.TryParse(value, out var parsed))
            return;

        var hours = (int)_remaining.TotalHours;
        var minutes = _remaining.Minutes;
        var seconds = _remaining.Seconds;
        switch (part)
        {
            case TimePart.Hours:
                hours = Math.Max(0, parsed);
                break;
            case TimePart.Minutes:
                minutes = Math.Clamp(parsed, 0, 59);
                break;
            default:
                seconds = Math.Clamp(parsed, 0, 59);
                break;
        }

        SetCountdown(new TimeSpan(hours, minutes, seconds));
    }

    private void Start()
    {
        if (IsCountdownMode && _remaining <= TimeSpan.Zero)
            return;

        _finished = false;
        _hasStarted = true;
        _isRunning = true;
        if (IsCountdownMode)
            _deadline = _clock.ElapsedMilliseconds + (long)_remaining.TotalMilliseconds;
        else
            _startedAt = _clock.ElapsedMilliseconds;
        Refresh();
    }

    private void Pause()
    {
        UpdateTime();
        _isRunning = false;
        Refresh();
    }

    private void Refresh()
    {
        if (_disposed)
            return;

        UpdateTime();
        TryRequestAutoMiniWindow();
        foreach (var name in new[]
        {
            nameof(IsCountdownMode), nameof(IsStopwatchMode), nameof(IsClockMode), nameof(HasControls),
            nameof(ModeIndex), nameof(IsRunning), nameof(StartPauseText), nameof(DisplayTime),
            nameof(SecondaryText), nameof(ClockTime), nameof(StopwatchFaceTime), nameof(RingBrush), nameof(Progress), nameof(HasLaps),
            nameof(SelectedTime), nameof(HoursText), nameof(MinutesText), nameof(SecondsText), nameof(StartPauseIcon)
        })
            OnPropertyChanged(name);

        UpdateRefreshTimer();
    }

    /// <summary>
    ///     只在真正需要驱动界面时运行定时器：计时进行中需要 33ms（秒表毫秒显示与进度环），
    ///     时钟模式可见时每秒刷新一次即可，静止的倒计时/秒表在**看着自动缩小时**每秒一次。
    ///     这样关闭计时器窗口后不会再有 30Hz 的空转刷新。
    /// </summary>
    /// <remarks>
    ///     「看着自动缩小」这一支不能省：页面停着不动时既没有计时在走、也不是时钟模式，
    ///     如果这里不跑，"无操作一段时间"就永远等不到人来判定——那正是这个功能要处理的场景。
    /// </remarks>
    private void UpdateRefreshTimer()
    {
        if (_disposed)
            return;

        var ticking = _attachedViewCount > 0 && _isRunning;
        var clockVisible = _attachedViewCount > 0 && !_isRunning && IsClockMode;
        var autoMiniWindowWatch = IsAutoMiniWindowWatchActive();
        var shouldRun = ticking || clockVisible || autoMiniWindowWatch;

        if (shouldRun)
        {
            var interval = ticking ? TimeSpan.FromMilliseconds(33) : TimeSpan.FromSeconds(1);
            if (_refreshTimer.Interval != interval)
                _refreshTimer.Interval = interval;
        }

        if (shouldRun == _refreshTimerRunning)
            return;

        _refreshTimerRunning = shouldRun;
        if (shouldRun)
            _refreshTimer.Start();
        else
            _refreshTimer.Stop();
    }

    /// <summary>还需要盯着"有没有操作"：页面开着、当前模式开了自动缩小、这一段无操作还没缩过。</summary>
    private bool IsAutoMiniWindowWatchActive() =>
        _attachedViewCount > 0
        && !_autoMiniWindowTriggered
        && IsAutoMiniWindowEnabledForCurrentMode()
        && (IsClockMode || _hasStarted);

    /// <summary>
    ///     已开始的计时器在页面上一段时间没有任何操作时请求一次自动缩小。只评估、不切窗口：窗口归 TimerViewService 管。
    /// </summary>
    /// <remarks>
    ///     看的是**人有没有在动这个页面**，不是计时走了多久：按开始、选预设、切模式、点按钮、鼠标在窗口里动，
    ///     任何一次都会把无操作计时清零（见 <see cref="NotifyUserActivity" />）。三种模式各有开关，
    ///     默认只开倒计时；同一段无操作只缩一次，下一次操作才重新开始算。
    /// </remarks>
    private void TryRequestAutoMiniWindow()
    {
        if (_disposed || !IsAutoMiniWindowWatchActive())
            return;

        var settings = _configHandler.Data.EffectiveTimerSettings;
        var idleSeconds = (_clock.ElapsedMilliseconds - _lastActivityAt) / 1000d;

        if (!settings.ShouldShrinkToMiniWindow(IsAutoMiniWindowEnabledForCurrentMode(), idleSeconds, _autoMiniWindowTriggered))
            return;

        _autoMiniWindowTriggered = true;
        AutoMiniWindowRequested?.Invoke();
    }

    /// <summary>当前模式（倒计时/秒表/时钟）有没有开自动缩小。</summary>
    private bool IsAutoMiniWindowEnabledForCurrentMode()
    {
        var settings = _configHandler.Data.EffectiveTimerSettings;
        return _mode switch
        {
            TimerMode.Countdown => settings.AutoMiniWindowCountdownEnabled,
            TimerMode.Stopwatch => settings.AutoMiniWindowStopwatchEnabled,
            TimerMode.Clock => settings.AutoMiniWindowClockEnabled,
            _ => false
        };
    }

    private void UpdateTime()
    {
        if (!_isRunning)
            return;

        if (IsCountdownMode)
        {
            var before = _remaining;
            _remaining = TimeSpan.FromMilliseconds(Math.Max(0, _deadline - _clock.ElapsedMilliseconds));
            if (CountdownEffect(before, _remaining) is { } trigger)
                _ = _audio?.TriggerEffectAsync(trigger);
            if (_remaining > TimeSpan.Zero)
                return;

            _isRunning = false;
            _finished = true;
        }
        else
        {
            _elapsed += TimeSpan.FromMilliseconds(Math.Max(0, _clock.ElapsedMilliseconds - _startedAt));
            _startedAt = _clock.ElapsedMilliseconds;
        }
    }

    internal static SoundEffectEvent? CountdownEffect(TimeSpan before, TimeSpan remaining)
    {
        var seconds = Math.Ceiling(remaining.TotalSeconds);
        if (seconds >= Math.Ceiling(before.TotalSeconds)) return null;
        return seconds switch
        {
            0 => SoundEffectEvent.TimerEnd,
            <= 3 => SoundEffectEvent.TimerTick,
            _ => null
        };
    }

    private static string FormatTime(TimeSpan value) => value.TotalHours >= 1
        ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}"
        : $"{value.Minutes:00}:{value.Seconds:00}";

    private static string FormatStopwatchTime(TimeSpan value, bool includeMilliseconds = true) => value.TotalHours >= 1
        ? $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}{(includeMilliseconds ? $".{value.Milliseconds:000}" : string.Empty)}"
        : $"{value.Minutes:00}:{value.Seconds:00}{(includeMilliseconds ? $".{value.Milliseconds:000}" : string.Empty)}";

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _refreshTimer.Stop();
        _refreshTimer.Tick -= _refreshHandler;
    }

    private enum TimerMode
    {
        Countdown,
        Stopwatch,
        Clock
    }

    private enum TimePart
    {
        Hours,
        Minutes,
        Seconds
    }

    public sealed record StopwatchLap(int Number, string LapTime, string TotalTime);
    public sealed record RecentTimerPreset(int Seconds, string Label);
}
