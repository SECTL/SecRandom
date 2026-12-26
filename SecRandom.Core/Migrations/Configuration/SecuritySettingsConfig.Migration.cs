using System.Text.Json.Serialization;

namespace SecRandom.Core.Models.SubConfigs;

public partial class SecuritySettingsConfig
{
    // 旧版还写入了所有开始开关的并集。只有缺少各项明细时才使用它，避免把闪抽也误锁。
    [JsonInclude, JsonPropertyName("protect_roll_call_start")] private bool? MemberStart { set => _memberStart = value; }
    [JsonInclude, JsonPropertyName("protect_lottery_start")] private bool? InventoryStart { set => _inventoryStart = value; }
    [JsonInclude, JsonPropertyName("protect_roll_call_reset")] private bool MemberReset { set => _reset |= value; }
    [JsonInclude, JsonPropertyName("protect_lottery_reset")] private bool InventoryReset { set => _reset |= value; }
    [JsonInclude, JsonPropertyName("verify_before_sensitive_operations")] private bool Sensitive { set => _sensitive = value; }
    [JsonInclude, JsonPropertyName("verify_before_linkage_operations")] private bool Linkage { set => _linkage = value; }

    private bool? _memberStart, _inventoryStart;
    private bool _reset, _sensitive, _linkage;

    void IJsonOnDeserialized.OnDeserialized()
    {
        ProtectDrawStart |= _memberStart == true || _inventoryStart == true;
        ProtectDrawReset |= _reset;
        ProtectLinkage |= _linkage;
        if (_sensitive && _memberStart is null && _inventoryStart is null)
            ProtectDrawStart = ProtectQuickDrawStart = true;
    }
}
