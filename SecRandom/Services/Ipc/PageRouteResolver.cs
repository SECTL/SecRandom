using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Attributes;
using SecRandom.Core.Services;
using SecRandom.Core.Services.Ipc;
using SecRandom.Core.Services.SimpleMode;
using SecRandom.Shared.Models;
using LR = SecRandom.Langs.Ipc.Resources;

namespace SecRandom.Services.Ipc;

public enum PageRouteKind
{
    Main,
    Settings
}

public sealed record PageRouteResult(
    bool Success,
    string? PageId,
    string? ErrorCode = null,
    string? Message = null)
{
    public static PageRouteResult Ok(string pageId) => new(true, pageId);

    public static PageRouteResult Fail(string code, string message) =>
        new(false, null, code, message);
}

/// <summary>
/// Resolves a page id against the real page registry instead of a hard-coded alias table.
/// Legacy aliases stay accepted, and the former lottery page resolves to the unified draw page.
/// Other hidden pages stay unreachable.
/// </summary>
public sealed class PageRouteResolver(IFeatureAvailabilityService featureAvailability)
{
    public const string DefaultMainPage = "main.rollCall";
    public const string DefaultSettingsPage = "settings.general.basic";

    private static readonly Dictionary<string, string> MainAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["roll_call_page"] = "main.rollCall",
        ["roll"] = "main.rollCall",
        ["lottery_page"] = DefaultMainPage,
        ["lottery"] = DefaultMainPage,
        ["history_page"] = "main.history",
        ["history"] = "main.history"
    };

    private static readonly Dictionary<string, string> SettingsAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["basicsettingsinterface"] = "settings.general.basic",
        ["listmanagementinterface"] = "settings.listManagement.rollCallList",
        ["extractionsettingsinterface"] = "settings.picking.default",
        ["floatingwindowmanagementinterface"] = "settings.personalized.floatingWindow",
        ["notificationsettingsinterface"] = "settings.notification.default",
        ["safetysettingsinterface"] = "settings.general.security",
        ["customsettingsinterface"] = "settings.more",
        ["moresettingsinterface"] = "settings.more",
        ["voicesettingsinterface"] = "settings.notification.voiceMusic",
        ["historyinterface"] = "settings.history.management",
        ["updateinterface"] = "settings.update",
        ["aboutinterface"] = "settings.about"
    };

    public PageRouteResult Resolve(PageRouteKind kind, string? page)
    {
        var requested = page?.Trim();
        if (kind == PageRouteKind.Main)
        {
            if (string.IsNullOrEmpty(requested))
                requested = DefaultMainPage;
            else if (MainAliases.TryGetValue(requested, out var alias))
                requested = alias;
            else if (string.Equals(requested, "main.lottery", StringComparison.OrdinalIgnoreCase))
                requested = DefaultMainPage;

            var pageInfo = FindMainPage(requested);
            if (pageInfo is null)
                return PageRouteResult.Fail(AutomationErrorCodes.PageNotFound,
                    string.Format(LR.M_PageNotFound, requested));

            if (pageInfo.IsHide)
                return PageRouteResult.Fail(AutomationErrorCodes.PageNotAvailable,
                    LR.M_PageUnavailable);

            if (featureAvailability.IsSimpleModeEnabled &&
                !SimpleModePolicy.IsMainPageAllowed(pageInfo.Id))
                return PageRouteResult.Fail(AutomationErrorCodes.PageNotAvailable,
                    LR.M_SimplePageUnavailable);

            return PageRouteResult.Ok(pageInfo.Id);
        }

        if (string.IsNullOrEmpty(requested))
            requested = DefaultSettingsPage;
        else if (SettingsAliases.TryGetValue(requested, out var settingsAlias))
            requested = settingsAlias;

        var settingsPage = FindSettingsPage(requested);
        if (settingsPage is null)
            return PageRouteResult.Fail(AutomationErrorCodes.PageNotFound,
                string.Format(LR.M_PageNotFound, requested));

        if (settingsPage.IsHide)
            return PageRouteResult.Fail(AutomationErrorCodes.PageNotAvailable,
                LR.M_PageUnavailable);

        if (featureAvailability.IsSimpleModeEnabled &&
            !SimpleModePolicy.IsSettingsPageAllowed(settingsPage.Id))
            return PageRouteResult.Fail(AutomationErrorCodes.PageNotAvailable,
                LR.M_SimplePageUnavailable);

        return PageRouteResult.Ok(settingsPage.Id);
    }

    public string? NormalizeSettingsPage(string? page)
    {
        var result = Resolve(PageRouteKind.Settings, page);
        return result.Success ? result.PageId : null;
    }

    private static PageInfo? FindMainPage(string pageId) =>
        PagesRegistryService.MainItems.FirstOrDefault(item =>
            !item.IsSeparator &&
            string.Equals(item.Id, pageId, StringComparison.OrdinalIgnoreCase));

    private static PageInfo? FindSettingsPage(string pageId) =>
        PagesRegistryService.SettingsItems.FirstOrDefault(item =>
            !item.IsSeparator &&
            string.Equals(item.Id, pageId, StringComparison.OrdinalIgnoreCase));
}
