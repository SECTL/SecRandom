using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Models.Orchestration;
using SecRandom.Core.Services.Profiles;
using SecRandom.Views.SettingsPages.ListManagement;
using PR = SecRandom.Langs.SettingsPages.Picking.Resources;

namespace SecRandom.Views.SettingsPages.Picking;

/// <summary>
///     右侧抽屉里创建或编辑一个编排名单：名称、来源名单和轮次数。
/// </summary>
/// <remarks>
///     The drawer owns the draft and only hands a finished result back through the page's callback, so cancelling
///     leaves the stored profile untouched. The name may stay blank: the page then names the list after its source
///     list.
/// </remarks>
public partial class OrchestrationEditorDrawer : UserControl, INotifyPropertyChanged
{
    private readonly Action<OrchestrationEditorResult> _apply;
    private readonly OrchestrationProfile? _profile;
    private RosterChoice? _selectedSourceList;
    private string _profileName = string.Empty;
    private double _roundCount = 1;
    private event PropertyChangedEventHandler? NotifyPropertyChanged;

    public OrchestrationEditorDrawer(OrchestrationProfile? profile, Action<OrchestrationEditorResult> apply)
    {
        _profile = profile;
        _apply = apply;
        var catalog = IAppHost.GetService<IProfileCatalogManager>();
        SourceLists = RosterChoice.Load(catalog, allowInventory: true);
        if (profile is not null)
        {
            _profileName = profile.Name;
            // 来源已丢失时，必须由用户显式选择替代名单，不能把同名旧名单或首项绑定回去。
            var key = new DrawListKey(profile.SourceListName, profile.Target == OrchestrationTarget.Lottery);
            _selectedSourceList = SourceLists.FirstOrDefault(option => option.Key == key);
            _roundCount = profile.EffectiveRoundCount;
        }
        else
            _selectedSourceList = SourceLists.FirstOrDefault();

        DataContext = this;
        InitializeComponent();
    }

    public IReadOnlyList<RosterChoice> SourceLists { get; }

    public bool IsEditing => _profile is not null;

    public string Title => IsEditing ? PR.S_Orchestration_ProfileEdit : PR.S_Orchestration_ProfileNew;

    public string PrimaryButtonText => IsEditing ? PR.C_Orchestration_Save : PR.C_Orchestration_Create;

    public bool HasAnySourceList => SourceLists.Count > 0;

    public string ProfileName
    {
        get => _profileName;
        set
        {
            if (_profileName == value)
                return;
            _profileName = value ?? string.Empty;
            OnPropertyChanged();
        }
    }

    public RosterChoice? SelectedSourceList
    {
        get => _selectedSourceList;
        set
        {
            if (_selectedSourceList == value)
                return;
            _selectedSourceList = value;
            OnPropertyChanged();
        }
    }

    public double RoundCount
    {
        get => _roundCount;
        set
        {
            var clamped = Math.Clamp(value, 1, OrchestrationProfile.MaxRounds);
            if (Math.Abs(clamped - _roundCount) < 0.0001)
                return;
            _roundCount = clamped;
            OnPropertyChanged();
        }
    }

    // AvaloniaObject 已经有一个 PropertyChanged，所以实现接口时改用私有事件转发。
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }

    private void CancelButton_OnClick(object? sender, RoutedEventArgs e) => SettingsView.Current?.CloseDrawer();

    private void ConfirmButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (SelectedSourceList is not { } source)
        {
            this.ShowWarningToast(PR.M_Orchestration_SourceRequired);
            return;
        }

        var target = source.Key.IsPrize ? OrchestrationTarget.Lottery : OrchestrationTarget.RollCall;
        var name = string.IsNullOrWhiteSpace(ProfileName) ? source.Label : ProfileName.Trim();
        _apply(new OrchestrationEditorResult(name, target, source.Key.Name,
            (int)Math.Clamp(RoundCount, 1, OrchestrationProfile.MaxRounds)));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>What the 编排名单抽屉 hands back once the user confirms.</summary>
public sealed record OrchestrationEditorResult(string Name, OrchestrationTarget Target, string SourceListName, int RoundCount);
