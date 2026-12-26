using System.Collections.Specialized;
using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Notification;
using R = SecRandom.Langs.SettingsPages.Picking.Resources;

namespace SecRandom.Views.SettingsPages.Picking;

/// <summary>四个入口使用同一组选项；以枚举值而非翻译后的标签回填选择。</summary>
public sealed class ResultContentSelection : ObservableObject
{
    private readonly MainConfigModel _config;
    private readonly NotificationSettingsType _kind;
    private readonly bool _fullscreen;
    private readonly bool _floating;
    private readonly Action _save;

    public ResultContentSelection(MainConfigModel config, Action save,
        NotificationSettingsType kind = NotificationSettingsType.RollCall, bool fullscreen = false, bool floating = false)
    {
        _config = config;
        _kind = kind;
        _fullscreen = fullscreen;
        _floating = floating;
        _save = save;
        Refresh();
    }

    public sealed record Option(ResultContent Value, string Label)
    {
        public override string ToString() => Label;
    }

    public AvaloniaList<Option> Options { get; } = [];
    public AvaloniaList<Option> Selected { get; } = [];
    public bool IsWriting { get; private set; }
    private ResultContent Content => ResultPresentation.Resolve(_config, _kind, _fullscreen, _floating);
    public bool HasImage => Content.HasFlag(ResultContent.Image);
    public bool HasMember => Content.HasFlag(ResultContent.Member);
    public bool IsMixed => HasImage && Content != ResultContent.Image;

    // 跟随时，不同来源可能一边是纯图、另一边是文字，两种设置都需要保留。
    private IEnumerable<ResultContent> Sources => _fullscreen && Following
        ? Enum.GetValues<NotificationSettingsType>().Select(kind => ResultPresentation.Resolve(_config, kind, fullscreen: true))
        : [Content];
    public bool UsesImageOnly => Sources.Any(value => value == ResultContent.Image);
    public bool UsesText => Sources.Any(value => value != ResultContent.Image);

    public bool Following
    {
        get => ResultPresentation.IsFollowing(_config, _kind, _fullscreen, _floating);
        set
        {
            if (value == Following || SettingsView.Current?.IsPreviewMode == true) return;
            Write(() => ResultPresentation.SetFollowing(_config, _kind, value, _fullscreen, _floating));
        }
    }

    public void Detach() => Selected.CollectionChanged -= SelectionChanged;

    public void Refresh()
    {
        Detach();
        Option[] options =
        [
            new(ResultContent.Name, R.O_ResultContent_Name), new(ResultContent.Number, R.O_ResultContent_Number),
            new(ResultContent.Image, R.O_ResultContent_Image), new(ResultContent.Group, R.O_ResultContent_Group),
            new(ResultContent.Member, R.O_ResultContent_Member), new(ResultContent.Tags, R.O_ResultContent_Tags)
        ];
        if (!Options.SequenceEqual(options))
        {
            Selected.Clear();
            Options.Clear();
            Options.AddRange(options);
        }

        var content = Content;
        if (SelectedFlags() != content)
        {
            Selected.Clear();
            Selected.AddRange(Options.Where(option => content.HasFlag(option.Value)));
        }
        Selected.CollectionChanged += SelectionChanged;
        OnPropertyChanged(nameof(Following));
        OnPropertyChanged(nameof(HasMember));
        OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(IsMixed));
        OnPropertyChanged(nameof(UsesImageOnly));
        OnPropertyChanged(nameof(UsesText));
    }

    private ResultContent SelectedFlags() => Selected.Aggregate(ResultContent.None, (value, option) => value | option.Value);

    private void SelectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var content = SelectedFlags();
        if (content == ResultContent.None || Following || SettingsView.Current?.IsPreviewMode == true)
        {
            // 最后一项不能移除，恢复原选择而不是强制显示姓名。
            Refresh();
            return;
        }
        if (content != Content)
            Write(() => ResultPresentation.Set(_config, _kind, content, _fullscreen, _floating));
    }

    private void Write(Action update)
    {
        IsWriting = true;
        try { update(); }
        finally { IsWriting = false; }
        Refresh();
        _save();
    }
}
