using System.Collections.Generic;
using SecRandom.Core.Enums.Configs;

namespace SecRandom.Services.Draw;

// 验证和实际清理使用同一次读取的范围，避免验证期间切换名单或修改重置设置后误删统计。
internal readonly record struct DrawResetRequest(SecurityOperation Operation, RandomNumberResetBehavior Behavior)
{
    public static DrawResetRequest Create(SecurityOperation operation, bool numbers, RandomNumberResetBehavior behavior) =>
        new(operation, numbers ? behavior : RandomNumberResetBehavior.TemporaryOnly);

    public SecurityOperation[] Operations(bool protectLinkage = false)
    {
        List<SecurityOperation> operations = [Operation];
        if (protectLinkage) operations.Add(SecurityOperation.LinkageAction);
        if (Behavior == RandomNumberResetBehavior.TemporaryAndStatistics) operations.Add(SecurityOperation.ClearOverview);
        return operations.ToArray();
    }
}
