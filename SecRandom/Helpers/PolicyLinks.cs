using System.Globalization;

namespace SecRandom.Helpers;

/// <summary>
/// 应用内展示的政策文档，正文统一维护在官网政策页。
/// </summary>
public enum PolicyDocument
{
    PrivacyPolicy,
    GplNotice,
    VerificationNotice
}

/// <summary>
/// 把政策文档解析为官网链接（含语言路径与锚点）。
/// 三份文档同处一个政策页、由页内切换控件选择，锚点只是深链的入口；
/// 官网页面的条款版本号由 <c>FirstRunOobeService.CurrentTermsVersion</c> 同步维护。
/// </summary>
public static class PolicyLinks
{
    public const string SiteBaseUrl = "https://secrandom.sectl.cn";

    /// <summary>
    ///     政策页本身，不带锚点：从页内切换控件的第一份文档开始看。
    ///     欢迎页的条款入口用它，用户不必被钉在某一份文档上。
    /// </summary>
    public static string ResolvePage(CultureInfo? culture = null) => SiteBaseUrl + PagePath(culture);

    public static string Resolve(PolicyDocument document, CultureInfo? culture = null) =>
        SiteBaseUrl + PagePath(culture) + Anchor(document);

    private static string PagePath(CultureInfo? culture)
    {
        culture ??= CultureInfo.CurrentUICulture;
        return culture.TwoLetterISOLanguageName switch
        {
            "ja" => "/ja/policy",
            "en" => "/en/policy",
            _ => "/policy"
        };
    }

    private static string Anchor(PolicyDocument document) => document switch
    {
        PolicyDocument.PrivacyPolicy => "#privacy-policy",
        PolicyDocument.GplNotice => "#gplv3",
        PolicyDocument.VerificationNotice => "#verification-notice",
        _ => string.Empty
    };
}
