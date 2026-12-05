using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Services.Notification;
using SecRandom.Shared.Interfaces;
using SecRandom.Shared.Models.Profile;
using SecRandom.Views;
using LR = SecRandom.Langs.SettingsPages.Notification.Texts.Resources;

namespace SecRandom.Views.SettingsPages.Notification;

/// <summary>
/// Binds fullscreen text libraries to roll-call lists and prize pools from a side drawer: every roster
/// picks the library it uses instead of a modal checkbox list, and rosters left on the default library
/// keep no binding at all.
/// </summary>
public partial class TextLibraryLinkRostersDrawer : UserControl, INotifyPropertyChanged
{
    private readonly TextLibraryService _textLibraryService;
    private readonly IProfileCatalogManager _catalog;
    private string _statusText = string.Empty;

    public TextLibraryLinkRostersDrawer(TextLibraryService service, IProfileCatalogManager catalog)
    {
        _textLibraryService = service;
        _catalog = catalog;
        DataContext = this;
        InitializeComponent();
        BuildRows();
    }

    public ObservableCollection<TextLibraryRosterBindingRow> Rows { get; } = [];

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value)
                return;
            _statusText = value;
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private static string Text(string key) => LR.ResourceManager.GetString(key, LR.Culture) ?? key;

    private void BuildRows()
    {
        Rows.Clear();
        var options = BuildLibraryOptions();
        foreach (var name in _catalog.GetStudentListNames())
        {
            var roster = _catalog.LoadStudentList(name);
            if (roster is null)
                continue;
            Rows.Add(new TextLibraryRosterBindingRow(name, Text("C_StudentRoster"), true, options, TextLibraryBinding.Get(roster)));
        }

        foreach (var name in _catalog.GetPrizeListNames())
        {
            var roster = _catalog.LoadPrizeList(name);
            if (roster is null)
                continue;
            Rows.Add(new TextLibraryRosterBindingRow(name, Text("C_PrizeRoster"), false, options, TextLibraryBinding.Get(roster)));
        }

        StatusText = string.Format(CultureInfo.CurrentCulture, Text("M_LinkRostersCount"), Rows.Count);
    }

    private List<TextLibraryLinkOption> BuildLibraryOptions()
    {
        var options = new List<TextLibraryLinkOption>();
        foreach (var library in _textLibraryService.Libraries)
        {
            var name = library.IsDefault && library.Name == "Default" ? Text("C_DefaultLibrary") : library.Name;
            options.Add(new TextLibraryLinkOption(library.Id, name));
        }

        if (options.Count == 0)
            options.Add(new TextLibraryLinkOption(_textLibraryService.DefaultLibraryId, Text("C_DefaultLibrary")));
        return options;
    }

    /// <summary>The default library is the fallback for every unbound roster, so it stores no binding.</summary>
    private string? NormalizeLibraryId(string? libraryId) =>
        string.IsNullOrEmpty(libraryId) || libraryId == _textLibraryService.DefaultLibraryId ? null : libraryId;

    private void SaveButton_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            foreach (var row in Rows)
            {
                IAttachableSettingsObject? roster = row.IsStudent
                    ? _catalog.LoadStudentList(row.Name)
                    : _catalog.LoadPrizeList(row.Name);
                if (roster is null)
                    continue;

                var target = NormalizeLibraryId(row.SelectedLibraryOption?.Id);
                if (NormalizeLibraryId(TextLibraryBinding.Get(roster)) == target)
                    continue;

                TextLibraryBinding.Set(roster, target);
                var saved = row.IsStudent
                    ? _catalog.SaveStudentList((StudentList)roster)
                    : _catalog.SavePrizeList((PrizeList)roster);
                if (!saved)
                    throw new InvalidOperationException(row.Name);
            }

            SettingsView.Current?.CloseDrawer();
        }
        catch (Exception exception) { this.ShowErrorToast(Text("M_OperationFailed"), exception); }
    }

    private void CancelButton_OnClick(object? sender, RoutedEventArgs e) => SettingsView.Current?.CloseDrawer();

    private event PropertyChangedEventHandler? NotifyPropertyChanged;

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }

    private void OnPropertyChanged(string propertyName) =>
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>One library a roster can be bound to.</summary>
public sealed record TextLibraryLinkOption(string Id, string Name);

/// <summary>
/// One roster row of the link drawer. The selected option is the library the roster draws its
/// fullscreen prompts from.
/// </summary>
public sealed class TextLibraryRosterBindingRow : INotifyPropertyChanged
{
    private TextLibraryLinkOption? _selectedLibraryOption;

    public TextLibraryRosterBindingRow(
        string name,
        string typeText,
        bool isStudent,
        IReadOnlyList<TextLibraryLinkOption> libraryOptions,
        string? currentLibraryId)
    {
        Name = name;
        TypeText = typeText;
        IsStudent = isStudent;
        LibraryOptions = new ObservableCollection<TextLibraryLinkOption>(libraryOptions);
        _selectedLibraryOption =
            LibraryOptions.FirstOrDefault(option => option.Id == currentLibraryId)
            ?? LibraryOptions.FirstOrDefault();
    }

    public string Name { get; }

    public string TypeText { get; }

    public bool IsStudent { get; }

    public ObservableCollection<TextLibraryLinkOption> LibraryOptions { get; }

    public TextLibraryLinkOption? SelectedLibraryOption
    {
        get => _selectedLibraryOption;
        set
        {
            if (ReferenceEquals(_selectedLibraryOption, value))
                return;
            _selectedLibraryOption = value;
            OnPropertyChanged(nameof(SelectedLibraryOption));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
