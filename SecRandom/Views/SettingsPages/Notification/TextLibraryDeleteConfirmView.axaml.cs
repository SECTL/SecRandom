using System.Collections.Generic;
using Avalonia.Controls;
using SecRandom.Views.SettingsPages.ListManagement;
using LR = SecRandom.Langs.SettingsPages.Notification.Texts.Resources;

namespace SecRandom.Views.SettingsPages.Notification;

/// <summary>
///     删除文案库确认对话框的内容视图：库的身份与条目规模、会退回默认文案库的名单清单，
///     以及不可撤销的删除提示。
///     <para>
///         这里只负责呈现，删除动作与受影响名单的收集仍由 <see cref="TextLibrarySettingsPage" /> 控制；
///         视图按请求一次性构建，不需要属性变更通知。
///     </para>
/// </summary>
public partial class TextLibraryDeleteConfirmView : UserControl
{
    public TextLibraryDeleteConfirmView()
        : this(new TextLibraryDeleteRequest(string.Empty, 0, []))
    {
    }

    public TextLibraryDeleteConfirmView(TextLibraryDeleteRequest request)
    {
        LibraryName = request.Name;
        EntryCountText = string.Format(LR.M_LibraryEntryCount, request.EntryCount);
        Rosters = request.Rosters;
        HasRosters = Rosters.Count > 0;
        ImpactHeader = string.Format(LR.M_DeleteLibraryImpactHeader, Rosters.Count);
        DataContext = this;
        InitializeComponent();
    }

    public string LibraryName { get; }

    public string EntryCountText { get; }

    public IReadOnlyList<RosterChoice> Rosters { get; }

    public bool HasRosters { get; }

    public bool HasNoRosters => !HasRosters;

    public string ImpactHeader { get; }

    public string ImpactBody => LR.M_DeleteLibraryImpactBody;

    public string NoImpactText => LR.M_DeleteLibraryNoImpact;

    public string IrreversibleText => LR.M_DeleteLibraryIrreversible;

    public string ExportHint => LR.M_DeleteLibraryExportHint;
}

/// <summary>一次删除文案库的请求：库名、条目数，以及正在用该库的名单。</summary>
public sealed record TextLibraryDeleteRequest(
    string Name,
    int EntryCount,
    IReadOnlyList<RosterChoice> Rosters);
