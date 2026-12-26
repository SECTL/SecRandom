using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using SecRandom.Core.Models;
using SecRandom.Core.Models.Linkage;
using SecRandom.Core.Models.SubConfigs;
using SecRandom.Core.Models.SubConfigs.Picking;
using SecRandom.Core.Services.Stats;

namespace SecRandom.Core.Migrations.Configuration;

/// <summary>本地 JSON 使用统一抽取字段。旧键只参与读取，不改变集控和插件使用的属性名。</summary>
internal static class DrawSettingsJson
{
    internal static void Configure(JsonTypeInfo type)
    {
        if (type.Options.PropertyNamingPolicy != JsonNamingPolicy.SnakeCaseLower) return;

        if (type.Type == typeof(MainConfigModel))
        {
            // 两套名单的规则和默认名单仍独立，同名的成员表和库存表不能互相覆盖。
            Rename(type, "member_draw_settings", "roll_call_settings");
            Rename(type, "inventory_draw_settings", "lottery_settings");
        }
        else if (type.Type == typeof(LotterySettingsConfig))
        {
            Rename(type, "show_random", "lottery_show_random");
            Rename(type, "custom_show_random_format", "custom_lottery_show_random_format");
            Rename(type, "image", "lottery_image");
            Rename(type, "image_position", "lottery_image_position");
            Rename(type, "image_size", "lottery_image_size");
        }
        else if (type.Type == typeof(MoreSettingsConfig))
        {
            Rename(type, "inventory_channel_enabled", "lottery_enabled");
            Rename(type, "assignment_list_selector", "lottery_student_list_selector");
            foreach (var key in type.Properties.Select(p => p.Name).Where(name => name.Contains("roll_call")).ToArray())
                Rename(type, key.Replace("roll_call", "draw"), key, key.Replace("roll_call", "lottery"));
        }
        else if (type.Type == typeof(RandomNumberSettingsConfig))
        {
            Rename(type, "range_start", "roll_call_range_start", "lottery_range_start");
            Rename(type, "range_end", "roll_call_range_end", "lottery_range_end");
        }
        else if (type.Type == typeof(NotificationSettingsConfig))
            Rename(type, "draw", "roll_call", "lottery");
        else if (type.Type == typeof(FloatingWindowSettingsConfig))
            Rename(type, "show_draw_button", "show_roll_call_button", "show_lottery_button");
        else if (type.Type == typeof(HistoryManagementSettingsConfig))
            Rename(type, "show_draw_history", "show_roll_call_history", "show_lottery_history");
        else if (type.Type == typeof(CourseRosterBinding))
        {
            Rename(type, "member_list_name", "roll_call_student_list_name");
            Rename(type, "inventory_list_name", "lottery_prize_list_name");
        }
        else if (type.Type == typeof(OverviewStatistics))
        {
            Rename(type, "members", "roll_call");
            Rename(type, "inventory", "lottery");
        }
    }

    // 混合版本的文件无论键顺序如何，始终优先使用新值，其次沿用当前可见抽取页的旧值。
    private static void Rename(JsonTypeInfo type, string name, string previous, string? fallback = null)
    {
        var field = type.Properties.Single(p => p.Name == previous);
        field.Name = name;
        var set = field.Set!;
        var priorities = new ConditionalWeakTable<object, StrongBox<int>>();
        Action<object, object?> Setter(int priority) => (target, value) =>
        {
            var seen = priorities.GetOrCreateValue(target);
            if (priority < seen.Value) return;
            seen.Value = priority;
            set(target, value);
        };
        void AddInput(string key, int priority)
        {
            var input = type.CreateJsonPropertyInfo(field.PropertyType, key);
            input.Set = Setter(priority);
            type.Properties.Add(input);
        }
        field.Set = Setter(3);
        AddInput(previous, 2);
        if (fallback is not null) AddInput(fallback, 1);
    }
}
