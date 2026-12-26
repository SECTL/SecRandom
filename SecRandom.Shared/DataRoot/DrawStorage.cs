using SecRandom.Shared.Abstraction;

namespace SecRandom.Shared.DataRoot;

/// <summary>抽取数据统一使用名单的字段布局和原名作键，允许两种布局拥有相同的显示名。</summary>
public static class DrawStorage
{
    public const string Database = "draw" + Utils.RosterDatabaseExtension;
    public const string LegacyCopies = "draw_list";
    public const string History = "draw_history";
    public const string RecordPrefix = "draw_record_";

    public static string Prefix(bool stock) => stock ? "1_" : "0_";

    public static string Key(string name, bool stock)
    {
        ProfileConfigBase.ValidateProfileName(name);
        return Prefix(stock) + name;
    }
}
