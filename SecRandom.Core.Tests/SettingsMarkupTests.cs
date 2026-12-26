namespace SecRandom.Core.Tests;

public class SettingsMarkupTests
{
    [Fact]
    public void SettingsSearchSupportsImmediateSelectionAndClearing()
    {
        string markup = File.ReadAllText(GetRepositoryPath("SecRandom/Views/SettingsView.axaml"));
        string source = File.ReadAllText(GetRepositoryPath("SecRandom/Views/SettingsView.axaml.cs"));

        Assert.Contains("SelectionChanged=\"SearchBox_OnSelectionChanged\"", markup, StringComparison.Ordinal);
        Assert.Contains("Click=\"SearchButton_OnClick\"", markup, StringComparison.Ordinal);
        Assert.Contains("Click=\"ClearSearchButton_OnClick\"", markup, StringComparison.Ordinal);
        Assert.Contains("IsVisible=\"{Binding ViewModel.HasSearchText}\"", markup, StringComparison.Ordinal);
        Assert.Contains("ExecuteSettingsSearch(settings);", source, StringComparison.Ordinal);

        int navigate = source.IndexOf("if (!await SelectNavigationItemByIdAsync(settings.PageId)) return;", StringComparison.Ordinal);
        int clear = source.IndexOf("ClearSearch();", navigate, StringComparison.Ordinal);
        int pageResultReturn = source.IndexOf("if (settings.IsPage) return;", navigate, StringComparison.Ordinal);
        Assert.InRange(clear, navigate + 1, pageResultReturn - 1);
    }

