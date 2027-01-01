using System.Collections.Generic;
using System;
using System.Threading.Tasks;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Core.Services.Archive;
using SecRandom.Core.Services.Config;
using SecRandom.Core.Services.Notification;
using SecRandom.Services.Config;
using SecRandom.Services.Desktop;
using SecRandom.Services.Linkage;

namespace SecRandom.Services.ImportExport;

/// <summary>
///     Desktop <see cref="IArchivePostImportHooks" />: refreshes desktop runtime services after an
///     import has been committed and re-synchronizes desktop integrations (autostart / URL
///     protocol) with the imported configuration, returning non-fatal warnings.
///     Core has already reloaded the main configuration and the configured profiles at this point.
/// </summary>
public sealed class DesktopArchivePostImportHooks(
    MainConfigHandler configHandler,
    DesktopIntegrationService desktopIntegrationService,
    DeviceUuidStore deviceUuidStore) : IArchivePostImportHooks
{
    public IReadOnlyList<string> OnSettingsImported()
    {
        return RefreshDesktopRuntime();
    }

    public IReadOnlyList<string> OnAllDataImported()
    {
        var warnings = RefreshDesktopRuntime();
        try
        {
            var library = IAppHost.TryGetService<TextLibraryService>();
            library?.Reload();
            if (library?.LoadError is { } error) warnings.Add(string.Format(Langs.SettingsView.Resources.M_LibraryLoadFailed, error));
        }
        catch (Exception exception) { warnings.Add(string.Format(Langs.SettingsView.Resources.M_LibraryLoadFailed, exception.Message)); }
        return warnings;
    }

    private List<string> RefreshDesktopRuntime()
    {
        deviceUuidStore.Reload();
        IAppHost.TryGetService<IFeatureAvailabilityService>()?.Refresh();
        IAppHost.TryGetService<GlobalShortcutService>()?.Refresh();
        IAppHost.TryGetService<ShortcutService>()?.Refresh();
        IAppHost.TryGetService<OnlineStatusService>()?.Refresh();
        _ = IAppHost.TryGetService<CourseLinkageService>()?.RefreshAsync();
        var warnings = new List<string>();
        desktopIntegrationService.EnsureConfiguredIntegrations();
        if (!configHandler.Data.General.Basic.Autostart && !desktopIntegrationService.TrySetAutostart(false, out var autostartError))
            warnings.Add(string.Format(Langs.SettingsView.Resources.M_AutostartRemovalFailed, autostartError));
        if (!configHandler.Data.General.Basic.UrlProtocol && !desktopIntegrationService.TrySetUrlProtocol(false, out var protocolError))
            warnings.Add(string.Format(Langs.SettingsView.Resources.M_ProtocolRemovalFailed, protocolError));
        return warnings;
    }
}
