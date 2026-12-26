using Avalonia.Controls;
using LR = SecRandom.Langs.SettingsPages.Notification.Texts.Resources;

namespace SecRandom.Views.SettingsPages.Notification;

/// <summary>
///     删除单条文案确认对话框的内容视图：整句引用待删文案，标出它的使用次数与占比，
///     再用一行描红提示删除不可撤销。
///     <para>这里只负责呈现，删除动作仍由 <see cref="TextLibrarySettingsPage" /> 控制。</para>
/// </summary>
public partial class TextLibraryEntryDeleteConfirmView : UserControl
{
    public TextLibraryEntryDeleteConfirmView()
        : this(new TextLibraryEntryDeleteRequest(string.Empty, 0, string.Empty))
    {
    }

    public TextLibraryEntryDeleteConfirmView(TextLibraryEntryDeleteRequest request)
    {
        EntryText = request.Text;
        UsageValue = request.UseCount.ToString();
        ShareValue = request.ShareText;
        DataContext = this;
        InitializeComponent();
    }

    public string EntryText { get; }

    public string UsageLabel => LR.C_UseCount;

    public string UsageValue { get; }

    public string ShareLabel => LR.C_Share;

    public string ShareValue { get; }

    public string IrreversibleText => LR.M_DeleteEntryIrreversible;
}

/// <summary>一次删除文案的请求：原文、累计使用次数与占比文本。</summary>
public sealed record TextLibraryEntryDeleteRequest(string Text, int UseCount, string ShareText);