    [Theory]
    [InlineData("SecRandom/Views/SettingsPages/General/VerificationSettingsPage.axaml", "S_VerificationMode")]
    [InlineData("SecRandom/Views/SettingsPages/General/BackupSettingsPage.axaml", "S_Includes")]
    [InlineData("SecRandom/Views/SettingsPages/More/MoreSettingsPage.axaml", "S_Shortcut")]
    [InlineData("SecRandom/Views/SettingsPages/More/ShortcutSettingsPage.axaml", "S_Shortcut_Enable")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/DefaultDrawSettingsPage.axaml", "S_ListRules")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/DefaultDrawSettingsPage.axaml", "S_DrawDefaults")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/DefaultDrawSettingsPage.axaml", "S_DefaultClass")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/DefaultDrawSettingsPage.axaml", "S_RollCallHistoryGroup")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/DefaultDrawSettingsPage.axaml", "S_AnimationStyle")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/RollCallDrawSettingsPage.axaml", "S_ReminderText")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/LotteryDrawSettingsPage.axaml", "S_LotteryImage")]
    [InlineData("SecRandom/Views/SettingsPages/Notification/DefaultNotificationSettingsPage.axaml", "S_Default_DisplayDuration")]
    [InlineData("SecRandom/Views/SettingsPages/Personalized/FloatingWindowSettingsPage.axaml", "S_Interaction_DoNotStealFocus")]
    public void SearchableSettingsUseStableControlNames(string relativePath, string controlId)
    {
        string markup = File.ReadAllText(GetRepositoryPath(relativePath));

        Assert.Contains($"x:Name=\"{controlId}\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchUsesExplicitControlIdsForNestedAndSharedSettings()
    {
        string metadata = File.ReadAllText(GetRepositoryPath("SecRandom/Models/SettingsMetadata.cs"));
        string view = File.ReadAllText(GetRepositoryPath("SecRandom/Views/SettingsView.axaml.cs"));

        Assert.Contains("public string ControlId", metadata, StringComparison.Ordinal);
        Assert.Contains("public string CategoryControlId", metadata, StringComparison.Ordinal);
        Assert.Contains("FindSettingsControl(pageRoot, settings.ControlId)", view, StringComparison.Ordinal);
        Assert.Contains("GetVisualDescendants()", view, StringComparison.Ordinal);
    }

    [Fact]
    public void MoreRollCallQuantityLabelIsContentNotSearchMetadata()
    {
        string resource = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Langs/SettingsPages/More/Resources.resx"));
        string markup = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Views/SettingsPages/More/MoreSettingsPage.axaml"));

        Assert.Contains("C_RollCallQuantityLabel", resource, StringComparison.Ordinal);
        Assert.DoesNotContain("S_RollCallQuantityLabel", resource, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"C_RollCallQuantityLabel\"", markup, StringComparison.Ordinal);
        Assert.Contains("Resources.C_RollCallQuantityLabel", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void MoreSettingsCheckboxLabelsUseContentResourceKeys()
    {
        string resource = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Langs/SettingsPages/More/Resources.resx"));
        string markup = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Views/SettingsPages/More/MoreSettingsPage.axaml"));

        string[] checkboxKeys =
        [
            "RollCallResetButton", "RollCallQuantityControl", "RollCallStartButton", "RollCallListSelector",
            "RollCallRangeSelector", "RollCallGenderSelector", "RollCallRemainingButton", "RollCallQuantityLabel",
            "RollCallHistoryGroupSelector"
        ];

        Assert.DoesNotContain("x:Name=\"S_LotteryControls\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Name=\"S_LotteryPanelPosition\"", markup, StringComparison.Ordinal);

        foreach (string key in checkboxKeys)
        {
            Assert.Contains($"C_{key}", resource, StringComparison.Ordinal);
            Assert.DoesNotContain($"S_{key}", resource, StringComparison.Ordinal);
            Assert.Contains($"x:Name=\"C_{key}\"", markup, StringComparison.Ordinal);
            Assert.Contains($"Resources.C_{key}", markup, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SettingsSearchViewModelTracksWhetherThereIsTextToClear()
    {
        var viewModel = new SecRandom.ViewModels.SettingsViewModel();

        Assert.False(viewModel.HasSearchText);

        viewModel.SearchText = "privacy";
        Assert.True(viewModel.HasSearchText);

        viewModel.SearchText = string.Empty;
        Assert.False(viewModel.HasSearchText);
    }

    [Fact]
    public void NotificationOverrideSectionsUseSettingsExpanderItems()
    {
        var document = System.Xml.Linq.XDocument.Load(GetNotificationMarkupPath());
        var overrideSections = document.Descendants()
            .Where(element => element.Name.LocalName == "FASettingsExpander"
                              && element.Attribute("IsExpanded") is not null)
            .ToList();

        var section = Assert.Single(overrideSections);
        var x = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        Assert.Equal("S_Default_NotificationService", (string?)section.Attribute(x + "Name"));
        var items = section.Elements()
            .Where(element => element.Name.LocalName != "FASettingsExpander.Footer")
            .ToArray();
        Assert.All(items, item => Assert.Equal("FASettingsExpanderItem", item.Name.LocalName));
        Assert.Equal(new[]
        {
            "S_Default_NotificationServiceType", "S_Default_NotificationServiceFailureFallback",
            "S_Default_DisplayDuration", "S_Default_UseMainWindowWhenExceedThreshold", "S_Default_MainWindowDisplayThreshold"
        }, items.Select(item => (string?)item.Attribute(x + "Name")));
    }

    [Fact]
    public void NotificationChannelSettingsDoNotRepeatThePageTitle()
    {
        string markup = File.ReadAllText(GetNotificationMarkupPath());

        Assert.DoesNotContain("ChannelTitle", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationMonitorShowsUnspecifiedWhenNoValueIsSelected()
    {
        var monitor = GetNotificationMonitorPicker();
        Assert.Equal("{x:Static lsp:Resources.O_Monitor_Unspecified}", (string?)monitor.Attribute("PlaceholderText"));
    }

    [Fact]
    public void NotificationOverrideSectionsExpandOnlyWhenEnabled()
    {
        string markup = File.ReadAllText(GetNotificationMarkupPath());

        Assert.DoesNotContain("OverrideBasicSettings", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("OverrideNotificationWindowSettings", markup, StringComparison.Ordinal);
        Assert.Contains("IsExpanded=\"{Binding OverrideServiceSettings, Mode=OneWay}\"", markup, StringComparison.Ordinal);
        Assert.Contains("IsChecked=\"{Binding OverrideServiceSettings}\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultNotificationSectionsDoNotExposeCollapseControls()
    {
        var document = System.Xml.Linq.XDocument.Load(GetDefaultNotificationMarkupPath());
        var pageContainer = document.Descendants().Single(element =>
            element.Name.LocalName == "StackPanel"
            && ((string?)element.Attribute("Classes"))?.Contains("page-container", StringComparison.Ordinal) == true);
        var rows = pageContainer.Elements()
            .Where(element => element.Name.LocalName == "FASettingsExpander")
            .ToList();

        var x = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        Assert.Equal(new[]
        {
            "S_Common_Test", "S_Default_NotificationServiceType", "S_Default_NotificationServiceFailureFallback",
            "S_Default_DisplayDuration", "S_Default_UseMainWindowWhenExceedThreshold", "S_Default_MainWindowDisplayThreshold"
        }, rows.Select(row => (string?)row.Attribute(x + "Name")));
        Assert.All(rows, row =>
        {
            Assert.Null(row.Attribute("IsExpanded"));
            Assert.DoesNotContain(row.Elements(), child => child.Name.LocalName == "FASettingsExpanderItem");
        });
        Assert.DoesNotContain(
            document.Descendants(),
            element => element.Name.LocalName == "NotificationChannelSettingsContent");
        Assert.DoesNotContain("BasicSettingsTitle", File.ReadAllText(GetDefaultNotificationMarkupPath()), StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationChannelBasicSettingsAreDirectRows()
    {
        string markup = File.ReadAllText(GetNotificationMarkupPath());

        Assert.Contains("Header=\"{Binding EnabledTitle}\"", markup, StringComparison.Ordinal);
        Assert.Contains("Header=\"{Binding AnimationTitle}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("AutoCloseTime", markup, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding OverridableSettingsTitle}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("FASettingsExpanderItem Content=\"{Binding EnabledTitle}\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void QuickDrawSettingsUseNotificationDisplayDurationOnly()
    {
        string markup = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Views/SettingsPages/Picking/QuickDrawSettingsPage.axaml"));
        string settings = File.ReadAllText(GetRepositoryPath(
            "SecRandom.Core/Models/SubConfigs/Picking/QuickDrawSettingsConfig.cs"));

        Assert.DoesNotContain("S_AutoCloseTime", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("AutoCloseTime", settings, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SecRandom/Views/SettingsPages/Notification/DefaultNotificationSettingsPage.axaml")]
    [InlineData("SecRandom/Views/SettingsPages/Notification/NotificationChannelSettingsContent.axaml")]
    public void NotificationChannelsDoNotEditGlobalWindowSettings(string relativePath)
    {
        string markup = File.ReadAllText(GetRepositoryPath(relativePath));
        foreach (var property in new[] { "WindowPosition", "MonitorOptions", "SelectedMonitor", "EnabledMonitor",
                     "HorizontalOffset", "VerticalOffset", "Transparency", "BackgroundStyle", "CountdownStyle" })
            Assert.DoesNotContain(property, markup, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationTransparencyUsesANumericSlider()
    {
        var row = GetNotificationWindowRow("S_FloatingWindow_Transparency");
        var slider = Assert.Single(row.Descendants(), element => element.Name.LocalName == "Slider");
        Assert.Equal("20", (string?)slider.Attribute("Minimum"));
        Assert.Equal("100", (string?)slider.Attribute("Maximum"));
        Assert.Equal("1", (string?)slider.Attribute("TickFrequency"));
        Assert.Equal("True", (string?)slider.Attribute("IsSnapToTickEnabled"));
        Assert.Equal("{Binding Settings.Transparency, Mode=TwoWay}", (string?)slider.Attribute("Value"));
        Assert.Contains(row.Descendants(), element => element.Name.LocalName == "TextBlock"
            && (string?)element.Attribute("Text") == "{Binding Settings.Transparency}");
        Assert.DoesNotContain(row.Descendants(), element => element.Name.LocalName == "NumericUpDown");
    }

    [Fact]
    public void NotificationWindowGeometryEditsOnlyTheDefaultChannel()
    {
        string source = File.ReadAllText(GetNotificationWindowMarkupPath() + ".cs");
        Assert.Contains("Settings = ConfigHandler.Data.NotificationSettings.Default;", source, StringComparison.Ordinal);
        var position = GetNotificationWindowRow("S_FloatingWindow_WindowPosition");
        var picker = Assert.Single(position.Descendants(), element => element.Name.LocalName == "AnchorGridDropDown");
        Assert.Equal("{Binding Settings.WindowPosition, Mode=TwoWay}", (string?)picker.Attribute("SelectedValue"));
        var offset = GetNotificationWindowRow("S_FloatingWindow_Offset");
        Assert.Equal(new[] { "{Binding Settings.HorizontalOffset, Mode=TwoWay}", "{Binding Settings.VerticalOffset, Mode=TwoWay}" },
            offset.Descendants().Where(element => element.Name.LocalName == "NumericUpDown")
                .Select(element => (string?)element.Attribute("Value")));
    }

    [Fact]
    public void NotificationMonitorRefreshDoesNotClearTheCurrentSelection()
    {
        var monitor = GetNotificationMonitorPicker();
        string source = File.ReadAllText(GetNotificationWindowMarkupPath() + ".cs");
        Assert.Equal("{Binding MonitorOptions}", (string?)monitor.Attribute("ItemsSource"));
        Assert.Equal("{Binding SelectedMonitor, Mode=TwoWay}", (string?)monitor.Attribute("SelectedItem"));
        Assert.Null(monitor.Attribute("SelectedValue"));
        Assert.Null(monitor.Attribute("SelectionChanged"));
        Assert.DoesNotContain("MonitorOptions.Clear()", source, StringComparison.Ordinal);
        Assert.DoesNotContain("MonitorOptions.Remove", source, StringComparison.Ordinal);
        Assert.Contains("MonitorOptions.Add(new MonitorOption(Settings.EnabledMonitor, Settings.EnabledMonitor))", source, StringComparison.Ordinal);
        Assert.Contains("if (value is null || value.Value == Settings.EnabledMonitor)", source, StringComparison.Ordinal);
        Assert.Contains("MonitorOptions.Add(new MonitorOption(selectedMonitor, selectedMonitor))", source, StringComparison.Ordinal);
        Assert.Contains("WindowsMonitorNameProvider.GetNames()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationMainWindowFallbackStopsFurtherDelivery()
    {
        string source = GetAutomaticNotificationQueueSource();
        int fallbackStart = source.IndexOf("if (useMainWindow)", StringComparison.Ordinal);
        int backendDeliveryStart = source.IndexOf("if (serviceSettings.UsesBuiltInNotificationService || fullscreenFallbackToBuiltIn)", StringComparison.Ordinal);
        Assert.True(fallbackStart >= 0 && backendDeliveryStart > fallbackStart);
        Assert.Matches(@"Dispatcher\.UIThread\.Post\(App\.ShowMainWindow\);\s*return;", source[fallbackStart..backendDeliveryStart]);
    }

    [Fact]
    public void NotificationDeliveryChecksTheChannelEnabledSwitchBeforeShowingBuiltInWindow()
    {
        string source = GetAutomaticNotificationQueueSource();
        int enabledCheck = source.IndexOf("if (!basicSettings.Enabled)", StringComparison.Ordinal);
        int builtInDelivery = source.IndexOf("ShowBuiltIn(", StringComparison.Ordinal);
        int externalDelivery = source.IndexOf("SendToClassIslandAsync(", StringComparison.Ordinal);

        Assert.True(enabledCheck >= 0 && builtInDelivery > enabledCheck);
        Assert.True(externalDelivery > enabledCheck);
        Assert.Matches(@"if \(!basicSettings\.Enabled\)\s*return;", source[enabledCheck..builtInDelivery]);
    }

    [Theory]
    [InlineData("SecRandom/Views/SettingsPages/Notification/DefaultNotificationSettingsPage.axaml")]
    [InlineData("SecRandom/Views/SettingsPages/Notification/NotificationChannelSettingsContent.axaml")]
    public void NotificationSettingsUseBackendNeutralFailureFallback(string relativePath)
    {
        string markup = File.ReadAllText(GetRepositoryPath(relativePath));

        Assert.Contains("UseBuiltInOnServiceFailure", markup, StringComparison.Ordinal);
        Assert.Contains("UsesExternalNotificationServiceOnly", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("UseBuiltInOnClassIslandFailure", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("ClassIslandFailureFallback", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void QuickDrawWindowPresentationFollowsTheBuiltInNotificationService()
    {
        string appSource = File.ReadAllText(GetRepositoryPath("SecRandom/App.axaml.cs"));
        string viewModelSource = File.ReadAllText(GetRepositoryPath(
            "SecRandom/ViewModels/MainPages/QuickDrawPageViewModel.cs"));

        Assert.Contains("UsesBuiltInNotificationService(NotificationSettingsType.QuickDraw)", appSource, StringComparison.Ordinal);
        Assert.Contains("StartAuthorizedTriggeredDrawAsync(count)", appSource, StringComparison.Ordinal);
        Assert.Contains("BeginBuiltInNotificationPresentationAsync(", viewModelSource, StringComparison.Ordinal);
        Assert.Contains("skipPreview = !showBuiltInNotificationAnimation;", viewModelSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "SecRandom/Views/SettingsPages/Picking/RollCallDrawSettingsPage.axaml",
        "OverrideDisplaySettings,OverrideAnimationSettings,OverrideColorSettings,OverrideStudentImageSettings,OverrideMusicSettings,OverrideVoiceAnnouncementSettings,OverrideReminderSettings")]
    [InlineData(
        "SecRandom/Views/SettingsPages/Picking/QuickDrawSettingsPage.axaml",
        "OverrideDisplaySettings,OverrideAnimationSettings,OverrideColorSettings,OverrideStudentImageSettings,OverrideMusicSettings,OverrideVoiceAnnouncementSettings")]
    [InlineData(
        "SecRandom/Views/SettingsPages/Picking/LotteryDrawSettingsPage.axaml",
        "OverrideDisplaySettings,OverrideAnimationSettings,OverrideColorSettings,OverrideStudentImageSettings,OverrideMusicSettings,OverrideVoiceAnnouncementSettings,OverrideReminderSettings")]
    public void DrawOverrideSectionsUseSettingsExpanderItems(string relativePath, string overrideNames)
    {
        var document = System.Xml.Linq.XDocument.Load(GetRepositoryPath(relativePath));

        foreach (string overrideName in overrideNames.Split(','))
        {
            string expandedBinding = $"{{Binding Settings.{overrideName}, Mode=OneWay}}";
            var section = document.Descendants().SingleOrDefault(element =>
                element.Name.LocalName is "FASettingsExpander" or "DrawMusicSettingsExpander"
                && (string?)element.Attribute("IsExpanded") == expandedBinding);
            Assert.True(section is not null, $"{relativePath} is missing the {overrideName} override expander.");

            // 自定义 DrawMusicSettingsExpander 的行定义在其自身的 axaml 中，单独校验。
            if (section!.Name.LocalName == "DrawMusicSettingsExpander")
            {
                var controlDocument = System.Xml.Linq.XDocument.Load(GetRepositoryPath(
                    "SecRandom/Views/SettingsPages/Picking/DrawMusicSettingsExpander.axaml"));
                var controlRows = controlDocument.Root!.Elements()
                    .Where(element => !element.Name.LocalName.EndsWith(".Footer", StringComparison.Ordinal))
                    .ToList();
                Assert.NotEmpty(controlRows);
                Assert.All(controlRows, row => Assert.Equal("FASettingsExpanderItem", row.Name.LocalName));
                continue;
            }

            var rows = section.Elements()
                .Where(element => element.Name.LocalName != "FASettingsExpander.Footer")
                .ToList();
            Assert.NotEmpty(rows);
            Assert.All(rows, row => Assert.Equal("FASettingsExpanderItem", row.Name.LocalName));
        }
    }

    [Theory]
    [InlineData("SecRandom/Views/SettingsPages/Picking/RollCallDrawSettingsPage.axaml")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/QuickDrawSettingsPage.axaml")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/LotteryDrawSettingsPage.axaml")]
    public void DrawSettingsUseOneOverridableSettingsHeading(string relativePath)
    {
        string markup = File.ReadAllText(GetRepositoryPath(relativePath));

        Assert.Contains("Text=\"{x:Static lp:Resources.Section_Overridable}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{x:Static lp:Resources.Section_Display}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{x:Static lp:Resources.Section_Animation}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{x:Static lp:Resources.Section_Color}\"", markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SecRandom/Views/SettingsPages/Picking/QuickDrawSettingsPage.axaml.cs")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/LotteryDrawSettingsPage.axaml.cs")]
    public void DrawSettingsPagesSubscribeBeforeNormalizing(string relativePath)
    {
        string source = File.ReadAllText(GetRepositoryPath(relativePath));
        int constructorStart = source.IndexOf("InitializeComponent();", StringComparison.Ordinal);
        int subscribe = source.IndexOf("SubscribeSettings();", constructorStart, StringComparison.Ordinal);
        int normalize = source.IndexOf("NormalizeDrawSettings();", constructorStart, StringComparison.Ordinal);

        Assert.True(subscribe >= 0, $"{relativePath} must subscribe to settings in its constructor.");
        Assert.True(normalize >= 0, $"{relativePath} must normalize settings in its constructor.");
        Assert.True(subscribe < normalize, $"{relativePath} must subscribe before normalization so repairs are saved.");
    }

    [Theory]
    [InlineData("SecRandom/Views/SettingsPages/Picking/QuickDrawSettingsPage.axaml.cs")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/LotteryDrawSettingsPage.axaml.cs")]
    public void DrawSettingsPagesDoNotNormalizeInReadOnlyPreview(string relativePath)
    {
        string settingsViewSource = File.ReadAllText(GetRepositoryPath("SecRandom/Views/SettingsView.axaml.cs"));
        string source = File.ReadAllText(GetRepositoryPath(relativePath));
        int normalize = source.IndexOf("private void NormalizeDrawSettings()", StringComparison.Ordinal);

        Assert.Contains("public bool IsPreviewMode => _isPreviewMode;", settingsViewSource, StringComparison.Ordinal);
        Assert.True(normalize >= 0, $"{relativePath} must define NormalizeDrawSettings().");
        Assert.Contains(
            "SettingsView.Current?.IsPreviewMode == true",
            source[normalize..],
            StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsPreviewCannotRestartTheApplication()
    {
        string source = File.ReadAllText(GetRepositoryPath("SecRandom/Views/SettingsView.axaml.cs"));
        int methodStart = source.IndexOf("private async Task ShowRestartDialog()", StringComparison.Ordinal);
        int methodEnd = source.IndexOf("private void ButtonRestartApp_OnClick", methodStart, StringComparison.Ordinal);

        Assert.True(methodStart >= 0 && methodEnd > methodStart);
        string method = source[methodStart..methodEnd];
        Assert.Contains("_isPreviewMode", method, StringComparison.Ordinal);
        Assert.Contains("SecurityOperation.RestartApplication", method, StringComparison.Ordinal);
        Assert.Contains("AuthorizeAsync", method, StringComparison.Ordinal);
    }

    [Fact]
    public void SecuritySettingsUseVerifiedEnablementAndSeparatePasswordCommands()
    {
        string markup = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Views/SettingsPages/General/SecuritySettingsPage.axaml"));
        string source = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Views/SettingsPages/General/SecuritySettingsPage.axaml.cs"));

        Assert.DoesNotContain("IsChecked=\"{Binding Settings.SecurityEnabled}\"", markup, StringComparison.Ordinal);
        Assert.Contains("IsCheckedChanged=\"SecurityEnabled_OnIsCheckedChanged\"", markup, StringComparison.Ordinal);
        Assert.Contains("Click=\"SetPassword_OnClick\"", markup, StringComparison.Ordinal);
        Assert.Contains("Click=\"ChangePassword_OnClick\"", markup, StringComparison.Ordinal);
        Assert.Contains("Click=\"RemovePassword_OnClick\"", markup, StringComparison.Ordinal);
        Assert.Contains("UpdateSecuritySettingsAsync", source, StringComparison.Ordinal);
        Assert.Contains("BeginTotpSetupAsync(xamlRoot", source, StringComparison.Ordinal);
        Assert.Contains("Click=\"RemoveTotp_OnClick\"", markup, StringComparison.Ordinal);
        Assert.Contains("IsVisible=\"{Binding HasTotp}\"", markup, StringComparison.Ordinal);
        Assert.Contains("RemoveTotpAsync(xamlRoot", source, StringComparison.Ordinal);
        Assert.Contains("GetUsbDevicesAsync", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SecuritySettingsRouteFactorAndProtectionChangesThroughVerifiedHandlers()
    {
        string markup = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Views/SettingsPages/General/SecuritySettingsPage.axaml"));
        string source = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Views/SettingsPages/General/SecuritySettingsPage.axaml.cs"));

        Assert.Contains("SelectedFactorOptionsOnCollectionChanged", source, StringComparison.Ordinal);
        Assert.Contains("UpdateSecuritySettingsAsync", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IsChecked=\"{Binding Settings.RequireAllSelectedFactors}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("IsChecked=\"{Binding Settings.AllowSettingsPreview}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "IsChecked=\"{Binding Settings.ProtectOpenSettings}\"",
            markup,
            StringComparison.Ordinal);
        Assert.Contains("Mode=OneWay", markup, StringComparison.Ordinal);
        Assert.Contains("SecurityOption_OnIsCheckedChanged", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void UsbBindingDialogUsesTabsAndSingleSelectionDeviceRows()
    {
        string source = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Services/Security/SecuritySetupWindows.cs"));
        string pageSource = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Views/SettingsPages/General/SecuritySettingsPage.axaml.cs"));

        Assert.Contains("TabControl", source, StringComparison.Ordinal);
        Assert.Contains("TabItem", source, StringComparison.Ordinal);
        Assert.Contains("SelectionMode.Single", source, StringComparison.Ordinal);
        Assert.Contains("UsbBindingDialogContentWidth = 480", source, StringComparison.Ordinal);
        Assert.Contains("UsbBindingDialogContentHeight = 340", source, StringComparison.Ordinal);
        Assert.Contains("ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto)", source, StringComparison.Ordinal);
        Assert.Contains("device.DriveLetter", source, StringComparison.Ordinal);
        Assert.Contains("device.DisplayName", source, StringComparison.Ordinal);
        Assert.Contains("device.DeviceId", source, StringComparison.Ordinal);
        Assert.Contains("device.HardwareName", source, StringComparison.Ordinal);
        Assert.Contains("device.BindingId is null", source, StringComparison.Ordinal);
        Assert.Contains("device.BindingId is not null", source, StringComparison.Ordinal);
        Assert.Contains("SR.C_UsbDisconnected", source, StringComparison.Ordinal);
        Assert.Contains("new UsbBindingResult(device.DeviceId, null)", source, StringComparison.Ordinal);
        Assert.Contains("action.Text = isBinding ? SR.C_Bind : SR.C_Unbind", source, StringComparison.Ordinal);
        Assert.Contains("action.DialogResult = isBinding ? \"bind\" : \"unbind\"", source, StringComparison.Ordinal);
        Assert.Contains("dialog.Buttons.Add(action)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("dialog.Buttons.Clear()", source, StringComparison.Ordinal);
        Assert.DoesNotContain("device.RootPath", source, StringComparison.Ordinal);
        Assert.Contains("result.DeviceId", pageSource, StringComparison.Ordinal);
        Assert.DoesNotContain("result.RootPath", pageSource, StringComparison.Ordinal);
    }

    [Fact]
    public void UsbBindingDialogFormatsOpaqueVolumeIdsForDisplay()
    {
        var displayId = SecRandom.Services.Security.SecuritySetupDialogs.FormatUsbDeviceId(
            @"volume-guid:\\?\Volume{a4194489-0000-0000-0000-100000000000}\");

        Assert.Equal("a4194489...0000", displayId);
    }

    private static string GetNotificationMarkupPath()
    {
        return GetRepositoryPath(
            "SecRandom/Views/SettingsPages/Notification/NotificationChannelSettingsContent.axaml");
    }

    private static string GetNotificationWindowMarkupPath() => GetRepositoryPath(
        "SecRandom/Views/SettingsPages/Notification/NotificationFloatingWindowSettingsPage.axaml");

    private static System.Xml.Linq.XElement GetNotificationWindowRow(string id)
    {
        var document = System.Xml.Linq.XDocument.Load(GetNotificationWindowMarkupPath());
        var x = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        return Assert.Single(document.Descendants(), element => element.Name.LocalName == "FASettingsExpander"
            && (string?)element.Attribute(x + "Name") == id);
    }

    private static System.Xml.Linq.XElement GetNotificationMonitorPicker() =>
        Assert.Single(GetNotificationWindowRow("S_FloatingWindow_EnabledMonitor").Descendants(),
            element => element.Name.LocalName == "ComboBox");

    private static string GetAutomaticNotificationQueueSource()
    {
        // Manual tests and operator messages intentionally bypass the automatic delivery switch.
        string source = File.ReadAllText(GetRepositoryPath("SecRandom/Services/Notification/NotificationService.cs"));
        int start = source.IndexOf("private void Queue(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = source.IndexOf("private void ShowBuiltIn(", start, StringComparison.Ordinal);
        Assert.True(end > start);
        return source[start..end];
    }

    /// <summary>
    /// A settings page whose code-behind forgets InitializeComponent() compiles and constructs fine,
    /// but its visual tree stays empty – the page simply renders as blank, which is easy to miss.
    /// </summary>
    [Theory]
    [InlineData("NotificationFloatingWindowSettingsPage")]
    [InlineData("FullscreenNotificationSettingsPage")]
    [InlineData("TextLibrarySettingsPage")]
    public void SettingsPageCodeBehindLoadsItsMarkup(string pageName)
    {
        string source = File.ReadAllText(GetRepositoryPath(
            $"SecRandom/Views/SettingsPages/Notification/{pageName}.axaml.cs"));

        Assert.Contains("InitializeComponent();", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SecRandom/Views/SettingsPages/Picking/RollCallDrawSettingsPage.axaml")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/QuickDrawSettingsPage.axaml")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/LotteryDrawSettingsPage.axaml")]
    [InlineData("SecRandom/Views/SettingsPages/Picking/DefaultDrawSettingsPage.axaml")]
    public void DrawPreferencesDoNotEditRosterRules(string relativePath)
    {
        string markup = File.ReadAllText(GetRepositoryPath(relativePath));
        string source = File.ReadAllText(GetRepositoryPath(relativePath + ".cs"));
        foreach (var rule in new[] { "S_DrawMode", "S_HalfRepeat", "S_DrawType", "S_LotteryAlgorithm", "S_FairDrawMode", "S_ClearRecord" })
            Assert.DoesNotContain($"x:Name=\"{rule}\"", markup, StringComparison.Ordinal);

        // A visit to a presentation page must not silently replace legacy rules before their migration.
        Assert.DoesNotContain("Settings.DrawMode =", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Settings.HalfRepeat =", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Settings.AlgorithmId =", source, StringComparison.Ordinal);
        Assert.Contains("SubscribeSettings();", source, StringComparison.Ordinal);
    }

    [Fact]
    public void RosterEditorKeepsThreeRepeatPoliciesSeparateFromTheDrawAlgorithm()
    {
        const string path = "SecRandom/Views/SettingsPages/ListManagement/RosterRuleEditor.axaml";
        var document = System.Xml.Linq.XDocument.Load(GetRepositoryPath(path));
        var x = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var pickers = document.Descendants().Where(element => element.Name.LocalName == "ComboBox")
            .ToDictionary(element => (string)element.Attribute(x + "Name")!);
        var methods = document.Descendants().Single(element => element.Name.LocalName == "ListBox" &&
            (string?)element.Attribute(x + "Name") == "AlgorithmPicker");
        Assert.Equal("2", (string?)methods.Descendants().Single(element => element.Name.LocalName == "UniformGrid").Attribute("Columns"));
        Assert.Contains("ResetPicker", pickers.Keys);
        Assert.Equal(2, pickers["FairPicker"].Elements().Count());
        var repeats = pickers["RepeatPicker"].Elements().ToArray();
        Assert.Equal(3, repeats.Length);
        Assert.DoesNotContain(repeats, row => row.ToString().Contains("O_Orchestrated", StringComparison.Ordinal));
        string source = File.ReadAllText(GetRepositoryPath(path + ".cs"));
        Assert.Contains("DrawModeCatalog.OrchestratedOptionId", source, StringComparison.Ordinal);
        Assert.Contains("DrawMode.HalfRepeat", source, StringComparison.Ordinal);
    }

    [Fact]
    public void DrawDefaultsAreInlineAndSearchableWithoutLegacyPreferencePages()
    {
        const string folder = "SecRandom/Views/SettingsPages/Picking/";
        string source = File.ReadAllText(GetRepositoryPath(folder + "DefaultDrawSettingsPage.axaml.cs"));
        string markup = File.ReadAllText(GetRepositoryPath(folder + "DefaultDrawSettingsPage.axaml"));
        string search = File.ReadAllText(GetRepositoryPath("SecRandom/Services/Settings/SettingsSearchService.cs"));
        Assert.Contains("settings.listManagement.rollCallList", source, StringComparison.Ordinal);
        Assert.DoesNotContain("settings.picking.rollCall", source, StringComparison.Ordinal);
        Assert.DoesNotContain("settings.picking.lottery", source, StringComparison.Ordinal);
        Assert.DoesNotContain("S_DrawOverrides", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Picking.RollCallDrawSettingsPage", search, StringComparison.Ordinal);
        Assert.DoesNotContain("Picking.LotteryDrawSettingsPage", search, StringComparison.Ordinal);
        foreach (var id in new[] { "S_DrawDefaults", "S_DefaultClass", "S_RollCallHistoryGroup", "S_ListRules_Method",
                     "S_ListRules_Fair", "S_ListRules_Repeat", "S_ListRules_Limit", "S_ListRules_Reset" })
        {
            Assert.Contains($"x:Name=\"{id}\"", markup, StringComparison.Ordinal);
            Assert.Contains($"Resources.{id}}}", markup, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OrchestrationSwitchChangesOnlyTheSourceRosterAlgorithm()
    {
        string source = File.ReadAllText(GetRepositoryPath(
            "SecRandom/Views/SettingsPages/Picking/OrchestrationSettingsPage.axaml.cs"));
        Assert.Contains("\"settings.listManagement\"", source, StringComparison.Ordinal);
        Assert.Contains("with { AlgorithmId = DrawModeCatalog.OrchestratedOptionId }", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DrawModeSelection.SelectOrchestrated", source, StringComparison.Ordinal);
    }

    [Fact]
    public void DrawResultsAlwaysUseCardsExceptForImageOnlyContent()
    {
        foreach (var page in new[] { "Default", "Quick", "RollCall", "Lottery" })
        {
            var markup = File.ReadAllText(GetRepositoryPath(
                $"SecRandom/Views/SettingsPages/Picking/{page}DrawSettingsPage.axaml"));
            Assert.DoesNotContain("DisplayStyle", markup, StringComparison.Ordinal);
        }
        foreach (var page in new[] { "QuickDrawPage", "RollCallResultPresenter", "LotteryResultPresenter" })
        {
            var markup = File.ReadAllText(GetRepositoryPath($"SecRandom/Views/MainPages/{page}.axaml"));
            Assert.DoesNotContain("IsPlain", markup, StringComparison.Ordinal);
            Assert.DoesNotContain("IsCardStyle", markup, StringComparison.Ordinal);
            Assert.Contains(page == "QuickDrawPage" ? "!IsImageOnly" : "IsSingleCard", markup, StringComparison.Ordinal);
        }
    }

    private static string GetDefaultNotificationMarkupPath()
    {
        return GetRepositoryPath(
            "SecRandom/Views/SettingsPages/Notification/DefaultNotificationSettingsPage.axaml");
    }

    private static string GetRepositoryPath(string relativePath) => Path.Combine(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../..")),
        relativePath);
}
