using System;
using System.Collections.Generic;
using System.Linq;
using SecRandom.Core.Models.SubConfigs;

namespace SecRandom.Services.Notification;

internal enum CapsuleFaceMode { Random, Group, Fixed, Hidden }

/// <summary>内置分组顺序与设置页一致，新增分组时保留已保存的组号。自定义条目单独成组。</summary>
internal static class CapsuleFaces
{
    private static readonly string[][] Groups =
    [
        ["(≧▽≦)", "(＾▽＾)", "(๑˃ᴗ˂)ﻭ", "(*´▽`*)", "(⌒‿⌒)", "(◕ᴗ◕✿)",
         "(๑>◡<๑)", "(✧∀✧)", "(⁀ᗢ⁀)", "(｡•̀ᴗ-)✧", "(˶ᵔ ᵕ ᵔ˶)", "(☆▽☆)"],
        ["(ﾉ◕ヮ◕)ﾉ✧", "٩(ˊᗜˋ*)و", "ヾ(≧▽≦*)o", "ヽ(・∀・)ﾉ", "╰(°▽°)╯", "＼(＾O＾)／",
         "ᕕ( ᐛ )ᕗ", "✧٩(•́⌄•́๑)و", "乁( ˙ω˙ )厂", "ヾ(＠⌒ー⌒＠)ノ", "ヽ(★ω★)ノ", "♪(๑ᴖ◡ᴖ๑)♪"],
        ["(=^･ω･^=)", "ฅ^•ﻌ•^ฅ", "(=｀ω´=)", "( Φ ω Φ )", "(=^‥^=)", "(=ↀωↀ=)",
         "ฅ(•ㅅ•❀)ฅ", "(=ＴェＴ=)", "(=①ω①=)", "(=^▽^=)ノ", "(=˘ω˘=)zZ", "(=✧ω✧=)"],
        ["ʕ•ᴥ•ʔ", "U・ᴥ・U", "(・◇・)", "(•ө•)♡", "ʕっ•ᴥ•ʔっ", "( ･×･ )",
         "ʕ￫ᴥ￩ʔ", "(ᵔᴥᵔ)", "(・θ・)", "∪･ω･∪", "(￣(工)￣)", "(◉Θ◉)"],
        ["(๑•̀ㅂ•́)و✧", "ᕦ(ò_óˇ)ᕤ", "(ง •̀_•́)ง", "( •̀ ω •́ )✧", "(￣^￣)ゞ", "(๑•̀ᄇ•́)و",
         "( •̀ᴗ•́ )و", "ᕙ(⇀‸↼‶)ᕗ", "(ง°ل͜°)ง", "(｀･ω･´)ゞ", "( •̀∀•́ )b", "(๑˃̵ᴗ˂̵)و"],
        ["(｡･ω･｡)ﾉ♡", "(づ｡◕‿‿◕｡)づ", "(♡˙︶˙♡)", "(っ˘ω˘ς )", "(ღ˘⌣˘ღ)", "(〃▽〃)",
         "(*/ω＼*)", "(｡•́‿•̀｡)", "(っ´▽`)っ", "♡( ◡‿◡ )", "(◍•ᴗ•◍)❤", "(ˊᵕˋ)♡"],
        ["Σ(°ロ°)", "(⊙o⊙)", "(ﾉﾟ0ﾟ)ﾉ", "(°□°；)", "(๑°⌓°๑)", "(☆ω☆)",
         "(⊙_⊙)？", "(・o・)!", "(✿☉｡☉)", "Σ(っ°Д°；)っ", "(◎_◎;)", "(☉∀☉)"],
        ["♪┏(・o･)┛", "┗(＾0＾)┓♬", "(～￣▽￣)～", "～(￣▽￣～)", "♪(´ε｀ )", "ヾ(´〇`)ﾉ♪",
         "(ノ◕ヮ◕)ノ♫", "ᕦ( ･ㅂ･)ᕤ♪", "(〜^∇^)〜", "(っ˘ڡ˘)っ♬", "♪( ´θ｀)ノ", "ヘ(￣ω￣ヘ)"],
    ];

    internal static readonly IReadOnlyList<string> Defaults = Array.AsReadOnly(Groups.SelectMany(g => g).ToArray());
    private static readonly Dictionary<string, int> GroupIds = Groups.SelectMany((group, i) =>
        group.Select(face => (face, i))).ToDictionary(item => item.face, item => item.i);

    internal static IReadOnlyList<string> All(CapsuleNotificationSettings settings) =>
        settings.Faces is { Length: > 0 } faces ? faces : Defaults;

    internal static string[] InGroup(CapsuleNotificationSettings settings, int group) =>
        All(settings).Where(face => GroupIds.GetValueOrDefault(face, Groups.Length) == group).ToArray();

    internal static string Choose(CapsuleNotificationSettings settings, string? previous)
    {
        var pool = All(settings);
        switch ((CapsuleFaceMode)settings.FaceMode)
        {
            case CapsuleFaceMode.Hidden: return string.Empty;
            case CapsuleFaceMode.Fixed: return pool.Contains(settings.SelectedFace) ? settings.SelectedFace : pool[0];
            case CapsuleFaceMode.Group:
                if (InGroup(settings, settings.FaceGroup) is { Length: > 0 } group) pool = group;
                break;
        }
        // 仅供展示，和抽取引擎无关。避免同一表情连续出现。
        var index = Random.Shared.Next(pool.Count);
        if (pool.Count > 1 && pool[index] == previous)
            index = (index + Random.Shared.Next(1, pool.Count)) % pool.Count;
        return pool[index];
    }
}
