using System.Text.Json.Serialization;

namespace SecRandom.Core.Models.SubConfigs;

public partial class UpdateSettingsConfig
{
    private static readonly DateOnly LegacyUnsetLastCheckDate = new(1970, 1, 1);

    partial void OnLastCheckTimeChanged(DateTime? value)
    {
        if (value.HasValue && DateOnly.FromDateTime(value.Value) == LegacyUnsetLastCheckDate)
            LastCheckTime = null;
    }

    // New settings start at v1, but a missing version in saved JSON denotes the legacy format.
    void IJsonOnDeserializing.OnDeserializing() => UpdateModeVersion = 0;

    void IJsonOnDeserialized.OnDeserialized()
    {
        if (UpdateModeVersion == 0)
        {
            // Old nonzero values meant scheduled checks; retain that behavior without upgrading users to auto-install.
            AutoUpdateMode = AutoUpdateMode == 0 ? 0 : 1;
            UpdateModeVersion = 1;
        }
    }
}
