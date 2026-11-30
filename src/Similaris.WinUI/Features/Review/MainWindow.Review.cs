using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Similaris.WinUI.Models;
using System.Runtime.InteropServices;

namespace Similaris.WinUI;

public sealed partial class MainWindow
{
    private sealed record ReviewPhoto(string Path, string Hash, int Width, int Height, long Bytes);
    private sealed record ReviewInventory(List<List<ReviewPhoto>> Groups, List<ReviewPhoto> Photos);

    private async Task ReviewPhotosAsync(CoreOperationRequest request)
    {
        var destination = request.OutputFolder;
        var content = await File.ReadAllTextAsync(request.ReviewManifest!);
        var inventory = request.RenamePrefix is null
            ? new ReviewInventory(JsonSerializer.Deserialize<List<List<ReviewPhoto>>>(content) ?? throw new InvalidDataException(), [])
            : JsonSerializer.Deserialize<ReviewInventory>(content) ?? throw new InvalidDataException();
        var rename = inventory.Photos.Count > 0;
        var groups = inventory.Groups;
        var pairs = groups.SelectMany(group => group.Skip(1).Select((next, index) =>
            (First: group[0], Next: next, StartsGroup: index == 0))).ToList();
        if (pairs.Count == 0 && !rename)
        {
            ShowStatus(T("completed"), T("empty"), InfoBarSeverity.Success);
            return;
        }

        var history = new List<(ReviewPhoto Left, ReviewPhoto? Keep, ReviewPhoto? Discard)>();
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.ActualTheme,
            CloseButtonStyle = (Style)RootGrid.Resources["ReviewCloseButtonStyle"],
            PrimaryButtonText = T(destination is null ? "apply_review" : "move_review"),
            CloseButtonText = T("cancel_review")
        };
        if (destination is null && !rename)
            dialog.PrimaryButtonStyle = (Style)RootGrid.Resources["ReviewRecycleButtonStyle"];
        var panel = new StackPanel { Spacing = 12 };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var cards = new Grid { ColumnSpacing = 8, MinHeight = 280 };
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var undo = new Button();
        SetAction(undo, Symbol.Undo, T("undo_review"));
        var skip = new Button();
        SetAction(skip, Symbol.Next, T("both"));
        controls.Children.Add(undo);
        controls.Children.Add(skip);
        panel.Children.Add(hint);
        panel.Children.Add(cards);
        panel.Children.Add(controls);
        dialog.Content = panel;

        var previews = new Dictionary<ReviewPhoto, Task<BitmapImage?>>();
        Task<BitmapImage?> Preview(ReviewPhoto photo)
        {
            if (!previews.TryGetValue(photo, out var task))
                previews[photo] = task = LoadPreviewAsync(photo);
            return task;
        }

