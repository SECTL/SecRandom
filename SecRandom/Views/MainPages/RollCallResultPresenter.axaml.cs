using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using SecRandom.Core.Abstraction.Services.Presentation;
using SecRandom.Helpers;
using SecRandom.ViewModels.MainPages;

namespace SecRandom.Views.MainPages;

/// <summary>Shared desktop/mobile projection of the desktop roll-call result model.</summary>
public sealed partial class RollCallResultPresenter : UserControl
{
    private readonly ItemsControl _resultPresenter;
    private RollCallPageViewModel? _viewModel;

    public RollCallResultPresenter()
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
        var viewModel = DataContext as RollCallPageViewModel;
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
        if (viewModel is null || e.PropertyName is not (nameof(RollCallPageViewModel.PreviewAnimationRevision)
            or nameof(RollCallPageViewModel.ResultAnimationRevision)))
            return;

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (!ReferenceEquals(viewModel, _viewModel)) return;
                if (e.PropertyName == nameof(RollCallPageViewModel.PreviewAnimationRevision))
                {
                    ResultPresentationBridge.RestoreHostResult(_resultPresenter);
                    if (await ResultPresentationBridge.TryPresentAsync(
                            BuildPresentationRequest(viewModel, DrawPresentationPhase.Preview), _resultPresenter))
                        return;

                    await DrawAnimationHelper.PreviewAsync(_resultPresenter, viewModel.AnimationStyle,
                        viewModel.PreviewAnimationDuration);
                }
                else if (e.PropertyName == nameof(RollCallPageViewModel.ResultAnimationRevision))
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

    private static DrawPresentationRequest BuildPresentationRequest(RollCallPageViewModel viewModel,
        DrawPresentationPhase phase)
    {
        var students = viewModel.LastResultStudents;
        return ResultPresentationBridge.BuildRequest(DrawPresentationChannel.RollCall, phase, students,
            listName: viewModel.SelectedStudentListName, groupScope: viewModel.SelectedGroup,
            genderScope: viewModel.SelectedGender, requestedCount: students.Count,
            pluginAnimationId: viewModel.PluginAnimationId,
            displayTitles: viewModel.LastResultDisplayTitles);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
