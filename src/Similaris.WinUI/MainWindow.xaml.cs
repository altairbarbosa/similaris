using System.Diagnostics;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Similaris.WinUI.Models;
using Similaris.WinUI.Infrastructure.AI;
using Similaris.WinUI.Infrastructure.Python;
using Windows.Graphics;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Similaris.WinUI;

public sealed partial class MainWindow : Window
{
    private const string SupportUrl =
        "https://www.paypal.com/donate/?business=QUPBFLPKAXG3E&no_recurring=0&item_name=Seu+apoio+ajuda+a+manter+o+projeto+atualizado%2C+corrigir+problemas+e+desenvolver+novos+recursos.&currency_code=BRL";

    private readonly PythonCoreRunner coreRunner = new();
    private AppWindow? appWindow;
    private CancellationTokenSource? runCancellation;
    private CoreOperation currentOperation = CoreOperation.Compare;
    private string currentLanguage = "en-US";
    private readonly List<string> selectedSourceFiles = [];
    private TextBlock? liveLogText;
    private ScrollViewer? liveLogScrollViewer;
    private double estimatedProgress;
    private bool initialized;

    public MainWindow()
    {
        InitializeComponent();
        RootGrid.ActualThemeChanged += (_, _) => ApplyTitleBarTheme();
        RootGrid.SizeChanged += (_, _) => ApplyResponsiveLayout();
        RootGrid.Loaded += (_, _) =>
        {
            ApplyTitleBarTheme();
            DispatcherQueue.TryEnqueue(ApplyResponsiveLayout);
        };
        SetInitialWindowSize();
        AppVersionText.Text = GetAppVersionLabel();
        currentLanguage = DetectLanguage();
        SelectComboByTag(LanguageCombo, currentLanguage);
        SelectComboByTag(ThemeCombo, "system");
        ApplyLanguage();
        Closed += (_, _) =>
        {
            CloseAiSettings();
            CloseEditor();
        };
        LoadLicenses();
        UpdatePage(CoreOperation.Compare);
        UpdateConversionOptionsState();
        initialized = true;
    }

    private void SetInitialWindowSize()
    {
        var windowId = Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(this));
        appWindow = AppWindow.GetFromWindowId(windowId);
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "similaris-icon.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }

