using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using SecRandom.Views.Mobile;

namespace SecRandom.DeviceLab;

internal sealed class PreviewWindow : Window
{
    private readonly bool _headless;
    private readonly string _output;
    private readonly Device _device;
    private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.8 };
    public Border ScreenArea { get; }
    internal ComboBox? SizePicker { get; }
    public MobileViewHost Host => (MobileViewHost)ScreenArea.Child!;

    public PreviewWindow(Device device, PreviewLifetime lifetime, string output, bool headless)
    {
        _device = device;
        _output = output;
        _headless = headless;
        ScreenArea = lifetime.Screen;
        ScreenArea.Bind(BackgroundProperty, this.GetResourceObservable("SolidBackgroundFillColorBaseBrush"));
        SetSize(device.Width, device.Height);
        if (headless)
        {
            Content = ScreenArea;
            return;
        }

        Width = device.Tablet ? 1080 : 600;
        Height = 880;
        MinWidth = 400;
        MinHeight = 360;
        if (Screens.Primary is { } screen)
        {
            Width = Math.Min(Width, screen.WorkingArea.Width / screen.Scaling - 32);
            Height = Math.Min(Height, screen.WorkingArea.Height / screen.Scaling - 72);
        }
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var sizes = SizePicker = new ComboBox
        {
            ItemsSource = device.Tablet ? new[] { "768 × 1024", "820 × 1180", "1280 × 800" }
                : new[] { "320 × 568", "360 × 800", "390 × 844", "430 × 932" },
            SelectedItem = $"{device.Width} × {device.Height}"
        };
        sizes.SelectionChanged += (_, _) =>
        {
            if (sizes.SelectedItem is not string size) return;
            var parts = size.Split('×');
            SetSize(int.Parse(parts[0]), int.Parse(parts[1]));
        };
        var rotate = new Button { Content = "旋转" };
        rotate.Click += (_, _) => Rotate();
        var theme = new Button { Content = "明暗切换" };
        theme.Click += (_, _) => SwitchTheme();
        var back = new Button { Content = "返回" };
        back.Click += async (_, _) => await Host.RequestBackAsync();
        var capture = new Button { Content = "截图" };
        capture.Click += (_, _) =>
        {
            try { Capture($"preview-{DateTime.Now:HHmmss-fff}"); }
            catch (Exception ex) { _status.Text = ex.Message; }
        };
        var bar = new WrapPanel
        {
            Margin = new Thickness(12, 10), HorizontalAlignment = HorizontalAlignment.Center,
            Children = { sizes, rotate, theme, back, capture }
        };
        foreach (var item in bar.Children) item.Margin = new Thickness(3);
        var frame = new Border
        {
            Padding = new Thickness(12), Background = Brush.Parse("#202734"),
            Child = new Viewbox { Stretch = Stretch.Uniform, Child = ScreenArea }
        };
        _status.Margin = new Thickness(16, 8);
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(_status, output);
        Grid.SetRow(frame, 1);
        Grid.SetRow(_status, 2);
        Content = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = { bar, frame, _status } };
    }

    public void Rotate() => SetSize((int)ScreenArea.Height, (int)ScreenArea.Width);

    public void SwitchTheme() => App.Current.RequestedThemeVariant =
        ScreenArea.ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;

    private void SetSize(int width, int height)
    {
        Title = $"SecRandom · {_device.Name} · {width} × {height}";
        _status.Text = $"{width} × {height}   ·   独立示例数据   ·   不支持相机和浏览器登录";
        ScreenArea.Width = width;
        ScreenArea.Height = height;
        if (_headless) (Width, Height) = (width, height);
    }

    public void Capture(string name)
    {
        string path = Path.Combine(_output, name + ".png");
        var pixels = new PixelSize((int)ScreenArea.Width, (int)ScreenArea.Height);
        using var bitmap = new RenderTargetBitmap(pixels, new Vector(96, 96));
        bitmap.Render(ScreenArea);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
        _status.Text = $"已保存 {path}";
        Console.WriteLine($"截图 {name}.png  {pixels.Width} × {pixels.Height}");
    }
}
