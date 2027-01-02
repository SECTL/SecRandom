using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Core.Services.Profiles;
using SecRandom.Helpers;
using SecRandom.Views.SettingsPages.ListManagement;
using LR = SecRandom.Langs.SettingsPages.HistoryManagement.Resources;

namespace SecRandom.Views.SettingsPages.History;

/// <summary>
///     名单历史记录组的管理页：顶部工具栏 + 表格展示，新建和改名在模态对话框里完成。
///     页面不出现在侧栏（由历史记录管理页的记录组设置卡跳转进来）。
/// </summary>
/// <remarks>
///     The table is the whole surface of this feature now: the old inline expander edited one row at a time inside a
///     collapsed card, so a group's count, its rename affordance and its delete confirmation were never visible at
///     the same time. All catalog operations use the selected store and name, never the active profile.
///     <para>
///         Creating and renaming both ask one short question — the group's name — so they share a modal
///         <see cref="FAContentDialog" /> instead of a drawer: the field validates live against
///         <see cref="HistoryGroupName" /> plus the catalog's existing names, which keeps the primary button disabled
///         until the name is acceptable and puts the reason right under the field.
///     </para>
/// </remarks>
[PageInfo("settings.history.groups", FluentIcons.HistoryFilled, "settings.history", isHide: true)]
public partial class HistoryGroupSettingsPage : UserControl, INotifyPropertyChanged
{
    private IHistoryGroupCatalog? _historyGroupCatalog;
    private HistoryGroupRow? _selectedRow;
    private RosterChoice? _selectedRoster;
    private bool _refreshingRosters;
    private event PropertyChangedEventHandler? NotifyPropertyChanged;

    public HistoryGroupSettingsPage()
    {
        DataContext = this;
        InitializeComponent();
        RefreshRosters();
    }

    public ObservableCollection<HistoryGroupRow> Rows { get; } = [];

    public bool HasRoster => _selectedRoster is not null;

    public string EmptyTitle => HasRoster ? LR.S_HistoryGroups_Empty : Langs.SettingsPages.ListManagement.RollCallList.Resources.C_NoList;

    public bool IsEmpty => Rows.Count == 0;

    public bool HasSelection => _selectedRow is not null;

    public string CountText => string.Format(CultureInfo.CurrentCulture, LR.M_HistoryGroups_Count, Rows.Count);

    private static HistoryGroupKind Kind(DrawListKey key) =>
        key.IsPrize ? HistoryGroupKind.Lottery : HistoryGroupKind.RollCall;

    private IHistoryGroupCatalog? HistoryGroupCatalog =>
        _historyGroupCatalog ??= IAppHost.TryGetService<IHistoryGroupCatalog>();

