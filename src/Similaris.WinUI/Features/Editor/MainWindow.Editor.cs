using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Similaris.WinUI.Infrastructure.AI;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using WinRT.Interop;
using Path = System.IO.Path;

namespace Similaris.WinUI;

public sealed partial class MainWindow
{
    private readonly Stack<string> editorHistory = new();
    private readonly List<EditorStroke> editorStrokes = [];
    private string? editorWorkspace;
    private string? editorSource;
    private string? editorOriginalPath;
    private string? editorImagePath;
    private string editorStatusKey = "empty";
    private CancellationTokenSource? editorCancellation;
    private bool editorBusy;
    private bool editorClosed;
    private bool editorShowingOriginal;
    private uint? editorPointer;
    private Point editorSelectionStart;
    private Rect editorCrop;
    private EditorStroke? editorStroke;
    private string editorTool = "pan";
    private string? editorSelectionTool;
    private bool editorOptionsOpen;
    private bool editorRefreshingToolButtons;

    private sealed record EditorStroke(double Radius, List<double[]> Points);

    private void SetEditorStatus(string key)
    {
        editorStatusKey = key;
        EditorStatus.Text = E(key);
    }

    private void RefreshEditorControls()
    {
        var hasImage = editorImagePath is not null;
        var ready = hasImage && !editorBusy && !editorShowingOriginal;
        var hasMask = editorStrokes.Count > 0;
        var generationReason = AiAvailable ? null : AiUnavailableKey;
        var generationReady = generationReason is null;
        var retouchReason = generationReason;

        EditorOpen.IsEnabled = !editorBusy;
        EditorSave.IsEnabled = ready;
        EditorUndo.IsEnabled = ready && editorHistory.Count > 0;
        EditorRestore.IsEnabled = ready && editorImagePath != editorOriginalPath;
        EditorCompareOriginal.IsEnabled = hasImage && !editorBusy && editorImagePath != editorOriginalPath;
        SetEditorIconLabel(EditorCompareOriginal, E(editorShowingOriginal ? "show_edit" : "show_original"));
        EditorPreview.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        EditorImageActions.Visibility = EditorPreview.Visibility;
        EditorToolbar.Visibility = hasImage || editorCancellation is not null ? Visibility.Visible : Visibility.Collapsed;
        editorRefreshingToolButtons = true;
        foreach (var tool in new[] { EditorPanTab, EditorColorsTab, EditorCropTab, EditorRemoveTab, EditorExpandTab })
        {
            tool.IsEnabled = ready || (hasImage && tool == EditorPanTab && !editorBusy);
            tool.IsChecked = Equals(tool.Tag, editorTool);
        }
        editorRefreshingToolButtons = false;
        EditorOptions.Visibility = hasImage && editorOptionsOpen && !editorShowingOriginal ? Visibility.Visible : Visibility.Collapsed;
        EditorOverlay.IsHitTestVisible = ready && editorTool is "crop" or "remove";
        RefreshEditorZoomButtons();
        EditorApplyColors.IsEnabled = EditorRotate.IsEnabled = EditorExpandQuick.IsEnabled = ready;
        EditorApplyCrop.IsEnabled = ready && editorCrop.Width >= 0.01 && editorCrop.Height >= 0.01;
        EditorClearMask.IsEnabled = EditorRemoveQuick.IsEnabled = ready && hasMask;
        EditorRemoveAi.IsEnabled = ready && hasMask && retouchReason is null;
        EditorGenerate.IsEnabled = ready && generationReady && hasMask;
        EditorOutpaint.IsEnabled = ready && generationReady;
        EditorPrompt.IsEnabled = EditorAdvanced.IsEnabled = ready && generationReady;
        EditorGenerationHint.Text = E(generationReason ?? "model_ready");
        SetEditorTooltip(EditorGenerate, EditorGenerateArea, "generate", generationReason ?? (hasMask ? null : "remove_hint"));
        SetEditorTooltip(EditorRemoveAi, EditorRemoveAiArea, "similaris_ai", retouchReason ?? (hasMask ? null : "remove_hint"));
        SetEditorTooltip(EditorOutpaint, EditorOutpaintArea, "outpaint", generationReason);
        SetEditorTooltip(EditorAdvanced, EditorOptionsArea, "advanced", generationReason);
        EditorCancel.Visibility = EditorProgress.Visibility = editorCancellation is not null ? Visibility.Visible : Visibility.Collapsed;
        EditorCancel.IsEnabled = editorCancellation is { IsCancellationRequested: false };
        EditorProgress.IsIndeterminate = editorCancellation is not null;
    }

