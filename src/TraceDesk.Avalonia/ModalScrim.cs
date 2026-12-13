using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Platform.Storage;

namespace TraceDesk.Avalonia;

internal sealed class ModalScrim : Border
{
    private int openDialogs;

    private ModalScrim(Control content)
    {
        IsHitTestVisible = false;
        if (content is WindowChrome chrome) this.Bind(CornerRadiusProperty, chrome.GetObservable(CornerRadiusProperty));
        this.Bind(BackgroundProperty, new DynamicResourceExtension("ModalScrimBrush"));
        AdornerLayer.SetAdornedElement(this, content);
    }

    internal static async Task<T> ShowAsync<T>(TopLevel owner, Func<Task<T>> show)
    {
        if (owner.Content is not Control content || AdornerLayer.GetAdornerLayer(content) is not { } layer)
            return await show();

        // Share one layer per owner, even when two dialogs close out of order.
        var scrim = layer.Children.OfType<ModalScrim>().FirstOrDefault() ?? new ModalScrim(content);
        if (scrim.openDialogs++ == 0) layer.Children.Add(scrim);
        try { return await show(); }
        finally
        {
            if (--scrim.openDialogs == 0) layer.Children.Remove(scrim);
        }
    }
}

internal static class ModalPickers
{
    internal static Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(this TopLevel owner, FilePickerOpenOptions options) =>
        ModalScrim.ShowAsync(owner, () => owner.StorageProvider.OpenFilePickerAsync(options));

    internal static Task<IStorageFile?> SaveFilePickerAsync(this TopLevel owner, FilePickerSaveOptions options) =>
        ModalScrim.ShowAsync(owner, () => owner.StorageProvider.SaveFilePickerAsync(options));

    internal static Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(this TopLevel owner, FolderPickerOpenOptions options) =>
        ModalScrim.ShowAsync(owner, () => owner.StorageProvider.OpenFolderPickerAsync(options));
}
