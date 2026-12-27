using Avalonia.Controls;

namespace SecRandom.Mobile;

/// <summary>Desktop test head only. Real mobile heads always use the OS sandbox and hosted services.</summary>
internal interface IMobilePreviewLifetime
{
    Control? MainView { set; }
    void PrepareDataRoot();
    void PrepareSampleData();
}
