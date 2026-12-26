namespace SecRandom.Services.ControlPlane;

/// <summary>
///     集控 API 与设备连接由思创联提供，官方网页控制台位于 SecRandom 项目官网。
/// </summary>
/// <remarks>
///     <para>
///         v1 的 <c>ControlPlaneClient</c> 已随旧 <c>/v1/*</c> 契约一起删除；这些地址是**位置信息**，
///         不属于某个客户端，因此单独留在这里，配对码接入、OOBE 与设置页都还能引用。
///     </para>
///     <para>
///         旧的独立域名 <c>secrandom-control.sectl.cn</c> 降级成**遗产地址**：读到或输入到它
///         一律按"出厂默认"处理并迁移到 <see cref="ProductionBaseUrl" />。
///     </para>
/// </remarks>
public static class ControlPlaneDefaults
{
    public const string ProductionBaseUrl = "https://sectl.cn";

    public static string DefaultBaseUrl => ProductionBaseUrl;

    /// <summary>自建集控站点的控制台路由。</summary>
    public const string ConsolePath = "/dashboard/control";

    /// <summary>旧版集控平台的域名（遗产地址：读到即迁移到 <see cref="ProductionBaseUrl" />）。</summary>
    public const string LegacyProductionHost = "secrandom-control.sectl.cn";

    /// <summary>官方站点用公开 ID 定位地点和班级。自建部署始终在自己的站点打开。</summary>
    public static string ConsoleUrl(string? baseUrl, string? siteId = null, string? classId = null)
    {
        var normalized = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.Trim().TrimEnd('/');
        if (!string.Equals(normalized, ProductionBaseUrl, StringComparison.OrdinalIgnoreCase)
            && !IsLegacyDefaultBaseUrl(normalized))
            return $"{normalized}{ConsolePath}";

        const string root = "https://secrandom.sectl.cn/control/";
        if (string.IsNullOrWhiteSpace(siteId))
            return root;

        var site = $"{root}?site={Uri.EscapeDataString(siteId)}";
        return string.IsNullOrWhiteSpace(classId) ? site : $"{site}&class={Uri.EscapeDataString(classId)}";
    }

    /// <summary>
    ///     这个地址是不是旧默认域名（任意协议、任意路径都算）。
    /// </summary>
    /// <remarks>只判断主机名，不判断路径：旧平台上用户可能存过带子路径的地址，迁移时要一并收回来。</remarks>
    public static bool IsLegacyDefaultBaseUrl(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return false;

        return Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var parsed)
               && string.Equals(parsed.Host, LegacyProductionHost, StringComparison.OrdinalIgnoreCase);
    }
}