        var workArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary).WorkArea;
        var width = ScaleToWorkArea(workArea.Width, 0.68, 860, 1220, 0.94);
        var height = ScaleToWorkArea(workArea.Height, 0.88, 720, 940, 0.92);
        appWindow.Resize(new SizeInt32(width, height));
        appWindow.Move(new PointInt32(
            workArea.X + Math.Max(0, (workArea.Width - width) / 2),
            workArea.Y + Math.Max(0, (workArea.Height - height) / 2)));
        ApplyTitleBarTheme();
    }

    private async void ChooseSourceButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsFileSourceMode())
        {
            var files = await PickFilesAsync();
            if (files.Count == 0)
            {
                return;
            }

            selectedSourceFiles.Clear();
            selectedSourceFiles.AddRange(files);
            SourcePathBox.Text = files.Count == 1
                ? files[0]
                : string.Format(T("source_files_selected"), files.Count);
            ShowStatus(T("status_ready"), T("source_files_selected_status"), InfoBarSeverity.Success);
            return;
        }

        var folder = await PickFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            selectedSourceFiles.Clear();
            SourcePathBox.Text = folder;
            ShowStatus(T("status_ready"), T("source_selected"), InfoBarSeverity.Success);
        }
    }

    private void SourceModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!initialized)
        {
            return;
        }

        selectedSourceFiles.Clear();
        SourcePathBox.Text = string.Empty;
        SourcePathBox.PlaceholderText = IsFileSourceMode() ? T("source_files_placeholder") : T("source_placeholder");
        SourceDescriptionText.Text = IsFileSourceMode() ? T("source_files_description") : T("source_description");
        SetAction(ChooseSourceButton, IsFileSourceMode() ? Symbol.Document : Symbol.Folder, T("choose"));
    }

    private async void ChooseOutputButton_Click(object sender, RoutedEventArgs e)
    {
        var compare = currentOperation == CoreOperation.Compare;
        var folder = await PickFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
            SetOutputFolder(compare, folder);
    }

    private void ClearOutputButton_Click(object sender, RoutedEventArgs e)
    {
        SetOutputFolder(currentOperation == CoreOperation.Compare, string.Empty);
    }

    private string comparisonOutputFolder = string.Empty;
    private string processingOutputFolder = string.Empty;

    private void SetOutputFolder(bool compare, string folder)
    {
        if (compare)
            comparisonOutputFolder = folder;
        else
            processingOutputFolder = folder;
        UpdateDestination();
    }

    private void UpdateDestination()
    {
        var compare = currentOperation == CoreOperation.Compare;
        OutputPathBox.Text = compare ? comparisonOutputFolder : processingOutputFolder;
        OutputPathBox.PlaceholderText = T(compare ? "compare_destination_placeholder" : "destination_placeholder");
        DestinationDescriptionText.Text = T(compare ? "compare_destination_description" : "destination_description");
    }

    private void EnableRenameCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (RenamePrefixBox is not null)
            RenamePrefixBox.Visibility = EnableRenameCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenameLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var sideBySide = e.NewSize.Width >= 520;
        Grid.SetColumnSpan(EnableRenameCheck, sideBySide ? 1 : 2);
        Grid.SetRow(RenamePrefixBox, sideBySide ? 0 : 1);
        Grid.SetColumn(RenamePrefixBox, sideBySide ? 1 : 0);
        Grid.SetColumnSpan(RenamePrefixBox, sideBySide ? 1 : 2);
        RenamePrefixBox.Margin = sideBySide ? new Thickness(24, 0, 0, 0) : new Thickness(0, 12, 0, 0);
    }

    private void ConvertTypeOptions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateConversionOptionsState();
    }

    private bool CanStartOperation()
    {
        if (runCancellation is not null)
            return false;
        if (currentOperation == CoreOperation.Enhance && !AiAvailable)
            return false;
        if (string.IsNullOrWhiteSpace(SourcePathBox.Text))
        {
            ShowStatus(T("source_required"), T("source_required_message"), InfoBarSeverity.Warning);
            return false;
        }
        return true;
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (CanStartOperation())
            await RunOperationAsync(BuildRequest(currentOperation));
    }

    private async Task RunOperationAsync(CoreOperationRequest request)
    {
        runCancellation = new CancellationTokenSource();
        SetRunningState(true);
        LogBox.Text = string.Empty;
        if (liveLogText is not null)
        {
            liveLogText.Text = string.Empty;
        }
        estimatedProgress = 0;
        OperationProgress.Value = 0;
        OperationProgress.IsIndeterminate = false;
        ProgressPercentText.Text = "0%";
        CurrentStepText.Text = T("starting");
        ShowStatus(T("running"), T("running_message"), InfoBarSeverity.Informational);

        var stopwatch = Stopwatch.StartNew();
        string? operationSummary = null;
        var progress = new Progress<CoreProgressEvent>(message =>
        {
            if (request.Operation == CoreOperation.Compress && !message.IsError)
                operationSummary = message.Message;
            OnCoreProgress(message);
        });

        try
        {
            if (request.Operation == CoreOperation.Compare)
                request = request with { ReviewManifest = Path.GetTempFileName() };
            var exitCode = await coreRunner.RunAsync(request, progress, runCancellation.Token);
            stopwatch.Stop();
            if (exitCode == 0)
            {
                OperationProgress.IsIndeterminate = false;
                OperationProgress.Value = 100;
                ProgressPercentText.Text = "100%";
                CurrentStepText.Text = T("completed");
                ShowStatus(T("completed"), operationSummary ?? string.Format(T("completed_message"), stopwatch.Elapsed), InfoBarSeverity.Success);
                if (request.ReviewManifest is not null)
                {
                    SetRunningState(true, canCancel: false);
                    await ReviewPhotosAsync(request);
                }
            }
            else
            {
                OperationProgress.IsIndeterminate = false;
                ProgressPercentText.Text = T("progress_error");
                CurrentStepText.Text = T("completed_errors");
                ShowStatus(T("completed_errors"), T("operation_error_message"), InfoBarSeverity.Error);
            }
        }
        catch (OperationCanceledException)
        {
            OperationProgress.IsIndeterminate = false;
            ProgressPercentText.Text = T("progress_canceled");
            CurrentStepText.Text = T("canceled");
            ShowStatus(T("canceled"), T("canceled_message"), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            OperationProgress.IsIndeterminate = false;
            ProgressPercentText.Text = T("progress_error");
            CurrentStepText.Text = T("could_not_start");
            AppendLog(ex.ToString(), isError: true);
            ShowStatus(T("could_not_start"), T("operation_error_message"), InfoBarSeverity.Error);
        }
        finally
        {
            if (request.ReviewManifest is not null) File.Delete(request.ReviewManifest);
            SetRunningState(false);
            runCancellation?.Dispose();
            runCancellation = null;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        runCancellation?.Cancel();
    }

    private void RootNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string tag)
        {
            return;
        }

        currentOperation = tag switch
        {
            "compress" => CoreOperation.Compress,
            "compare" => CoreOperation.Compare,
            "convert" => CoreOperation.Convert,
            "enhance" => CoreOperation.Enhance,
            "edit" => CoreOperation.Edit,
            "settings" => CoreOperation.Settings,
            _ => CoreOperation.Compare
        };
        UpdatePage(currentOperation);
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || LanguageCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        currentLanguage = item.Tag?.ToString() ?? "en-US";
        ApplyLanguage();
        UpdatePage(currentOperation);
        ShowStatus(T("status_ready"), T("language_updated"), InfoBarSeverity.Success);
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || ThemeCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        RootGrid.RequestedTheme = (item.Tag?.ToString()) switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        ApplyTitleBarTheme();
    }

    private void ApplyTitleBarTheme()
    {
        if (appWindow is null || !AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var titleBar = appWindow.TitleBar;
        var isDark = RootGrid.ActualTheme == ElementTheme.Dark;
        var background = isDark ? ColorHelper.FromArgb(255, 32, 32, 32) : ColorHelper.FromArgb(255, 243, 243, 243);
        var foreground = isDark ? Colors.White : Colors.Black;
        var inactiveBackground = background;
        var hoverBackground = isDark ? ColorHelper.FromArgb(255, 44, 44, 44) : ColorHelper.FromArgb(255, 232, 232, 232);
        var pressedBackground = isDark ? ColorHelper.FromArgb(255, 56, 56, 56) : ColorHelper.FromArgb(255, 216, 216, 216);

        titleBar.BackgroundColor = background;
        titleBar.ForegroundColor = foreground;
        titleBar.InactiveBackgroundColor = inactiveBackground;
        titleBar.InactiveForegroundColor = foreground;
        titleBar.ButtonBackgroundColor = background;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonInactiveBackgroundColor = inactiveBackground;
        titleBar.ButtonInactiveForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = hoverBackground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = pressedBackground;
        titleBar.ButtonPressedForegroundColor = foreground;
    }

    private static int ScaleToWorkArea(int workAreaSize, double preferredRatio, int minSize, int maxSize, double maxRatio)
    {
        var preferred = (int)Math.Round(workAreaSize * preferredRatio);
        var upperBound = Math.Min(maxSize, (int)Math.Round(workAreaSize * maxRatio));
        var lowerBound = Math.Min(minSize, upperBound);
        return Math.Clamp(preferred, lowerBound, upperBound);
    }

    private void SettingsSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var selected = sender.SelectedItem;
        AppearanceSettingsPanel.Visibility = selected == AppearanceSelectorItem ? Visibility.Visible : Visibility.Collapsed;
        AiSettingsPanel.Visibility = selected == AiSelectorItem ? Visibility.Visible : Visibility.Collapsed;
        SupportSettingsPanel.Visibility = selected == SupportSelectorItem ? Visibility.Visible : Visibility.Collapsed;
        LicensesSettingsPanel.Visibility = selected == LicensesSelectorItem ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SensitivityOptions_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ArrangeSensitivity(e.NewSize.Width);
    }

    private void ArrangeSensitivity(double width)
    {
        int count = SensitivityOptions.Children.Count;
        int columns = width >= count * 156 ? count : width >= 312 ? 2 : 1;
        int rows = (count + columns - 1) / columns;
        while (SensitivityOptions.RowDefinitions.Count < rows)
            SensitivityOptions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (SensitivityOptions.RowDefinitions.Count > rows)
            SensitivityOptions.RowDefinitions.RemoveAt(SensitivityOptions.RowDefinitions.Count - 1);

        SensitivityOptions.RowSpacing = rows > 1 ? 8 : 0;
        for (int i = 0; i < SensitivityOptions.Children.Count; i++)
        {
            SensitivityOptions.ColumnDefinitions[i].Width = i < columns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn((FrameworkElement)SensitivityOptions.Children[i], i % columns);
            Grid.SetRow((FrameworkElement)SensitivityOptions.Children[i], i / columns);
        }
    }

    private void MainScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout();
    }

    private void ApplyResponsiveLayout()
    {
        var viewportWidth = MainScrollViewer.ViewportWidth > 0 ? MainScrollViewer.ViewportWidth : RootGrid.ActualWidth;
        var compactHeader = viewportWidth < 700;
        PageHeader.Padding = new Thickness(24, RootNavigation.DisplayMode == NavigationViewDisplayMode.Minimal ? 48 : 20, 24, 20);
        Grid.SetColumnSpan(HeaderText, compactHeader ? 2 : 1);
        var headerActions = currentOperation == CoreOperation.Edit ? EditorFileButtons : ActionButtonsPanel;
        Grid.SetColumn(headerActions, compactHeader ? 0 : 1);
        Grid.SetRow(headerActions, compactHeader ? 1 : 0);
        Grid.SetColumnSpan(headerActions, compactHeader ? 2 : 1);
        HeaderLayout.RowSpacing = compactHeader && headerActions.Visibility == Visibility.Visible ? 10 : 0;

        var shouldStackSidePanel = viewportWidth < 1240;
        var contentMaxWidth = shouldStackSidePanel ? 920 : 1600;
        var contentWidth = Math.Max(0, Math.Min(viewportWidth, contentMaxWidth));
        var shouldUseWideCards = contentWidth - MainContentGrid.Padding.Left - MainContentGrid.Padding.Right
            - (shouldStackSidePanel ? 0 : 384) >= 790;

        MainContentGrid.ColumnDefinitions[1].Width = shouldStackSidePanel
            ? new GridLength(0)
            : new GridLength(360);
        MainContentGrid.ColumnSpacing = shouldStackSidePanel ? 0 : 24;
        MainContentGrid.RowSpacing = shouldStackSidePanel ? 20 : 0;
        MainContentGrid.Width = contentWidth;
        MainContentGrid.MaxWidth = contentMaxWidth;

        Grid.SetColumn(SidePanel, shouldStackSidePanel ? 0 : 1);
        Grid.SetRow(SidePanel, shouldStackSidePanel ? 1 : 0);
        Grid.SetColumnSpan(SidePanel, 1);

        OperationContent.ColumnDefinitions[1].Width = shouldUseWideCards
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        OperationContent.ColumnSpacing = shouldUseWideCards ? 16 : 0;

        Grid.SetRow(SourceCard, 0);
        Grid.SetColumn(SourceCard, 0);
        Grid.SetColumnSpan(SourceCard, shouldUseWideCards ? 1 : 2);

        Grid.SetRow(DestinationCard, shouldUseWideCards ? 0 : 1);
        Grid.SetColumn(DestinationCard, shouldUseWideCards ? 1 : 0);
        Grid.SetColumnSpan(DestinationCard, shouldUseWideCards ? 1 : 2);

        var operationRow = shouldUseWideCards ? 1 : 2;
        foreach (var page in new FrameworkElement[] { ComparePage, ConvertPage, EnhancePage })
        {
            Grid.SetRow(page, operationRow);
            Grid.SetColumn(page, 0);
            Grid.SetColumnSpan(page, 2);
        }
    }

    private async void ViewLogButton_Click(object sender, RoutedEventArgs e)
    {
        var textBlock = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(LogBox.Text) ? T("log_placeholder") : LogBox.Text,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            FontSize = 12,
            Padding = new Thickness(12)
        };
        var scrollViewer = new ScrollViewer
        {
            Width = 680,
            MaxWidth = 760,
            Height = 440,
            MaxHeight = 520,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = textBlock
        };
        liveLogText = textBlock;
        liveLogScrollViewer = scrollViewer;
        ScrollLiveLogToEnd();

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = T("processing_log"),
            PrimaryButtonText = T("copy"),
            CloseButtonText = T("close"),
            DefaultButton = ContentDialogButton.Close,
            Content = scrollViewer
        };

        var result = await dialog.ShowAsync();
        if (ReferenceEquals(liveLogText, textBlock))
        {
            liveLogText = null;
            liveLogScrollViewer = null;
        }
        if (result == ContentDialogResult.Primary)
        {
            CopyLogToClipboard();
        }
    }

    private void DonateButton_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = SupportUrl,
            UseShellExecute = true
        });
    }

    private CoreOperationRequest BuildRequest(CoreOperation operation)
    {
        var sensitivity = GetSelectedSensitivity();
        var comparisonModel = operation == CoreOperation.Compare && sensitivity == "ai" && AiAvailable
            ? aiModels.ModelPath(AiModelInstallation.ComparisonModel) : null;
        if (sensitivity == "ai" && comparisonModel is null)
            sensitivity = "balanced";
        return new CoreOperationRequest(
            operation,
            GetSourceFolderForRequest(),
            selectedSourceFiles.ToArray(),
            operation == CoreOperation.Rename || string.IsNullOrWhiteSpace(OutputPathBox.Text) ? null : OutputPathBox.Text,
            operation == CoreOperation.Compare && EnableRenameCheck.IsChecked == true
                ? string.IsNullOrWhiteSpace(RenamePrefixBox.Text) ? "img" : RenamePrefixBox.Text.Trim()
                : null,
            IsImageConversionMode(),
            !IsImageConversionMode(),
            GetSelectedTag(ImageFormatCombo),
            GetSelectedTag(VideoFormatCombo),
            (int)Math.Round(JpgQualitySlider.Value),
            GetVideoCrfFromQuality(),
            int.Parse(GetSelectedTag(EnhancementScaleCombo)),
            GetSelectedTag(EnhancementModelCombo),
            sensitivity,
            currentLanguage,
            SimilarityModel: comparisonModel,
            EnhancementModelDirectory: operation == CoreOperation.Enhance ? aiModels.EnhancementDirectory : null);
    }

    private void RefreshCompareAiDescription()
    {
        var available = AiAvailable;
        if (!available && SensitivityAiItem.IsChecked == true)
            SensitivityBalancedItem.IsChecked = true;
        SensitivityAiItem.IsEnabled = available;
        SensitivityAiHint.Text = T("ai_advanced_hint");
        ToolTipService.SetToolTip(SensitivityAiArea, available ? T("ai_advanced_tooltip") : E(AiUnavailableKey));
    }

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    private async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        foreach (var extension in currentOperation == CoreOperation.Compress ? new[] { ".jpg", ".jpeg", ".png" } : new[]
                 { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff", ".heic", ".mp4", ".mov", ".avi", ".mkv", ".webm" })
        {
            picker.FileTypeFilter.Add(extension);
        }
        var files = await picker.PickMultipleFilesAsync();
        return files.Select(file => file.Path).Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
    }

    private bool IsFileSourceMode()
    {
        return SourceModeFilesRadio.IsChecked == true;
    }

    private string GetSourceFolderForRequest()
    {
        if (selectedSourceFiles.Count == 0)
        {
            return SourcePathBox.Text;
        }

        return Path.GetDirectoryName(selectedSourceFiles[0]) ?? Environment.CurrentDirectory;
    }

    private void UpdatePage(CoreOperation operation)
    {
        var showOperation = operation is not (CoreOperation.Settings or CoreOperation.Edit);
        OperationContent.Visibility = showOperation ? Visibility.Visible : Visibility.Collapsed;
        ImageEditorPage.Visibility = operation == CoreOperation.Edit ? Visibility.Visible : Visibility.Collapsed;
        EditorFileButtons.Visibility = ImageEditorPage.Visibility;
        MainScrollViewer.Visibility = operation == CoreOperation.Edit ? Visibility.Collapsed : Visibility.Visible;
        SettingsPage.Visibility = operation == CoreOperation.Settings ? Visibility.Visible : Visibility.Collapsed;
        SidePanel.Visibility = OperationContent.Visibility;
        ActionButtonsPanel.Visibility = OperationContent.Visibility;

        var compare = operation == CoreOperation.Compare;
        UpdateDestination();
        ComparePage.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        ConvertPage.Visibility = operation == CoreOperation.Convert ? Visibility.Visible : Visibility.Collapsed;
        EnhancePage.Visibility = operation == CoreOperation.Enhance ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = runCancellation is null && (operation != CoreOperation.Enhance || AiAvailable);

        switch (operation)
        {
            case CoreOperation.Compress:
                PageTitleText.Text = T("compress");
                PageDescriptionText.Text = T("compress_hint");
                SetAction(StartButton, Symbol.BackToWindow, T("start_compress"));
                break;
            case CoreOperation.Compare:
                PageTitleText.Text = T("compare");
                PageDescriptionText.Text = T("compare_hint");
                RefreshCompareAiDescription();
                SetAction(StartButton, Symbol.Find, T("scan"));
                break;
            case CoreOperation.Convert:
                PageTitleText.Text = T("nav_convert");
                PageDescriptionText.Text = T("convert_description");
                SetAction(StartButton, Symbol.Switch, T("start_convert"));
                break;
            case CoreOperation.Enhance:
                PageTitleText.Text = T("nav_enhance");
                PageDescriptionText.Text = T("enhance_description");
                SetAction(StartButton, Symbol.Repair, T("start_enhance"));
                break;
            case CoreOperation.Edit:
                PageTitleText.Text = E("edit");
                PageDescriptionText.Text = E("description");
                break;
            case CoreOperation.Settings:
                PageTitleText.Text = T("nav_settings");
                PageDescriptionText.Text = T("settings_description");
                break;
        }

        DispatcherQueue.TryEnqueue(ApplyResponsiveLayout);
    }

    private void SetRunningState(bool running, bool canCancel = true)
    {
        ViewLogButton.IsEnabled = !running || currentOperation != CoreOperation.Compare;
        StartButton.IsEnabled = !running && (currentOperation != CoreOperation.Enhance || AiAvailable);
        CancelButton.IsEnabled = running && canCancel;
    }

    private void UpdateConversionOptionsState()
    {
        var imageMode = IsImageConversionMode();
        ImageConversionPanel.Visibility = imageMode ? Visibility.Visible : Visibility.Collapsed;
        VideoConversionPanel.Visibility = imageMode ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool IsImageConversionMode()
    {
        return (ConvertTypeOptions.SelectedItem as RadioButton)?.Tag?.ToString() != "videos";
    }

    private void OnCoreProgress(CoreProgressEvent progress)
    {
        AppendLog(progress.Message, progress.IsError);
        CurrentStepText.Text = DescribeProgressMessage(progress.Message, progress.IsError);
        if (progress.Progress is { } value)
        {
            var bounded = Math.Clamp(value, 0, 100);
            estimatedProgress = Math.Max(estimatedProgress, bounded);
            OperationProgress.IsIndeterminate = false;
            OperationProgress.Value = estimatedProgress;
            ProgressPercentText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}%", estimatedProgress);
        }
        else
        {
            UpdateEstimatedProgress(progress.Message);
        }
    }

    private void AppendLog(string message, bool isError)
    {
        var prefix = isError ? "[error] " : string.Empty;
        var line = prefix + message;
        LogBox.Text += line + Environment.NewLine;
        if (liveLogText is not null)
        {
            liveLogText.Text += line + Environment.NewLine;
            ScrollLiveLogToEnd();
        }
    }

    private void ScrollLiveLogToEnd()
    {
        if (liveLogScrollViewer is null)
        {
            return;
        }

        liveLogScrollViewer.UpdateLayout();
        liveLogScrollViewer.ChangeView(null, liveLogScrollViewer.ScrollableHeight, null, disableAnimation: true);
    }

    private void UpdateEstimatedProgress(string message)
    {
        var text = message.ToLowerInvariant();
        var floor = text switch
        {
            var value when value.Contains("convertendo") || value.Contains("converting") || value.Contains("convirtiendo") => 18,
            var value when value.Contains("analisando") || value.Contains("analyzing") || value.Contains("analizando") => 10,
            var value when value.Contains("comparando") || value.Contains("comparing") => 38,
            var value when value.Contains("real-esrgan") || value.Contains("melhoria") || value.Contains("enhance") || value.Contains("mejora") => 20,
            var value when value.Contains("validando") || value.Contains("validating") => 76,
            var value when value.Contains("relat") || value.Contains("report") || value.Contains("salvo") || value.Contains("saved") || value.Contains("guardado") => 88,
            var value when value.Contains("conclu") || value.Contains("completed") || value.Contains("finished") || value.Contains("finalizado") => 96,
            _ => 5
        };

        estimatedProgress = Math.Min(96, Math.Max(Math.Max(estimatedProgress + 2, floor), OperationProgress.Value));
        OperationProgress.IsIndeterminate = false;
        OperationProgress.Value = estimatedProgress;
        ProgressPercentText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0}%", estimatedProgress);
    }

    private void CopyLogToClipboard()
    {
        var package = new DataPackage();
        package.SetText(LogBox.Text);
        Clipboard.SetContent(package);
    }

    private string DescribeProgressMessage(string message, bool isError)
    {
        if (isError)
        {
            return T("step_error");
        }

        var text = message.ToLowerInvariant();
        if (text.Contains("comparando") || text.Contains("comparing") || text.Contains("comparando"))
        {
            return T("step_comparing");
        }
        if (text.Contains("analisando") || text.Contains("analyzing") || text.Contains("analizando"))
        {
            return T("step_analyzing");
        }
        if (text.Contains("convertendo") || text.Contains("converting") || text.Contains("convirtiendo"))
        {
            return T("step_converting");
        }
        if (text.Contains("enhance") || text.Contains("real-esrgan") || text.Contains("melhoria") || text.Contains("mejora"))
        {
            return T("step_enhancing");
        }
        if (text.Contains("validando") || text.Contains("validating"))
        {
            return T("step_validating");
        }
        if (text.Contains("relatório") || text.Contains("report") || text.Contains("archivo guardado") || text.Contains("arquivo salvo"))
        {
            return T("step_saving");
        }
        if (text.Contains("conclu") || text.Contains("completed") || text.Contains("finished") || text.Contains("finalizado"))
        {
            return T("step_finished");
        }

        return T("step_processing");
    }

    private void ShowStatus(string title, string message, InfoBarSeverity severity)
    {
        StatusTitleText.Text = title;
        StatusMessageText.Text = message;
        StatusIcon.Glyph = severity switch
        {
            InfoBarSeverity.Success => "\uE73E",
            InfoBarSeverity.Warning => "\uE7BA",
            InfoBarSeverity.Error => "\uEA39",
            _ => "\uE946"
        };
    }

    private static void SetAction(Button button, Symbol symbol, string label)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        content.Children.Add(new FontIcon { Glyph = char.ConvertFromUtf32((int)symbol), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        button.Content = content;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
    }

    private void ApplyLanguage()
    {
        CompressNavItem.Content = T("compress");
        CompareNavItem.Content = T("compare");
        ConvertNavItem.Content = T("nav_convert");
        EnhanceNavItem.Content = T("nav_enhance");
        SettingsNavItem.Content = T("nav_settings");
        ApplyEditorLanguage();
        SetAction(CancelButton, Symbol.Cancel, T("cancel"));
        SetAction(ChooseOutputButton, Symbol.Folder, T("choose"));
        SetAction(ClearOutputButton, Symbol.Clear, T("clear"));
        ToolTipService.SetToolTip(ViewLogButton, T("view_log"));
        SetAction(DonateButton, Symbol.Like, T("donate"));
        ProgressTitleText.Text = T("progress");

        SourceTitleText.Text = T("source");
        SourceDescriptionText.Text = IsFileSourceMode() ? T("source_files_description") : T("source_description");
        SourcePathBox.PlaceholderText = IsFileSourceMode() ? T("source_files_placeholder") : T("source_placeholder");
        SourceModeFolderRadio.Content = T("source_mode_folder");
        SourceModeFilesRadio.Content = T("source_mode_files");
        SetAction(ChooseSourceButton, IsFileSourceMode() ? Symbol.Document : Symbol.Folder, T("choose"));
        DestinationTitleText.Text = T("destination");
        UpdateDestination();

        CompareSectionTitleText.Text = T("sensitivity");
        EnableRenameCheck.Content = T("rename_files");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RenamePrefixBox, T("rename_prefix"));
        SensitivityAiText.Text = T("ai_mode");
        RefreshCompareAiDescription();
        SensitivitySaferText.Text = T("sensitivity_safer");
        SensitivityBalancedText.Text = T("sensitivity_balanced");
        SensitivityBroaderText.Text = T("sensitivity_broader");
        SensitivitySaferDescriptionText.Text = T("sensitivity_safer_description");
        SensitivityBalancedDescriptionText.Text = T("sensitivity_balanced_description");
        SensitivityBroaderDescriptionText.Text = T("sensitivity_broader_description");

        ConvertSectionTitleText.Text = T("convert_section_title");
        ConvertSectionDescriptionText.Text = T("convert_section_description");
        ConvertTypeLabelText.Text = T("conversion_type");
        ConvertImagesOption.Content = T("convert_images");
        ConvertVideosOption.Content = T("convert_videos");
        ImageFormatCombo.Header = T("image_format");
        VideoFormatCombo.Header = T("video_format");
        JpgQualityText.Text = T("jpg_quality");
        VideoQualityText.Text = T("video_quality");

        EnhanceSectionTitleText.Text = T("enhance_section_title");
        UpdateEnhanceAiState();
        RefreshAiSettings();
        ApplyAiModelCatalogLanguage();
        EnhancementScaleCombo.Header = T("upscale");
        EnhancementModelCombo.Header = T("image_type");
        EnhancementPhotoItem.Content = T("photo");
        EnhancementIllustrationItem.Content = T("illustration");

        AppearanceTitleText.Text = T("appearance_title");
        BrandDescriptionText.Text = T("brand_description");
        AppearanceDescriptionText.Text = T("appearance_description");
        LanguageCombo.Header = T("language");
        ThemeCombo.Header = T("theme");
        ThemeSystemItem.Content = T("theme_system");
        ThemeLightItem.Content = T("theme_light");
        ThemeDarkItem.Content = T("theme_dark");
        SupportTitleText.Text = T("support_title");
        AppearanceSelectorItem.Text = T("appearance_tab");
        SupportSelectorItem.Text = T("support_tab");
        LicensesSelectorItem.Text = T("licenses_tab");
        SupportDescriptionText.Text = T("support_description");
        LicensesTitleText.Text = T("licenses_title");
        LicensesDescriptionText.Text = T("licenses_description");

        LogBox.PlaceholderText = T("log_placeholder");
        if (!OperationProgress.IsIndeterminate && OperationProgress.Value <= 0)
        {
            ProgressPercentText.Text = "0%";
            CurrentStepText.Text = T("waiting_to_start");
        }
        ShowStatus(T("status_ready"), T("ready_message"), InfoBarSeverity.Informational);
    }

    private void LoadLicenses()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidates = new[]
            {
                Path.Combine(directory.FullName, "Licenses", "THIRD_PARTY_NOTICES.txt"),
                Path.Combine(directory.FullName, "THIRD_PARTY_NOTICES.txt")
            };
            var path = candidates.FirstOrDefault(File.Exists);
            if (path is not null)
            {
                var notices = File.ReadAllText(path);
                var modelLicense = Path.Combine(Path.GetDirectoryName(path)!, "StableDiffusion-LICENSE.txt");
                if (File.Exists(modelLicense))
                    notices += Environment.NewLine + Environment.NewLine + File.ReadAllText(modelLicense);
                LicensesBox.Text = notices;
                return;
            }
            directory = directory.Parent;
        }

        LicensesBox.Text = T("licenses_missing");
    }

    private string T(string key)
    {
        return Strings[currentLanguage].TryGetValue(key, out var value)
            ? value
            : Strings["en-US"][key];
    }

    private static string DetectLanguage()
    {
        var language = CultureInfo.CurrentUICulture.Name.ToLowerInvariant();
        if (language.StartsWith("pt"))
        {
            return "pt-BR";
        }
        if (language.StartsWith("es"))
        {
            return "es-ES";
        }
        return "en-US";
    }

    private static string GetAppVersionLabel()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version;
        return version is null
            ? "v0.0.0.0"
            : string.Format(CultureInfo.InvariantCulture, "v{0}.{1}.{2}.{3}", version.Major, version.Minor, version.Build, version.Revision);
    }

    private static string GetSelectedTag(ComboBox comboBox)
    {
        return ((ComboBoxItem)comboBox.SelectedItem).Tag?.ToString() ?? string.Empty;
    }

    private string GetSelectedSensitivity()
    {
        if (SensitivityAiItem.IsChecked == true)
            return "ai";
        return SensitivityOptions.Children.OfType<RadioButton>().FirstOrDefault(item => item.IsChecked == true)?.Tag?.ToString() ?? "balanced";
    }

    private int GetVideoCrfFromQuality()
    {
        var quality = Math.Clamp(VideoQualitySlider.Value, 1, 100);
        return (int)Math.Round(35 - ((quality - 1) * 17 / 99));
    }

    private static void SelectComboByTag(ComboBox comboBox, string tag)
    {
        foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag?.ToString() == tag)
            {
                comboBox.SelectedItem = item;
                return;
            }
        }
    }

    private static readonly Dictionary<string, Dictionary<string, string>> Strings = new()
    {
        ["en-US"] = new()
        {
            ["nav_convert"] = "Convert", ["nav_enhance"] = "Enhance", ["nav_settings"] = "Configure",
            ["brand_description"] = "Find duplicate images, convert media, and enhance images locally.",
            ["compare"] = "Compare",
            ["start_compress"] = "Compress",
            ["scan"] = "Analyze",
            ["compress"] = "Compress",
            ["compress_hint"] = "Make JPG and PNG files smaller without losing quality.",
            ["apply_review"] = "Send to Recycle Bin",
            ["cancel_review"] = "Close without applying",
            ["undo_review"] = "Undo",
            ["review_done"] = "Review complete",
            ["pending_review"] = "Photos marked for recycling: {0}",
            ["compare_hint"] = "Choose the photo to keep, then apply your choices.",
            ["compare_destination_placeholder"] = "Recycle Bin",
            ["compare_destination_description"] = "Choose a folder for discarded copies. Leave this blank to send them to the Recycle Bin.",
            ["move_review"] = "Move to folder",
            ["pending_move_review"] = "Photos to move: {0}. Destination: {1}",
            ["moved_review"] = "Photos moved",
            ["rename_action"] = "Rename",
            ["apply_and_rename"] = "Apply and rename",
            ["rename_after_review"] = "The images you keep will be renamed in place using names like {0} (1).jpg.",
            ["renamed_review"] = "Images renamed: {0}",
            ["both"] = "Skip pair",
            ["finish"] = "Finish review",
            ["pair"] = "Pair",
            ["recycled"] = "Photos sent to the Recycle Bin",
            ["empty"] = "No similar photos found.",
            ["changed"] = "File changed since analysis",
            ["preview"] = "Preview unavailable",
            ["convert_description"] = "Make copies of images and videos in another format.",
            ["enhance_description"] = "Enlarge images and make them sharper on your computer.",
            ["settings_description"] = "Personalize Similaris, review licenses, and support development.",
            ["cancel"] = "Cancel", ["choose"] = "Choose", ["choose_files"] = "Choose files...", ["clear"] = "Clear", ["copy"] = "Copy", ["view"] = "View", ["close"] = "Close", ["donate"] = "Donate",
            ["source"] = "Source", ["source_description"] = "Choose the folder with the files you want to use.", ["source_files_description"] = "Choose the files you want to use.",
            ["source_placeholder"] = "No source selected", ["source_files_placeholder"] = "No files selected", ["source_mode_folder"] = "Folder", ["source_mode_files"] = "Files",
            ["source_files_selected"] = "{0} files selected", ["source_files_selected_status"] = "Source files selected.",
            ["destination"] = "Destination", ["destination_description"] = "Choose where to save the results, or leave this blank to use the default folder.", ["destination_placeholder"] = "Default destination",
            ["rename_files"] = "Standardize file names", ["rename_prefix"] = "Prefix",
            ["ai_mode"] = "Similaris IA",
            ["ai_advanced_hint"] = "Advanced visual similarity",
            ["ai_advanced_tooltip"] = "Uses the local DINOv2 model to find similar photos.",
            ["sensitivity"] = "Sensitivity", ["sensitivity_safer"] = "Safer", ["sensitivity_balanced"] = "Balanced", ["sensitivity_broader"] = "Broader",
            ["sensitivity_safer_description"] = "More strict.", ["sensitivity_balanced_description"] = "Recommended.", ["sensitivity_broader_description"] = "More matches.",
            ["convert_section_title"] = "File conversion", ["convert_section_description"] = "Choose one media type and create converted copies while preserving originals.",
            ["conversion_type"] = "Conversion type", ["convert_images"] = "Images", ["convert_videos"] = "Videos", ["image_format"] = "Image format", ["video_format"] = "Video format", ["jpg_quality"] = "Image quality", ["video_quality"] = "Video quality",
            ["enhance_section_title"] = "Image enhancement", ["enhance_section_description"] = "Choose how much to enlarge your images and whether they are photos or illustrations.",
            ["upscale"] = "Upscale", ["image_type"] = "Image type", ["photo"] = "Photo", ["illustration"] = "Illustration",
            ["appearance_title"] = "Appearance and language", ["appearance_description"] = "Choose a theme and language for Similaris.",
            ["appearance_tab"] = "Appearance", ["support_tab"] = "Support", ["licenses_tab"] = "Licenses",
            ["language"] = "Language", ["theme"] = "Theme", ["theme_system"] = "System", ["theme_light"] = "Light", ["theme_dark"] = "Dark",
            ["support_title"] = "Support Similaris development", ["support_description"] = "Similaris is free and independently developed. Contributions help keep the project updated.",
            ["licenses_title"] = "Licenses", ["licenses_description"] = "Review the licenses bundled with Similaris and third-party components.", ["licenses_missing"] = "License notices were not found.",
            ["processing_log"] = "Activity details", ["log_placeholder"] = "Activity details appear here after you start.", ["open_destination"] = "Open destination",
            ["progress"] = "Progress", ["progress_pending"] = "Calculating...", ["progress_error"] = "Error", ["progress_canceled"] = "Canceled",
            ["waiting_to_start"] = "Waiting to start.", ["starting"] = "Getting your files ready...",
            ["view_log"] = "View activity details", ["step_processing"] = "Processing files", ["step_analyzing"] = "Analyzing files",
            ["step_comparing"] = "Comparing images", ["step_converting"] = "Converting files", ["step_enhancing"] = "Enhancing images",
            ["step_validating"] = "Checking results", ["step_saving"] = "Saving results", ["step_finished"] = "Finishing operation", ["step_error"] = "A problem occurred",
            ["status_ready"] = "Ready", ["ready_message"] = "Choose a folder or files to get started.", ["source_selected"] = "Source folder selected.", ["language_updated"] = "Language updated.",
            ["source_required"] = "Select files to continue", ["source_required_message"] = "Choose a folder or files before starting.",
            ["running"] = "Running", ["running_message"] = "Similaris is working on your files.", ["completed"] = "Completed", ["completed_message"] = "Finished in {0:mm\\:ss}.",
            ["completed_errors"] = "Completed with errors", ["operation_error_message"] = "Open the activity details to see what happened.", ["canceled"] = "Canceled", ["canceled_message"] = "The operation was canceled.",
            ["could_not_start"] = "Could not start", ["destination_unavailable"] = "Destination unavailable", ["destination_unavailable_message"] = "Choose an existing destination folder first.",
            ["start_convert"] = "Convert", ["start_enhance"] = "Enhance"
        },
        ["pt-BR"] = new()
        {
            ["nav_convert"] = "Converter", ["nav_enhance"] = "Aprimorar", ["nav_settings"] = "Configurar",
            ["brand_description"] = "Encontre imagens duplicadas, converta mídia e melhore imagens localmente.",
            ["compare"] = "Comparar",
            ["start_compress"] = "Compactar",
            ["scan"] = "Analisar",
            ["compress"] = "Compactar",
            ["compress_hint"] = "Diminua o tamanho dos arquivos JPG e PNG sem perder qualidade.",
            ["apply_review"] = "Enviar à Lixeira",
            ["cancel_review"] = "Fechar sem aplicar",
            ["undo_review"] = "Desfazer",
            ["review_done"] = "Revisão concluída",
            ["pending_review"] = "Fotos marcadas para a Lixeira: {0}",
            ["compare_hint"] = "Escolha a foto que deseja manter e depois aplique suas escolhas.",
            ["compare_destination_placeholder"] = "Lixeira",
            ["compare_destination_description"] = "Escolha uma pasta para as cópias descartadas. Deixe em branco para enviá-las à Lixeira.",
            ["move_review"] = "Mover para a pasta",
            ["pending_move_review"] = "Fotos a mover: {0}. Destino: {1}",
            ["moved_review"] = "Fotos movidas",
            ["rename_action"] = "Renomear",
            ["apply_and_rename"] = "Aplicar e renomear",
            ["rename_after_review"] = "As imagens mantidas serão renomeadas no mesmo local, com nomes como {0} (1).jpg.",
            ["renamed_review"] = "Imagens renomeadas: {0}",
            ["both"] = "Pular par",
            ["finish"] = "Encerrar revisão",
            ["pair"] = "Par",
            ["recycled"] = "Fotos enviadas à Lixeira",
            ["empty"] = "Nenhuma foto semelhante encontrada.",
            ["changed"] = "Arquivo alterado desde a análise",
            ["preview"] = "Prévia indisponível",
            ["convert_description"] = "Crie cópias de imagens e vídeos em outro formato.",
            ["enhance_description"] = "Aumente o tamanho e melhore a nitidez das imagens no seu computador.",
            ["settings_description"] = "Personalize o Similaris, consulte licenças e apoie o desenvolvimento.",
            ["cancel"] = "Cancelar", ["choose"] = "Escolher", ["choose_files"] = "Escolher arquivos...", ["clear"] = "Limpar", ["copy"] = "Copiar", ["view"] = "Ver", ["close"] = "Fechar", ["donate"] = "Doar",
            ["source"] = "Origem", ["source_description"] = "Escolha a pasta onde estão os arquivos que você quer usar.", ["source_files_description"] = "Escolha os arquivos que você quer usar.",
            ["source_placeholder"] = "Nenhuma origem selecionada", ["source_files_placeholder"] = "Nenhum arquivo selecionado", ["source_mode_folder"] = "Pasta", ["source_mode_files"] = "Arquivos",
            ["source_files_selected"] = "{0} arquivos selecionados", ["source_files_selected_status"] = "Arquivos de origem selecionados.",
            ["destination"] = "Destino", ["destination_description"] = "Escolha onde salvar os resultados ou deixe em branco para usar a pasta padrão.", ["destination_placeholder"] = "Destino padrão",
            ["rename_files"] = "Padronizar nomes dos arquivos", ["rename_prefix"] = "Prefixo",
            ["ai_mode"] = "Similaris IA",
            ["ai_advanced_hint"] = "Semelhança visual avançada",
            ["ai_advanced_tooltip"] = "Usa o modelo local DINOv2 para encontrar fotos semelhantes.",
            ["sensitivity"] = "Sensibilidade", ["sensitivity_safer"] = "Mais segura", ["sensitivity_balanced"] = "Equilibrada", ["sensitivity_broader"] = "Mais abrangente",
            ["sensitivity_safer_description"] = "Mais rigorosa.", ["sensitivity_balanced_description"] = "Recomendada.", ["sensitivity_broader_description"] = "Mais achados.",
            ["convert_section_title"] = "Conversão de arquivos", ["convert_section_description"] = "Escolha um tipo de mídia e crie cópias convertidas preservando os originais.",
            ["conversion_type"] = "Tipo de conversão", ["convert_images"] = "Imagens", ["convert_videos"] = "Vídeos", ["image_format"] = "Formato da imagem", ["video_format"] = "Formato do vídeo", ["jpg_quality"] = "Qualidade da imagem", ["video_quality"] = "Qualidade do vídeo",
            ["enhance_section_title"] = "Melhoria de imagens", ["enhance_section_description"] = "Escolha quanto quer ampliar as imagens e indique se são fotos ou ilustrações.",
            ["upscale"] = "Ampliação", ["image_type"] = "Tipo de imagem", ["photo"] = "Foto", ["illustration"] = "Ilustração",
            ["appearance_title"] = "Aparência e idioma", ["appearance_description"] = "Escolha o tema e o idioma do Similaris.",
            ["appearance_tab"] = "Aparência", ["support_tab"] = "Apoie", ["licenses_tab"] = "Licenças",
            ["language"] = "Idioma", ["theme"] = "Tema", ["theme_system"] = "Sistema", ["theme_light"] = "Claro", ["theme_dark"] = "Escuro",
            ["support_title"] = "Apoie o desenvolvimento do Similaris", ["support_description"] = "O Similaris é gratuito e desenvolvido de forma independente. Contribuições ajudam a manter o projeto atualizado.",
            ["licenses_title"] = "Licenças", ["licenses_description"] = "Consulte as licenças incluídas com o Similaris e componentes de terceiros.", ["licenses_missing"] = "Os avisos de licença não foram encontrados.",
            ["processing_log"] = "Detalhes da atividade", ["log_placeholder"] = "Os detalhes aparecem aqui quando você inicia uma tarefa.", ["open_destination"] = "Abrir destino",
            ["progress"] = "Progresso", ["progress_pending"] = "Calculando...", ["progress_error"] = "Erro", ["progress_canceled"] = "Cancelado",
            ["waiting_to_start"] = "Aguardando início.", ["starting"] = "Preparando seus arquivos...",
            ["view_log"] = "Ver detalhes da atividade", ["step_processing"] = "Processando arquivos", ["step_analyzing"] = "Analisando arquivos",
            ["step_comparing"] = "Comparando imagens", ["step_converting"] = "Convertendo arquivos", ["step_enhancing"] = "Aprimorando imagens",
            ["step_validating"] = "Conferindo os resultados", ["step_saving"] = "Salvando os resultados", ["step_finished"] = "Finalizando operação", ["step_error"] = "Ocorreu um problema",
            ["status_ready"] = "Pronto", ["ready_message"] = "Escolha uma pasta ou alguns arquivos para começar.", ["source_selected"] = "Pasta de origem selecionada.", ["language_updated"] = "Idioma atualizado.",
            ["source_required"] = "Selecione os arquivos para continuar", ["source_required_message"] = "Escolha uma pasta ou alguns arquivos antes de iniciar.",
            ["running"] = "Processando", ["running_message"] = "O Similaris está trabalhando com seus arquivos.", ["completed"] = "Concluído", ["completed_message"] = "Finalizado em {0:mm\\:ss}.",
            ["completed_errors"] = "Concluído com erros", ["operation_error_message"] = "Abra os detalhes da atividade para ver o que aconteceu.", ["canceled"] = "Cancelado", ["canceled_message"] = "A operação foi cancelada.",
            ["could_not_start"] = "Não foi possível iniciar", ["destination_unavailable"] = "Destino indisponível", ["destination_unavailable_message"] = "Escolha uma pasta de destino existente primeiro.",
            ["start_convert"] = "Converter", ["start_enhance"] = "Aprimorar"
        },
        ["es-ES"] = new()
        {
            ["nav_convert"] = "Convertir", ["nav_enhance"] = "Mejorar", ["nav_settings"] = "Configurar",
            ["brand_description"] = "Encuentre imágenes duplicadas, convierta medios y mejore imágenes localmente.",
            ["compare"] = "Comparar",
            ["start_compress"] = "Comprimir",
            ["scan"] = "Analizar",
            ["compress"] = "Comprimir",
            ["compress_hint"] = "Reduce el tamaño de los archivos JPG y PNG sin perder calidad.",
            ["apply_review"] = "Enviar a la papelera",
            ["cancel_review"] = "Cerrar sin aplicar",
            ["undo_review"] = "Deshacer",
            ["review_done"] = "Revisión terminada",
            ["pending_review"] = "Fotos marcadas para la papelera: {0}",
            ["compare_hint"] = "Elige la foto que deseas conservar y aplica tus decisiones.",
            ["compare_destination_placeholder"] = "Papelera",
            ["compare_destination_description"] = "Elige una carpeta para las copias descartadas. Deja el campo vacío para enviarlas a la papelera.",
            ["move_review"] = "Mover a la carpeta",
            ["pending_move_review"] = "Fotos que se moverán: {0}. Destino: {1}",
            ["moved_review"] = "Fotos movidas",
            ["rename_action"] = "Renombrar",
            ["apply_and_rename"] = "Aplicar y renombrar",
            ["rename_after_review"] = "Las imágenes que conserves se renombrarán en el mismo lugar con nombres como {0} (1).jpg.",
            ["renamed_review"] = "Imágenes renombradas: {0}",
            ["both"] = "Omitir par",
            ["finish"] = "Finalizar revisión",
            ["pair"] = "Par",
            ["recycled"] = "Fotos enviadas a la papelera",
            ["empty"] = "No se encontraron fotos similares.",
            ["changed"] = "Archivo modificado desde el análisis",
            ["preview"] = "Vista previa no disponible",
            ["convert_description"] = "Crea copias de imágenes y vídeos en otro formato.",
            ["enhance_description"] = "Amplía las imágenes y mejora su nitidez en tu equipo.",
            ["settings_description"] = "Personalice Similaris, revise licencias y apoye el desarrollo.",
            ["cancel"] = "Cancelar", ["choose"] = "Elegir", ["choose_files"] = "Elegir archivos...", ["clear"] = "Limpiar", ["copy"] = "Copiar", ["view"] = "Ver", ["close"] = "Cerrar", ["donate"] = "Donar",
            ["source"] = "Origen", ["source_description"] = "Elige la carpeta donde están los archivos que quieres usar.", ["source_files_description"] = "Elige los archivos que quieres usar.",
            ["source_placeholder"] = "Ningún origen seleccionado", ["source_files_placeholder"] = "Ningún archivo seleccionado", ["source_mode_folder"] = "Carpeta", ["source_mode_files"] = "Archivos",
            ["source_files_selected"] = "{0} archivos seleccionados", ["source_files_selected_status"] = "Archivos de origen seleccionados.",
            ["destination"] = "Destino", ["destination_description"] = "Elige dónde guardar los resultados o deja el campo vacío para usar la carpeta predeterminada.", ["destination_placeholder"] = "Destino predeterminado",
            ["rename_files"] = "Estandarizar nombres de archivo", ["rename_prefix"] = "Prefijo",
            ["ai_mode"] = "Similaris IA",
            ["ai_advanced_hint"] = "Similitud visual avanzada",
            ["ai_advanced_tooltip"] = "Usa el modelo local DINOv2 para encontrar fotos similares.",
            ["sensitivity"] = "Sensibilidad", ["sensitivity_safer"] = "Más segura", ["sensitivity_balanced"] = "Equilibrada", ["sensitivity_broader"] = "Más amplia",
            ["sensitivity_safer_description"] = "Más estricta.", ["sensitivity_balanced_description"] = "Recomendada.", ["sensitivity_broader_description"] = "Más hallazgos.",
            ["convert_section_title"] = "Conversión de archivos", ["convert_section_description"] = "Elija un tipo de medio y cree copias convertidas conservando los originales.",
            ["conversion_type"] = "Tipo de conversión", ["convert_images"] = "Imágenes", ["convert_videos"] = "Videos", ["image_format"] = "Formato de imagen", ["video_format"] = "Formato de video", ["jpg_quality"] = "Calidad de imagen", ["video_quality"] = "Calidad de video",
            ["enhance_section_title"] = "Mejora de imágenes", ["enhance_section_description"] = "Elige cuánto quieres ampliar las imágenes e indica si son fotos o ilustraciones.",
            ["upscale"] = "Ampliación", ["image_type"] = "Tipo de imagen", ["photo"] = "Foto", ["illustration"] = "Ilustración",
            ["appearance_title"] = "Apariencia e idioma", ["appearance_description"] = "Elige el tema y el idioma de Similaris.",
            ["appearance_tab"] = "Apariencia", ["support_tab"] = "Apoyar", ["licenses_tab"] = "Licencias",
            ["language"] = "Idioma", ["theme"] = "Tema", ["theme_system"] = "Sistema", ["theme_light"] = "Claro", ["theme_dark"] = "Oscuro",
            ["support_title"] = "Apoye el desarrollo de Similaris", ["support_description"] = "Similaris es gratuito y se desarrolla de forma independiente. Las contribuciones ayudan a mantener el proyecto actualizado.",
            ["licenses_title"] = "Licencias", ["licenses_description"] = "Revise las licencias incluidas con Similaris y componentes de terceros.", ["licenses_missing"] = "No se encontraron los avisos de licencia.",
            ["processing_log"] = "Detalles de la actividad", ["log_placeholder"] = "Los detalles aparecen aquí cuando inicias una tarea.", ["open_destination"] = "Abrir destino",
            ["progress"] = "Progreso", ["progress_pending"] = "Calculando...", ["progress_error"] = "Error", ["progress_canceled"] = "Cancelado",
            ["waiting_to_start"] = "Esperando inicio.", ["starting"] = "Preparando tus archivos...",
            ["view_log"] = "Ver detalles de la actividad", ["step_processing"] = "Procesando archivos", ["step_analyzing"] = "Analizando archivos",
            ["step_comparing"] = "Comparando imágenes", ["step_converting"] = "Convirtiendo archivos", ["step_enhancing"] = "Mejorando imágenes",
            ["step_validating"] = "Comprobando los resultados", ["step_saving"] = "Guardando los resultados", ["step_finished"] = "Finalizando operación", ["step_error"] = "Ocurrió un problema",
            ["status_ready"] = "Listo", ["ready_message"] = "Elige una carpeta o algunos archivos para empezar.", ["source_selected"] = "Carpeta de origen seleccionada.", ["language_updated"] = "Idioma actualizado.",
            ["source_required"] = "Selecciona los archivos para continuar", ["source_required_message"] = "Elige una carpeta o algunos archivos antes de empezar.",
            ["running"] = "Procesando", ["running_message"] = "Similaris está trabajando con tus archivos.", ["completed"] = "Completado", ["completed_message"] = "Finalizado en {0:mm\\:ss}.",
            ["completed_errors"] = "Completado con errores", ["operation_error_message"] = "Abre los detalles de la actividad para ver qué ocurrió.", ["canceled"] = "Cancelado", ["canceled_message"] = "La operación fue cancelada.",
            ["could_not_start"] = "No se pudo iniciar", ["destination_unavailable"] = "Destino no disponible", ["destination_unavailable_message"] = "Elija primero una carpeta de destino existente.",
            ["start_convert"] = "Convertir", ["start_enhance"] = "Mejorar"
        }
    };
}
