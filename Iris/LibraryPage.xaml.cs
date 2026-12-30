using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace Iris;

public sealed partial class LibraryPage : Page
{
    static readonly FriseSource Timeline = new(Tr("Photothèque", "Library"), "visibility=timeline", "timeline", Cache: true);
    static readonly FriseSource Archive = new("Archive", "visibility=archive", "archive");

    public LibraryPage()
    {
        InitializeComponent();
        albums = []; // pas ceux d'un autre compte
        // Une fois le menu affiché seulement : choisie plus tôt, la Photothèque garderait son trait bleu pendant une recherche.
        Nav.Loaded += (_, _) => Nav.SelectedItem ??= TimelineItem;
        Frise.TagsChanged += () => Tags.LoadedAt = default;
        Settings.LogoutRequested += AskLogout;
        Loaded += async (_, _) =>
        {
            if (Environment.GetCommandLineArgs().Contains("--uitest")) { await SelfTestAsync(); return; }
            try { await Nouveautes.ShowOnceAsync(); } catch (Exception ex) { Log.Write(ex); }
        };
        Albums.Opened += card => ShowFrise(new FriseSource(card.Title, $"albumId={card.Id}", "album", card.Id, Note: AlbumOf(card)?.Description), back: () => Show("albums"));
        // Après un changement, la page se relit par GestionAlbum.Changed.
        Albums.FillMenu = (card, menu) =>
        {
            if (AlbumOf(card) is { } a) GestionAlbum.Fill(menu.Items, a, () => Albums.Open(card), _ => { }, () => { }, Albums.Say);
        };
        Albums.RenameKey = card => { if (AlbumOf(card) is { } a) _ = GestionAlbum.RenameAsync(a, _ => { }, Albums.Say); };
        Albums.DeleteKey = card => { if (AlbumOf(card) is { } a) _ = GestionAlbum.RemoveAsync(a, () => { }, Albums.Say); };
        Albums.Setup = (button, card) => GestionAlbum.AcceptPhotos(button, () => card() is { } c ? AlbumOf(c) : null, Tell);
        Albums.EnableChecking(n => n == 1 ? Tr("1 album coché", "1 album selected") : Tr($"{n} albums cochés", $"{n} albums selected"),
            (Tr("Fusionner…", "Merge…"), "\uE8B7", async cards => { if (Chosen(cards) is { Count: > 0 } list && await GestionAlbum.MergeAsync(list, Albums.Say)) Albums.UncheckAll(); }, null),
            (Tr("Exporter…", "Export…"), "\uE896", async cards => await GestionAlbum.ExportAsync(Chosen(cards)), null),
            (Tr("Supprimer…", "Delete…"), "\uE74D", async cards =>
            {
                var list = Chosen(cards);
                if (list.Count == 1) await GestionAlbum.RemoveAsync(list[0], () => { }, Albums.Say);
                else if (list.Count > 1 && await GestionAlbum.RemoveManyAsync(list, Albums.Say)) Albums.UncheckAll();
            }, Tr("Suppr", "Delete")));
        AutomationProperties.SetName(albumSearch, Tr("Chercher un album", "Search albums"));
        albumSearch.TextChanged += (_, _) => { if (albumsRead) Albums.Display(AlbumCards()); };
        Albums.AddTool(albumSearch);
        var sorts = new[] { ("recent", Tr("Plus récents", "Newest")), ("nom", Tr("Nom (A à Z)", "Name (A to Z)")), ("photos", Tr("Plus de photos", "Most photos")) };
        var sort = new ComboBox { ItemsSource = sorts.Select(s => s.Item2).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(sorts, s => s.Item1 == Prefs.Current.AlbumSort)) };
        AutomationProperties.SetName(sort, Tr("Trier les albums", "Sort albums"));
        sort.SelectionChanged += (_, _) =>
        {
            if (sort.SelectedIndex < 0) return;
            Prefs.Current.AlbumSort = sorts[sort.SelectedIndex].Item1;
            try { Prefs.Current.Save(); }
            catch (Exception ex) { Log.Write(ex); }
            if (albumsRead) Albums.Display(AlbumCards());
        };
        Albums.AddTool(sort);
        Frise.AlbumGone += text => { Nav.SelectedItem = AlbumsItem; Show("albums"); Albums.Say(text); };
        People.Opened += card => ShowFrise(new FriseSource(card.Title, $"personId={card.Id}&visibility=timeline", "person", card.Id), back: () => Show("people"));
        People.FillMenu = (card, menu) =>
        {
            Menus.Add(menu.Items, Tr("Ouvrir", "Open"), "\uE8A7", () => People.Open(card), Tr("Entrée", "Enter"));
            Menus.Add(menu.Items, card.Title == NoName ? Tr("Nommer…", "Name…") : Tr("Renommer…", "Rename…"), "\uE8AC", () => RenamePerson(card), "F2");
            Menus.Add(menu.Items, Tr("Fusionner avec…", "Merge with…"), "\uE716", async () =>
            {
                if (await GestionPersonne.MergeAsync(card.Id, card.Title) is not { } other) return;
                Show("people");
                People.Say(Tr($"Les photos de « {card.Title} » sont passées à « {other.Name} ».", $"The photos of “{card.Title}” have moved to “{other.Name}”."));
            });
            menu.Items.Add(new MenuFlyoutSeparator());
            Menus.Add(menu.Items, hiddenPeople ? Tr("Réafficher", "Unhide") : Tr("Masquer", "Hide"), hiddenPeople ? "\uE890" : "\uED1A", async () =>
            {
                var hide = !hiddenPeople;
                if (!await GestionPersonne.HideAsync(card.Id, hide)) return;
                Show("people");
                People.Say(hide
                    ? Tr($"« {card.Title} » n'apparaît plus dans Personnes, ici et dans Immich. Ses photos restent. Pour revenir en arrière : « {SeeHidden} ».", $"“{card.Title}” no longer appears in People, here and in Immich. Their photos stay. To undo this: “{SeeHidden}”.")
                    : Tr($"« {card.Title} » est de nouveau dans Personnes.", $"“{card.Title}” is back in People."));
            });
        };
        People.RenameKey = RenamePerson;
        hiddenPeople = false;
        hiddenButton = People.AddHeaderButton(SeeHidden, () =>
        {
            hiddenPeople = !hiddenPeople;
            hiddenButton!.Content = hiddenPeople ? Tr("Revenir aux personnes", "Back to people") : SeeHidden;
            Show("people");
        });
        Places.FillMenu = (card, menu) =>
        {
            Menus.Add(menu.Items, Tr("Ouvrir", "Open"), "\uE8A7", () => Places.Open(card), Tr("Entrée", "Enter"));
            Menus.Add(menu.Items, Tr("Voir sur la carte", "Show on map"), "\uE707", () => ShowPlaceOnMap(card));
        };
        Places.Opened += card => SearchBar.Request(new SearchQuery("", City: card.Title));
        Tags.Opened += card => { ShowOnly(Frise); _ = Frise.TagAsync(new Tag(card.Id, card.Title, card.Title), back: () => Show("tags")); };
        Tags.SetNote(Tr("Les étiquettes viennent des mots-clés écrits dans tes fichiers (souvent des images téléchargées) ou ajoutés à la main. " +
            "Pour en ajouter : clic droit sur des photos → « Ajouter une étiquette… ». Clic droit sur une étiquette pour la supprimer (les photos restent).",
            "Tags come from keywords written in your files (often downloaded images) or added by hand. " +
            "To add one: right-click photos → “Add a tag…”. Right-click a tag to delete it (the photos stay)."));
        Tags.FillMenu = (card, menu) =>
        {
            Menus.Add(menu.Items, Tr("Ouvrir", "Open"), "\uE8A7", () => Tags.Open(card), Tr("Entrée", "Enter"));
            menu.Items.Add(new MenuFlyoutSeparator());
            Menus.Add(menu.Items, Tr("Supprimer l'étiquette…", "Delete tag…"), "\uE74D", () => DeleteTag(card), Tr("Suppr", "Delete"));
        };
        Tags.DeleteKey = DeleteTag;
        Map.SpotOpened += (title, ids) => { ShowOnly(Frise); _ = Frise.SpotAsync(title, ids, back: () => Show("map")); };
        Map.CityOpened += city => SearchBar.Request(new SearchQuery("", City: city));
        Albums.AddHeaderButton(Tr("Nouvel album…", "New album…"), NewAlbum, "\uE710");
        var albumsMenu = new MenuFlyout();
        Menus.Add(albumsMenu.Items, Tr("Nouvel album…", "New album…"), "\uE710", NewAlbum);
        AlbumsItem.ContextFlyout = albumsMenu;
    }

    public void Retry() => Frise.Retry(); // réseau reconnu

    static string NoName => Tr("Sans nom", "Unnamed");
    static string SeeHidden => Tr("Voir les personnes masquées", "Show hidden people");
    static Album[] albums = []; // ceux de la page Albums : le menu du clic droit y lit la description et les droits
    readonly TextBox albumSearch = new() { PlaceholderText = Tr("Chercher un album", "Search albums"), Width = 220 };
    bool albumsRead;           // la liste a été lue : chercher et trier peuvent la réafficher
    int asked, applied;        // lectures de la liste : une réponse plus ancienne que la dernière reçue est ignorée
    readonly Dictionary<string, NavigationViewItem> pins = []; // albums épinglés, sous « Albums »
    static List<Album> Chosen(IReadOnlyList<Card> cards) => cards.Select(AlbumOf).OfType<Album>().ToList();
    static bool hiddenPeople;   // la page Personnes montre les masqués
    readonly Button hiddenButton;
    static Album? AlbumOf(Card card) => albums.FirstOrDefault(a => a.Id == card.Id);

    async void NewAlbum()
    {
        if (await Dialogs.AskAsync(Tr("Nouvel album", "New album"), Tr("Nom de l'album", "Album name")) is not { } name) return;
        try
        {
            await Immich.Current!.CreateAlbumAsync(name, []);
            Nav.SelectedItem = AlbumsItem;
            SearchBar.Reset();
            albumSearch.Text = ""; // sinon le nouvel album pourrait être caché par la recherche
            Show("albums");
            Albums.Say(Tr($"Album « {name} » créé. Pour le remplir : coche des photos, puis clic droit → « Ajouter à un album ».", $"Album “{name}” created. To fill it: select photos, then right-click → “Add to album”."));
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    async void RenamePerson(Card card)
    {
        if (await GestionPersonne.RenameAsync(card.Id, card.Title) is not { } name) return;
        Show("people");
        People.Say(card.Title == NoName ? Tr($"C'est noté : « {name} ».", $"Got it: “{name}”.") : Tr($"« {card.Title} » s'appelle maintenant « {name} ».", $"“{card.Title}” is now called “{name}”."));
    }

    async void DeleteTag(Card card)
    {
        if (!await Dialogs.ConfirmAsync(Tr($"Supprimer l'étiquette « {card.Title} » ?", $"Delete the tag “{card.Title}”?"), Tr("Elle est retirée de toutes les photos. Les photos, elles, restent.", "It is removed from all photos. The photos themselves stay."), Tr("Supprimer", "Delete"))) return;
        try { await Immich.Current!.DeleteTagAsync(card.Id); Tags.LoadedAt = default; Show("tags"); Tags.Say(Tr($"Étiquette « {card.Title} » supprimée.", $"Tag “{card.Title}” deleted.")); }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    // Lieux → « Voir sur la carte » : la carte, centrée sur la ville (la carte de la ville porte l'identifiant d'une de ses photos).
    async void ShowPlaceOnMap(Card card)
    {
        try
        {
            if ((await Immich.Current!.AssetAsync(card.Id)).ExifInfo is not { Latitude: { } lat, Longitude: { } lon }) throw new IrisException(Tr("Immich ne connaît pas la position de cette ville.", "Immich doesn't know where this city is."));
            Nav.SelectedItem = MapItem;
            ShowOnly(Map);
            await Map.LoadAsync();
            Map.CenterOn(new MapMarker(card.Id, lat, lon, card.Title, null), mark: false);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        SearchBar.Requested += OnSearch;
        Uploader.Finished += OnUploaded;
        FriseView.ShowInTimeline += OnShowInTimeline;
        FriseView.SimilarRequested += OnSimilar;
        MapView.ShowRequested += OnShowOnMap;
        Verrou.Locked += OnLocked;
        Verrou.Expired += OnLockExpired;
        GestionAlbum.Changed += OnAlbumsChanged;
        ShowFrise(Timeline);
        if (Prefs.Current.PinnedAlbums.Count > 0) _ = PinsAsync(); // sans faire attendre l'ouverture
        _ = Traces.BelongToAsync(Immich.Current!.Account);
        Uploader.Resume();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        SearchBar.Requested -= OnSearch;
        Uploader.Finished -= OnUploaded;
        FriseView.ShowInTimeline -= OnShowInTimeline;
        FriseView.SimilarRequested -= OnSimilar;
        MapView.ShowRequested -= OnShowOnMap;
        Verrou.Locked -= OnLocked;
        Verrou.Expired -= OnLockExpired;
        GestionAlbum.Changed -= OnAlbumsChanged;
    }

    // ---- Albums : lecture de la liste et épingles du menu de gauche ----

    async Task ReadAlbumsAsync()
    {
        var turn = ++asked;
        var api = Immich.Current!;
        var list = await api.AlbumsAsync();
        if (turn < applied || Immich.Current != api) return;
        applied = turn;
        albums = list;
        // La liste a bien été lue : un album épinglé qui n'y est plus a disparu. Une erreur de réseau, elle, n'arrive pas jusqu'ici.
        if (Prefs.Current.PinnedAlbums.RemoveAll(id => !list.Any(a => a.Id == id)) > 0)
            try { Prefs.Current.Save(); }
            catch (Exception ex) { Log.Write(ex); }
        DrawPins();
    }

    async Task PinsAsync()
    {
        try { await ReadAlbumsAsync(); }
        catch (Exception ex)
        {
            if (!await MainWindow.Instance.LeaveIfExpiredAsync(ex) && !Erreur.IsNetwork(ex)) Log.Write(ex); // hors ligne : les épingles attendront
        }
    }

    void OnAlbumsChanged()
    {
        DrawPins(); // une épingle retirée part tout de suite, même hors ligne
        if (Albums.Visibility == Visibility.Visible) Show("albums");
        else _ = PinsAsync();
    }

    void DrawPins()
    {
        var wanted = Prefs.Current.PinnedAlbums.Select(id => albums.FirstOrDefault(a => a.Id == id)).OfType<Album>().ToList();
        foreach (var (id, old) in pins.Where(p => !wanted.Any(a => a.Id == p.Key)).ToList())
        {
            if (ReferenceEquals(Nav.SelectedItem, old)) Nav.SelectedItem = AlbumsItem;
            AlbumsItem.MenuItems.Remove(old);
            pins.Remove(id);
        }
        var more = false;
        for (var i = 0; i < wanted.Count; i++)
        {
            var id = wanted[i].Id;
            if (!pins.TryGetValue(id, out var item))
            {
                item = pins[id] = PinItem(id);
                AlbumsItem.MenuItems.Insert(Math.Min(i, AlbumsItem.MenuItems.Count), item);
                more = true;
            }
            item.Content = wanted[i].AlbumName;
            ToolTipService.SetToolTip(item, wanted[i].AlbumName);
        }
        if (more && Nav.IsPaneOpen) AlbumsItem.IsExpanded = true; // menu replié : l'ouvrir ferait surgir une liste
    }

    NavigationViewItem PinItem(string id)
    {
        var item = new NavigationViewItem { Tag = "album:" + id, Icon = new FontIcon { Glyph = "\uE8B7" } };
        Album? Album() => albums.FirstOrDefault(a => a.Id == id);
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (Album() is { } a) GestionAlbum.Fill(menu.Items, a, () => { Nav.SelectedItem = item; SearchBar.Reset(); OpenAlbum(a); }, PinChanged, () => PinGone(id), Tell);
        };
        item.ContextFlyout = menu;
        item.KeyDown += (_, e) =>
        {
            if (Album() is not { } a) return;
            if (e.Key == Windows.System.VirtualKey.F2) _ = GestionAlbum.RenameAsync(a, PinChanged, Tell);
            else if (e.Key == Windows.System.VirtualKey.Delete) _ = GestionAlbum.RemoveAsync(a, () => PinGone(id), Tell);
            else return;
            e.Handled = true;
        };
        GestionAlbum.AcceptPhotos(item, Album, Tell);
        return item;
    }

    void OpenAlbum(Album a) => ShowFrise(new FriseSource(a.AlbumName, $"albumId={a.Id}", "album", a.Id, Note: a.Description), back: BackToAlbums);

    void BackToAlbums()
    {
        Nav.SelectedItem = AlbumsItem;
        Show("albums");
    }

    // Depuis le menu de gauche, pendant que cet album est ouvert : son titre suit, ou on revient aux albums.
    void PinChanged(Album a)
    {
        if (Frise.Visibility == Visibility.Visible && Frise.Source.Id == a.Id)
            _ = Frise.LoadAsync(Frise.Source with { Title = a.AlbumName, Note = a.Description }, BackToAlbums);
    }

    void PinGone(string id)
    {
        if (Frise.Visibility == Visibility.Visible && Frise.Source.Id == id) BackToAlbums();
    }

    // Le message va sur la page qu'on regarde.
    void Tell(string text)
    {
        if (Frise.Visibility == Visibility.Visible) Frise.Say(InfoBarSeverity.Success, text, brief: true);
        else Albums.Say(text);
    }

    // Dossier verrouillé refermé (bouton « Verrouiller », ou Iris cachée près de l'horloge) : retour à la photothèque.
    void OnLocked()
    {
        if (Frise.Source.Kind != "locked") return;
        MainWindow.Instance.Viewer.CloseIfOpen();
        Nav.SelectedItem = TimelineItem;
        ShowFrise(Timeline);
    }

    // Le serveur a refermé le dossier tout seul : ses photos quittent l'écran, et on redemande le code.
    void OnLockExpired()
    {
        if (Frise.Source.Kind != "locked") return;
        Frise.Visibility = Visibility.Collapsed;
        MainWindow.Instance.Viewer.CloseIfOpen();
        _ = OpenLockedAsync(Tr("Le dossier s'est refermé tout seul au bout d'un moment : retape ton code.", "The folder locked itself after a while: enter your PIN again."));
    }

    async Task OpenLockedAsync(string? hint = null)
    {
        try
        {
            if (await Verrou.UnlockAsync(hint))
            {
                ShowOnly(Frise, keepUnlocked: true);
                _ = Frise.LoadAsync(new(Tr("Dossier verrouillé", "Locked folder"), "visibility=locked", "locked"));
                return;
            }
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
        Nav.SelectedItem = TimelineItem; // code annulé : on reste sur la photothèque
        ShowFrise(Timeline);
    }

    // Photo en grand → « Voir sur la carte » : la carte, centrée sur la photo, qui y est marquée.
    async void OnShowOnMap(MapMarker photo)
    {
        var secret = Thumbs.Private.Contains(photo.Id); // dossier verrouillé : l'endroit seulement, sans la photo
        MainWindow.Instance.Viewer.CloseIfOpen();
        SearchBar.Reset();
        Nav.SelectedItem = MapItem;
        ShowOnly(Map);
        await Map.LoadAsync();
        Map.CenterOn(photo, mark: !secret);
    }

    // Photo en grand → « Photos qui ressemblent » : la liste, calculée par Immich.
    void OnSimilar(string id, string name)
    {
        MainWindow.Instance.Viewer.CloseIfOpen();
        var (menu, search, list) = (Nav.SelectedItem, Frise.Search, Frise.Bookmark());
        SearchBar.Reset();
        Nav.SelectedItem = null;
        ShowOnly(Frise);
        _ = Frise.SimilarAsync(id, name, back: () => // la page d'où l'on vient, là où est la photo
        {
            Nav.SelectedItem = menu;
            SearchBar.Display(search ?? new SearchQuery(""));
            ShowOnly(Frise);
            _ = list(id);
        });
    }

    // Ctrl+V : les fichiers copiés (ou une image copiée, comme une capture d'écran) partent vers Immich.
    async void OnPasteKey(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or AutoSuggestBox) return; // coller du texte
        if (MainWindow.Instance.Viewer.Visibility == Visibility.Visible) return;
        args.Handled = true;
        try
        {
            var data = Clipboard.GetContent();
            var paths = new List<string>();
            if (data.Contains(StandardDataFormats.StorageItems))
                paths.AddRange((await data.GetStorageItemsAsync()).Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p) && !Transfer.IsSecret(p))); // une photo du dossier verrouillé est déjà dans Immich
            else if (data.Contains(StandardDataFormats.Bitmap))
            {
                var folder = Path.Combine(Immich.DataDir, "collages");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, $"{Tr("Collage", "Pasted")} {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");
                using (var input = await (await data.GetBitmapAsync()).OpenReadAsync())
                using (var output = File.Create(file))
                {
                    var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
                    var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
                        Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, output.AsRandomAccessStream());
                    encoder.SetSoftwareBitmap(await decoder.GetSoftwareBitmapAsync());
                    await encoder.FlushAsync();
                }
                paths.Add(file);
            }
            if (paths.Count == 0 || Uploader.Add(paths).Count == 0 && Uploader.Skipped is null) return;
            Nav.SelectedItem = UploadsItem;
            Show("uploads");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    // Des photos sont arrivées : la photothèque se recharge si on la regarde.
    void OnUploaded()
    {
        if (Frise.Visibility == Visibility.Visible && Frise.Source.Kind == "timeline") ShowFrise(Timeline);
    }

    // Glisser des photos ou des dossiers sur la fenêtre = les envoyer (sauf celles qui viennent d'Iris).
    void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Properties.ContainsKey("iris")) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Tr("Envoyer vers Immich", "Upload to Immich");
    }

    async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Properties.ContainsKey("iris")) return;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            Uploader.Add(items.Select(i => i.Path));
        }
        finally { deferral.Complete(); }
        Nav.SelectedItem = UploadsItem;
        Show("uploads");
    }

    // Retour à la photothèque, à la date de la photo.
    async void OnShowInTimeline(string id)
    {
        MainWindow.Instance.Viewer.CloseIfOpen();
        Nav.SelectedItem = TimelineItem;
        ShowOnly(Frise);
        await Frise.LoadAsync(Timeline);
        if (await Frise.RevealAsync(id) || Frise.Visibility != Visibility.Visible || Frise.Source != Timeline) return;
        // Elle n'y est pas : on dit pourquoi, et une photo archivée est montrée là où elle est.
        Asset photo;
        try { photo = await Immich.Current!.AssetAsync(id); }
        catch (Exception ex)
        {
            if (!Erreur.IsNetwork(ex)) Frise.Say(InfoBarSeverity.Informational, Tr("Cette photo n'est pas dans la photothèque.", "This photo isn't in the library.")); // hors ligne : c'est déjà dit
            return;
        }
        if (Frise.Visibility != Visibility.Visible || Frise.Source != Timeline) return; // parti ailleurs entre-temps
        if (photo.IsTrashed || photo.Visibility != "archive")
        {
            Frise.Say(InfoBarSeverity.Informational, photo.IsTrashed ? Tr("Cette photo est à la corbeille : elle n'est plus dans la photothèque.", "This photo is in the trash: it is no longer in the library.") : Tr("Cette photo n'est pas dans la photothèque.", "This photo isn't in the library."));
            return;
        }
        Nav.SelectedItem = ArchiveItem;
        await Frise.LoadAsync(Archive);
        if (Frise.Source != Archive) return;
        Frise.Say(InfoBarSeverity.Informational, Tr("Cette photo est archivée : elle n'est pas dans la photothèque. La voici dans l'Archive.", "This photo is archived: it isn't in the library. Here it is in the Archive."));
        await Frise.RevealAsync(id);
    }

    void OnSearch(SearchQuery q)
    {
        MainWindow.Instance.Viewer.CloseIfOpen();
        if (q.IsEmpty) // plus rien à chercher (filtres effacés) : retour à la photothèque
        {
            Nav.SelectedItem = TimelineItem;
            ShowFrise(Timeline);
            return;
        }
        Nav.SelectedItem = null;
        ShowOnly(Frise);
        _ = Frise.SearchAsync(q);
    }

    void OnNavInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        SearchBar.Reset();
        if (args.IsSettingsInvoked) { ShowOnly(Settings); _ = Settings.LoadAsync(); }
        else if (args.InvokedItemContainer?.Tag is string tag)
        {
            if (tag.StartsWith("album:"))
            {
                if (albums.FirstOrDefault(a => a.Id == tag[6..]) is { } album) OpenAlbum(album);
                return;
            }
            if (tag == "people" && hiddenPeople) { hiddenPeople = false; hiddenButton.Content = SeeHidden; } // par le menu : toujours les personnes d'abord
            if (tag == "map") Map.Unmark(); // la carte ouverte par le menu : plus de « Cette photo »
            Show(tag);
            // Le clic qui ouvre la page replie aussi les épingles : on les garde sous les yeux (la petite flèche, elle, les replie).
            if (tag == "albums" && pins.Count > 0 && Nav.IsPaneOpen) DispatcherQueue.TryEnqueue(() => AlbumsItem.IsExpanded = true);
        }
    }

    void Show(string tag)
    {
        switch (tag)
        {
            case "timeline": ShowFrise(Timeline); break;
            case "favorites": ShowFrise(new(Tr("Favoris", "Favourites"), "isFavorite=true&visibility=timeline", "favorites")); break;
            case "archive": ShowFrise(Archive); break;
            case "trash": ShowOnly(Frise); _ = Frise.TrashListAsync(); break;
            case "duplicates": ShowOnly(Frise); _ = Frise.DuplicatesAsync(); break;
            case "recent": ShowOnly(Frise); _ = Frise.RecentAsync(); break;
            // Importations : tout ce qui est arrivé dans Immich (téléphone, Iris, site), du plus récent au plus ancien.
            case "imports": ShowFrise(new(Tr("Importations", "Recently added"), "visibility=timeline&orderBy=createdAt", "imports")); break;
            case "videos": ShowOnly(Frise); _ = Frise.MediaAsync(Tr("Vidéos", "Videos"), "videos", new() { ["type"] = new { eq = "VIDEO" } }); break;
            case "motion": ShowOnly(Frise); _ = Frise.MediaAsync(Tr("Photos animées", "Motion photos"), "motion", new() { ["isMotion"] = new { eq = true } }); break;
            case "shares": ShowOnly(Shares); _ = Shares.LoadAsync(); break;
            case "locked": _ = OpenLockedAsync(); break;
            case "random": ShowOnly(Frise); _ = Frise.RandomAsync(); break;
            case "large": ShowOnly(Frise); _ = Frise.LargeAsync(); break;
            case "map": ShowOnly(Map); _ = Map.LoadAsync(); break;
            case "tags":
                ShowOnly(Tags);
                // Deux demandes par étiquette : relue au plus une fois par minute, sauf si Iris vient d'en changer une (ou F5).
                if (DateTime.UtcNow - Tags.LoadedAt > TimeSpan.FromMinutes(1)) _ = Tags.LoadAsync(Tr("Étiquettes", "Tags"), LoadTags, round: false);
                break;
            case "albums":
                ShowOnly(Albums);
                _ = Albums.LoadAsync("Albums", LoadAlbums, round: false);
                break;
            case "people":
                ShowOnly(People);
                _ = People.LoadAsync(hiddenPeople ? Tr("Personnes masquées", "Hidden people") : Tr("Personnes", "People"), LoadPeople, round: true);
                break;
            case "places":
                ShowOnly(Places);
                _ = Places.LoadAsync(Tr("Lieux", "Places"), LoadPlaces, round: false);
                break;
            case "uploads": ShowOnly(Uploads); break;
            case "logout": AskLogout(); break;
        }
    }

    void ShowFrise(FriseSource source, Action? back = null)
    {
        ShowOnly(Frise);
        _ = Frise.LoadAsync(source, back);
    }

    // Tout changement de page passe ici : quitter le dossier verrouillé le referme, quel que soit le chemin.
    void ShowOnly(UIElement view, bool keepUnlocked = false)
    {
        if (!keepUnlocked) _ = Verrou.LockAsync();
        foreach (var v in new UIElement[] { Frise, Albums, People, Places, Tags, Map, Shares, Uploads, Settings })
            v.Visibility = v == view ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task<IReadOnlyList<Card>> LoadAlbums()
    {
        await ReadAlbumsAsync();
        albumsRead = true;
        return AlbumCards();
    }

    // Les albums lus, filtrés par la recherche (sans tenir compte des accents ni des majuscules) et dans l'ordre choisi.
    IReadOnlyList<Card> AlbumCards()
    {
        var culture = Culture;
        var text = albumSearch.Text.Trim();
        var found = albums.Where(a => culture.CompareInfo.IndexOf(a.AlbumName, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
        var names = StringComparer.Create(culture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering); // « 2 » avant « 10 »
        var sorted = Prefs.Current.AlbumSort switch
        {
            "nom" => found.OrderBy(a => a.AlbumName, names),
            "photos" => found.OrderByDescending(a => a.AssetCount).ThenBy(a => a.AlbumName, names),
            _ => found.OrderByDescending(a => a.StartDate),
        };
        var cards = sorted.Select(a => new Card(a.Id, a.AlbumName,
            $"{a.AssetCount} {Tr(a.AssetCount, "élément", "éléments", "item", "items")}" + (a.StartDate is { Length: >= 4 } d ? " · " + d[..4] : ""),
            a.AlbumThumbnailAssetId, Face: false)).ToList();
        Albums.SetEmpty(cards.Count == 0 && text.Length > 0 ? Tr($"Aucun album ne contient « {text} ».", $"No album contains “{text}”.") : null);
        return cards;
    }

    // Une carte par ville connue d'Immich, avec une de ses photos ; ouvrir = chercher les photos de cette ville.
    static async Task<IReadOnlyList<Card>> LoadPlaces()
    {
        var names = StringComparer.Create(Culture, true);
        var api = Immich.Current!;
        var cities = (await api.CitiesAsync()).Where(a => a.ExifInfo?.City is { Length: > 0 }).OrderBy(a => a.ExifInfo!.City, names).ToArray();
        var cards = new Card[cities.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, cities.Length), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, _) =>
        {
            var a = cities[i];
            var city = a.ExifInfo!.City!;
            string? cover = a.Id;
            if (a.Thumbhash is null) // la photo choisie par Immich n'a pas d'aperçu : une autre de la même ville
            {
                try { cover = Cover(await api.FilterAsync(new(Immich.Library()) { ["city"] = new { eq = city } }, max: 50)); }
                catch (Exception) { cover = null; }
            }
            cards[i] = new Card(a.Id, city, Pays.Name(a.ExifInfo.Country) ?? "", cover, Face: false);
        });
        return cards;
    }

    static string? Cover(IEnumerable<Asset> photos) => photos.FirstOrDefault(p => p.Thumbhash is not null)?.Id;

    // Une carte par étiquette, avec une de ses photos et leur nombre ; les plus fournies d'abord ; ouvrir = ses photos.
    static async Task<IReadOnlyList<Card>> LoadTags()
    {
        var api = Immich.Current!;
        var tags = await api.TagsAsync();
        if (tags.Length == 0) throw new IrisException(Tr("Aucune étiquette : clic droit sur des photos → « Ajouter une étiquette… ».", "No tags yet: right-click photos → “Add a tag…”."));
        var found = new (Tag Tag, int Count, string? Cover)[tags.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, tags.Length), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, _) =>
        {
            var filter = new Dictionary<string, object>(Immich.Library()) { ["tagIds"] = new { all = new[] { tags[i].Id } } };
            try
            {
                var n = await api.CountAsync(filter);
                var cover = n > 0 ? Cover(await api.FilterAsync(filter, max: 10)) : null;
                found[i] = (tags[i], n, cover);
            }
            catch (Exception) { found[i] = (tags[i], -1, null); } // nombre inconnu : l'étiquette reste visible
        });
        var names = StringComparer.Create(Culture, true);
        return found.Where(f => f.Count != 0)
            .OrderByDescending(f => f.Count).ThenBy(f => f.Tag.Value, names)
            .Select(f => new Card(f.Tag.Id, f.Tag.Value, f.Count switch { -1 => "", 1 => "1 photo", var n => $"{n} photos" }, f.Cover, Face: false))
            .ToList();
    }

    static async Task<IReadOnlyList<Card>> LoadPeople()
    {
        var people = await Immich.Current!.PeopleAsync(hiddenPeople);
        // Les personnes nommées d'abord (par ordre alphabétique), puis les visages sans nom.
        return people.OrderBy(p => p.Name.Length == 0).ThenBy(p => p.Name, StringComparer.Create(Culture, true))
            .Select(p => new Card(p.Id, p.Name.Length > 0 ? p.Name : NoName, "", p.Id, Face: true)).ToList();
    }

    async void AskLogout()
    {
        var after = Tr("Il faudra retaper l'adresse, l'e-mail et le mot de passe pour revenir. Tes photos restent sur le serveur.", "You will need to type the address, email and password again to come back. Your photos stay on the server.");
        var ok = Uploader.Remaining is > 0 and var n
            ? await Dialogs.ConfirmAsync(Tr("Se déconnecter pendant l'envoi ?", "Sign out while uploading?"), (n == 1
                    ? Tr("1 photo n'est pas encore partie : l'envoi s'arrête, il faudra les remettre dans Envois. ", "1 photo has not been sent yet: the upload stops and you will have to add it to Uploads again. ")
                    : Tr($"{n} photos ne sont pas encore parties : l'envoi s'arrête, il faudra les remettre dans Envois. ", $"{n} photos have not been sent yet: the upload stops and you will have to add them to Uploads again. ")) + after, Tr("Se déconnecter", "Sign out"))
            : await Dialogs.ConfirmAsync(Tr("Se déconnecter ?", "Sign out?"), after, Tr("Se déconnecter", "Sign out"));
        if (!ok) return;
        Uploader.Stop();
        IsEnabled = false; // le temps de tout effacer
        var api = Immich.Current!;
        await Verrou.LockAsync();
        Immich.Forget();
        await api.LogoutAsync();
        await Traces.ClearAsync();
        Prefs.Current.PinnedAlbums.Clear();
        try { Prefs.Current.Save(); }
        catch (Exception ex) { Log.Write(ex); }
        MainWindow.Instance.ShowLogin(expired: false);
    }
}