    private void SetEditorTooltip(Control control, Border area, string label, string? reason)
    {
        var message = reason is null ? string.Empty : E(reason);
        ToolTipService.SetToolTip(area, reason is null ? null : $"{E(label)}\n{message}");
        AutomationProperties.SetHelpText(control, message);
    }

    private void EditorTool_Changed(object sender, RoutedEventArgs e)
    {
        if (editorRefreshingToolButtons || sender is not Control { Tag: string tool })
            return;

        editorOptionsOpen = tool != "pan" && (tool != editorTool || !editorOptionsOpen);
        editorTool = tool;
        if (tool is "crop" or "remove" && editorSelectionTool != tool)
        {
            ClearEditorSelection();
            editorSelectionTool = tool;
        }

        EditorOptionsTitle.Text = E(tool);
        EditorColorsPanel.Visibility = tool == "colors" ? Visibility.Visible : Visibility.Collapsed;
        EditorCropPanel.Visibility = tool == "crop" ? Visibility.Visible : Visibility.Collapsed;
        EditorRemovePanel.Visibility = tool == "remove" ? Visibility.Visible : Visibility.Collapsed;
        EditorExpandPanel.Visibility = tool == "expand" ? Visibility.Visible : Visibility.Collapsed;
        EditorGenerationPanel.Visibility = tool is "remove" or "expand"
            ? Visibility.Visible : Visibility.Collapsed;
        DrawEditorSelection();
        RefreshEditorControls();
    }

    private void EditorCloseOptions_Click(object sender, RoutedEventArgs e)
    {
        editorOptionsOpen = false;
        RefreshEditorControls();
    }

