using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Models.Guide;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Models.Guide;
using LR = SecRandom.Langs.SettingsPages.Tutorial.Resources;

namespace SecRandom.Services.Guide;

public partial class GuideService
{
    private readonly List<string> _route = [];
    private readonly HashSet<int> _missedActions = [];
    private bool _progressFinalized;
    private bool _numberDrawn;
    private Action? _detachAction;

    private static string TutorialText(string key) => LR.ResourceManager.GetString(key, LR.Culture) ?? key;

    internal bool SnoozedToday
    {
        get => _state.SnoozedOn == DateOnly.FromDateTime(DateTime.Now);
        set
        {
            _state.SnoozedOn = value ? DateOnly.FromDateTime(DateTime.Now) : null;
            SaveState();
            GuideStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal string GetLessonStatus(string path) =>
        _state.CompletedSteps.Contains(path) ? "completed" :
        _state.ResumeLines.ContainsKey(path) ? "inProgress" :
        _state.SkippedSteps.Contains(path) ? "skipped" : "new";

    private void ClearResumePosition(string path)
    {
        _state.ResumeLines.Remove(path);
        if (path == "rollCall/basics") _state.ResumeRollCallAsNumbers = false;
    }

    private void FinishProgress(string path, bool skipped)
    {
        _progressFinalized = true;
        ClearResumePosition(path);
        var wasCompleted = _state.CompletedSteps.Contains(path);
        if (skipped && !wasCompleted)
            _state.SkippedSteps.Add(path);
        else
        {
            _state.SkippedSteps.Remove(path);
            if (!wasCompleted) _state.CompletedSteps.Add(path);
        }
        SaveState();
        if (!skipped && !wasCompleted && !_manual) GuideStepCompleted?.Invoke(path);
    }

    private void RememberPosition()
    {
        if (_progressFinalized || _currentTopic is null || CurrentLine is null ||
            CurrentStep is not { ShowInCatalog: true } step) return;
        var path = $"{_currentTopic.Id}/{step.Id}";
        if (GetIsGuideCompleted(path)) return; // 回看已完成章节不撤销原先的完成记录。
        var index = step.Lines.IndexOf(CurrentLine);
        if (_missedActions.Count > 0) index = Math.Min(index, _missedActions.Min());
        _state.ResumeLines[path] = index;
        if (path == "rollCall/basics") _state.ResumeRollCallAsNumbers = _numberDrawn;
        _state.SkippedSteps.Remove(path);
        SaveState();
    }

    private int ResumeIndex(GuideTopic topic, GuideStep step)
    {
        if (_lines.Length == 0) return -1;
        if (!_state.ResumeLines.TryGetValue($"{topic.Id}/{step.Id}", out var saved) ||
            saved < 0 || saved >= step.Lines.Count) return 0;
        if (topic.Id == "rosters" && HasNoRosters()) return 0;
        // 不持久化所选文件、预览或抽屉状态；从依赖这些临时状态的提示恢复时重新选择文件。
        if (topic.Id == "rosterImport")
        {
            var preview = step.Lines.FindIndex(line => line.WaitEvent == "tut.roster.import.preview");
            var submit = step.Lines.FindIndex(line => line.WaitEvent == "tut.roster.import.done");
            if (preview >= 0 && saved > preview && saved <= submit) saved = preview;
        }
        return Math.Max(0, Array.IndexOf(_lines, step.Lines[saved]));
    }

    // 保留原有主课程的路径，旧版并行课程只在读取进度或兼容旧调用时映射。
    private static string LessonPath(string path) => path switch
    {
        "lottery/basics" => "rollCall/basics",
        "prizes/basics" or "prizeSetup/basics" => "rosters/basics",
        "lotterySettings/basics" => "rollCallSettings/basics",
        "lotNotice/basics" => "rollNotice/basics",
        "lotHistory/basics" => "rollHistory/basics",
        "auditPrize/basics" => "auditClass/basics",
        "lotDelivery/basics" => "rollDelivery/basics",
        _ => path
    };

    internal static void MergeLessonProgress(GuideStateConfig state)
    {
        var paths = state.CompletedSteps.Concat(state.ResumeLines.Keys).Concat(state.SkippedSteps).Distinct().ToArray();
        foreach (var old in paths)
        {
            var path = LessonPath(old);
            if (old == path) continue;
            var completed = state.CompletedSteps.Remove(old);
            var paused = state.ResumeLines.Remove(old, out var line);
            var skipped = state.SkippedSteps.Remove(old);
            if (completed || state.CompletedSteps.Contains(path))
            {
                if (!state.CompletedSteps.Contains(path)) state.CompletedSteps.Add(path);
                state.ResumeLines.Remove(path);
                state.SkippedSteps.Remove(path);
            }
            else if (paused || state.ResumeLines.ContainsKey(path))
            {
                // 新建流程与旧版不同，不把尚未完成的操作映射到其他按钮。
                state.ResumeLines.TryAdd(path, path == "rosters/basics" ? 0 : line);
                state.SkippedSteps.Remove(path);
            }
            else if (skipped) state.SkippedSteps.Add(path);
        }
    }

    private static bool IsAvailablePath(string path) => ParseStepPath(path) is { } parsed && IsStepAvailable(parsed.Step);
    private static bool HasNoRosters() => IAppHost.TryGetService<IProfileCatalogManager>() is { } catalog &&
        catalog.GetStudentListNames().Count == 0 && catalog.GetPrizeListNames().Count == 0;

    private static bool NeedsEntries() => IAppHost.TryGetService<IProfileCatalogManager>() is { } catalog &&
        !catalog.GetStudentListNames().Any(name =>
            catalog.LoadStudentList(name)?.Students.Any(item => item.IsCandidate) == true) &&
        !catalog.GetPrizeListNames().Any(name =>
            catalog.LoadPrizeList(name)?.Prizes.Any(item => item.IsCandidate) == true);

    internal bool CanStartRoute(string id) => id switch
    {
        "draw" => IsAvailablePath("rollCall/basics"),
        "numbers" => IsAvailablePath("numberDraw/basics"),
        "quick" => IsAvailablePath("floating/intro") &&
                   IAppHost.TryGetService<FeatureRuntimeSnapshot>()?.IsEnabled(StartupFeatureCatalog.QuickDraw) != false,
        _ => false
    };

    internal void StartRoute(string id)
    {
        if (!CanStartRoute(id)) return;
        StopGuide();
        _manual = true;
        switch (id)
        {
            case "draw":
                // 已经在首次向导里导过名单时不再要求创建或覆盖它。
                if (NeedsEntries()) _route.Add("rosterImport/basics");
                _route.AddRange(["rollCall/basics", "rollHistory/basics"]);
                break;
            case "numbers":
                _route.AddRange(["randomNumber/basics", "numberDraw/basics"]);
                break;
            case "quick":
                _route.AddRange(["quickDrawSettings/basics", "floating/intro"]);
                break;
        }
        _route.RemoveAll(path => !IsAvailablePath(path));
        if (!ContinueRoute()) StopGuide();
    }

    private bool ShouldOfferLesson(string path) => !_numberDrawn || path != "rollHistory/basics";

    private bool ContinueRoute()
    {
        while (_route.Count > 0)
        {
            var path = _route[0];
            _route.RemoveAt(0);
            if (!ShouldOfferLesson(path) || ParseStepPath(path) is not { } next || !IsStepAvailable(next.Step)) continue;
            if (path == "rosterImport/basics" && _currentTopic?.Id == "rosters")
            {
                if (HasNoRosters()) return false;
                // 抽取任务中已手动填好名单就直接开抽。单独学习导入时保留用户选的章节。
                if (_route.Contains("rollCall/basics") && !NeedsEntries()) continue;
            }
            StartStep(next.Topic, next.Step);
            return true;
        }
        return false;
    }

    private void RemoveMissingLine()
    {
        _lines = _lines.Where(line => !ReferenceEquals(line, CurrentLine)).ToArray();
        _lineIndex = Math.Min(_lineIndex, _lines.Length - 1);
        StartLine(_lines[_lineIndex]);
    }

    // 只订阅该句解析出的真实控件。切页、重排和后退都会解除订阅；迟到的回调不能命中同名下一句。
    private void ObserveAction(Control target, GuideLine line)
    {
        var card = _currentCard;
        void Signal() => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_currentCard, card) && ReferenceEquals(CurrentLine, line))
                PushEvent(line.WaitEvent);
        }, DispatcherPriority.Background);

        if (line.WaitEvent == "ui.click" && target is Button button)
        {
            void Clicked(object? sender, RoutedEventArgs args) => Signal();
            button.AddHandler(Button.ClickEvent, Clicked, RoutingStrategies.Bubble, handledEventsToo: true);
            _detachAction = () => button.RemoveHandler(Button.ClickEvent, Clicked);
            return;
        }

        AvaloniaProperty? watched = (line.WaitEvent, target) switch
        {
            ("ui.selection", SelectingItemsControl) => SelectingItemsControl.SelectedIndexProperty,
            ("ui.value", NumericUpDown) => NumericUpDown.ValueProperty,
            ("ui.value", Slider) => RangeBase.ValueProperty,
            _ => null
        };
        if (watched is null) return;
        void Changed(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == watched && target.IsEffectivelyEnabled &&
                (target.IsKeyboardFocusWithin || target.IsPointerOver || target is ComboBox { IsDropDownOpen: true }))
                Signal();
        }
        target.PropertyChanged += Changed;
        _detachAction = () => target.PropertyChanged -= Changed;
    }
}
