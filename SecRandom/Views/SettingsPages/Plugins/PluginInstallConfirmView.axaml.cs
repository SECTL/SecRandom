using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;
using SecRandom.PluginSdk;
using LR = SecRandom.Langs.SettingsPages.Plugins.Overview.Resources;

namespace SecRandom.Views.SettingsPages.Plugins;

/// <summary>
///     插件安装确认对话框的内容视图：插件身份、来源可信度、将一并安装的依赖、声明的权限，
///     以及整块描红的安全提示。
///     <para>
///         这里只负责呈现，安装流程本身仍由宿主页面控制；视图按请求一次性构建，不需要属性变更通知。
///     </para>
/// </summary>
public partial class PluginInstallConfirmView : UserControl
{
    public PluginInstallConfirmView()
        : this(new PluginInstallRequest(string.Empty, string.Empty, string.Empty, string.Empty, false, [], []))
    {
    }

    public PluginInstallConfirmView(PluginInstallRequest request)
    {
        PluginName = ValueOrUnknown(string.IsNullOrWhiteSpace(request.Name) ? request.Id : request.Name);
        PluginId = ValueOrUnknown(request.Id);
        VersionValue = ValueOrUnknown(request.Version);
        AuthorValue = ValueOrUnknown(request.Author);
        SourceSeverity = request.FromMarket ? FAInfoBarSeverity.Informational : FAInfoBarSeverity.Warning;
        SourceDescription = request.FromMarket ? LR.M_InstallMarketSource : LR.M_InstallLocalSource;
        Dependencies = request.Dependencies.Select(dependency => new PluginInstallDependencyRow(
            ValueOrUnknown(string.IsNullOrWhiteSpace(dependency.Name) ? dependency.Id : dependency.Name),
            string.Join(" · ", new[]
                {
                    ValueOrUnknown(dependency.Id),
                    string.Format(LR.C_VersionWithValue, ValueOrUnknown(dependency.Version)),
                    string.Format(LR.C_AuthorWithValue, ValueOrUnknown(dependency.Author))
                }
                .Where(static part => part.Length > 0)))).ToArray();
        Permissions = PluginPermissionNames.Normalize(request.Permissions)
            .Select(static name => new PluginPermissionChip(name))
            .ToArray();

        DataContext = this;
        InitializeComponent();
    }

    public string PluginName { get; }
    public string PluginId { get; }
    public string VersionLabel => LR.C_Version;
    public string VersionValue { get; }
    public string AuthorLabel => LR.S_Author;
    public string AuthorValue { get; }

    public string SourceTitle => LR.M_InstallSourceTitle;
    public string SourceDescription { get; }
    public FAInfoBarSeverity SourceSeverity { get; }

    public bool HasDependencies => Dependencies.Count > 0;
    public string DependencyHeader => LR.M_InstallDependencyList;
    public IReadOnlyList<PluginInstallDependencyRow> Dependencies { get; }

    public bool HasPermissions => Permissions.Count > 0;
    public string PermissionsHeader => LR.C_InstallPermissions;
    public string PermissionsHint => LR.C_InstallPermissionsHint;
    public IReadOnlyList<PluginPermissionChip> Permissions { get; }

    public string SecurityTitle => LR.M_InstallSecurityTitle;
    public string SecurityRisk => LR.M_InstallSecurityRisk;
    public string SecurityAdvice => LR.M_InstallSecurityAdvice;
    public string SecurityLoadHint => LR.M_InstallSecurityLoadHint;

    private static string ValueOrUnknown(string value) => string.IsNullOrWhiteSpace(value) ? LR.C_Unknown : value;
}

/// <summary>一次安装请求：市场条目或本地包清单，<see cref="Dependencies" /> 为将一并安装的依赖。</summary>
public sealed record PluginInstallRequest(
    string Name,
    string Id,
    string Version,
    string Author,
    bool FromMarket,
    IReadOnlyList<PluginInstallRequest> Dependencies,
    IReadOnlyList<string>? Permissions = null)
{
    /// <summary>依赖在对话框里只需要身份信息，不再层层带依赖。</summary>
    public static PluginInstallRequest Single(string name, string id, string version, string author, bool fromMarket) =>
        new(name, id, version, author, fromMarket, []);

    /// <summary>本地包：清单里的 <c>permissions</c> 已经可读，市场条目要等下载解析后才可知。</summary>
    public static PluginInstallRequest FromManifest(PluginManifest manifest) =>
        new(manifest.Name, manifest.Id, manifest.Version, manifest.Author, false, [], manifest.Permissions);
}

/// <summary>依赖行：名称加一行"标识 · 版本 · 作者"的次要信息。</summary>
public sealed record PluginInstallDependencyRow(string Name, string Meta);

/// <summary>权限胶囊。</summary>
public sealed record PluginPermissionChip(string Name);