    private async void EditorOpen_Click(object sender, RoutedEventArgs e)
    {
        await RunEditorActionAsync(async () =>
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            foreach (var extension in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff" })
                picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null || editorClosed)
                return;

            await ProcessEditorImageAsync("open", file.Path);
            EditorZoom.ChangeView(0, 0, 1, disableAnimation: true);
            editorSource = file.Path;
            editorOriginalPath = editorImagePath;
            foreach (var path in editorHistory)
                DeleteEditorFile(path);
            editorHistory.Clear();
        });
    }

    private async void EditorSave_Click(object sender, RoutedEventArgs e)
    {
        if (editorImagePath is not { } source)
            return;

        await RunEditorActionAsync(async () =>
        {
            var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(editorSource) + "-edit" };
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            picker.FileTypeChoices.Add("PNG", [".png"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null || editorClosed)
                return;
            if (string.Equals(file.Path, editorSource, StringComparison.OrdinalIgnoreCase))
            {
                SetEditorStatus("save_original");
                return;
            }

            using var output = await file.OpenTransactedWriteAsync();
            using (var destination = output.Stream.AsStreamForWrite())
            {
                destination.SetLength(0);
                await using var input = File.OpenRead(source);
                await input.CopyToAsync(destination);
                await destination.FlushAsync();
                await output.CommitAsync();
            }
            SetEditorStatus("saved");
        });
    }

    private async void EditorUndo_Click(object sender, RoutedEventArgs e)
    {
        await RunEditorActionAsync(async () =>
        {
            if (!editorHistory.TryPeek(out var previous) || editorImagePath is not { } current)
                return;
            await ShowEditorImageAsync(previous);
            editorHistory.Pop();
            if (current != editorOriginalPath)
                DeleteEditorFile(current);
            ClearEditorSelection();
            SetEditorStatus("ready");
        });
    }

    private async void EditorRestore_Click(object sender, RoutedEventArgs e)
    {
        await RunEditorActionAsync(async () =>
        {
            if (editorOriginalPath is not { } original || editorImagePath is not { } current || current == original)
                return;

            await ShowEditorImageAsync(original);
            editorHistory.Push(current);
            ClearEditorSelection();
            ResetEditorColorAdjustments();
            SetEditorStatus("restored");
        });
    }

    private async void EditorCompareOriginal_Click(object sender, RoutedEventArgs e)
    {
        var path = editorShowingOriginal ? editorImagePath : editorOriginalPath;
        if (path is null)
            return;

        await RunEditorActionAsync(async () =>
        {
            await ShowEditorPreviewAsync(path);
            editorShowingOriginal = !editorShowingOriginal;
            ClearEditorSelection();
            SetEditorStatus(editorShowingOriginal ? "original_preview" : "ready");
        });
    }

    private async void EditorApply_Click(object sender, RoutedEventArgs e)
    {
        if (editorImagePath is { } path && sender is Button { Tag: string operation })
            await RunEditorActionAsync(() => ProcessEditorImageAsync(operation, path));
    }

    private async Task RunEditorActionAsync(Func<Task> action)
    {
        if (editorBusy || editorClosed)
            return;

        editorBusy = true;
        RefreshEditorControls();
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            if (!editorClosed)
                SetEditorStatus("canceled");
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!editorClosed)
                SetEditorStatus("error");
        }
        finally
        {
            editorBusy = false;
            if (editorClosed)
                DeleteEditorWorkspace();
            else
                RefreshEditorControls();
        }
    }

    private async Task ProcessEditorImageAsync(string operation, string source)
    {
        var usesGeneration = operation is "generate" or "outpaint";
        var usesRetouch = operation == "remove_ai";
        if ((usesGeneration || usesRetouch) && !AiAvailable)
        {
            SetEditorStatus(AiUnavailableKey);
            return;
        }
        (string Engine, string Model)? generation = usesGeneration
            ? (AiModelInstallation.GenerationEngine, aiModels.ModelPath(AiModelInstallation.GenerationModel)) : null;
        var retouchModel = usesRetouch ? aiModels.ModelPath(AiModelInstallation.RetouchModel) : null;

        editorWorkspace ??= Directory.CreateTempSubdirectory("similaris-edit-").FullName;
        var job = Directory.CreateDirectory(Path.Combine(editorWorkspace, Guid.NewGuid().ToString("N"))).FullName;
        var result = Path.Combine(job, "output.png");
        var request = Path.Combine(job, "request.json");
        var final = Path.Combine(editorWorkspace, Guid.NewGuid().ToString("N") + ".png");
        var diagnostics = new Progress<Models.CoreProgressEvent>(entry => Debug.WriteLine(entry.Message));
        using var cancellation = new CancellationTokenSource();
        editorCancellation = cancellation;
        SetEditorStatus(usesGeneration ? "generating" : "working");
        RefreshEditorControls();
        try
        {
            var parameters = new
            {
                operation, source, output = result,
                brightness = EditorBrightness.Value, contrast = EditorContrast.Value,
                saturation = EditorSaturation.Value, temperature = EditorTemperature.Value, sharpness = EditorSharpness.Value,
                selection = new[] { editorCrop.Left, editorCrop.Top, editorCrop.Right, editorCrop.Bottom },
                strokes = editorStrokes.Select(stroke => new { radius = stroke.Radius, points = stroke.Points }),
                expansion = EditorExpansion.Value, direction = (EditorDirection.SelectedItem as ComboBoxItem)?.Tag ?? "all",
                engine = generation?.Engine, model = generation?.Model,
                retouch_model = retouchModel, prompt = EditorPrompt.Text, steps = NumberOr(EditorSteps, 16),
                guidance = double.IsFinite(EditorGuidance.Value) ? EditorGuidance.Value : 7,
                seed = NumberOr(EditorSeed, -1)
            };
            await File.WriteAllTextAsync(request, JsonSerializer.Serialize(parameters), cancellation.Token);
            var exitCode = await coreRunner.EditImageAsync(request, diagnostics, cancellation.Token);
            if (exitCode != 0 || !File.Exists(result))
                throw new InvalidOperationException($"Image editing failed with code {exitCode}.");
            File.Move(result, final);
            var previous = editorImagePath;
            await ShowEditorImageAsync(final);
            if (previous is not null)
            {
                if (operation == "open")
                    DeleteEditorFile(previous);
                else
                    editorHistory.Push(previous);
            }
            ClearEditorSelection();
            if (operation is "open" or "adjust")
                ResetEditorColorAdjustments();
            editorShowingOriginal = false;
            SetEditorStatus("ready");
        }
        finally
        {
            editorCancellation = null;
            if (editorImagePath != final)
                DeleteEditorFile(final);
            DeleteEditorDirectory(job);
        }
    }

    private void ResetEditorColorAdjustments()
    {
        foreach (var slider in new[] { EditorBrightness, EditorContrast, EditorSaturation, EditorTemperature, EditorSharpness })
            slider.Value = 0;
    }

    private static int NumberOr(NumberBox box, int fallback) => double.IsFinite(box.Value) ? (int)box.Value : fallback;

    private async Task ShowEditorImageAsync(string path)
    {
        await ShowEditorPreviewAsync(path);
        editorImagePath = path;
    }

    private async Task ShowEditorPreviewAsync(string path)
    {
        const int previewPixelLimit = 4096;
        var preview = new BitmapImage();
        using var stream = File.OpenRead(path);
        using var source = stream.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(source);
        if (decoder.PixelWidth >= decoder.PixelHeight && decoder.PixelWidth > previewPixelLimit)
            preview.DecodePixelWidth = previewPixelLimit;
        else if (decoder.PixelHeight > previewPixelLimit)
            preview.DecodePixelHeight = previewPixelLimit;
        source.Seek(0);
        await preview.SetSourceAsync(source);
        if (editorClosed)
            throw new OperationCanceledException();
        EditorImage.Source = preview;
        LayoutEditorPreview();
    }

    private void EditorCancel_Click(object sender, RoutedEventArgs e)
    {
        editorCancellation?.Cancel();
        RefreshEditorControls();
    }

    private void CloseEditor()
    {
        editorClosed = true;
        editorCancellation?.Cancel();
        if (!editorBusy)
            DeleteEditorWorkspace();
    }

    private void DeleteEditorWorkspace()
    {
        if (editorWorkspace is { } path)
            DeleteEditorDirectory(path);
    }

    private static void DeleteEditorFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException error) { Debug.WriteLine(error); }
        catch (UnauthorizedAccessException error) { Debug.WriteLine(error); }
    }

    private static void DeleteEditorDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException error) { Debug.WriteLine(error); }
        catch (UnauthorizedAccessException error) { Debug.WriteLine(error); }
    }

    private Point EditorPoint(PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(EditorOverlay).Position;
        return new Point(Math.Clamp(position.X / EditorSurface.Width, 0, 1),
            Math.Clamp(position.Y / EditorSurface.Height, 0, 1));
    }

    private void EditorOverlay_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(EditorOverlay);
        if (editorBusy || editorPointer is not null || editorTool is not ("crop" or "remove") ||
            pointer.PointerDeviceType == PointerDeviceType.Touch ||
            !pointer.Properties.IsLeftButtonPressed || !EditorOverlay.CapturePointer(e.Pointer))
            return;

        if (pointer.PointerDeviceType == PointerDeviceType.Pen)
            EditorOverlay.CancelDirectManipulations();
        editorPointer = e.Pointer.PointerId;
        editorSelectionStart = EditorPoint(e);
        if (editorTool == "remove")
        {
            editorStroke = new EditorStroke(EditorBrushSize.Value / 200,
                [[editorSelectionStart.X, editorSelectionStart.Y]]);
            editorStrokes.Add(editorStroke);
        }
        else
        {
            editorCrop = default;
        }
        DrawEditorSelection();
        e.Handled = true;
    }

    private void EditorOverlay_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (editorPointer != e.Pointer.PointerId)
            return;

        UpdateEditorSelection(EditorPoint(e));
        e.Handled = true;
    }

    private void EditorOverlay_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (editorPointer != e.Pointer.PointerId)
            return;

        UpdateEditorSelection(EditorPoint(e));
        EditorOverlay.ReleasePointerCapture(e.Pointer);
        FinishEditorSelection();
        e.Handled = true;
    }

    private void EditorOverlay_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (editorPointer == e.Pointer.PointerId)
            FinishEditorSelection();
    }

    private void UpdateEditorSelection(Point point)
    {
        if (editorStroke is { } stroke)
            stroke.Points.Add([point.X, point.Y]);
        else
            editorCrop = new Rect(editorSelectionStart, point);
        DrawEditorSelection();
    }

    private void FinishEditorSelection()
    {
        editorPointer = null;
        editorStroke = null;
        RefreshEditorControls();
    }

    private void EditorClearMask_Click(object sender, RoutedEventArgs e)
    {
        ClearEditorSelection();
        RefreshEditorControls();
    }

    private void ClearEditorSelection()
    {
        editorPointer = null;
        editorStroke = null;
        EditorOverlay.ReleasePointerCaptures();
        editorCrop = default;
        editorStrokes.Clear();
        EditorOverlay.Children.Clear();
    }

    private void DrawEditorSelection()
    {
        EditorOverlay.Children.Clear();
        var width = EditorSurface.Width;
        var height = EditorSurface.Height;
        if (!double.IsFinite(width) || !double.IsFinite(height))
            return;
        EditorOverlay.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) };
        if (editorTool is "pan" or "crop" && editorCrop.Width > 0 && editorCrop.Height > 0)
        {
            var outline = new Rectangle
            {
                Width = editorCrop.Width * width, Height = editorCrop.Height * height,
                Stroke = new SolidColorBrush(Colors.DeepSkyBlue), StrokeThickness = 2,
                Fill = new SolidColorBrush(ColorHelper.FromArgb(48, 0, 160, 255))
            };
            Canvas.SetLeft(outline, editorCrop.Left * width);
            Canvas.SetTop(outline, editorCrop.Top * height);
            EditorOverlay.Children.Add(outline);
        }
        if (editorTool is not ("pan" or "remove"))
            return;

        var brush = new SolidColorBrush(ColorHelper.FromArgb(150, 255, 80, 90));
        foreach (var stroke in editorStrokes)
        {
            var radius = stroke.Radius * Math.Min(width, height);
            var line = new Polyline
            {
                Stroke = brush, StrokeThickness = radius * 2, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            foreach (var point in stroke.Points)
                line.Points.Add(new Point(point[0] * width, point[1] * height));
            EditorOverlay.Children.Add(line);
            if (stroke.Points.Count <= 2 && stroke.Points[0].SequenceEqual(stroke.Points[^1]))
            {
                var dot = new Ellipse { Width = radius * 2, Height = radius * 2, Fill = brush };
                Canvas.SetLeft(dot, stroke.Points[0][0] * width - radius);
                Canvas.SetTop(dot, stroke.Points[0][1] * height - radius);
                EditorOverlay.Children.Add(dot);
            }
        }
    }
}
