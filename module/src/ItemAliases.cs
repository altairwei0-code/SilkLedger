using System;
using System.Collections.Generic;

namespace SilkLedger;

/// <summary>
/// 游戏里没有本地化名的物品的手工翻译。
///
/// 极少数工具在 toolitems.bundle 里 displayName 是 None（不是空 LocalisedString，
/// 是根本没有这个字段值），游戏内也就直接显示英文内部名。实测只有两个：
///   Lifeblood Syringe / Flea Brew
/// 这里给它们补中文，避免面板上中英混杂。
///
/// 只放「确认游戏没有本地化名」的条目——有名字却翻译不出来是另一类问题，
/// 那种情况该去修解析，不是在这里硬编码。
/// </summary>
public static class ItemAliases
{
    private static readonly Dictionary<string, string> Map =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Lifeblood Syringe"] = "生命之血注射器",
            ["Flea Brew"] = "跳蚤酿",
        };

    /// <summary>查手工译名；没有就返回 null，调用方继续走别的回退。</summary>
    public static string? Of(string id) =>
        !string.IsNullOrWhiteSpace(id) && Map.TryGetValue(id, out var v) ? v : null;
}
