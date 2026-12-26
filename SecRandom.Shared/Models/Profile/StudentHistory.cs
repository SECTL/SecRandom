using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Shared.Abstraction;
using SecRandom.Shared.ComponentModels;

namespace SecRandom.Shared.Models.Profile;

public partial class StudentHistory : ProfileConfigBase
{
    [ObservableProperty] private int _totalRounds;
    [ObservableProperty] private int _totalStats;

    public StudentHistory()
    {
    }

    public StudentHistory(string name)
    {
        Name = name;
    }

    [JsonIgnore] public sealed override string Name { get; set; } = string.Empty;

    [JsonIgnore]
    public override string ConfigFilePath =>
        GetDrawHistoryPath(false);

    /// <summary>
    ///     The history database for this list. <see cref="ConfigFilePath" /> identifies its legacy JSON
    ///     after migration to the shared draw history directory.
    /// </summary>
    [JsonIgnore]
    public string DatabaseFilePath =>
        GetDrawHistoryPath(false, SecRandom.Shared.Utils.HistoryDatabaseExtension);

    public ObservableDictionary<string, History> Students { get; set; } = [];
    public ObservableDictionary<string, int> GroupStats { get; set; } = [];
    public ObservableDictionary<string, int> GenderStatus { get; set; } = [];

    /// <summary>
    ///     Registered history groups of this profile. Empty group names are the implicit default group and are never
    ///     listed. Counts are derived from <see cref="Students"/> records, never stored here.
    /// </summary>
    public ObservableDictionary<string, HistoryGroupInfo> HistoryGroups { get; set; } = [];
}
