using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using SecRandom.Shared.Abstraction;

namespace SecRandom.Core.Abstraction;

// 读取失败的占位对象只供界面展示，不能作为空档案写回。按对象标识，不影响同路径的正常重载。
internal static class ConfigReadGuard
{
    private static readonly ConditionalWeakTable<ConfigBase, object> Failed = new();

    internal static T MarkFailed<T>(T fallback) where T : ConfigBase
    {
        Failed.GetOrCreateValue(fallback);
        return fallback;
    }

    internal static bool IsFailed(ConfigBase data) => Failed.TryGetValue(data, out _);

    internal static void EnsureWritable(ConfigBase data)
    {
        if (IsFailed(data)) throw new IOException("上次读取失败，请重新加载后再保存。");
    }
}

public abstract class ConfigHandlerBase<T> where T : ConfigBase
{
    private int _autoSaveSuspensionDepth;
    protected ConfigHandlerBase(Func<T> fallbackFactory)
    {
        Logger = (ILogger)IAppHost.Host?.Services.GetService(typeof(ILogger<>).MakeGenericType(GetType()))!;
        ConfigService = IAppHost.GetService<ConfigServiceBase>();
        FallbackFactory = fallbackFactory;

        Logger.LogInformation("Loading config file.");
        Data = LoadData();
        Data.PropertyChanged += Data_OnPropertyChanged;
    }

    protected ConfigHandlerBase(ILogger logger, ConfigServiceBase configService, Func<T> fallbackFactory)
    {
        Logger = logger;
        ConfigService = configService;
        FallbackFactory = fallbackFactory;

        Logger.LogInformation("Loading config file.");
        Data = LoadData();
        Data.PropertyChanged += Data_OnPropertyChanged;
    }

    public T Data { get; private set; }
    public event EventHandler? Reloaded;

    /// <summary>
    ///     配置文件成功写入磁盘后触发。应用层用它记录整份配置的防篡改指纹，
    ///     因此必须在 <see cref="ConfigServiceBase.SaveConfig{T}" /> 之后触发。
    /// </summary>
    public event EventHandler? Saved;

    protected ILogger Logger { get; }
    protected ConfigServiceBase ConfigService { get; }
    protected Func<T> FallbackFactory { get; }

    /// <summary>
    ///     从持久化位置读取配置。默认走 <see cref="ConfigServiceBase" /> 的 JSON 文件；历史记录改写到小数据库里，
    ///     由子类覆盖这三个存储接缝，其余配置仍然共用同一套 JSON 读写。
    /// </summary>
    protected virtual T LoadData() => ConfigService.LoadConfig(FallbackFactory());

    protected virtual void SaveData() => ConfigService.SaveConfig(Data);

    protected virtual void DeleteData() => ConfigService.DeleteConfig(Data);

    public virtual void Reload()
    {
        Logger.LogInformation("Reloading config file.");
        var loaded = LoadData();
        if (ConfigReadGuard.IsFailed(loaded)) return;
        Data.PropertyChanged -= Data_OnPropertyChanged;
        Data = loaded;
        Data.PropertyChanged += Data_OnPropertyChanged;
        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    public virtual void Save()
    {
        Logger.LogInformation("Saving config file.");
        SaveData();
        Saved?.Invoke(this, EventArgs.Empty);
    }

    public virtual void Delete()
    {
        Logger.LogInformation("Deleting config file.");
        DeleteData();
    }

    /// <summary>Temporarily prevents property notifications from writing the same document repeatedly.</summary>
    public IDisposable SuspendAutoSave()
    {
        _autoSaveSuspensionDepth++;
        return new AutoSaveSuspension(this);
    }

    protected virtual void Data_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_autoSaveSuspensionDepth > 0 || ConfigReadGuard.IsFailed(Data))
            return;

        Save();
    }

    private sealed class AutoSaveSuspension(ConfigHandlerBase<T> owner) : IDisposable
    {
        private ConfigHandlerBase<T>? _owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } owner)
                owner._autoSaveSuspensionDepth = Math.Max(0, owner._autoSaveSuspensionDepth - 1);
        }
    }
}
