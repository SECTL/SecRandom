using SecRandom.Core.Services.Config;

namespace SecRandom.Services.FirstRun;

public sealed class FirstRunOobeService(MainConfigHandler configHandler)
{
    /// <summary>
    ///     隐私政策、GNU GPLv3 说明与可验证抽取须知合并成一份条款后的版本号。
    ///     任意一份文档改版时提高这里，用户只需在欢迎页确认一次；
    ///     官网 /policy 页顶部的条款版本必须与此值保持一致。
    /// </summary>
    public const int CurrentTermsVersion = 2;

    public bool IsRequired()
    {
        return IsTermsAcknowledgementRequired() || !configHandler.Data.General.Basic.GuideCompleted;
    }

    /// <summary>
    ///     引导已经走完、只是合并后的条款版本前进了：只重新确认条款，不再问一遍设置。
    /// </summary>
    public bool IsTermsAcknowledgementRequired()
    {
        var basic = configHandler.Data.General.Basic;
        return basic.GuideCompleted && basic.AcceptedTermsVersion < CurrentTermsVersion;
    }

    public void Complete()
    {
        var basic = configHandler.Data.General.Basic;
        basic.AcceptedTermsVersion = CurrentTermsVersion;
        basic.GuideCompleted = true;
        configHandler.Save();
    }
}
