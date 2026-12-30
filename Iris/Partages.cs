using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Iris;

/// Créer un lien de partage, pareil partout : on montre ce qui part, on demande les réglages, et le lien est copié.
/// Rend le lien, ou null (annulé, ou raté : c'est déjà dit).
static class Partage
{
    public static Task<string?> PhotosAsync(IReadOnlyCollection<string> ids) =>
        LinkAsync(ids.Count == 1 ? "1 photo" : $"{ids.Count} photos", ids, ids.Count,
            ids.Count == 1 ? "Toute personne qui a le lien voit cette photo" : "Toute personne qui a le lien voit ces photos",
            (api, o) => api.ShareLinkAsync(ids, o));

    /// count 0 : nombre inconnu.
    public static Task<string?> AlbumAsync(string id, string name, int count, IEnumerable<string> photos) =>
        LinkAsync($"Album « {name} »" + count switch { 0 => "", 1 => " · 1 élément", _ => $" · {count} éléments" }, photos, count,
            "Toute personne qui a le lien voit cet album, même les photos ajoutées plus tard",
            (api, o) => api.ShareAlbumAsync(id, o));

    static async Task<string?> LinkAsync(string what, IEnumerable<string> photos, int count, string who, Func<Immich, ShareOptions, Task<string>> create)
    {
        if (await Dialogs.ShareOptionsAsync(Preview(what, photos, count), who + ", sans pouvoir rien envoyer ni modifier. Le lien est copié : colle-le dans un message.") is not { } o) return null;
        try
        {
            var url = await create(Immich.Current!, o);
            Copy(url);
            return url;
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); return null; }
    }

    public static void Copy(string url)
    {
        var data = new DataPackage();
        data.SetText(url);
        Clipboard.SetContent(data);
    }

    /// Les premières photos en petit, combien il y en a d'autres, et ce que c'est.
    public static StackPanel Preview(string what, IEnumerable<string> photos, int count)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var shown = photos.Take(5).ToList();
        foreach (var id in shown)
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            row.Children.Add(new Border { Width = 60, Height = 60, CornerRadius = new CornerRadius(6), Child = image,
                Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"] });
            _ = SharesView.Thumb(image, id);
        }
        if (count > shown.Count && shown.Count > 0) row.Children.Add(new TextBlock { Text = $"+ {count - shown.Count}", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
        var stack = new StackPanel { Spacing = 8 };
        if (shown.Count > 0) stack.Children.Add(row);
        stack.Children.Add(new TextBlock { Text = what, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        return stack;
    }
}

/// Page Partages : tous les liens de partage du compte (photos ou albums), avec copier, ouvrir, modifier, révoquer,
/// et la création d'un lien pour un album. Pour des photos : les cocher, puis clic droit → Partager.
public sealed partial class SharesView : Grid
{
    static readonly CultureInfo Fr = new("fr-FR");
    readonly TextBlock count = new() { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4), Opacity = 0.7 };
    readonly StackPanel list = new() { Spacing = 10, Margin = new Thickness(28, 0, 28, 28) };
    readonly ProgressRing ring = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly InfoBar message = new() { IsClosable = true, Margin = new Thickness(28, 0, 28, 8) };

    public SharesView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(28, 20, 28, 4) };
        header.Children.Add(new TextBlock { Text = "Partages", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] });
        header.Children.Add(count);
        var album = new Button { Content = "Partager un album…", VerticalAlignment = VerticalAlignment.Bottom };
        album.Click += async (_, _) => await ShareAlbumAsync();
        header.Children.Add(album);
        var refresh = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Bottom, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        ToolTipService.SetToolTip(refresh, "Rafraîchir");
        refresh.Click += async (_, _) => await LoadAsync();
        header.Children.Add(refresh);
        Children.Add(header);
        var help = new TextBlock
        {
            Text = "Pour partager des photos : coche-les dans la photothèque, puis clic droit → « Partager par un lien… ». Pour un album : « Partager l'album… », en haut de l'album. Révoquer un lien le rend inutilisable tout de suite.",
            Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 0, 28, 12),
        };
        SetRow(help, 1);
        Children.Add(help);
        var scroller = new ScrollViewer { Content = list };
        SetRow(scroller, 2);
        SetRow(ring, 2);
        SetRow(message, 2);
        message.VerticalAlignment = VerticalAlignment.Top;
        Children.Add(scroller);
        Children.Add(ring);
        Children.Add(message);
        CardsView.OnF5(this, () => _ = LoadAsync());
    }

    void Say(InfoBarSeverity severity, string text)
    {
        message.Severity = severity;
        message.Message = text;
        message.IsOpen = true;
    }

    public async Task LoadAsync()
    {
        ring.IsActive = list.Children.Count == 0;
        try
        {
            var api = Immich.Current!;
            await api.ConnectAsync();
            var links = (await api.SharedLinksAsync()).OrderByDescending(l => l.CreatedAt, StringComparer.Ordinal).ToList();
            list.Children.Clear();
            count.Text = links.Count switch { 0 => "Aucun lien", 1 => "1 lien", var n => $"{n} liens" };
            if (links.Count == 0)
                list.Children.Add(new TextBlock { Text = "Aucun lien de partage pour l'instant.", Opacity = 0.6 });
            foreach (var link in links) list.Children.Add(Row(api, link));
        }
        catch (Exception ex)
        {
            if (await MainWindow.Instance.LeaveIfExpiredAsync(ex)) return;
            Say(InfoBarSeverity.Error, ex is IrisException ? ex.Message : "Impossible de charger les partages. " + Erreur.Text(ex));
        }
        finally { ring.IsActive = false; }
    }

    static string Date(string iso) =>
        DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.ToLocalTime().ToString("d MMMM yyyy", Fr) : iso;

    // Ce que montre un lien, assez précis pour ne pas confondre deux liens : l'album, le nom de la photo, ou les dates des photos.
    static string What(SharedLinkInfo link)
    {
        if (link.Album is { } album) return $"Album « {album.AlbumName} »";
        var photos = link.Assets ?? [];
        if (photos.Length == 1) return (photos[0].Type == "VIDEO" ? "1 vidéo" : "1 photo") + (photos[0].OriginalFileName is { Length: > 0 } name ? " : " + name : "");
        var days = photos.Select(p => p.LocalDateTime).Where(d => d is { Length: >= 10 }).Select(d => d[..10]).Order(StringComparer.Ordinal).ToList();
        if (days.Count == 0) return photos.Length == 0 ? "Aucune photo" : $"{photos.Length} photos";
        static string Day(string d) => DateTime.Parse(d, CultureInfo.InvariantCulture).ToString("d MMMM yyyy", Fr);
        return $"{photos.Length} photos" + (days[0] == days[^1] ? $" du {Day(days[0])}" : $", du {Day(days[0])} au {Day(days[^1])}");
    }

    FrameworkElement Row(Immich api, SharedLinkInfo link)
    {
        var url = api.ShareUrl(link.Key, link.Slug);
        var described = !string.IsNullOrWhiteSpace(link.Description);
        var title = described ? link.Description! : What(link);
        var expired = link.ExpiresAt is string e && DateTimeOffset.TryParse(e, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end) && end < DateTimeOffset.Now;
        var details = string.Join(" · ", new[]
        {
            described ? What(link) : null,
            "créé le " + Date(link.CreatedAt),
            link.ExpiresAt is string x ? (expired ? "expiré le " : "expire le ") + Date(x) : "sans date de fin",
            string.IsNullOrEmpty(link.Password) ? "sans mot de passe" : "avec mot de passe",
            link.AllowUpload ? "les visiteurs peuvent envoyer des fichiers (Modifier… pour l'enlever)" : null,
        }.Where(d => d is not null));

        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(10), CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cover = new Image { Stretch = Stretch.UniformToFill };
        grid.Children.Add(new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(6), Child = cover,
            Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"] });
        if ((link.Album?.AlbumThumbnailAssetId ?? link.Assets?.FirstOrDefault()?.Id) is string coverId) _ = Thumb(cover, coverId);

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var detailText = new TextBlock { Text = details, FontSize = 12, Opacity = expired ? 1 : 0.7, TextWrapping = TextWrapping.Wrap };
        if (expired) detailText.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        text.Children.Add(detailText);
        text.Children.Add(new TextBlock { Text = url, FontSize = 12, Opacity = 0.55, IsTextSelectionEnabled = true, TextTrimming = TextTrimming.CharacterEllipsis });
        SetColumn(text, 1);
        grid.Children.Add(text);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var menu = new MenuFlyout(); // clic droit : les mêmes choix
        void Act(string label, string glyph, Action click)
        {
            var b = new Button { Content = label };
            b.Click += (_, _) => click();
            buttons.Children.Add(b);
            Menus.Add(menu.Items, label, glyph, click);
        }
        Act("Copier le lien", "\uE8C8", () => Copy(url));
        Act("Ouvrir", "\uE8A7", async () => { if (await Dialogs.TrustAsync(url)) await Windows.System.Launcher.LaunchUriAsync(new Uri(url)); });
        Act("Modifier…", "\uE70F", () => _ = EditAsync(link));
        Act("Révoquer", "\uE74D", () => _ = RevokeAsync(link, title, details + "\n" + url));
        SetColumn(buttons, 2);
        grid.Children.Add(buttons);
        grid.ContextFlyout = menu;
        return grid;
    }

    internal static async Task Thumb(Image target, string id)
    {
        try { target.Source = await Thumbs.ToBitmapAsync(await Thumbs.GetAsync(id, default)); }
        catch (Exception) { } // pas de vignette : la case grise reste
    }

    void Copy(string url)
    {
        Partage.Copy(url);
        Say(InfoBarSeverity.Success, "Lien copié : " + url);
    }

    async Task RevokeAsync(SharedLinkInfo link, string title, string details)
    {
        var photos = link.Album is { } album ? [album.AlbumThumbnailAssetId] : link.Assets?.Select(a => (string?)a.Id) ?? [];
        var which = Partage.Preview(title, photos.OfType<string>(), link.Album is null ? link.Assets?.Length ?? 0 : 0);
        which.Children.Add(new TextBlock { Text = details, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        if (!await Dialogs.ConfirmAsync("Révoquer ce lien ?", "Il ne marchera plus pour personne. Les photos restent dans Immich.", "Révoquer", which)) return;
        try
        {
            await Immich.Current!.DeleteSharedLinkAsync(link.Id);
            await LoadAsync();
            Say(InfoBarSeverity.Success, "Lien révoqué.");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    async Task EditAsync(SharedLinkInfo link)
    {
        if (await Dialogs.EditShareAsync(link.Description ?? "", !string.IsNullOrEmpty(link.Password), link.AllowUpload) is not { } changes) return;
        try
        {
            await Immich.Current!.EditSharedLinkAsync(link.Id, changes);
            await LoadAsync();
            Say(InfoBarSeverity.Success, "Lien modifié.");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    async Task ShareAlbumAsync()
    {
        try
        {
            var api = Immich.Current!;
            var albums = (await api.AlbumsAsync()).OrderBy(a => a.AlbumName, StringComparer.Create(Fr, true)).ToList();
            if (albums.Count == 0) { Say(InfoBarSeverity.Informational, "Aucun album à partager."); return; }
            var i = await Dialogs.PickAsync("Quel album partager ?", albums.Select(a => $"{a.AlbumName} ({a.AssetCount})").ToList());
            if (i < 0) return;
            var album = albums[i];
            if (await Partage.AlbumAsync(album.Id, album.AlbumName, album.AssetCount, new[] { album.AlbumThumbnailAssetId }.OfType<string>()) is not string url) return;
            await LoadAsync();
            Say(InfoBarSeverity.Success, "Lien copié : " + url);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }
}
