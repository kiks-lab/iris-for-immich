using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Iris;

public sealed partial class UploadsView : UserControl
{
    public UploadsView()
    {
        InitializeComponent();
        List.ItemsSource = Uploader.Items;
        Loaded += (_, _) => { Uploader.Changed += Refresh; Refresh(); };
        Unloaded += (_, _) => Uploader.Changed -= Refresh;
    }

    void Refresh()
    {
        NoteBar.Message = Uploader.Note ?? "";
        NoteBar.IsOpen = Uploader.Note is not null;
        SkippedBar.Message = Uploader.Skipped ?? "";
        SkippedBar.IsOpen = Uploader.Skipped is not null;
        RetryButton.Visibility = Uploader.Items.Any(i => i.Failed) ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnRetry(object sender, RoutedEventArgs e) => Uploader.Retry();

    async void OnPickFiles(object sender, RoutedEventArgs e) => Uploader.Add(await Transfer.PickFilesAsync());

    async void OnPickFolder(object sender, RoutedEventArgs e)
    {
        if (await Transfer.PickFolderAsync() is string folder) Uploader.Add([folder]);
    }

    void OnClearDone(object sender, RoutedEventArgs e) => Uploader.ClearDone();

    // Clic droit (ou touche Menu) sur un fichier de la liste.
    void OnItemMenu(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
    {
        if ((e.OriginalSource is ListViewItem row ? row.Content : (e.OriginalSource as FrameworkElement)?.DataContext) is not UploadItem item) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        if (item.AssetId is string id && item.Status != UploadItem.InTrash) Menus.Add(menu.Items, Tr("Voir dans la photothèque", "Show in library"), "\uE8B9", () => FriseView.RequestShowInTimeline(id));
        if (File.Exists(item.FilePath)) Menus.Add(menu.Items, Tr("Montrer dans l'Explorateur", "Show in File Explorer"), "\uEC50", () => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{item.FilePath}\""));
        if (item.Removable) Menus.Add(menu.Items, item.Done || item.Failed ? Tr("Retirer de la liste", "Remove from list") : Tr("Ne pas envoyer", "Don't upload"), "\uE711", () => Uploader.Remove(item));
        if (menu.Items.Count == 0) return;
        var target = (FrameworkElement)e.OriginalSource;
        if (e.TryGetPosition(target, out var at)) menu.ShowAt(target, at); else menu.ShowAt(target);
    }

    void OnSkippedClosed(InfoBar sender, object args) => Uploader.Skipped = null;

    // Une photo envoyée : on la montre à sa date dans la photothèque. À la corbeille : on propose de l'en sortir.
    async void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not UploadItem { AssetId: string id } item) return;
        if (item.Status == UploadItem.InTrash)
        {
            if (!await Dialogs.ConfirmAsync(Tr("La sortir de la corbeille ?", "Take it out of the trash?"), Tr("Cette photo est déjà dans Immich, mais à la corbeille : elle y serait effacée pour de bon au bout de 30 jours.", "This photo is already in Immich, but in the trash: it would be permanently deleted there after 30 days."), Tr("Restaurer", "Restore"))) return;
            try { await Immich.Current!.RestoreAsync([id]); item.Status = UploadItem.AlreadyThere; }
            catch (Exception ex) { await Dialogs.ErrorAsync(ex); return; }
        }
        FriseView.RequestShowInTimeline(id);
    }
}