        async Task RenderPairAsync()
        {
            var position = history.Count;
            cards.Visibility = position == pairs.Count ? Visibility.Collapsed : Visibility.Visible;
            foreach (Button card in cards.Children) card.IsEnabled = false;
            undo.IsEnabled = skip.IsEnabled = false;
            dialog.IsPrimaryButtonEnabled = false;
            try
            {

                var done = position == pairs.Count;
                skip.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
                var hasDiscard = history.Any(action => action.Discard is not null);
                dialog.Title = done ? T(pairs.Count == 0 ? "empty" : "review_done") : $"{T("pair")} {position + 1} / {pairs.Count}";
                hint.Text = done
                    ? string.Format(T(destination is null ? "pending_review" : "pending_move_review"),
                        history.Count(x => x.Discard != null), destination)
                    : T("compare_hint");
                if (rename && done)
                {
                    var renameHint = string.Format(T("rename_after_review"), request.RenamePrefix);
                    hint.Text = hasDiscard ? hint.Text + Environment.NewLine + renameHint : renameHint;
                    dialog.PrimaryButtonText = T(hasDiscard ? "apply_and_rename" : "rename_action");
                }
                if (!done)
                {
                    var pair = pairs[position];
                    var left = pair.StartsGroup ? pair.First : history[^1].Keep ?? history[^1].Left;
                    var right = pair.Next;
                    var following = position + 1 < pairs.Count ? pairs[position + 1].Next : null;
                    foreach (var cached in previews.Keys.Where(p => p != left && p != right && p != following).ToArray())
                        previews.Remove(cached);
                    var images = await Task.WhenAll(Preview(left), Preview(right));
                    var leftCard = PhotoCard(left, images[0]);
                    var rightCard = PhotoCard(right, images[1]);
                    cards.Children.Clear();
                    leftCard.IsEnabled = rightCard.IsEnabled = leftCard.IsEnabled && rightCard.IsEnabled;
                    leftCard.Click += async (_, _) =>
                    {
                        history.Add((left, left, right));
                        await RenderPairAsync();
                    };
                    rightCard.Click += async (_, _) =>
                    {
                        history.Add((left, right, left));
                        await RenderPairAsync();
                    };
                    Grid.SetColumn(rightCard, 1);
                    cards.Children.Add(leftCard);
                    cards.Children.Add(rightCard);
                    skip.Tag = left;
                    if (following != null) _ = Preview(following);
                }
            }
            finally
            {
                undo.Visibility = pairs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                undo.IsEnabled = position > 0;
                skip.IsEnabled = true;
                dialog.IsPrimaryButtonEnabled = rename
                    ? position == pairs.Count
                    : history.Any(x => x.Discard != null);
            }
        }

        undo.Click += async (_, _) =>
        {
            history.RemoveAt(history.Count - 1);
            await RenderPairAsync();
        };
        skip.Click += async (_, _) =>
        {
            history.Add(((ReviewPhoto)skip.Tag, null, null));
            await RenderPairAsync();
        };
        var firstPair = RenderPairAsync();
        var pendingDialog = dialog.ShowAsync();
        await firstPair;
        var result = await pendingDialog;
        if (result != ContentDialogResult.Primary)
            return;

        var applied = 0;
        var failed = 0;
        foreach (var action in history)
        {
            if (action.Keep is not {} keep || action.Discard is not {} discard) continue;
            try
            {
                using var keptStream = File.OpenRead(keep.Path);
                await VerifyPhotoAsync(keep, keptStream);
                using (var stream = File.OpenRead(discard.Path))
                    await VerifyPhotoAsync(discard, stream);
                if (destination is null)
                    RecyclePhoto(discard.Path);
                else
                    MoveReviewedPhoto(discard.Path, destination);
                applied++;
            }
            catch (Exception error)
            {
                failed++;
                AppendLog(error.Message, isError: true);
            }
        }

        var summary = $"{T(destination is null ? "recycled" : "moved_review")}: {applied}";
        if (rename)
        {
            var discarded = history.Where(action => action.Discard is not null)
                .Select(action => action.Discard!.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var (renamed, renameErrors) = await RenameReviewedPhotosAsync(request, inventory.Photos, discarded);
            failed += renameErrors;
            var renameSummary = string.Format(T("renamed_review"), renamed);
            summary = history.Any(action => action.Discard is not null) ? summary + " · " + renameSummary : renameSummary;
        }
        ShowStatus(T(failed > 0 ? "completed_errors" : "completed"), summary,
                   failed > 0 ? InfoBarSeverity.Error : InfoBarSeverity.Success);
    }

