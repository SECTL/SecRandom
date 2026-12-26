using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Profiles;
using static SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText;
using PickingResources = SecRandom.Langs.SettingsPages.Picking.Resources;

namespace SecRandom.Views.SettingsPages.ListManagement;

public partial class RosterVersionDetails : UserControl
{
    public RosterVersionDetails() => InitializeComponent();

    internal RosterVersionDetails(RosterVersionRow row, RosterRestorePreview preview) : this()
    {
        MaxWidth = 420;
        MinWidth = 240;
        MaxHeight = 420;
        // 恢复前展示当前名单到目标快照的全部差异，不能复用搜索后的版本明细。
        DataContext = new RosterVersionDiff(preview.Changes)
        {
            Description = string.Format(Get("C_RosterRestoreContent"), row.TimeText),
            Impact = string.Format(Get("C_RosterImpact"), preview.CurrentCount, preview.TargetCount)
        };
    }
}

public sealed record RosterVersionRow(RosterVersionEntry Entry)
{
    public string TimeText { get; } = $"#{Entry.VersionId}  ·  {Entry.ChangedAtUtc.ToLocalTime():G}";
    public string SourceText { get; } = Entry.Source == RosterChangeSource.Restore && Entry.RelatedVersionId is { } id
        ? string.Format(Get("C_RosterRestoredFrom"), id) : Get($"C_RosterSource_{Entry.Source}");
    public RosterVersionDiff Details { get; private init; } = new(Entry.Changes,
        Entry.Source == RosterChangeSource.Create && Entry.AddedCount == 0 ? Get("C_RosterCreatedEmpty") : null);
    public string CurrentLabel => Get("C_RosterCurrent");
    public string RestoreLabel => Get("C_RosterRestore");
    public bool CanRestore => !Entry.IsCurrent;

    internal RosterVersionRow? Filter(string query)
    {
        bool Contains(string? value) => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
        // 纯数字可能是编号，不能因为碰巧出现在时间或变动总数里就显示整批记录。
        if (query.StartsWith('#') && long.TryParse(query.AsSpan(1), out var version))
            return version == Entry.VersionId ? this : null;
        var numeric = query.All(char.IsDigit);
        if (!numeric && (Contains(TimeText) || Contains(SourceText) || Contains(Details.Summary))) return this;

        var matches = Entry.Changes.Where(change =>
            Contains(change.BeforeName) || Contains(change.AfterName) || change.Fields.Any(field =>
                field.Field is "Id" or "Name" && (Contains(field.Before) || Contains(field.After)))).ToArray();
        if (matches.Length == 0) return numeric && query == Entry.VersionId.ToString() ? this : null;
        if (matches.Length == Entry.Changes.Count) return this;
        return this with { Details = new RosterVersionDiff(matches,
            string.Format(Get("C_RosterMatches"), matches.Length, Entry.Changes.Count)) };
    }
}

public sealed class RosterVersionDiff(IReadOnlyList<RosterVersionMemberChange> changes, string? summary = null)
{
    private IReadOnlyList<RosterVersionDetailRow>? _rows;

    public string? Description { get; init; }
    public string? Impact { get; init; }
    public bool IsPreview => Description is not null;
    public string Summary { get; } = summary ?? Summarize(changes);
    public bool ShowSummary => IsPreview || summary is not null || changes.Count != 1;
    public bool HasChanges => changes.Count > 0;
    public IReadOnlyList<RosterVersionDetailRow> Changes =>
        _rows ??= changes.Select(change => new RosterVersionDetailRow(change)).ToArray();

    private static string Summarize(IReadOnlyList<RosterVersionMemberChange> changes)
    {
        var parts = new List<string>();
        void AddCount(RosterMemberChangeKind kind, string key)
        {
            var count = changes.Count(change => !change.IsListSettings && change.Kind == kind);
            if (count > 0) parts.Add(string.Format(Get(key), count));
        }
        AddCount(RosterMemberChangeKind.Added, "C_RosterAdded");
        AddCount(RosterMemberChangeKind.Removed, "C_RosterRemoved");
        AddCount(RosterMemberChangeKind.Modified, "C_RosterModified");
        if (changes.Any(change => change.IsListSettings)) parts.Add(Get("C_RosterSettingsChanged"));
        return parts.Count == 0 ? Get("C_RosterNoFieldChange") : string.Join(" · ", parts);
    }
}

public sealed class RosterVersionDetailRow(RosterVersionMemberChange change)
{
    public bool IsAdded => change.Kind == RosterMemberChangeKind.Added;
    public bool IsRemoved => change.Kind == RosterMemberChangeKind.Removed;
    public string Action => change.Kind switch
    {
        RosterMemberChangeKind.Added => Get("C_RosterDetailAdded"),
        RosterMemberChangeKind.Removed => Get("C_RosterDetailRemoved"),
        _ => Get("C_RosterDetailModified")
    };

    public string Heading => change.IsListSettings ? Get("C_RosterField_ListSettings")
        : IsAdded ? change.AfterName : change.BeforeName;
    public bool HasFields => change.Fields.Count > 0;
    public string Fields => string.Join(Environment.NewLine, change.Fields.Select(FormatField));

    private static string FormatField(RosterVersionFieldChange field)
    {
        // 专属设置只保存了变动标记，不能将其作为前后值显示。
        if (field.Field == "ListSettings") return Get("C_RosterSettingsChanged");
        if (field.Field == "AttachedSettings") return Get("C_RosterAttachedChanged");
        var label = field.Field switch
        {
            "AlgorithmId" => PickingResources.S_DrawType,
            "Repeat" => Get("C_RuleRepeat"),
            "HalfRepeat" => PickingResources.S_HalfRepeat,
            "FairMode" => PickingResources.S_FairDrawMode,
            "ClearRecord" => PickingResources.S_ClearRecord,
            "Id" or "Name" or "Gender" or "Group" or "Tags" or "Enabled" or "Count" or "Weight" or "Order"
                => Get($"C_RosterField_{field.Field}"),
            _ => Get("C_RosterOtherField")
        };
        return string.Format(Get("C_RosterDetailField"), label, FormatValue(field.Field, field.Before), FormatValue(field.Field, field.After));
    }

    private static string FormatValue(string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Get("C_RosterBlank");
        return (field, value) switch
        {
            ("Enabled", "true") => Get("C_RosterYes"),
            ("Enabled", "false") => Get("C_RosterNo"),
            ("AlgorithmId", DrawModeCatalog.OrchestratedOptionId) or ("Repeat", "Orchestrated") => PickingResources.O_Orchestrated,
            ("AlgorithmId", _) => RosterRuleEditor.Methods().FirstOrDefault(m => m.Id == value)?.Label ?? value,
            ("Repeat", "Repeat") => PickingResources.O_Repeat,
            ("Repeat", "NoRepeat") => PickingResources.O_NoRepeat,
            ("Repeat", "HalfRepeat") => PickingResources.O_HalfRepeat,
            ("FairMode", "UniformFirst") => PickingResources.O_FairDrawModeUniform,
            ("FairMode", "RandomFirst") => PickingResources.O_FairDrawModeRandom,
            ("ClearRecord", "Restarted") => PickingResources.O_Restarted,
            ("ClearRecord", "Cleared") => PickingResources.O_Cleared,
            ("Weight", _) when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight)
                => weight.ToString(CultureInfo.CurrentCulture),
            _ => value
        };
    }
}
