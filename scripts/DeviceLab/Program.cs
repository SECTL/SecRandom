using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Abstraction.Services;
using SecRandom.Mobile;
using SecRandom.Platforms;
using SecRandom.Platforms.Abstractions;
using SecRandom.Shared;
using SecRandom.Shared.DataRoot;
using SecRandom.Shared.Models.Profile;

namespace SecRandom.DeviceLab;

internal record Device(string Name, PlatformKind Kind, bool Tablet, int Width, int Height)
{
    public static Device Parse(string name) => name switch
    {
        "phone" => new("Android 手机", PlatformKind.Android, false, 360, 800),
        "iphone" => new("iPhone", PlatformKind.Ios, false, 390, 844),
        "tablet" => new("Android 平板", PlatformKind.Android, true, 1280, 800),
        "ipad" => new("iPad", PlatformKind.Ios, true, 820, 1180),
        _ => throw new ArgumentException("请选择 phone、iphone、tablet 或 ipad。")
    };
}

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var device = Device.Parse(args.ElementAtOrDefault(0) ?? "phone");
            string mode = args.ElementAtOrDefault(1) ?? "preview";
            if (mode is not ("preview" or "check" or "window-check") || args.Length > 3)
                throw new ArgumentException("用法: SecRandom.DeviceLab <device> [preview|check|window-check] [output]");
            var output = Directory.CreateDirectory(args.ElementAtOrDefault(2) ??
                Path.Combine("artifacts", "DeviceLab", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")));
            var lifetime = new PreviewLifetime(output.CreateSubdirectory($"session-{Guid.NewGuid():N}").FullName);
            PlatformStartupContext.Set(new MobilePlatformServiceRoot(device.Kind)
            {
                UsesDesktopMainView = device.Tablet,
                DeviceName = "DeviceLab",
                UriLauncher = _ => false,
                PathLauncher = _ => false,
                StartupErrorLogger = ex => Console.Error.WriteLine(ex)
            });
            var builder = AppBuilder.Configure(() => new App { MobilePreview = lifetime }).With(new FontManagerOptions
            {
                DefaultFamilyName = "avares://SecRandom/Assets/Fonts/MiSans/#MiSans"
            });
            if (mode == "check")
                builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
            else
                builder.UsePlatformDetect();
            builder.SetupWithoutStarting();
            return Run(device, lifetime, mode, output.FullName);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static int Run(Device device, PreviewLifetime lifetime, string mode, string output)
    {
        using var stop = new CancellationTokenSource();
        using var timeout = new Timer(_ =>
        {
            Console.Error.WriteLine("页面巡检超时，已停止当前设备进程。");
            Environment.Exit(2);
        }, null, mode == "preview" ? Timeout.Infinite : 90000, Timeout.Infinite);
        var window = new PreviewWindow(device, lifetime, output, mode == "check");
        int result = 1;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                if (mode == "preview")
                    await closed.Task;
                else
                    await new DeviceChecks(window, device, mode == "check").RunAsync();
                result = 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                try { window.Capture("failure"); }
                catch (Exception error) { Console.Error.WriteLine(error.Message); }
            }
            finally
            {
                await App.Current.StopMobileHostAsync();
                if (window.IsVisible) window.Close();
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return result;
    }
}

internal sealed class PreviewLifetime(string session) : IMobilePreviewLifetime
{
    public Border Screen { get; } = new() { ClipToBounds = true };
    public Control? MainView { get => Screen.Child; set => Screen.Child = value; }

    public void PrepareDataRoot()
    {
        string root = Path.Combine(session, "data");
        var prepared = Utils.PrepareDesktopDataRoot(new DesktopDataRootOptions
        {
            AppDirectory = session, PackageRoot = session, CommandLineDataRoot = root,
            StandardDataRoot = root, AnchorPath = Path.Combine(session, "data-root.json"), WriteAnchor = false
        });
        if (!prepared.IsWritable || Utils.DataRoot != root)
            throw new IOException($"无法初始化独立测试目录 {root}。{prepared.ErrorMessage}");
        Console.WriteLine($"测试目录 {root}");
    }

    public void PrepareSampleData()
    {
        var profiles = IAppHost.GetService<IProfileService>();
        profiles.LoadStudentProfile("示例班级");
        var list = profiles.CurrentStudentList ?? throw new InvalidOperationException("无法创建示例名单。");
        for (int i = 1; i <= 12; i++)
            list.Students.Add(new Student
            {
                Id = i.ToString("D2"), Name = $"同学 {i:D2}", Group = $"第{(i - 1) / 4 + 1}组", RecordId = Guid.NewGuid()
            });
        profiles.SaveProfile();
    }
}