    private async Task<(int Renamed, int Errors)> RenameReviewedPhotosAsync(
        CoreOperationRequest request, List<ReviewPhoto> photos, HashSet<string> discarded)
    {
        var files = new List<string>();
        var errors = 0;
        foreach (var photo in photos.Where(photo => !discarded.Contains(photo.Path)))
        {
            try
            {
                using var stream = File.OpenRead(photo.Path);
                await VerifyPhotoAsync(photo, stream);
                files.Add(photo.Path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                errors++;
                AppendLog(error.Message, isError: true);
            }
        }
        if (files.Count == 0)
            return (0, errors);

        var fileList = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(fileList, JsonSerializer.Serialize(files));
            var rename = request with
            {
                Operation = CoreOperation.Rename, SourceFiles = [], OutputFolder = null,
                ReviewManifest = null, RenameFileList = fileList
            };
            var progress = new Progress<CoreProgressEvent>(entry => AppendLog(entry.Message, entry.IsError));
            if (await coreRunner.RunAsync(rename, progress, CancellationToken.None) != 0)
                return (0, errors + 1);
            if (request.SourceFiles.Count > 0 && selectedSourceFiles.SequenceEqual(request.SourceFiles))
            {
                selectedSourceFiles.Clear();
                SourcePathBox.Text = string.Empty;
            }
            return (files.Count, errors);
        }
        finally
        {
            File.Delete(fileList);
        }
    }

    private static void MoveReviewedPhoto(string path, string folder)
    {
        var targetFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), targetFolder, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"The photo is already in the destination folder: {path}");

        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (int index = 1; ; index++)
        {
            var target = Path.Combine(targetFolder, index == 1 ? name + extension : $"{name} ({index}){extension}");
            try
            {
                File.Move(path, target, overwrite: false);
                return;
            }
            catch (IOException) when (File.Exists(target))
            {
            }
        }
    }

    // FOFX_RECYCLEONDELETE asks the Windows Shell for a recycle operation.
    // EARLYFAIL prevents silent continuation if the Shell cannot complete it.
    private static void RecyclePhoto(string path)
    {
        var operationType = Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true)!;
        var operation = (IFileOperation)Activator.CreateInstance(operationType)!;
        try
        {
            operation.SetOperationFlags(0x00080000 | 0x00100000 | 0x0004 | 0x0010 | 0x0400);
            var itemId = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId, out var item);
            try
            {
                operation.DeleteItem(item, IntPtr.Zero);
                operation.PerformOperations();
                operation.GetAnyOperationsAborted(out var aborted);
                if (aborted || File.Exists(path)) throw new IOException(path);
            }
            finally { Marshal.Release(item); }
        }
        finally { Marshal.ReleaseComObject(operation); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IntPtr item);

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IntPtr sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(IntPtr message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, IntPtr name, IntPtr sink);
        void RenameItems(IntPtr items, IntPtr name);
        void MoveItem(IntPtr item, IntPtr destination, IntPtr name, IntPtr sink);
        void MoveItems(IntPtr items, IntPtr destination);
        void CopyItem(IntPtr item, IntPtr destination, IntPtr name, IntPtr sink);
        void CopyItems(IntPtr items, IntPtr destination);
        void DeleteItem(IntPtr item, IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr destination, uint attributes, IntPtr name, IntPtr template, IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    private async Task VerifyPhotoAsync(ReviewPhoto photo, Stream stream)
    {
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream));
        if (!digest.Equals(photo.Hash, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"{T("changed")}: {photo.Path}");
    }

    private static async Task<BitmapImage?> LoadPreviewAsync(ReviewPhoto photo)
    {
        try
        {
            using var stream = File.OpenRead(photo.Path);
            using var source = stream.AsRandomAccessStream();
            var bitmap = new BitmapImage();
            if (photo.Width >= photo.Height) bitmap.DecodePixelWidth = 650;
            else bitmap.DecodePixelHeight = 650;
            await bitmap.SetSourceAsync(source);
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private Button PhotoCard(ReviewPhoto photo, BitmapImage? bitmap)
    {
        var panel = new StackPanel { Spacing = 6 };
        var button = new Button { Content = panel, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, IsEnabled = bitmap != null };
        if (bitmap == null)
            panel.Children.Add(new TextBlock { Text = T("preview"), TextWrapping = TextWrapping.Wrap });
        else
            panel.Children.Add(new Image { Source = bitmap, Height = 210, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform });
        panel.Children.Add(new TextBlock { Text = Path.GetFileName(photo.Path), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = $"{photo.Width} × {photo.Height} · {photo.Bytes / 1024.0:N0} KB" });
        ToolTipService.SetToolTip(button, photo.Path);
        return button;
    }
}
