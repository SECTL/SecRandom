using CommunityToolkit.Mvvm.ComponentModel;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Services.Profiles;
using System.Text.Json.Serialization;

namespace SecRandom.Core.Models.SubConfigs.Picking;

public partial class QuickDrawSettingsConfig : OverridableDrawSettings, IOrchestratedDrawSettings, IJsonOnDeserializing
{
    [ObservableProperty] private ResultContentOverride? _contentOverride = new ResultContentOverride();

    // 旧文件缺少内容覆盖字段，需要等默认抽取设置也读完后再合并旧的两项覆盖。
    void IJsonOnDeserializing.OnDeserializing()
    {
        ContentOverride = null;
        DefaultList = null;
    }

    [ObservableProperty] private DrawMode _drawMode = DrawMode.NoRepeat;
    [ObservableProperty] private int _halfRepeat = 1;
    [ObservableProperty] private DrawType _drawType = DrawType.Fair;
    [ObservableProperty] private string _algorithmId = "builtin.fair";
    // 仅旧配置缺少完整键。等名单库加载完毕后再根据名单管理顺序迁移。
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DefaultClass))]
    private DrawListKey? _defaultList = new(RosterSelection.None, false);

    // 保留旧接口。旧 JSON 只供导入校验，不能覆盖同名的库存名单或显式选择的随机数。
    [JsonIgnore]
    public string DefaultClass
    {
        get => DefaultList is { } key ? (key.IsPrize ? string.Empty : key.Name) : LegacyDefaultClass ?? string.Empty;
        set => DefaultList = string.IsNullOrEmpty(value) ? null : new(value, false);
    }

    [JsonInclude, JsonPropertyName("default_class"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? LegacyDefaultClass
    {
        get => DefaultList is null ? field : null;
        set => field = value;
    }

    [ObservableProperty] private int _disableAfterClick = 1;

    /// <summary>
    ///     Whether the take-over window shows the "drawing" status line while a draw is running.
    /// </summary>
    /// <remarks>
    ///     The animation itself already tells the class that a draw is in progress, so a text line on top of it
    ///     costs a re-layout in the middle of a lesson. Turning it off keeps the overlay steady from the moment
    ///     the button is pressed until the result lands; every other status (no members, draw failed, result
    ///     count) stays as it is, because those carry information the animation cannot.
    /// </remarks>
    [ObservableProperty] private bool _showDrawingStatus = true;

    /// <summary>
    ///     闪抽默认锁定的历史记录组（空串 = 默认记录组，即只算未分组的记录）。
    /// </summary>
    /// <remarks>按所选名单及其字段布局读取记录组。组已删除时回到默认记录组，随机数不使用名单历史。</remarks>
    [ObservableProperty] private string _historyGroup = string.Empty;
}
