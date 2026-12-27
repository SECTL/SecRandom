namespace SecRandom.Platforms.Abstractions;

/// <summary>只请求系统锁定当前桌面会话。是否完成锁定和如何解锁均由系统决定。</summary>
public interface IPlatformSessionLock
{
    bool IsSupported { get; }

    bool TryRequestLock();
}
