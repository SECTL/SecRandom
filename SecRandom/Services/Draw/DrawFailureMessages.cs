using SecRandom.Services.ControlNode;
using LR = SecRandom.Langs.Ipc.Resources;
using Quick = SecRandom.Langs.MainPages.QuickDraw.Resources;
using RollCall = SecRandom.Langs.MainPages.RollCall.Resources;

namespace SecRandom.Services.Draw;

/// <summary>本机 IPC 抽取失败的可读说明。只插入协议字段和数值，不回显名单或异常。</summary>
internal static class DrawFailureMessages
{
    internal static string Describe(RemoteDrawOutcome outcome) => Describe(outcome.Reason, outcome.Cause);

    internal static string Describe(string? reason, string? cause = null) => reason switch
    {
        "busy" => LR.M_DrawBusy,
        "draw_locked" => RollCall.M_DrawLocked,
        "draw_denied" => cause switch
        {
            "draw_locked" => RollCall.M_DrawLocked,
            "blocked_by_class_time" => LR.M_ClassTime,
            "local_verification_required" => LR.M_LocalVerification,
            "lottery_disabled" => LR.M_LotteryOff,
            "cooldown" => Quick.M_Cooldown,
            "default_list_required" => Quick.M_DefaultListRequired,
            "no_candidate" => LR.M_NoCandidate,
            _ => LR.M_AuthorizationDenied
        },
        "feature_disabled" => LR.M_QuickDisabled,
        "invalid_value:list_name:not_found" or "invalid_value:student_list:not_found" => LR.M_RollCallListNotFound,
        "invalid_value:list_name:no_candidate" => LR.M_NoCandidate,
        "invalid_value:gender:not_in_list" => LR.M_GenderMissing,
        "invalid_value:group:not_in_list" => LR.M_GroupMissing,
        "invalid_value:prize_tags:not_in_list" => LR.M_TagMissing,
        "invalid_command:student_list:required" => LR.M_RecipientListRequired,
        "invalid_value:target:unsupported" => LR.M_UnsupportedTarget,
        "invalid_value:count:type_mismatch" => LR.M_InvalidCount,
        "invalid_command" => LR.M_DrawParameters,
        _ when reason?.StartsWith("invalid_value:", StringComparison.Ordinal) == true ||
               reason?.StartsWith("invalid_command:", StringComparison.Ordinal) == true => Invalid(reason),
        _ => LR.M_CommandFailed
    };

    private static string Invalid(string reason) => reason.Split(':') switch
    {
        [_, "count", "out_of_range", var range] when range.StartsWith("1..", StringComparison.Ordinal)
            && int.TryParse(range.AsSpan(3), out var maximum) && maximum > 0 => string.Format(LR.M_CountRange, maximum),
        [_, _, "no_matching_member"] => LR.M_FilterEmpty,
        [_, _, "not_applicable" or "version_unsupported" or "unsupported_field"] => LR.M_FilterUnsupported,
        [_, var field, "type_mismatch"] => string.Format(LR.M_InvalidParameterFormat, field),
        _ => LR.M_UnsupportedCommand
    };
}
