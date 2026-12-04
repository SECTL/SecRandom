using System;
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
/// 官网页面的版本号由 <c>FirstRunOobeService.Current*Version</c> 同步维护。
/// </summary>
public static class PolicyLinks
{
    public const string SiteBaseUrl = "https://secrandom.sectl.cn";

    public static string Resolve(PolicyDocument document, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        var path = culture.TwoLetterISOLanguageName switch
        {
            "ja" => "/policy/ja",
            "en" => "/en/policy",
            _ => "/policy"
        };

        return SiteBaseUrl + path + Anchor(document);
    }

    private static string Anchor(PolicyDocument document) => document switch
    {
        PolicyDocument.PrivacyPolicy => "#privacy-policy",
        PolicyDocument.GplNotice => "#gplv3",
        PolicyDocument.VerificationNotice => "#verification-notice",
        _ => string.Empty
    };
}
