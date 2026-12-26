using System.Collections.Generic;
using Avalonia.Controls;

namespace SecRandom.Views.SettingsPages;

/// <summary>Describes the target, measurable impact, and warning for a destructive confirmation.</summary>
public sealed record DestructiveActionConfirmRequest(
    string SubjectType,
    string SubjectName,
    IReadOnlyList<DestructiveActionMetric> Metrics,
    string ImpactTitle,
    string ImpactMessage,
    string IrreversibleText,
    string AdviceText);

/// <summary>A compact impact chip shown in a destructive-action confirmation.</summary>
public sealed record DestructiveActionMetric(string Label, string Value);

/// <summary>Structured content shared by history, overview-statistics, and list deletion confirmations.</summary>
public partial class DestructiveActionConfirmView : UserControl
{
    public DestructiveActionConfirmView()
        : this(new DestructiveActionConfirmRequest(string.Empty, string.Empty, [], string.Empty, string.Empty,
            string.Empty, string.Empty))
    {
    }

    public DestructiveActionConfirmView(DestructiveActionConfirmRequest request)
    {
        SubjectType = request.SubjectType;
        SubjectName = request.SubjectName;
        Metrics = request.Metrics;
        HasMetrics = Metrics.Count > 0;
        ImpactTitle = request.ImpactTitle;
        ImpactMessage = request.ImpactMessage;
        IrreversibleText = request.IrreversibleText;
        AdviceText = request.AdviceText;
        HasAdvice = !string.IsNullOrWhiteSpace(AdviceText);

        DataContext = this;
        InitializeComponent();
    }

    public string SubjectType { get; }
    public string SubjectName { get; }
    public IReadOnlyList<DestructiveActionMetric> Metrics { get; }
    public bool HasMetrics { get; }
    public string ImpactTitle { get; }
    public string ImpactMessage { get; }
    public string IrreversibleText { get; }
    public string AdviceText { get; }
    public bool HasAdvice { get; }
}
