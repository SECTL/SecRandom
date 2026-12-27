using System.Text.Json;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Services.ControlNode;
using SecRandom.Platforms.Abstractions;
using SecRandom.Shared.Models.ControlNode;

namespace SecRandom.Services.ControlNode;

/// <summary>发起一次系统锁屏请求，解锁完全交给本机操作系统。</summary>
public sealed class ControlLockScreenHandler(
    IControlNodeStateStore stateStore,
    ILogger<ControlLockScreenHandler> logger,
    IPlatformSessionLock? sessionLock = null)
{
    public bool IsSupported => sessionLock?.IsSupported == true;

    public ControlCommandOutcome Execute(JsonElement? payload, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ControlLockScreenRequest.IsSystemLock(payload))
            return ControlCommandOutcome.Failure(ControlRejectReasons.InvalidCommand);
        if (sessionLock is not { IsSupported: true })
            return ControlCommandOutcome.Failure(ControlRejectReasons.CapabilityUnsupported);
        // 会话通过权限检查后还需发送 ack，期间本机可能已关闭远控。
        if (!stateStore.Current.RemoteControlEnabled)
            return ControlCommandOutcome.Failure(ControlRejectReasons.LocalRemoteDisabled);

        if (sessionLock.TryRequestLock())
            return ControlCommandOutcome.SuccessWith(new { system_lock_requested = true });

        logger.LogWarning("系统未接受集控锁屏请求");
        return ControlCommandOutcome.Failure(ControlRejectReasons.ExecutionFailed);
    }
}
