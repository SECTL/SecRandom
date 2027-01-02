using System;
using System.Collections.Generic;
using System.Linq;
using SecRandom.Core.Enums.Configs;
using SecRandom.Core.Models.Linkage;
using SecRandom.Core.Services.Profiles;

namespace SecRandom.Core.Services.Linkage;

public enum CourseDrawChannel
{
    RollCall,
    QuickDraw,
    Lottery
}

public static class CourseRosterBindingResolver
{
    private static CourseRosterBinding? Find(IEnumerable<CourseRosterBinding>? bindings,
        LinkageDataSource source, string? courseName) => string.IsNullOrWhiteSpace(courseName) ? null
        : bindings?.FirstOrDefault(item => item.DataSource == source && item.CourseName == courseName);

    public static DrawListKey? ResolveDrawList(IEnumerable<CourseRosterBinding>? bindings,
        LinkageDataSource source, string? courseName) => Find(bindings, source, courseName)?.DrawList;

    public static DrawListKey? ResolveQuickDrawList(IEnumerable<CourseRosterBinding>? bindings,
        LinkageDataSource source, string? courseName) => Find(bindings, source, courseName)?.QuickDrawList;

    public static string? Resolve(
        IEnumerable<CourseRosterBinding>? bindings,
        LinkageDataSource dataSource,
        string? courseName,
        CourseDrawChannel channel)
    {
        var binding = Find(bindings, dataSource, courseName);
        if (binding is null)
            return null;

        var listName = channel switch
        {
            CourseDrawChannel.RollCall => binding.RollCallStudentListName,
            CourseDrawChannel.QuickDraw => binding.QuickDrawStudentListName,
            CourseDrawChannel.Lottery => binding.LotteryPrizeListName,
            _ => throw new ArgumentOutOfRangeException(nameof(channel))
        };
        return string.IsNullOrWhiteSpace(listName) ? null : listName;
    }
}
