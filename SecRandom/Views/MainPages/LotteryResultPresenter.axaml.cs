using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Helpers;
using SecRandom.ViewModels.MainPages;

namespace SecRandom.Views.MainPages;

/// <summary>Shared desktop/mobile projection of the desktop lottery result model.</summary>
public sealed partial class LotteryResultPresenter : UserControl
{
    private readonly ItemsControl _resultPresenter;
    private LotteryPageViewModel? _viewModel;

    public LotteryResultPresenter()
    {
        InitializeComponent();
        _resultPresenter = this.FindControl<ItemsControl>("ResultPresenter")!;
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => AttachViewModel();
        DetachedFromVisualTree += (_, _) => DetachViewModel();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        AttachViewModel();
    }

    private void AttachViewModel()
    {
        var viewModel = DataContext as LotteryPageViewModel;
        if (ReferenceEquals(_viewModel, viewModel))
            return;

        DetachViewModel();
        _viewModel = viewModel;
        if (_viewModel is not null)
            _viewModel.PropertyChanged += ViewModelOnPropertyChanged;
    }

    private void DetachViewModel()
    {
        DrawAnimationHelper.Cancel(_resultPresenter);
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= ViewModelOnPropertyChanged;
        _viewModel = null;
    }

    private void ViewModelOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var viewModel = _viewModel;
        if (viewModel is null || e.PropertyName is not (nameof(LotteryPageViewModel.PreviewAnimationRevision)
            or nameof(LotteryPageViewModel.ResultAnimationRevision)))
            return;

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (!ReferenceEquals(viewModel, _viewModel)) return;
                if (e.PropertyName == nameof(LotteryPageViewModel.PreviewAnimationRevision))
                {
                    ResultPresentationBridge.RestoreHostResult(_resultPresenter);
                    if (await ResultPresentationBridge.TryPresentAsync(
                            BuildPresentationRequest(viewModel, DrawPresentationPhase.Preview), _resultPresenter))
                        return;

                    await DrawAnimationHelper.PreviewAsync(_resultPresenter, viewModel.AnimationStyle,
                        viewModel.PreviewAnimationDuration);
                }
                else if (e.PropertyName == nameof(LotteryPageViewModel.ResultAnimationRevision))
                {
                    if (await ResultPresentationBridge.TryPresentAsync(
                            BuildPresentationRequest(viewModel, DrawPresentationPhase.Reveal), _resultPresenter))
                        return;

                    await DrawAnimationHelper.RevealAsync(_resultPresenter, viewModel.AnimationEnabled,
                        viewModel.AnimationStyle, viewModel.AnimationDuration);
                }
            }
            catch
            {
                // A presentation animation must not affect the completed draw.
            }
        }, DispatcherPriority.Render);
    }

    private static DrawPresentationRequest BuildPresentationRequest(LotteryPageViewModel viewModel,
        DrawPresentationPhase phase)
    {
        var prizes = viewModel.LastResultPrizes;
        return ResultPresentationBridge.BuildRequest(DrawPresentationChannel.Lottery, phase,
            prizes: prizes, listName: viewModel.SelectedStudentListName,
            prizeListName: viewModel.SelectedPrizeListName, groupScope: viewModel.SelectedGroup,
            genderScope: viewModel.SelectedGender, requestedCount: prizes.Count,
            pluginAnimationId: viewModel.PluginAnimationId,
            displayTitles: viewModel.LastResultDisplayTitles);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
