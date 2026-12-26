using System.Collections;
using System.Reflection;
using FluentAvalonia.UI.Windowing;
using SecRandom.Shared;
using Xunit.v3;

// Headless fixtures share App, the registry and the process-wide data root.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: SecRandom.Mobile.Tests.HeadlessTestIsolation]

namespace SecRandom.Mobile.Tests;

internal sealed class HeadlessTestIsolationAttribute : BeforeAfterTestAttribute
{
    private static readonly Action Reset = typeof(Utils)
        .GetMethod("ResetDataRootForTests", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Action>();

    public override void Before(MethodInfo methodUnderTest, IXunitTest test) => Reset();

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        Reset();
        if (!OperatingSystem.IsWindows()) return;

        // Headless reuses a single simulated HWND and never sends WM_DESTROY. FluentAvalonia
        // normally removes its registration on that message, even after a window has closed.
        var manager = typeof(FAAppWindow).Assembly.GetType("FluentAvalonia.UI.Windowing.Win32WindowManager");
        var field = manager?.GetField("_appWindowRegistry", BindingFlags.NonPublic | BindingFlags.Static);
        if (field?.GetValue(null) is IDictionary registry) registry.Clear();
    }
}
