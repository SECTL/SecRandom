using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using SecRandom.Shared;
using R = SecRandom.Langs.DataRootStartup.Resources;
using MigrationText = SecRandom.Langs.DataRootMigration.Resources;

namespace SecRandom.Views;

/// <summary>Only shown before Host startup when no safe automatic choice remains.</summary>
internal sealed class PortableDataRootChoiceWindow : Window
{
    private readonly StackPanel _options = new() { Spacing = 6 };
    private readonly Button _confirm = new() { Content = R.C_Confirm, IsEnabled = false };
    private readonly Button _exit = new() { Content = MigrationText.W_Exit };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private string? _selected;
    private bool _busy;
    private bool _saved;

    internal PortableDataRootChoiceWindow(Utils.DesktopDataRootPreparationResult preparation,
        Action<string> confirm, Action restart)
    {
        Title = R.M_ChooseTitle;
        Width = 590;
        MinWidth = 420;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        foreach (var path in preparation.PendingDataRootChoices)
        {
            var option = new RadioButton
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap }
            };
            option.IsCheckedChanged += (_, _) =>
            {
                if (option.IsChecked != true) return;
                _selected = path;
                _status.IsVisible = false;
                _confirm.IsEnabled = true;
            };
            _options.Children.Add(option);
        }
        _confirm.Classes.Add("accent");
        _confirm.Click += async (_, _) => await ApplyAsync(confirm, restart);
        _exit.Click += (_, _) => Close();
        Closing += (_, e) => e.Cancel = _busy;
        Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 14,
            Children =
            {
                new TextBlock { Text = R.M_ChooseTitle, FontSize = 21, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = R.M_ChooseHint, TextWrapping = TextWrapping.Wrap },
                new ScrollViewer
                {
                    Content = _options, MaxHeight = 212,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                },
                new TextBlock
                {
                    Text = string.Format(R.M_CopyHint, preparation.DataRoot),
                    TextWrapping = TextWrapping.Wrap, Opacity = 0.8
                },
                new ScrollViewer
                {
                    Content = _status, MaxHeight = 100,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { _exit, _confirm }
                }
            }
        };
    }

    private async Task ApplyAsync(Action<string> confirm, Action restart)
    {
        if (_busy || _selected is not { } path) return;
        _busy = true;
        _options.IsEnabled = _confirm.IsEnabled = _exit.IsEnabled = false;
        _status.IsVisible = true;
        _status.Text = R.M_Saving;
        try
        {
            if (!_saved)
            {
                await Task.Run(() => confirm(path));
                _saved = true;
            }
            restart();
        }
        catch (InvalidOperationException) when (!_saved)
        {
            _status.Text = R.M_Changed;
            return;
        }
        catch (Exception error)
        {
            // Once the anchor is committed, a restart retry must never copy or back up the data again.
            _status.Text = string.Format(_saved ? R.M_RestartFailed : R.M_SaveFailed, error.Message);
            _options.IsEnabled = !_saved;
            _confirm.Content = _saved ? MigrationText.W_Restart : MigrationText.W_Retry;
            _confirm.IsEnabled = true;
            return;
        }
        finally
        {
            _busy = false;
            _exit.IsEnabled = true;
        }
        Close();
    }
}
