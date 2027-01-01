using System.Globalization;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.System;

namespace Iris;

/// La visionneuse plein écran : photo en grand, zoom, vidéo, photo suivante, informations.
public sealed partial class Viewer : UserControl
{
    List<string> ids = [];
    int index;
    bool changed;

    /// Une photo a changé (favori, corbeille) : la frise se recharge à la fermeture.
    public event Action? Changed;
    CancellationTokenSource? cts;
    bool fullLoaded, previewShown, isVideo;
    Microsoft.UI.Xaml.Media.Imaging.BitmapImage? small; // vignette de la photo affichée (aperçu quand on la glisse)

    public Viewer()
    {
        InitializeComponent();
        watch.Tick += (_, _) => WatchMouse();
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => moved = DateTime.UtcNow), true); // au doigt aussi, les boutons reviennent
        PreviewKeyDown += (_, e) => { if (e.Key == VirtualKey.Tab && IsFullScreen) Wake(); };
    }

    public void Open(IReadOnlyList<string> ids, int index, UIElement? from)
    {
        this.ids = [.. ids];
        this.index = index;
        changed = false;
        if (from is not null) ConnectedAnimationService.GetForCurrentView().PrepareToAnimate("ouvrir", from);
        Visibility = Visibility.Visible;
        UpdateLayout();
        FitPhoto();
        Focus(FocusState.Programmatic);
        _ = ShowAsync(animate: from is not null);
    }

    public void CloseIfOpen()
    {
        if (Visibility == Visibility.Visible) Close();
    }

    void Close()
    {
        cts?.Cancel();
        LeaveDescription();
        StopSlideshow();
        CloseEditor();
        CloseText();
        current = null;
        StopVideo();
        Photo.Source = null;
        Visibility = Visibility.Collapsed;
        if (IsFullScreen) ToggleFullScreen();
        if (changed) Changed?.Invoke();
    }

    // La pellicule : 12 photos de chaque côté ; un clic y saute.
    int stripGen;
    void FillStrip()
    {
        var gen = ++stripGen;
        Strip.Children.Clear();
        var accent = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        for (int i = Math.Max(0, index - 12); i <= Math.Min(ids.Count - 1, index + 12); i++)
        {
            var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
            var current = i == index;
            var b = new Button
            {
                Content = image, Padding = new Thickness(0), Width = 52, Height = 52, CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(current ? 2 : 0), BorderBrush = accent, Opacity = current ? 1 : 0.55,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            var j = i;
            b.Click += (_, _) => { index = j; _ = ShowAsync(animate: false); };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"Photo {j + 1}");
            Strip.Children.Add(b);
            _ = LoadStripImage(b, image, ids[i], gen);
        }
    }

    async Task LoadStripImage(Button box, Image image, string id, int gen)
    {
        try
        {
            var bitmap = await Thumbs.ToBitmapAsync(await Thumbs.GetAsync(id, default));
            if (gen == stripGen) image.Source = bitmap;
        }
        catch (Exception) { if (gen == stripGen) box.Content = new FontIcon { Glyph = "\uEB9F", FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center }; } // pas d'aperçu : une icône, pas une case noire
    }

    Morceaux? video;
    MediaSource? media;

    // Coupe la vidéo : le lecteur la lâche, puis sa demande au serveur est arrêtée (sans attendre).
    void StopVideo()
    {
        Player.Source = null;
        media?.Dispose();
        media = null;
        video?.Dispose();
        video = null;
    }

    void Move(int step)
    {
        if (EditorOpen) return; // pendant la retouche, les flèches ne changent pas de photo
        var i = index + step;
        if (i < 0 || i >= ids.Count) return;
        index = i;
        _ = ShowAsync(animate: false);
    }

    async Task ShowAsync(bool animate)
    {
        cts?.Cancel();
        var ct = (cts = new CancellationTokenSource()).Token;
        var api = Immich.Current!;
        var id = ids[index];
        current = null;
        CloseEditor();
        CloseText();
        FillStrip();
        PlaceBars();
        Zoomer.ChangeView(0, 0, 1, true);
        fullLoaded = previewShown = false;
        StopVideo();
        Player.Visibility = Visibility.Collapsed;
        Zoomer.Visibility = Visibility.Visible;
        DateText.Text = PlaceText.Text = "";
        NoPreview.Visibility = Visibility.Collapsed;
        videoRunning = false;
        if (slides is { } s) { s.Stop(); s.Start(); } // diaporama : 4 secondes pour chaque photo
        LeaveDescription();
        Info.Children.Clear();
        try
        {
            // La vignette tout de suite (déjà en cache), l'image en grand ensuite.
            try { Photo.Source = small = await Thumbs.ToBitmapAsync(await Thumbs.GetAsync(id, ct)); }
            catch (Exception) when (!ct.IsCancellationRequested) { Photo.Source = small = null; } // pas de vignette : surtout pas la photo d'avant
            if (animate) ConnectedAnimationService.GetForCurrentView().GetAnimation("ouvrir")?.TryStart(Photo);
            var asset = await api.AssetAsync(id);
            if (ct.IsCancellationRequested) return;
            current = asset;
            if (asset.Visibility != "locked") Recents.Add(asset); // dossier verrouillé : aucune trace sur le PC
            EditButton.Visibility = asset.Type == "VIDEO" || asset.IsTrashed ? Visibility.Collapsed : Visibility.Visible;
            TextButton.Visibility = asset.Type == "VIDEO" ? Visibility.Collapsed : Visibility.Visible;
            SimilarButton.Visibility = asset.Visibility == "locked" ? Visibility.Collapsed : Visibility.Visible;
            ShowInfo(asset, ct);
            FavoriteButton.IsChecked = asset.IsFavorite;
            DeleteButton.Visibility = asset.IsTrashed ? Visibility.Collapsed : Visibility.Visible;
            RestoreButton.Visibility = asset.IsTrashed ? Visibility.Visible : Visibility.Collapsed;
            isVideo = asset.Type == "VIDEO";
            PlaceBars();
            if (isVideo)
            {
                Zoomer.Visibility = Visibility.Collapsed;
                Player.Visibility = Visibility.Visible;
                videoRunning = true; // le diaporama attend aussi pendant l'ouverture
                var opened = await Morceaux.OpenAsync((from, stop) => api.VideoAsync(id, from, stop), ct);
                if (ct.IsCancellationRequested) { opened.Dispose(); return; }
                video = opened;
                Player.Source = media = MediaSource.CreateFromStream(new VideoStream(video), video.Type);
                WatchVideo();
                return;
            }
            Microsoft.UI.Xaml.Media.Imaging.BitmapImage big;
            try { big = await Thumbs.ToBitmapAsync(await api.ImageAsync(id, "preview", ct)); }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // Immich n'a pas d'aperçu (certains .hif, ou photo tout juste arrivée) : on essaie d'ouvrir l'original.
                NoPreview.Text = Tr("Pas d'aperçu dans Immich : ouverture de l'original…", "No preview in Immich: opening the original…");
                NoPreview.Visibility = Visibility.Visible;
                try { big = await OriginalAsync(asset, ct); }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    NoPreview.Text = Tr("Immich n'a pas d'aperçu de cette photo, et Windows ne sait pas l'afficher. « Exporter l'original » et « Ouvrir avec… » marchent quand même.", "Immich has no preview of this photo, and Windows can't display it. “Export original” and “Open with…” still work.");
                    return;
                }
                if (ct.IsCancellationRequested) return;
                NoPreview.Visibility = Visibility.Collapsed;
                fullLoaded = true;
            }
            if (ct.IsCancellationRequested) return;
            Photo.Source = big;
            previewShown = true;
            OnZoomChanged(null, null); // déjà zoomée pendant le chargement
            if (asset.Visibility != "locked") _ = Transfer.Prefetch(id); // l'original arrive en avance : glisser ou copier sera instantané
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested || await Verrou.ExpiredAsync() || await MainWindow.Instance.LeaveIfExpiredAsync(ex) || ct.IsCancellationRequested) return;
            videoRunning = false;
            var cut = Erreur.IsNetwork(ex);
            PlaceText.Text = Tr("Image indisponible. ", "Picture unavailable. ") + (cut ? Tr("Le serveur ne répond pas : elle s'affichera toute seule dès son retour.", "The server is not responding: it will appear by itself when it is back.") : Erreur.Text(ex));
            if (cut) _ = RetryAsync(ct);
        }
    }

    // Coupure : on attend le retour du serveur, puis on recommence, tant que cette photo est affichée.
    async Task RetryAsync(CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            if (ct.IsCancellationRequested || Immich.Current is not { } api) return;
            try { await api.ConnectAsync(); }
            catch (Exception) { continue; } // toujours coupé
            if (ct.IsCancellationRequested) return;
            if (description is { Box.FocusState: not FocusState.Unfocused }) continue; // en train d'écrire la description : on n'y touche pas
            _ = ShowAsync(animate: false);
            return;
        }
    }

    // Zoom au-delà de 1,6× : on charge l'image en pleine définition, une fois : l'original, déjà arrivé en avance.
    // (Pour un jpg, le « fullsize » d'Immich n'est qu'un renvoi vers l'original, que .NET suit sans le jeton : refusé.)
    async void OnZoomChanged(object? sender, ScrollViewerViewChangedEventArgs? e)
    {
        Photo.CanDrag = Zoomer.ZoomFactor <= 1.01f; // agrandie : la souris déplace la photo ; entière : elle la glisse vers une autre appli
        if (fullLoaded || isVideo || !previewShown || Zoomer.ZoomFactor < 1.6f || current is not { } a) return;
        fullLoaded = true;
        var ct = cts?.Token ?? default;
        var api = Immich.Current!;
        try
        {
            Microsoft.UI.Xaml.Media.Imaging.BitmapImage full;
            try { full = await OriginalAsync(a, ct); }
            catch (Exception) when (!ct.IsCancellationRequested) // format que Windows ne lit pas (.heic, .raw…) : la version du serveur, s'il en a une
            {
                full = await Thumbs.ToBitmapAsync(await api.ImageAsync(a.Id, "fullsize", ct));
            }
            if (!ct.IsCancellationRequested) Photo.Source = full;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!ct.IsCancellationRequested) PlaceText.Text = Tr("Pas de meilleure définition disponible pour cette photo.", "No higher resolution is available for this photo."); }
    }

    // L'original, ouvert par Windows. Dossier verrouillé : en mémoire seulement, rien sur le disque.
    static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> OriginalAsync(Asset a, CancellationToken ct)
    {
        if (a.Visibility == "locked") return await Thumbs.ToBitmapAsync(await Immich.Current!.OriginalAsync(a.Id, ct));
        var path = await Transfer.OriginalPathAsync(a.Id);
        ct.ThrowIfCancellationRequested(); // une autre photo est affichée : rien à ouvrir
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16, useAsync: true);
        return await Thumbs.ToBitmapAsync(file);
    }

    void OnZoomerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        FitPhoto();
        if (TextOpen) DrawZones(); // les cadres du texte suivent la nouvelle taille
    }

    // Sans taille fixe, l'image déborderait : le ScrollViewer lui laisse une largeur infinie.
    void FitPhoto()
    {
        PhotoBox.Width = Photo.MaxWidth = Zoomer.ActualWidth;
        PhotoBox.Height = Photo.MaxHeight = Zoomer.ActualHeight;
    }

    // Double-clic : zoom ×2,5 sur l'endroit cliqué, ou retour à l'image entière.
    void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Zoomer.ZoomFactor > 1.1f) { Zoomer.ChangeView(0, 0, 1); return; }
        const float z = 2.5f;
        var p = e.GetPosition(PhotoBox);
        Zoomer.ChangeView(p.X * z - Zoomer.ViewportWidth / 2, p.Y * z - Zoomer.ViewportHeight / 2, z);
    }

    // Panneau d'informations, organisé comme celui d'Immich : description, date, fichier, appareil, lieu, personnes, albums.
    void ShowInfo(Asset a, CancellationToken ct)
    {
        var date = DateTime.Parse(a.LocalDateTime, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        var day = date.ToString("dddd d MMMM yyyy", Culture);
        day = char.ToUpper(day[0], Culture) + day[1..];
        DateText.Text = day + date.ToString(Tr(" 'à' HH:mm", " 'at' HH:mm"), Culture);
        var e = a.ExifInfo;
        PlaceText.Text = Join(", ", e?.City, Pays.Name(e?.Country)) ?? "";
        Info.Children.Clear();

        var id = a.Id;
        description = new Description(id, e?.Description ?? "");
        Info.Children.Add(description.Box);

        Heading(Tr("Détails", "Details"));
        Row("\uE787", day, Join(" · ", date.ToString("HH:mm", Culture), e?.TimeZone));
        var w = e?.ExifImageWidth ?? a.Width;
        var h = e?.ExifImageHeight ?? a.Height;
        Row("\uE91B", a.OriginalFileName, Join(" · ",
            w is double ww && h is double hh ? (ww * hh / 1e6).ToString("0.#", Culture) + " MP" : null,
            w is double w2 && h is double h2 ? $"{w2:0} × {h2:0}" : null,
            e?.FileSizeInByte is long b ? (b / 1048576.0).ToString("0.0", Culture) + Tr(" Mo", " MB") : null));
        var camera = Frise.Camera(e?.Make, e?.Model);
        if (camera is not null)
            Row("\uE722", camera, e?.LensModel, Join(" · ",
                e?.FNumber is double f ? "ƒ/" + f.ToString("0.#", Culture) : null,
                e?.FocalLength is double mm ? mm.ToString("0.#", Culture) + " mm" : null,
                e?.Iso is double iso ? "ISO " + iso.ToString("0", Culture) : null,
                e?.ExposureTime is string t ? t + " s" : null));
        var place = Join(", ", e?.City, e?.State, Pays.Name(e?.Country));
        if (place is not null || e?.Latitude is not null)
        {
            Row("\uE707", place ?? Tr("Position GPS", "GPS position"));
            if (e?.Latitude is double lat && e.Longitude is double lon)
            {
                // La carte d'Iris, centrée sur l'endroit, avec les photos prises autour.
                var onMap = new HyperlinkButton { Content = Tr("Voir sur la carte", "Show on map"), Margin = new Thickness(28, -8, 0, 0) };
                onMap.Click += (_, _) => MapView.RequestShow(new MapMarker(id, lat, lon, e.City, e.Country));
                Info.Children.Add(onMap);
            }
        }

        // Personnes : visages ronds avec le prénom, comme dans Immich.
        var people = a.People?.Where(p => p.Name.Length > 0).ToList() ?? [];
        if (people.Count > 0)
        {
            Heading(Tr("Personnes", "People"));
            var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 70, ItemHeight = 84 };
            foreach (var p in people)
            {
                var face = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
                var stack = new StackPanel { Spacing = 4 };
                stack.Children.Add(new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(26), Child = face });
                stack.Children.Add(new TextBlock { Text = p.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center });
                grid.Children.Add(stack);
                _ = LoadImage(face, p.Id, true, ct);
            }
            Info.Children.Add(grid);
        }
        _ = ShowAlbumsAsync(id, ct);
    }

    Description? description; // celle de la photo affichée

    /// On quitte la photo : ce qui est tapé dans la description part avant.
    void LeaveDescription()
    {
        _ = description?.SaveAsync();
        description = null;
    }

    /// Iris se ferme : ce qui vient d'être tapé dans la description part avant.
    public void SaveDescriptionNow() => description?.SaveNow();

    async Task ShowAlbumsAsync(string id, CancellationToken ct)
    {
        try
        {
            var albums = await Immich.Current!.AlbumsOfAsync(id);
            if (ct.IsCancellationRequested || albums.Length == 0) return;
            Heading(Tr("Dans les albums", "In albums"));
            foreach (var al in albums)
            {
                var cover = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                row.Children.Add(new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), Child = cover });
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = al.AlbumName });
                text.Children.Add(new TextBlock { Text = al.AssetCount == 1 ? Tr("1 élément", "1 item") : Tr($"{al.AssetCount} éléments", $"{al.AssetCount} items"), FontSize = 12, Opacity = 0.6 });
                row.Children.Add(text);
                Info.Children.Add(row);
                if (al.AlbumThumbnailAssetId is string c) _ = LoadImage(cover, c, false, ct);
            }
        }
        catch (Exception) { } // albums indisponibles : le reste du panneau suffit
    }

    static async Task LoadImage(Image target, string id, bool face, CancellationToken ct)
    {
        try { target.Source = await Thumbs.ToBitmapAsync(await Thumbs.GetAsync(id, ct, face)); }
        catch (Exception) { } // pas d'image : la case reste vide
    }

    void Heading(string text) =>
        Info.Children.Add(new TextBlock { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = 0.7, Margin = new Thickness(0, 10, 0, 0) });

    void Row(string glyph, string main, params string?[] more)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = main, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        foreach (var m in more.Where(m => !string.IsNullOrWhiteSpace(m)))
            text.Children.Add(new TextBlock { Text = m, FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Info.Children.Add(grid);
    }

    static string? Join(string sep, params string?[] parts)
    {
        var s = string.Join(sep, parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return s.Length == 0 ? null : s;
    }

    void OnInfoToggled(object sender, RoutedEventArgs e) =>
        InfoPanel.Visibility = InfoButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    async void OnFavorite(object sender, RoutedEventArgs e)
    {
        try { await Immich.Current!.SetFavoriteAsync([ids[index]], FavoriteButton.IsChecked == true); changed = true; }
        catch (Exception ex) { FavoriteButton.IsChecked = !FavoriteButton.IsChecked; await Dialogs.ErrorAsync(ex); }
    }

    async void OnExport(object sender, RoutedEventArgs e) => await Transfer.ExportAsync([ids[index]]);

    async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (current?.IsTrashed == true) return; // déjà à la corbeille
        var id = ids[index]; // retenue avant la question : le diaporama ou les flèches peuvent changer de photo pendant ce temps
        StopSlideshow();
        if (!await Dialogs.ConfirmAsync(Tr("Mettre cet élément à la corbeille ?", "Move this item to the trash?"),
                Tr("Il reste récupérable 30 jours dans la corbeille d'Immich.", "You can restore it from the Immich trash for 30 days."), Tr("Mettre à la corbeille", "Move to trash"))) return;
        try
        {
            await Immich.Current!.TrashAsync([id]);
            Leave(id);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    async void OnRestore(object sender, RoutedEventArgs e)
    {
        var id = ids[index];
        StopSlideshow();
        try
        {
            await Immich.Current!.RestoreAsync([id]);
            Leave(id);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    // La photo n'est plus dans la liste (jetée ou restaurée) : on passe à la suivante.
    void Leave(string id)
    {
        changed = true;
        if (Visibility != Visibility.Visible) { Changed?.Invoke(); return; } // refermée entre-temps
        var gone = ids.IndexOf(id);
        if (gone < 0) return;
        ids.RemoveAt(gone);
        if (ids.Count == 0) { Close(); return; }
        if (gone < index) index--;
        index = Math.Min(index, ids.Count - 1);
        _ = ShowAsync(animate: false);
    }

    // Le menu du clic droit suit la photo : « gardée » = pas à la corbeille, « jetée » = à la corbeille,
    // « libre » = ni à la corbeille ni dans le dossier verrouillé.
    void OnPhotoMenuOpening(object? sender, object e)
    {
        if (current is not { } a) return;
        var line = false; // pas deux traits de suite
        foreach (var item in ((MenuFlyout)sender!).Items)
        {
            var show = item is MenuFlyoutSeparator ? line : item.Tag switch
            {
                "gardée" => !a.IsTrashed,
                "jetée" => a.IsTrashed,
                "libre" => !a.IsTrashed && a.Visibility != "locked",
                _ => true,
            };
            item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) line = item is not MenuFlyoutSeparator;
        }
    }

    // Photo agrandie : on la déplace avec la souris (au doigt, Windows le fait déjà).
    (Windows.Foundation.Point At, double X, double Y)? pan;

    void OnPanPressed(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(Zoomer);
        if (Zoomer.ZoomFactor <= 1.01f || p.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse || !p.Properties.IsLeftButtonPressed) return;
        if (PhotoBox.CapturePointer(e.Pointer)) pan = (p.Position, Zoomer.HorizontalOffset, Zoomer.VerticalOffset);
    }

    void OnPanMoved(object sender, PointerRoutedEventArgs e)
    {
        if (pan is not { } s) return;
        var p = e.GetCurrentPoint(Zoomer).Position;
        Zoomer.ChangeView(s.X + s.At.X - p.X, s.Y + s.At.Y - p.Y, null, true);
    }

    void OnPanReleased(object sender, PointerRoutedEventArgs e) { pan = null; PhotoBox.ReleasePointerCapture(e.Pointer); }
    void OnPanLost(object sender, PointerRoutedEventArgs e) => pan = null;

    static AppWindow Window => MainWindow.Instance.AppWindow;
    static bool IsFullScreen => Window.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    void ToggleFullScreen()
    {
        if (!IsFullScreen) Window.SetPresenter(AppWindowPresenterKind.FullScreen);
        else
        {
            Window.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (Window.Presenter is OverlappedPresenter p) p.Maximize();
        }
        if (IsFullScreen) watch.Start(); else watch.Stop();
        Wake();
    }

    // Plein écran : la photo occupe tout l'écran, les boutons se posent dessus. Souris immobile depuis 3 secondes : il ne reste que la photo.
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PointInt32 point);
    static readonly SolidColorBrush Shade = new(Windows.UI.Color.FromArgb(0xB0, 0x0B, 0x0B, 0x0C));
    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(100) };
    PointInt32 mouse;
    DateTime moved;
    bool alone; // il ne reste que la photo

    // La place de la souris, et pas ses événements : Windows en envoie aussi quand les boutons apparaissent sous une souris immobile.
    void WatchMouse()
    {
        GetCursorPos(out var p);
        var here = p.X >= Window.Position.X && p.X < Window.Position.X + Window.Size.Width && p.Y >= Window.Position.Y && p.Y < Window.Position.Y + Window.Size.Height;
        if (here && (p.X != mouse.X || p.Y != mouse.Y)) moved = DateTime.UtcNow; // sur un autre écran : la photo reste seule
        mouse = p;
        SetAlone(DateTime.UtcNow - moved > TimeSpan.FromSeconds(3) && VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Count == 0);
    }

    void Wake()
    {
        moved = DateTime.UtcNow;
        SetAlone(false);
        PlaceBars();
    }

    void SetAlone(bool on)
    {
        on &= IsFullScreen && !EditorOpen && !TextOpen;
        if (on == alone) return;
        alone = on;
        if (on && Clavier.In(this) && !Clavier.In(InfoPanel)) Focus(FocusState.Programmatic); // sinon le clavier suivrait un bouton caché
        PlaceBars();
    }

    void PlaceBars()
    {
        static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        var over = IsFullScreen && !EditorOpen && !TextOpen; // retouche et lecture du texte : leurs boutons gardent toute leur place
        Grid.SetRow(Stage, over ? 0 : 1);
        Grid.SetRowSpan(Stage, over ? 3 : 1);
        TopBar.Background = Strip.Background = over ? Shade : null;
        TopBar.Visibility = V(!alone);
        Strip.Visibility = V(!alone && !(over && isVideo)); // vidéo : la pellicule cacherait les boutons du lecteur
        PrevButton.Visibility = V(!alone && index > 0);
        NextButton.Visibility = V(!alone && index < ids.Count - 1);
    }

    void OnFullScreen(object sender, RoutedEventArgs e) => ToggleFullScreen();
    void OnFullScreenKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) { e.Handled = true; ToggleFullScreen(); }

    // Diaporama : chaque photo 4 secondes, chaque vidéo jusqu'au bout ; s'arrête à la dernière.
    DispatcherTimer? slides;
    bool videoRunning, watchingVideo;

    void WatchVideo()
    {
        if (watchingVideo || Player.MediaPlayer is not { } mp) return;
        watchingVideo = true;
        mp.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() => { if (videoRunning && slides is not null) NextSlide(); videoRunning = false; });
        mp.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() => videoRunning = false); // illisible : 4 secondes, comme une photo
    }

    void NextSlide() { if (index < ids.Count - 1) Move(1); else StopSlideshow(); }

    void OnSlideshow(object sender, RoutedEventArgs e) { if (SlideButton.IsChecked == true) StartSlideshow(); else StopSlideshow(); }
    void OnSlideKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) =>
        Shortcut(e, () => { if (slides is null) StartSlideshow(); else StopSlideshow(); });
    void StartSlideshow()
    {
        SlideButton.IsChecked = true;
        slides = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        slides.Tick += (_, _) => { if (!videoRunning) NextSlide(); };
        slides.Start();
        if (videoRunning) Player.MediaPlayer?.Play(); // vidéo en pause : elle repart
    }
    void StopSlideshow()
    {
        slides?.Stop();
        slides = null;
        SlideButton.IsChecked = false;
    }

    void OnPrev(object sender, RoutedEventArgs e) => Move(-1);
    void OnNext(object sender, RoutedEventArgs e) => Move(1);
    void OnClose(object sender, RoutedEventArgs e) => Close();
    // Raccourcis : ignorés pendant la frappe dans un champ (description, recherche).
    bool Typing => FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox;
    void Shortcut(KeyboardAcceleratorInvokedEventArgs e, Action action) { if (Typing) return; e.Handled = true; action(); }
    void OnPrevKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) => Shortcut(e, () => Move(-1));
    void OnNextKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) => Shortcut(e, () => Move(1));
    void OnCloseKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) => Shortcut(e, () => { if (EditorOpen) CloseEditor(); else if (TextOpen) CloseText(); else if (IsFullScreen) ToggleFullScreen(); else Close(); });
    void OnFavoriteKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) =>
        Shortcut(e, () => { FavoriteButton.IsChecked = FavoriteButton.IsChecked != true; OnFavorite(this, new RoutedEventArgs()); });
    void OnInfoKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) =>
        Shortcut(e, () => { InfoButton.IsChecked = InfoButton.IsChecked != true; OnInfoToggled(this, new RoutedEventArgs()); });
    void OnDeleteKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) => Shortcut(e, () => { if (!EditorOpen) OnDelete(this, new RoutedEventArgs()); });
    void OnCopyKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) => Shortcut(e, () => _ = Transfer.CopyAsync([ids[index]]));

    // Menu du clic droit sur la photo en grand.
    void OnCopy(object sender, RoutedEventArgs e) => _ = Transfer.CopyAsync([ids[index]]);
    async void OnOpenWith(object sender, RoutedEventArgs e) { if (await Transfer.OpenWithAsync(ids[index]) is string said) PlaceText.Text = said; }
    void OnShowInTimeline(object sender, RoutedEventArgs e) => FriseView.RequestShowInTimeline(ids[index]);

    // Les photos qui ressemblent à celle-ci, dans toute la photothèque (calculé par Immich, rien sur le PC).
    void OnSimilar(object sender, RoutedEventArgs e)
    {
        if (current is { } a && a.Visibility != "locked") FriseView.RequestSimilar(a.Id, a.OriginalFileName);
    }

    async void OnShare(object sender, RoutedEventArgs e)
    {
        var id = ids[index]; // retenue avant la question, comme pour la corbeille
        StopSlideshow();
        if (await Partage.PhotosAsync([id]) is string link) PlaceText.Text = Tr("Lien de partage copié : ", "Shared link copied: ") + link;
    }
    void OnFavoriteMenu(object sender, RoutedEventArgs e) { FavoriteButton.IsChecked = FavoriteButton.IsChecked != true; OnFavorite(this, e); }
    void OnInfoMenu(object sender, RoutedEventArgs e) { InfoButton.IsChecked = InfoButton.IsChecked != true; OnInfoToggled(this, e); }

    // Glisser la photo affichée vers une autre appli (Discord, bureau…).
    // L'aperçu sous la souris est la petite vignette, pas l'image en grand.
    void OnPhotoDragStarting(UIElement sender, DragStartingEventArgs e)
    {
        e.AllowedOperations = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        Transfer.SetDragData(e.Data, [ids[index]]);
        if (small is not null) e.DragUI.SetContentFromBitmapImage(small);
    }
}
