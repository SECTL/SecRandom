using Microsoft.Extensions.Logging;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Enums;
using SecRandom.Core.Services.Config;
using SecRandom.Shared.Abstraction;
using SecRandom.Shared.ComponentModels;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.Core.Services.Profiles;

/// <summary>
///     Default <see cref="IHistoryGroupCatalog" />: per-kind group CRUD over the loaded profile's roll-call or lottery
///     history file, persisted through that file's own config handler.
/// </summary>
/// <remarks>
///     <para>
///         Identity is the raw stored name, compared with <see cref="StringComparison.Ordinal" />; only names the caller
///         supplies for <i>creation</i> go through <see cref="HistoryGroupName.Normalize" />. Rename and delete therefore
///         accept exactly the string that <see cref="GetGroupNames" /> returned, which is what keeps imported or
///         hand-edited files (whose group values may not be trimmed the way this build writes them) actionable instead
///         of unaddressable.
///     </para>
///     <para>
///         <b>Only the touched file is written.</b> Each mutation saves through
///         <see cref="IProfileService.StudentHistoryConfig" /> or <see cref="IProfileService.PrizeHistoryConfig" /> —
///         never <see cref="IProfileService.SaveProfile" />, which would also rewrite the roster and the other history
///         file for an operation that cannot have changed them. Creating a roll-call group must not touch lottery
///         history (and vice versa), because a needless rewrite is a needless chance to lose the other file to a
///         half-finished write or to clobber an edit made between the two saves.
///     </para>
///     <para>
///         <b>Active profile vs named profile.</b> The members without a profile name answer for the active profile,
///         because a draw reads and writes that one. The members that take a name answer for exactly that file: the
///         live instance when it happens to be the active one (so observable collections update in place), otherwise a
///         detached handler that is only read or saved — never one that switches the active profile, which would make a
///         running draw see another class's history.
///     </para>
///     <para>
///         <see cref="Touch" /> deliberately does <b>not</b> save. It only stamps
///         <see cref="HistoryGroupInfo.LastUsedAt" /> in memory, so a caller that touches a group immediately before the
///         draw writes its history gets the stamp persisted by that same history save — touching must not turn every
///         draw into an extra profile write. A touch that no later save follows is lost, which is exactly the right
///         weight for advisory bookkeeping.
///     </para>
/// </remarks>
internal sealed class HistoryGroupCatalog(
    ILogger<HistoryGroupCatalog> logger,
    IProfileService profileService,
    ConfigServiceBase configService) : IHistoryGroupCatalog
{
    private readonly object _gate = new();

    public IReadOnlyList<string> GetGroupNames(HistoryGroupKind kind)
    {
        var view = ResolveKind(kind);
        return view is null ? [] : CollectGroupNames(view);
    }

    public IReadOnlyList<HistoryGroupSummary> GetGroupSummaries(HistoryGroupKind kind, string profileName)
    {
        var view = ResolveKind(kind, profileName);
        return view is null ? [] : CollectGroupSummaries(view);
    }

    public bool TryCreate(HistoryGroupKind kind, string name, out string error) =>
        TryCreateCore(kind, null, name, out error);

    public bool TryCreate(HistoryGroupKind kind, string profileName, string name, out string error) =>
        TryCreateCore(kind, profileName, name, out error);

    public bool TryRename(HistoryGroupKind kind, string from, string to, out string error) =>
        TryRenameCore(kind, null, from, to, out error);

    public bool TryRename(HistoryGroupKind kind, string profileName, string from, string to, out string error) =>
        TryRenameCore(kind, profileName, from, to, out error);

    public void Delete(HistoryGroupKind kind, string name) => DeleteCore(kind, null, name);

    public void Delete(HistoryGroupKind kind, string profileName, string name) =>
        DeleteCore(kind, profileName, name);

    public void Touch(HistoryGroupKind kind, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        lock (_gate)
        {
            var view = ResolveKind(kind);
            if (view is null)
                return;

            var now = DateTime.Now;
            if (view.Groups.TryGetValue(name, out var info))
            {
                info.LastUsedAt = now;
                return;
            }

            // Self-healing: a record can carry a group that was never registered (history written by this build after a
            // downgrade dropped the list, or a hand-edited file). Touching it registers it instead of failing.
            if (CountRecords(view.Records, name) == 0)
                return;

            view.Groups[name] = new HistoryGroupInfo { CreatedAt = now, LastUsedAt = now };
        }
    }

    public int CountRecords(HistoryGroupKind kind, string name)
    {
        var view = ResolveKind(kind);
        return view is null ? 0 : CountRecords(view.Records, name ?? string.Empty);
    }

    private bool TryCreateCore(HistoryGroupKind kind, string? profileName, string name, out string error)
    {
        if (!HistoryGroupName.Validate(name, out var normalized, out error))
            return false;

        lock (_gate)
        {
            var view = ResolveKind(kind, profileName);
            if (view is null)
            {
                error = HistoryGroupName.ErrorProfileUnavailable;
                return false;
            }

            if (ContainsName(CollectGroupNames(view), normalized))
            {
                error = HistoryGroupName.ErrorNameExists;
                return false;
            }

            view.Groups[normalized] = new HistoryGroupInfo { CreatedAt = DateTime.Now };
            return TrySave(view, "create", normalized, out error);
        }
    }

    private bool TryRenameCore(
        HistoryGroupKind kind,
        string? profileName,
        string from,
        string to,
        out string error)
    {
        if (!HistoryGroupName.Validate(to, out var target, out error))
            return false;

        lock (_gate)
        {
            var view = ResolveKind(kind, profileName);
            if (view is null)
            {
                error = HistoryGroupName.ErrorProfileUnavailable;
                return false;
            }

            if (string.Equals(from, target, StringComparison.Ordinal))
            {
                error = HistoryGroupName.ErrorNameUnchanged;
                return false;
            }

            var existing = CollectGroupNames(view);
            if (string.IsNullOrWhiteSpace(from) || !ContainsName(existing, from))
            {
                error = HistoryGroupName.ErrorNameNotFound;
                return false;
            }

            if (ContainsName(existing, target))
            {
                error = HistoryGroupName.ErrorNameExists;
                return false;
            }

            var rewritten = RewriteRecords(view.Records, from, target);
            MoveRegistration(view.Groups, from, target);

            logger.LogInformation("已重命名历史记录组：类型={Kind}，旧名称={OldName}，新名称={NewName}，重写记录={RecordCount}。",
                kind, from, target, rewritten);

            return TrySave(view, "rename", target, out error);
        }
    }

    private void DeleteCore(HistoryGroupKind kind, string? profileName, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        lock (_gate)
        {
            var view = ResolveKind(kind, profileName);
            if (view is null) throw new IOException(HistoryGroupName.ErrorProfileUnavailable);

            var affected = view.Records.Values.SelectMany(record => record.Histories)
                .Where(item => string.Equals(item.HistoryGroup, name, StringComparison.Ordinal)).ToArray();
            var registered = view.Groups.TryGetValue(name, out var info);
            if (!registered && affected.Length == 0) return;

            foreach (var item in affected) item.HistoryGroup = string.Empty;
            view.Groups.Remove(name);
            try
            {
                view.Save();
            }
            catch
            {
                if (registered) view.Groups[name] = info!;
                foreach (var item in affected) item.HistoryGroup = name;
                throw;
            }
            logger.LogInformation("已删除历史记录组：类型={Kind}，名称={GroupName}，移回默认组={Count}。",
                kind, name, affected.Length);
        }
    }

    /// <summary>Both live views of one history file: its group list, its records, and how that file is saved.</summary>
    private sealed record KindView(
        ObservableDictionary<string, HistoryGroupInfo> Groups,
        ObservableDictionary<string, History> Records,
        Action Save);

    /// <summary>
    ///     Resolves one history file: the active profile when no name is given (or the given name <i>is</i> the active
    ///     one), otherwise a detached handler for that name.
    /// </summary>
    private KindView? ResolveKind(HistoryGroupKind kind, string? profileName = null)
    {
        if (string.IsNullOrWhiteSpace(profileName))
            return ResolveActiveKind(kind);

        // Same file as the active one → reuse the live view so its observable collections stay the ones the UI binds to.
        var activeName = ActiveProfileName(kind);
        if (activeName is not null && string.Equals(activeName, profileName, StringComparison.Ordinal))
            return ResolveActiveKind(kind);

        return ResolveNamedKind(kind, profileName);
    }

    private string? ActiveProfileName(HistoryGroupKind kind) => kind switch
    {
        HistoryGroupKind.RollCall => profileService.StudentHistoryConfig?.Name,
        HistoryGroupKind.Lottery => profileService.PrizeHistoryConfig?.Name,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown history group kind.")
    };

    private KindView? ResolveActiveKind(HistoryGroupKind kind)
    {
        switch (kind)
        {
            case HistoryGroupKind.RollCall:
            {
                var history = profileService.CurrentStudentHistory;
                return history is null || ConfigReadGuard.IsFailed(history)
                    ? null
                    : new KindView(history.HistoryGroups, history.Students, SaveStudentHistory);
            }

            case HistoryGroupKind.Lottery:
            {
                var history = profileService.CurrentPrizeHistory;
                return history is null || ConfigReadGuard.IsFailed(history)
                    ? null
                    : new KindView(history.HistoryGroups, history.Prizes, SavePrizeHistory);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown history group kind.");
        }
    }

    /// <summary>
    ///     Detached handler for a profile that is not active. It is created, read, and saved on demand and never becomes
    ///     the active profile, so a viewer can look at another class without disturbing the running draw.
    /// </summary>
    private KindView? ResolveNamedKind(HistoryGroupKind kind, string profileName)
    {
        // A malformed name is a caller bug, not a file problem: answer "nothing" instead of throwing into the viewer.
        if (!ProfileConfigBase.IsValidProfileName(profileName))
        {
            logger.LogWarning("读取历史记录组失败：档案名不可用。类型={Kind}", kind);
            return null;
        }

        try
        {
            switch (kind)
            {
                case HistoryGroupKind.RollCall:
                {
                    var config = new StudentHistoryConfig(profileName, logger, configService);
                    if (ConfigReadGuard.IsFailed(config.Data)) return null;
                    return new KindView(config.Data.HistoryGroups, config.Data.Students, config.Save);
                }

                case HistoryGroupKind.Lottery:
                {
                    var config = new PrizeHistoryConfig(profileName, logger, configService);
                    if (ConfigReadGuard.IsFailed(config.Data)) return null;
                    return new KindView(config.Data.HistoryGroups, config.Data.Prizes, config.Save);
                }

                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown history group kind.");
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "读取历史记录组失败：类型={Kind}，档案={ProfileName}。", kind, profileName);
            return null;
        }
    }

    private void SaveStudentHistory() => profileService.StudentHistoryConfig?.Save();

    private void SavePrizeHistory() => profileService.PrizeHistoryConfig?.Save();

    private static int CountRecords(ObservableDictionary<string, History> records, string target)
    {
        var count = 0;
        foreach (var record in records.Values)
            foreach (var item in record.Histories)
                if (string.Equals(item.HistoryGroup ?? string.Empty, target, StringComparison.Ordinal))
                    count++;

        return count;
    }

    private static int RewriteRecords(ObservableDictionary<string, History> records, string from, string to)
    {
        var rewritten = 0;
        foreach (var record in records.Values)
        {
            foreach (var item in record.Histories)
            {
                if (!string.Equals(item.HistoryGroup ?? string.Empty, from, StringComparison.Ordinal))
                    continue;

                item.HistoryGroup = to;
                rewritten++;
            }
        }

        return rewritten;
    }

    private static void MoveRegistration(
        ObservableDictionary<string, HistoryGroupInfo> groups,
        string from,
        string to)
    {
        var info = groups.TryGetValue(from, out var existing)
            ? existing
            : new HistoryGroupInfo { CreatedAt = DateTime.Now };

        groups.Remove(from);
        groups[to] = info;
    }

    private static List<string> CollectGroupNames(KindView view)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var key in view.Groups.Keys)
        {
            if (!string.IsNullOrWhiteSpace(key))
                names.Add(key);
        }

        foreach (var record in view.Records.Values)
        {
            foreach (var item in record.Histories)
            {
                if (!string.IsNullOrWhiteSpace(item.HistoryGroup))
                    names.Add(item.HistoryGroup!);
            }
        }

        return [.. names];
    }

    /// <summary>
    ///     Names plus their record counts in one pass. Registered-but-empty groups still show up with a count of zero,
    ///     which is what makes "create the group before the first draw" visible in the viewer.
    /// </summary>
    private static List<HistoryGroupSummary> CollectGroupSummaries(KindView view)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var record in view.Records.Values)
        {
            foreach (var item in record.Histories)
            {
                var group = item.HistoryGroup;
                if (string.IsNullOrWhiteSpace(group))
                    continue;

                counts[group] = counts.TryGetValue(group, out var count) ? count + 1 : 1;
            }
        }

        var names = CollectGroupNames(view);
        var summaries = new List<HistoryGroupSummary>(names.Count);
        foreach (var name in names)
            summaries.Add(new HistoryGroupSummary(name, counts.TryGetValue(name, out var count) ? count : 0));

        return summaries;
    }

    private static bool ContainsName(List<string> names, string name) =>
        names.Any(candidate => string.Equals(candidate, name, StringComparison.Ordinal));

    private bool TrySave(KindView view, string operation, string name, out string error)
    {
        try
        {
            view.Save();
            error = string.Empty;
            return true;
        }
        catch (Exception exception)
        {
            // The in-memory change stays: the next successful save (or an explicit retry) persists it, and reverting a
            // half-applied rename across a history file would be the fragile option.
            logger.LogError(exception, "保存历史记录组失败：操作={Operation}，名称={GroupName}。", operation, name);
            error = HistoryGroupName.ErrorSaveFailed;
            return false;
        }
    }
}