    // AvaloniaObject 已经有一个 PropertyChanged，所以实现接口时改用私有事件转发。
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }

    private void OnAttachedToVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        // 页面实例由 DI 复用，从别处返回时必须重新读一遍目录，否则删掉的组会留在表格里
        RefreshRosters();
    }

    private void RefreshRosters()
    {
        var profiles = IAppHost.TryGetService<IProfileService>();
        var choices = HistoryRosterChoices.Load(out _);
        var selection = choices.FirstOrDefault(choice => choice.Key == _selectedRoster?.Key)
            ?? choices.FirstOrDefault(choice => !choice.Key.IsPrize && choice.Key.Name == profiles?.CurrentStudentList?.Name)
            ?? choices.FirstOrDefault(choice => choice.Key.IsPrize && choice.Key.Name == profiles?.CurrentPrizeList?.Name)
            ?? choices.FirstOrDefault();
        _refreshingRosters = true;
        try
        {
            GroupRoster.ItemsSource = choices;
            GroupRoster.SelectedItem = selection;
            GroupRoster.IsEnabled = choices.Count > 0;
        }
        finally
        {
            _refreshingRosters = false;
        }
        SelectRoster(selection);
    }

    private void GroupRoster_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_refreshingRosters)
            SelectRoster(GroupRoster.SelectedItem as RosterChoice);
    }

    private void SelectRoster(RosterChoice? choice)
    {
        if (_selectedRoster?.Key != choice?.Key)
            _selectedRow = null;
        _selectedRoster = choice;
        OnPropertyChanged(nameof(HasRoster));
        OnPropertyChanged(nameof(EmptyTitle));
        RefreshRows();
    }

    /// <summary>Rebuilds the rows from the catalog, keeping the selected group selected when it still exists.</summary>
    public void RefreshRows()
    {
        var selectedName = _selectedRow?.Name;
        Rows.Clear();

        var catalog = HistoryGroupCatalog;
        if (catalog is not null && _selectedRoster is { Key: var key })
        {
            try
            {
                foreach (var summary in catalog.GetGroupSummaries(Kind(key), key.Name)
                             .OrderBy(item => NaturalNameKey.Create(item.Name)))
                    Rows.Add(new HistoryGroupRow(summary.Name, summary.Count));
            }
            catch (Exception exception)
            {
                this.ShowErrorToast(LR.S_HistoryGroups_Error_SaveFailed, exception);
            }
        }

        _selectedRow = selectedName is null
            ? null
            : Rows.FirstOrDefault(row => string.Equals(row.Name, selectedName, StringComparison.Ordinal));

        if (RowsGrid is not null)
            RowsGrid.SelectedItem = _selectedRow;

        NotifyListState();
    }

    private void NotifyListState()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CountText));
    }

    private void RowsGrid_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selectedRow = RowsGrid.SelectedItem as HistoryGroupRow;
        NotifyListState();
    }

    private void RowsGrid_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is HistoryGroupRow row)
            _ = ShowEditorDialogAsync(row);
    }

    private void NewButton_OnClick(object? sender, RoutedEventArgs e) => _ = ShowEditorDialogAsync(null);

    private void RefreshButton_OnClick(object? sender, RoutedEventArgs e) => RefreshRosters();

    private void RenameButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedRow is { } row)
            _ = ShowEditorDialogAsync(row);
    }

    private void DeleteButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedRow is { } row)
            _ = DeleteAsync(row);
    }

    private void RenameRow_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HistoryGroupRow row)
            _ = ShowEditorDialogAsync(row);
    }

    private void DeleteRow_OnClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HistoryGroupRow row)
            _ = DeleteAsync(row);
    }

    /// <summary>Asks for one group name in a modal dialog and applies it; <paramref name="row" /> null means create.</summary>
    private async Task ShowEditorDialogAsync(HistoryGroupRow? row)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || _selectedRoster is not { } roster)
            return;

        var originalName = row?.Name;
        var textBox = new TextBox
        {
            Text = originalName ?? string.Empty,
            MinWidth = 320,
            MaxLength = HistoryGroupName.MaxLength
        };
        var error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            Foreground = Brushes.OrangeRed
        };

        // 输入框右侧的圆环只表达"已用掉多少字符额度"，不写文字：名字最多 32 个字符，
        // 超过额度由 MaxLength 直接拦住，所以这个环永远不会溢出。
        // 空输入时整个环隐藏——否则一个空环一直挂在输入框右侧很碍眼
        var accentColor = this.TryFindResource("AccentFillColorDefaultBrush", out var accent) &&
                          accent is ISolidColorBrush accentSolid
            ? accentSolid.Color
            : Colors.Gray;
        var usageRing = new CircularProgressRing
        {
            Width = 22,
            Height = 22,
            Thickness = 3.5,
            RingBrush = new SolidColorBrush(accentColor),
            TrackBrush = new SolidColorBrush(accentColor, 0.25),
            IsVisible = false,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center
        };

        var nameField = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8
        };
        nameField.Children.Add(textBox);
        nameField.Children.Add(usageRing);
        Grid.SetColumn(textBox, 0);
        Grid.SetColumn(usageRing, 1);

        var dialog = new FAContentDialog
        {
            Title = originalName is null ? LR.S_HistoryGroups_Add : LR.S_HistoryGroups_Rename,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = string.Format(CultureInfo.CurrentCulture, LR.S_HistoryGroups_Scope, roster.Label), TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = LR.C_HistoryGroups_Name },
                    nameField,
                    error
                }
            },
            PrimaryButtonText = originalName is null ? LR.C_HistoryGroups_Create : LR.S_HistoryGroups_Save,
            CloseButtonText = LR.S_HistoryGroups_Cancel,
            DefaultButton = FAContentDialogButton.Primary
        };

        // 实时校验：名字合法且不与别的组重名时主按钮才可用，错误提示贴在输入框下方
        // 空输入只禁用主按钮、不立刻报错，避免对话框一打开就是红字
        void Validate()
        {
            var valid = TryValidateCandidate(roster.Key, originalName, textBox.Text, out var message);
            error.Text = message;
            error.IsVisible = message.Length > 0;
            dialog.IsPrimaryButtonEnabled = valid;

            var used = textBox.Text?.Length ?? 0;
            usageRing.Value = Math.Min(1d, (double)used / HistoryGroupName.MaxLength);
            usageRing.IsVisible = used > 0;
        }

        textBox.TextChanged += (_, _) => Validate();
        Validate();
        dialog.Opened += (_, _) =>
        {
            textBox.Focus();
            textBox.SelectAll();
        };

        if (await dialog.ShowAsync(topLevel) != FAContentDialogResult.Primary)
            return;

        var name = HistoryGroupName.Normalize(textBox.Text);
        if (!TryApplyGroup(roster.Key, originalName, name, out var failure))
        {
            this.ShowErrorToast(failure);
            return;
        }

        RefreshRows();
        this.ShowSuccessToast(string.Format(CultureInfo.CurrentCulture,
            originalName is null ? LR.M_HistoryGroups_Created : LR.M_HistoryGroups_Renamed, name));
    }

    /// <summary>
    ///     Live name check for the dialog: the Core naming rules first, then the catalog's existing names and the
    ///     unchanged-name rule. Returns <c>false</c> without a message while the field is still empty.
    /// </summary>
    private bool TryValidateCandidate(DrawListKey key, string? originalName, string? rawName, out string message)
    {
        message = string.Empty;

        var name = HistoryGroupName.Normalize(rawName);
        if (name.Length == 0)
            return false;

        if (!HistoryGroupName.Validate(name, out name, out var code))
        {
            message = MapError(code);
            return false;
        }

        var catalog = HistoryGroupCatalog;
        if (catalog is null || _selectedRoster?.Key != key)
        {
            message = LR.S_HistoryGroups_Error_ProfileUnavailable;
            return false;
        }

        if (originalName is not null && string.Equals(name, originalName, StringComparison.Ordinal))
        {
            message = MapError(HistoryGroupName.ErrorNameUnchanged);
            return false;
        }

        var collision = catalog.GetGroupSummaries(Kind(key), key.Name).Any(summary =>
            string.Equals(summary.Name, name, StringComparison.Ordinal)
            && !string.Equals(summary.Name, originalName, StringComparison.Ordinal));
        if (collision)
        {
            message = MapError(HistoryGroupName.ErrorNameExists);
            return false;
        }

        return true;
    }

    /// <summary>Creates or renames through the catalog; on failure the reason is localized for the toast.</summary>
    internal bool TryApplyGroup(DrawListKey key, string? originalName, string name, out string failure)
    {
        failure = string.Empty;

        var catalog = HistoryGroupCatalog;
        if (catalog is null || _selectedRoster?.Key != key)
        {
            failure = LR.S_HistoryGroups_Error_ProfileUnavailable;
            return false;
        }

        try
        {
            if (originalName is null)
            {
                if (catalog.TryCreate(Kind(key), key.Name, name, out var createError))
                    return true;

                failure = MapError(createError);
                return false;
            }

            if (catalog.TryRename(Kind(key), key.Name, originalName, name, out var renameError))
                return true;

            failure = MapError(renameError);
            return false;
        }
        catch (Exception)
        {
            failure = LR.S_HistoryGroups_Error_SaveFailed;
            return false;
        }
    }

    private async Task DeleteAsync(HistoryGroupRow row)
    {
        if (_selectedRoster is not { } roster) return;
        var content = string.Format(CultureInfo.CurrentCulture, LR.M_HistoryGroups_DeleteContent, row.Name, roster.Label);
        if (!await ConfirmAsync(LR.M_HistoryGroups_DeleteTitle, content, LR.S_HistoryGroups_ConfirmDelete))
            return;

        var catalog = HistoryGroupCatalog;
        if (catalog is null || _selectedRoster?.Key != roster.Key)
        {
            this.ShowErrorToast(LR.S_HistoryGroups_Error_ProfileUnavailable);
            return;
        }

        try
        {
            catalog.Delete(Kind(roster.Key), roster.Key.Name, row.Name);
        }
        catch (Exception exception)
        {
            this.ShowErrorToast(LR.S_HistoryGroups_Error_SaveFailed, exception);
            return;
        }

        RefreshRows();
        this.ShowSuccessToast(string.Format(CultureInfo.CurrentCulture, LR.M_HistoryGroups_Deleted, row.Name));
    }

    private async Task<bool> ConfirmAsync(string title, string content, string primaryText)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return false;

        var dialog = new FAContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primaryText,
            CloseButtonText = LR.S_HistoryGroups_Cancel,
            DefaultButton = FAContentDialogButton.Close
        };

        return await dialog.ShowAsync(topLevel) == FAContentDialogResult.Primary;
    }

    private static string MapError(string? error) => error switch
    {
        HistoryGroupName.ErrorNameEmpty => LR.S_HistoryGroups_Error_NameEmpty,
        HistoryGroupName.ErrorNameTooLong => LR.S_HistoryGroups_Error_NameTooLong,
        HistoryGroupName.ErrorNameControlChars => LR.S_HistoryGroups_Error_NameControlChars,
        HistoryGroupName.ErrorNameReserved => LR.S_HistoryGroups_Error_NameReserved,
        HistoryGroupName.ErrorNameExists => LR.S_HistoryGroups_Error_AlreadyExists,
        HistoryGroupName.ErrorNameNotFound => LR.S_HistoryGroups_Error_NotFound,
        HistoryGroupName.ErrorNameUnchanged => LR.S_HistoryGroups_Error_NameUnchanged,
        HistoryGroupName.ErrorProfileUnavailable => LR.S_HistoryGroups_Error_ProfileUnavailable,
        HistoryGroupName.ErrorSaveFailed => LR.S_HistoryGroups_Error_SaveFailed,
        _ => LR.S_HistoryGroups_Error_SaveFailed
    };

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>表格里的一行：记录组名就是身份，记录数由目录按记录实时统计。</summary>
public sealed record HistoryGroupRow(string Name, int Count)
{
    public IComparable NameSortValue => NaturalNameKey.Create(Name);
}
