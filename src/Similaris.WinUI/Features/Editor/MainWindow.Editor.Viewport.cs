using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace Similaris.WinUI;

public sealed partial class MainWindow
{
    private uint? editorPanPointer;
    private Point editorPanOrigin;
    private double editorPanHorizontalOffset;
    private double editorPanVerticalOffset;

    private void EditorWorkspace_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        var overlay = width < 740;
        Grid.SetColumn(EditorOptions, overlay ? 0 : 1);
        EditorOptions.HorizontalAlignment = HorizontalAlignment.Right;
        EditorOptions.Width = Math.Clamp(width - 70, 120, 290);
    }

    private void EditorPreview_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutEditorPreview();

    private void LayoutEditorPreview()
    {
        if (EditorImage.Source is not BitmapImage { PixelWidth: > 0, PixelHeight: > 0 } image ||
            EditorPreview.ActualWidth <= 0 || EditorPreview.ActualHeight <= 0)
            return;

        EditorStage.Width = EditorPreview.ActualWidth;
        EditorStage.Height = EditorPreview.ActualHeight;
        var scale = Math.Min(EditorStage.Width / image.PixelWidth, EditorStage.Height / image.PixelHeight);
        EditorSurface.Width = image.PixelWidth * scale;
        EditorSurface.Height = image.PixelHeight * scale;
        DrawEditorSelection();
    }

    private void EditorZoom_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e) => RefreshEditorZoomButtons();

    private void RefreshEditorZoomButtons()
    {
        if (EditorZoomIn is null)
            return;

        var hasPreview = editorImagePath is not null;
        EditorZoomIn.IsEnabled = hasPreview && EditorZoom.ZoomFactor < EditorZoom.MaxZoomFactor;
        EditorZoomOut.IsEnabled = EditorFit.IsEnabled = hasPreview && EditorZoom.ZoomFactor > EditorZoom.MinZoomFactor;
    }

    private void EditorZoom_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string action })
            return;

        if (action == "fit")
        {
            EditorZoom.ChangeView(0, 0, EditorZoom.MinZoomFactor, disableAnimation: true);
            return;
        }

        var center = new Point(EditorZoom.ViewportWidth / 2, EditorZoom.ViewportHeight / 2);
        ZoomEditor(action == "in" ? 1.25 : 0.8, center);
    }

    private void EditorStage_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(EditorZoom);
        if (point.Properties.IsHorizontalMouseWheel)
            return;

        e.Handled = true;
        if (editorPointer is null && editorPanPointer is null)
            ZoomEditor(Math.Pow(1.25, point.Properties.MouseWheelDelta / 120.0), point.Position);
    }

    private void ZoomEditor(double multiplier, Point anchor)
    {
        var previous = EditorZoom.ZoomFactor;
        var target = (float)Math.Clamp(previous * multiplier, EditorZoom.MinZoomFactor, EditorZoom.MaxZoomFactor);
        if (target == previous || !double.IsFinite(EditorStage.Width) || !double.IsFinite(EditorStage.Height))
            return;

        // The stage is viewport-sized at 1×. Keep the same stage point beneath the pointer.
        var ratio = target / previous;
        var x = Math.Clamp((EditorZoom.HorizontalOffset + anchor.X) * ratio - anchor.X,
            0, Math.Max(0, EditorStage.Width * target - EditorZoom.ViewportWidth));
        var y = Math.Clamp((EditorZoom.VerticalOffset + anchor.Y) * ratio - anchor.Y,
            0, Math.Max(0, EditorStage.Height * target - EditorZoom.ViewportHeight));
        EditorZoom.ChangeView(x, y, target, disableAnimation: true);
    }

    private void EditorStage_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(EditorZoom);
        if (point.PointerDeviceType != PointerDeviceType.Mouse || editorPanPointer is not null ||
            editorPointer is not null || EditorZoom.ZoomFactor <= EditorZoom.MinZoomFactor ||
            (!point.Properties.IsMiddleButtonPressed && !((editorTool == "pan" || editorShowingOriginal) && point.Properties.IsLeftButtonPressed)) ||
            !EditorStage.CapturePointer(e.Pointer))
            return;

        editorPanPointer = e.Pointer.PointerId;
        editorPanOrigin = point.Position;
        editorPanHorizontalOffset = EditorZoom.HorizontalOffset;
        editorPanVerticalOffset = EditorZoom.VerticalOffset;
        e.Handled = true;
    }

    private void EditorStage_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (editorPanPointer != e.Pointer.PointerId)
            return;

        var point = e.GetCurrentPoint(EditorZoom).Position;
        var x = Math.Clamp(editorPanHorizontalOffset + editorPanOrigin.X - point.X, 0, EditorZoom.ScrollableWidth);
        var y = Math.Clamp(editorPanVerticalOffset + editorPanOrigin.Y - point.Y, 0, EditorZoom.ScrollableHeight);
        EditorZoom.ChangeView(x, y, null, disableAnimation: true);
        e.Handled = true;
    }

    private void EditorStage_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (editorPanPointer != e.Pointer.PointerId)
            return;

        editorPanPointer = null;
        EditorStage.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void EditorStage_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (editorPanPointer == e.Pointer.PointerId)
            editorPanPointer = null;
    }
}
