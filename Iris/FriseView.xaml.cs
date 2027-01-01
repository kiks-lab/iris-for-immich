using System.Numerics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Iris;

/// Ce qu'affiche une frise. Kind : timeline, favorites, album, person, archive, trash.
public record FriseSource(string Title, string Query, string Kind, string? Id = null, bool Cache = false, string? Note = null);

/// Une frise de photos par mois : photothèque, album, personne, favoris, corbeille…
public sealed partial class FriseView : UserControl
{
    const double Gap = 3;
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer refresh;
    FriseSource source = new("", "", "timeline");
    Action? back;
    readonly Selection selection = new();
    string? cacheFile;
    Month[] months = [];
    List<Row> rows = [];
    double[] offsets = [];   // haut de chaque ligne, pour la réglette
    string[] monthOf = [];   // mois de chaque ligne, pour la bulle de la réglette
    int[] rowOf = [];        // ligne de chaque photo de « flat »
    (string Key, int Count)[]? shownBuckets; // les mois de « months » tels que le serveur les a comptés ; null : inconnus (cache, changé ici, relecture complète en cours)
    int saves;               // la dernière frise à écrire sur le disque
    string? shownQuery;      // la frise par mois affichée en ce moment (null : une liste, ou rien)
    (string Id, double Above, double Offset)? held; // la photo gardée en haut par la dernière mise en page, tant qu'on ne défile pas
    double total, laidOutWidth;
    List<string> flat = [];  // toutes les photos dans l'ordre, pour la visionneuse
    Dictionary<string, int> position = [];
    readonly HashSet<string> favorites = []; // celles de la frise qui sont en favori
    int generation, lastScrub = -1;
    bool scrubbing;

    public FriseView()
    {
        InitializeComponent();
        var menu = new MenuFlyout();
        menu.Opening += OnTileMenuOpening;
        Repeater.ItemTemplate = new RowFactory(OpenPhoto, selection, menu, Gap);
        Scrubber.SizeChanged += (_, _) => DrawYears();
        Whole.SizeChanged += (_, e) => { if (e.PreviousSize.Width < 700 != e.NewSize.Width < 700) UpdateBars(); };
        selection.Changed += UpdateBars;
        selection.RangeOf = (a, b) =>
        {
            if (!position.TryGetValue(a, out var i) || !position.TryGetValue(b, out var j)) return [b];
            return flat.GetRange(Math.Min(i, j), Math.Abs(i - j) + 1);
        };
        Loaded += (_, _) => Attach(true);
        Unloaded += (_, _) => Attach(false); // déconnexion : cette page ne doit plus rien demander au serveur

        // Raccourcis de la frise (inactifs pendant la visionneuse ou la frappe dans un champ).
        Key(VirtualKey.A, VirtualKeyModifiers.Control, () => selection.SelectAll(flat));
        Key(VirtualKey.C, VirtualKeyModifiers.Control, () => { if (selection.Active) _ = Transfer.CopyAsync(selection.Ids.ToList()); });
        Key(VirtualKey.Delete, VirtualKeyModifiers.None, () => { if (selection.Active && source.Kind != "trash") _ = TrashAsync(selection.Ids.ToList()); });
        Key(VirtualKey.Escape, VirtualKeyModifiers.None, selection.Clear);

        // Rafraîchissement automatique : au délai choisi dans Paramètres (10 s au départ), on regarde si le serveur a des photos en plus ou en moins.
        refresh = DispatcherQueue.CreateTimer();
        refresh.Interval = TimeSpan.FromSeconds(Math.Max(5, Prefs.Current.RefreshSeconds));
        Key(VirtualKey.F5, VirtualKeyModifiers.None, Reload);
        refresh.Tick += async (_, _) =>
        {
            if (source.Kind == "locked" && VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Count == 0) await Verrou.TickAsync();
            await CheckForChangesAsync();
        };
        InitExtras();
    }

    void Attach(bool on)
    {
        MainWindow.Instance.Viewer.Changed -= OnViewerChanged;
        Prefs.Changed -= OnPrefs;
        refresh.Stop();
        if (!on) return;
        MainWindow.Instance.Viewer.Changed += OnViewerChanged;
        Prefs.Changed += OnPrefs;
        refresh.Start();
    }

    void OnViewerChanged() { if (Visibility == Visibility.Visible) Reload(); }

    void OnPrefs()
    {
        refresh.Interval = TimeSpan.FromSeconds(Math.Max(5, Prefs.Current.RefreshSeconds));
        Relayout(Top());
        if (!Prefs.Current.ShowMemories) MemoriesPanel.Visibility = Visibility.Collapsed;
    }

    void Key(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var k = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        k.Invoked += (_, e) =>
        {
            if (Visibility != Visibility.Visible || MainWindow.Instance.Viewer.Visibility == Visibility.Visible
                || FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox) return;
            e.Handled = true;
            action();
        };
        KeyboardAccelerators.Add(k);
    }

    // Filtres de la frise + ordre de tri choisi.
    string Query() => source.Query + (Prefs.Current.NewestFirst ? "" : "&order=asc");

    void OnRefresh(object sender, RoutedEventArgs e) => Reload();

    async Task CheckForChangesAsync()
    {
        if (!Prefs.Current.AutoRefresh || Visibility != Visibility.Visible || again is not null || selection.Active
            || source.Kind == "locked" // ces demandes empêcheraient le dossier de se refermer tout seul
            || LoadingPanel.Visibility == Visibility.Visible || MainWindow.Instance.Viewer.Visibility == Visibility.Visible
            || Immich.Current is null) return;
        try
        {
            var g = generation;
            var buckets = await Immich.Current.BucketsAsync(Query());
            var count = buckets.Sum(b => b.Count);
            if (g != generation) return;
            if (offline) { await LoadAsync(source, back); return; } // le serveur répond de nouveau : tout est relu, et le bandeau s'en va
            if (shownBuckets is { } shown ? Signature(buckets).SequenceEqual(shown) : count == flat.Count && buckets.Length == months.Length) return;
            var added = count - flat.Count;
            await LoadAsync(source, back, onlyChanged: true);
            if (added > 0) Say(InfoBarSeverity.Success, added == 1 ? Tr("1 nouvelle photo", "1 new photo") : Tr($"{added} nouvelles photos", $"{added} new photos"), brief: true);
            else if (added < 0) Say(InfoBarSeverity.Informational, added == -1 ? Tr("1 photo retirée ailleurs", "1 photo removed elsewhere") : Tr($"{-added} photos retirées ailleurs", $"{-added} photos removed elsewhere"), brief: true);
        }
        catch (Exception ex) { await MainWindow.Instance.LeaveIfExpiredAsync(ex); } // serveur injoignable : on réessaiera au prochain tour
    }

    static (string Key, int Count)[] Signature(Bucket[] buckets) => [.. buckets.Select(b => (b.TimeBucket, b.Count))];

    int said;
    bool offline; // le dernier chargement n'a pas trouvé le serveur

    /// brief : le message s'en va tout seul au bout de 6 secondes.
    public async void Say(InfoBarSeverity severity, string text, bool brief = false)
    {
        var n = ++said;
        MessageBox.VerticalAlignment = flat.Count == 0 ? VerticalAlignment.Top : VerticalAlignment.Bottom; // page vide : en haut, où l'on regarde
        Message.Severity = severity;
        Message.Message = text;
        ((Button)Message.ActionButton).Visibility = severity == InfoBarSeverity.Error ? Visibility.Visible : Visibility.Collapsed;
        Message.IsOpen = true;
        if (!brief) return;
        await Task.Delay(6000);
        if (n == said) Message.IsOpen = false;
    }

    void OnSort(object sender, RoutedEventArgs e)
    {
        Prefs.Current.NewestFirst = ReferenceEquals(sender, SortNewest);
        Prefs.Current.Save();
        Reload();
    }

    public FriseSource Source => source;

    /// Charge une frise depuis le serveur. Cache : affiche d'abord la dernière frise connue (démarrage instantané, hors ligne).
    /// back : action du bouton Retour (album ou personne ouverts depuis leur liste).
    /// onlyChanged : ne redemande que les mois dont le compte a changé (vérification automatique) ; les autres restent ceux affichés.
    public async Task LoadAsync(FriseSource source, Action? back = null, bool onlyChanged = false)
    {
        if (source.Kind != this.source.Kind || source.Id != this.source.Id) selection.Clear();
        this.source = source;
        this.back = back;
        again = null;
        if (!onlyChanged) shownBuckets = null; // une vérification automatique lancée entre-temps relira tout, elle aussi
        var query = Query();
        var g = ++generation;
        SortButton.Visibility = Visibility.Visible;
        Chips.Visibility = Visibility.Collapsed;
        SortButton.Content = Prefs.Current.NewestFirst ? Tr("Récentes d'abord", "Newest first") : Tr("Anciennes d'abord", "Oldest first");
        SortNewest.IsChecked = Prefs.Current.NewestFirst;
        SortOldest.IsChecked = !Prefs.Current.NewestFirst;
        TitleText.Text = source.Title;
        LockButton.Visibility = source.Kind == "locked" ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = back is null ? Visibility.Collapsed : Visibility.Visible;
        if (source.Kind != "timeline") MemoriesPanel.Visibility = Visibility.Collapsed;
        UpdateBars();
        Message.IsOpen = false;
        offline = false;
        cacheFile = source.Cache && Prefs.Current.NewestFirst ? Path.Combine(Immich.DataDir, "frise.json") : null;
        // Même frise que celle affichée (rafraîchir, favori, corbeille…) : elle reste à l'écran, à la même place, jusqu'à la nouvelle.
        var same = shownQuery == query && flat.Count > 0;
        var cached = same ? null : ReadCache();
        if (!same)
        {
            shownQuery = null;
            Show(cached ?? [], keepPlace: false);
        }
        var nothing = !same && cached is null;
        LoadingPanel.Visibility = nothing ? Visibility.Visible : Visibility.Collapsed;
        if (nothing) CountText.Text = "";
        LoadingText.Text = Tr("Connexion au serveur…", "Connecting to the server…");
        try
        {
            var api = Immich.Current!;
            await api.ConnectAsync();
            var buckets = await api.BucketsAsync(query);
            if (g != generation) return;
            var loaded = new Month[buckets.Length];
            var signature = Signature(buckets);
            var kept = Frise.Same(onlyChanged && same && shownBuckets is { } shown ? shown : [], signature);
            for (int i = 0; i < kept.Length; i++) if (kept[i] >= 0) loaded[i] = months[kept[i]];
            int done = kept.Count(k => k >= 0);
            await Parallel.ForEachAsync(Enumerable.Range(0, buckets.Length).Where(i => kept[i] < 0),
                new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (i, _) =>
                {
                    var b = await api.BucketAsync(query, buckets[i].TimeBucket);
                    var monthTitle = Frise.MonthTitle(buckets[i].TimeBucket);
                    if (source.Kind == "imports") monthTitle = Tr($"Importées en {monthTitle.ToLower(Culture)}", $"Added in {monthTitle}");
                    loaded[i] = new Month(monthTitle, b.Id, b.Ratio,
                        b.Thumbhash.Select(Frise.AverageColor).ToArray(),
                        b.IsImage.Select((img, k) => Frise.Duration(img, b.Duration[k])).ToArray(),
                        b.Id.Where((_, k) => b.IsFavorite?[k] == true).ToArray());
                    var n = Interlocked.Increment(ref done);
                    DispatcherQueue.TryEnqueue(() => { if (g == generation) LoadingText.Text = Tr($"Chargement : {n} / {buckets.Length} mois", $"Loading: {n} / {buckets.Length} months"); });
                });
            if (g != generation) return;
            if (source.Kind == "locked") foreach (var m in loaded) Thumbs.Private.UnionWith(m.Ids);
            Show(loaded);
            shownQuery = query;
            shownBuckets = signature;
            if (cacheFile is { } file)
            {
                // Hors du fil de l'interface ; seulement si c'est encore la dernière frise, et le même compte.
                var n = ++saves;
                _ = Task.Run(() =>
                {
                    try { Fichiers.Write(file, JsonSerializer.Serialize(loaded), () => n == Volatile.Read(ref saves) && ReferenceEquals(Immich.Current, api)); }
                    catch (Exception ex) { Log.Write(ex); } // pas de cache : la frise viendra du serveur au prochain démarrage
                });
            }
            if (source.Kind == "timeline" && Prefs.Current.ShowMemories) await ShowMemoriesAsync(g);
        }
        catch (Exception ex) { if (g == generation) Fail(ex, !nothing); }
        finally
        {
            if (g == generation) { LoadingPanel.Visibility = Visibility.Collapsed; selection.Keep(position.ContainsKey); }
        }
    }

    static string Relocked => Tr("Le dossier verrouillé s'est refermé tout seul : rouvre-le avec ton code.", "The locked folder locked itself: open it again with your PIN.");

    async Task LockedFailAsync()
    {
        if (!await Verrou.ExpiredAsync()) Say(InfoBarSeverity.Informational, Relocked);
    }

    async void Fail(Exception ex, bool hasCache)
    {
        // Dossier verrouillé : un refus du serveur veut dire « code redemandé », pas « session expirée ».
        if (source.Kind == "locked" && ex is SessionExpiredException or HttpRequestException { StatusCode: not null }) { _ = LockedFailAsync(); return; }
        if (await MainWindow.Instance.LeaveIfExpiredAsync(ex)) return;
        offline = ex is OfflineException or HttpRequestException { StatusCode: null } or TaskCanceledException;
        if (hasCache && offline) Say(InfoBarSeverity.Informational, Tr("Hors ligne : voici la dernière frise connue.", "Offline: here is the last known timeline."));
        else Say(InfoBarSeverity.Error, ex is IrisException ? ex.Message : Tr("Impossible de charger les photos. ", "Couldn't load the photos. ") + Erreur.Text(ex));
    }

    // ---- Listes calculées par le serveur : recherche, doublons ----

    Func<Task<(Month[] Blocks, string Count)>>? lister; // null : frise par mois classique
    SearchQuery? search;

    public Task SearchAsync(SearchQuery q) =>
        ShowListAsync(new FriseSource(q.Text.Length > 0 ? Tr($"« {q.Text} »", $"“{q.Text}”") : q.City ?? Tr("Recherche", "Search"), "", "search"), q, Tr("Recherche…", "Searching…"), async api =>
        {
            var found = await api.SearchAsync(q);
            // Recherche par le sens : un seul bloc, par pertinence. Par filtres : rangée par mois, comme la frise.
            Month[] blocks = found.Length == 0 ? []
                : q.Text.Length > 0 && q.Mode == "smart" ? [ToMonth(Tr("Les plus proches", "Closest matches"), found)]
                : ByDate(found);
            var smart = q.Text.Length > 0 && q.Mode == "smart"; // le serveur rend toujours les plus proches, pas un compte exact
            return (blocks, found.Length switch { 0 => Tr("Aucun résultat", "No results"), 1 => Tr("1 résultat", "1 result"), var n when smart => Tr($"les {n} plus proches", $"{n} closest matches"), var n => Tr($"{n} résultats", $"{n} results") });
        });

    // Rangée par mois ; par année quand les résultats sont trop clairsemés (sinon une photo par bloc).
    static Month[] ByDate(Asset[] found)
    {
        var dated = found.Where(a => a.LocalDateTime.Length >= 10).ToArray();
        var months = dated.GroupBy(a => a.LocalDateTime[..7]).ToArray();
        if (dated.Length >= 8 * months.Length)
            return months.Select(m => ToMonth(Frise.MonthTitle(m.Key + "-01"), m.ToArray())).ToArray();
        return dated.GroupBy(a => a.LocalDateTime[..4]).Select(y => ToMonth(y.Key, y.ToArray())).ToArray();
    }

    /// Les groupes de photos semblables trouvés par Immich : on coche celles en trop, puis Suppr.
    public Task DuplicatesAsync() =>
        ShowListAsync(new FriseSource(Tr("Doublons", "Duplicates"), "", "duplicates"), null, Tr("Recherche des doublons…", "Looking for duplicates…"), async api =>
        {
            var groups = (await api.DuplicatesAsync()).Where(d => d.Assets.Length > 1).ToArray();
            dupGroups = groups;
            // Les copies en trop : tout sauf la photo qu'Immich conseille de garder (la meilleure qualité).
            extras = [.. groups.SelectMany(d =>
            {
                var keep = Best(d);
                return d.Assets.Select(a => a.Id).Where(id => !keep.Contains(id));
            })];
            var blocks = groups
                .Select((d, i) => ToMonth(Tr($"Groupe {i + 1} · {d.Assets.Length} photos semblables", $"Group {i + 1} · {d.Assets.Length} similar photos"), d.Assets)).ToArray();
            return (blocks, blocks.Length switch { 0 => Tr("Aucun doublon", "No duplicates"), 1 => Tr("1 groupe", "1 group"), var n => Tr($"{n} groupes", $"{n} groups") });
        });

    /// La photo (ou les photos) d'un groupe qu'Immich conseille de garder ; jamais vide.
    static string[] Best(Duplicate d) =>
        d.Assets.Select(a => a.Id).Where(id => d.SuggestedKeepAssetIds?.Contains(id) == true).ToArray() is { Length: > 0 } k ? k : [d.Assets[0].Id];

    string[] extras = [];
    void OnSelectExtras(object sender, RoutedEventArgs e) => selection.SelectAll(extras);

    Func<Task>? again; // relance la liste affichée (Rafraîchir, F5) ; null pour une frise par mois

    async Task ShowListAsync(FriseSource src, SearchQuery? q, string waiting, Func<Immich, Task<(Month[] Blocks, string Count)>> list, Action? goBack = null, bool reload = false)
    {
        again = () => ShowListAsync(src, q, waiting, list, goBack, reload: true);
        if (!reload) selection.Clear(); // une autre recherche, une autre liste : rien ne reste coché
        source = src;
        search = q;
        lister = () => list(Immich.Current!);
        back = goBack;
        cacheFile = null;
        var g = ++generation;
        TitleText.Text = source.Title;
        BackButton.Visibility = goBack is null ? Visibility.Collapsed : Visibility.Visible;
        MemoriesPanel.Visibility = Visibility.Collapsed;
        SortButton.Visibility = Visibility.Collapsed;
        LockButton.Visibility = Visibility.Collapsed;
        Chips.Visibility = q is null ? Visibility.Collapsed : Visibility.Visible;
        if (q is not null) Chips.Show(q);
        UpdateBars();
        Message.IsOpen = false;
        shownQuery = null;
        if (!reload || flat.Count == 0) // sinon la liste reste à l'écran jusqu'à la nouvelle
        {
            Show([], keepPlace: false);
            CountText.Text = "";
            LoadingPanel.Visibility = Visibility.Visible;
            LoadingText.Text = waiting;
        }
        try
        {
            await Immich.Current!.ConnectAsync();
            var (blocks, count) = await lister();
            if (g != generation) return;
            Show(blocks);
            CountText.Text = count;
        }
        catch (Exception ex) { if (g == generation) Fail(ex, false); }
        finally
        {
            if (g == generation) { LoadingPanel.Visibility = Visibility.Collapsed; selection.Keep(position.ContainsKey); }
        }
    }

    /// « Afficher dans la photothèque » : demandé depuis une recherche, un album, la visionneuse…
    public static event Action<string>? ShowInTimeline;
    public static void RequestShowInTimeline(string id) => ShowInTimeline?.Invoke(id);

    /// « Photos qui ressemblent » : demandé depuis la visionneuse (identifiant et nom de la photo).
    public static event Action<string, string>? SimilarRequested;
    public static void RequestSimilar(string id, string name) => SimilarRequested?.Invoke(id, name);

    /// La recherche affichée, ou null.
    public SearchQuery? Search => source.Kind == "search" ? search : null;

    /// De quoi revenir plus tard à la liste affichée maintenant, là où se trouve une photo.
    public Func<string, Task> Bookmark()
    {
        var (was, wasBack, wasAgain) = (source, back, again);
        return async id =>
        {
            selection.Clear();
            Show([], keepPlace: false); // la liste qu'on quitte ne reste pas à l'écran en attendant
            await (wasAgain is not null ? wasAgain() : LoadAsync(was, wasBack));
            if (source == was) await RevealAsync(id);
        };
    }

    /// Fait défiler jusqu'à la photo et la fait clignoter pour qu'on la repère. Faux si elle n'est pas dans cette liste.
    public async Task<bool> RevealAsync(string id)
    {
        if (!position.TryGetValue(id, out var n) || n >= rowOf.Length) return false;
        var i = rowOf[n];
        // Les souvenirs peuvent arriver au-dessus entre-temps : on vise, on laisse se dessiner, on corrige.
        for (int k = 0; k < 6; k++)
        {
            var y = Math.Max(0, Repeater.ActualOffset.Y + offsets[i] - (Scroller.ViewportHeight - rows[i].Height) / 2);
            if (k > 0 && Math.Abs(Scroller.VerticalOffset - y) < 4) break;
            Scroller.ChangeView(null, y, null, true);
            await Task.Delay(150);
        }
        if (Repeater.TryGetElement(i) is not RowView row || row.Tile(id) is not PhotoTile tile) return true;
        for (int k = 0; k < 3; k++)
        {
            tile.Opacity = 0.2;
            await Task.Delay(180);
            tile.Opacity = 1;
            await Task.Delay(180);
        }
        return true;
    }

    static Month ToMonth(string title, Asset[] assets, string?[]? badges = null) => new(title,
        assets.Select(a => a.Id).ToArray(),
        assets.Select(a => a.Width is double w && a.Height is double h && h > 0 ? w / h : 1).ToArray(),
        assets.Select(a => Frise.AverageColor(a.Thumbhash)).ToArray(),
        badges ?? assets.Select(a => Frise.Duration(a.Type != "VIDEO", a.Duration)).ToArray(),
        assets.Where(a => a.IsFavorite).Select(a => a.Id).ToArray());

    // ---- Souvenirs du jour ----

    async Task ShowMemoriesAsync(int g)
    {
        Memory[] memories;
        try { memories = await Immich.Current!.MemoriesAsync(); }
        catch (Exception) { return; } // pas de souvenirs : la frise suffit
        if (g != generation) return;
        LeaveCursor(Memories);
        Memories.Children.Clear(); // seulement maintenant : sinon la frise saute pendant l'attente
        var covers = new List<(Image, string)>();
        foreach (var m in memories.Where(m => m.Assets.Length > 0))
        {
            var years = m.Data?.Year is int y ? DateTime.Now.Year - y : 0;
            var label = years switch { 0 => Tr("Souvenir", "Memory"), 1 => Tr("Il y a 1 an", "1 year ago"), _ => Tr($"Il y a {years} ans", $"{years} years ago") };
            var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
            var ring = new Border { Width = 88, Height = 88, CornerRadius = new CornerRadius(44), Child = image,
                BorderThickness = new Thickness(3), BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] };
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(ring);
            stack.Children.Add(new TextBlock { Text = label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
            var button = new Button { Content = stack, Style = (Style)Application.Current.Resources["SubtleButtonStyle"], Padding = new Thickness(6) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, Tr("Souvenir : ", "Memory: ") + label);
            var ids = m.Assets.Select(a => a.Id).ToList();
            button.Click += (_, _) => MainWindow.Instance.Viewer.Open(ids, 0, ring);
            Memories.Children.Add(button);
            covers.Add((image, ids[0]));
        }
        // Les ronds s'affichent tout de suite ; leurs images arrivent ensuite.
        MemoriesPanel.Visibility = Memories.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (image, id) in covers)
            try { image.Source = await Thumbs.ToBitmapAsync(await Thumbs.GetAsync(id, default)); } catch (Exception) { }
    }

    Month[]? ReadCache()
    {
        try { return cacheFile is null ? null : JsonSerializer.Deserialize<Month[]>(File.ReadAllText(cacheFile)); }
        catch { return null; } // pas encore de cache, ou cache d'une ancienne version : on recharge depuis le serveur
    }

    void Show(Month[] loaded, bool keepPlace = true)
    {
        var top = keepPlace ? Top() : null;
        if (!keepPlace) { held = null; Scroller.ChangeView(null, 0, null, true); }
        HoldCursor();
        var (old, at) = (flat, cursor?.Id is string on && position.TryGetValue(on, out var place) ? place : -1);
        months = loaded;
        flat = months.SelectMany(m => m.Ids).ToList();
        position = new Dictionary<string, int>(flat.Count);
        for (int i = 0; i < flat.Count; i++) position[flat[i]] = i;
        if (cursor is { } was) cursor = (at < 0 ? null : Frise.Nearest(old, at, position.ContainsKey), was.State);
        favorites.Clear();
        foreach (var m in months) favorites.UnionWith(m.Favorites ?? []);
        if (selection.Active) UpdateBars();
        CountText.Text = flat.Count switch { 0 => Tr("Aucune photo", "No photos"), 1 => Tr("1 élément", "1 item"), var n => Tr($"{n:N0} photos et vidéos", $"{n.ToString("N0", Culture)} photos and videos") };
        Relayout(top);
    }

    void OnRepeaterSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(Repeater.ActualWidth - laidOutWidth) >= 1) Relayout(Top());
    }

    /// La photo en haut de l'écran (l'ancienne liste, sa place dedans, et combien elle dépasse du bord) ; null tout en haut de la frise.
    (List<string> Old, int Index, double Above)? Top()
    {
        if (held is { } h && Math.Abs(Scroller.VerticalOffset - h.Offset) < 1 && position.TryGetValue(h.Id, out var same)) return (flat, same, h.Above);
        var y = Scroller.VerticalOffset - Repeater.ActualOffset.Y;
        if (y <= 0) return null;
        for (int i = Frise.RowAt(offsets, y); i < rows.Count; i++)
            if (rows[i] is PhotoRow p) return position.TryGetValue(p.Cells[0].Id, out var n) ? (flat, n, offsets[i] - y) : null;
        return null;
    }

    void ScrollTo(double y) => Scroller.ChangeView(null, y, null, true);

    // Changer les lignes ferait sauter le curseur du clavier sur une photo hors de l'écran, que la liste irait montrer.
    // Il attend donc sur la liste elle-même, puis revient sur sa photo, sans rien faire défiler.
    (string? Id, FocusState State)? cursor;
    int cursorTurn;

    void HoldCursor()
    {
        if (XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is PhotoTile { Id: string id } tile) ParkCursor(id, tile.FocusState);
    }

    void ParkCursor(string? id, FocusState state)
    {
        cursor = (id, state);
        Scroller.IsTabStop = true;
        Scroller.Focus(FocusState.Programmatic);
    }

    /// Cette partie de la page va disparaître : si le curseur y est, il passe à la première photo à l'écran.
    void LeaveCursor(UIElement part)
    {
        if (!Clavier.In(part)) return;
        ParkCursor(null, FocusState.Programmatic);
        ReturnCursor();
    }

    async void ReturnCursor()
    {
        if (cursor is null) return;
        var turn = ++cursorTurn;
        await Task.Delay(200); // que la liste soit dessinée à sa nouvelle place
        if (turn != cursorTurn || XamlRoot is null || cursor is not { } c) return;
        cursor = null;
        // Déjà parti ailleurs (clic, touche Tab) : on n'y touche pas.
        if (!ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), Scroller) || (OnScreen(c.Id) ?? OnScreen(null))?.Focus(c.State) == true)
            Scroller.IsTabStop = false;
    }

    /// La vignette d'une photo, seulement si elle est entière à l'écran ; null : la première à l'écran.
    PhotoTile? OnScreen(string? id)
    {
        double top = Scroller.VerticalOffset - Repeater.ActualOffset.Y, bottom = top + Scroller.ViewportHeight;
        for (int i = Frise.RowAt(offsets, top); i < rows.Count && offsets[i] + rows[i].Height <= bottom; i++)
            if (offsets[i] >= top && rows[i] is PhotoRow p && (id is null || p.Cells.Any(c => c.Id == id)) && Repeater.TryGetElement(i) is RowView row)
                return row.Tile(id ?? p.Cells[0].Id);
        return null;
    }

    /// Recalcule les lignes ; top : la photo à garder en haut de l'écran.
    void Relayout((List<string> Old, int Index, double Above)? top)
    {
        HoldCursor();
        ReturnCursor();
        var width = Repeater.ActualWidth;
        if (width < 100) return;
        laidOutWidth = width;
        rows = Frise.Layout(months, width, Prefs.Current.RowHeight, Gap);
        offsets = new double[rows.Count];
        monthOf = new string[rows.Count];
        rowOf = new int[flat.Count];
        int seen = 0;
        double y = 0;
        string current = "";
        for (int i = 0; i < rows.Count; i++)
        {
            offsets[i] = y;
            y += rows[i].Height + Gap;
            if (rows[i] is HeaderRow h) current = h.Title;
            else foreach (var _ in ((PhotoRow)rows[i]).Cells) rowOf[seen++] = i;
            monthOf[i] = current;
        }
        total = y;
        Lines.Set(offsets, total);
        Repeater.ItemsSource = rows;
        DrawYears();
        held = null;
        if (top is not { } t) return;
        if (Frise.Nearest(t.Old, t.Index, position.ContainsKey) is not string id) { ScrollTo(0); return; } // tout autre liste
        Scroller.UpdateLayout(); // la nouvelle hauteur, avant d'y défiler
        var target = Repeater.ActualOffset.Y + offsets[rowOf[position[id]]] - t.Above;
        held = (id, t.Above, target);
        ScrollTo(target);
    }

    void OpenPhoto(string id, UIElement tile)
    {
        if (position.TryGetValue(id, out var index)) MainWindow.Instance.Viewer.Open(flat, index, tile);
    }

    void OnRetry(object sender, RoutedEventArgs e) => Reload();

    void Reload() => _ = again is not null ? again() : LoadAsync(source, back);

    /// Le réseau vient d'être reconnu : ce qui n'avait pas pu se charger est relu.
    public void Retry() { if (offline) Reload(); }

    void OnBack(object sender, RoutedEventArgs e) => back?.Invoke();

    // ---- Sélection et actions ----

    void UpdateBars()
    {
        var k = source.Kind;
        var n = selection.Ids.Count;
        if (n == 0) LeaveCursor(SelectionBar);
        SelectionBar.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        PersonBar.Visibility = n == 0 && k == "person" ? Visibility.Visible : Visibility.Collapsed;
        AlbumBar.Visibility = n == 0 && k == "album" ? Visibility.Visible : Visibility.Collapsed;
        RestoreAllButton.Visibility = EmptyTrashButton.Visibility = n == 0 && k == "trash" ? Visibility.Visible : Visibility.Collapsed;
        CountText.Visibility = Whole.ActualWidth < 700 && (k is "album" or "person" or "trash") ? Visibility.Collapsed : Visibility.Visible; // petite fenêtre : la place va au titre
        NoteText.Text = source.Note ?? "";
        NoteText.Visibility = string.IsNullOrWhiteSpace(source.Note) ? Visibility.Collapsed : Visibility.Visible;
        SelectionText.Text = n == 1 ? Tr("1 sélectionnée", "1 selected") : Tr($"{n} sélectionnées", $"{n} selected");
        static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        ExtrasButton.Visibility = V(k == "duplicates" && n == 0);
        FavoriteButton.Visibility = AlbumButton.Visibility = DeleteButton.Visibility = ExportButton.Visibility = V(k != "trash");
        var (heart, label) = AllFavorite(selection.Ids) ? ("\uEA92", Tr("Retirer des favoris", "Remove from favourites")) : ("\uEB51", Tr("Ajouter aux favoris", "Add to favourites"));
        ((FontIcon)FavoriteButton.Content).Glyph = heart;
        ToolTipService.SetToolTip(FavoriteButton, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FavoriteButton, label);
        if (k == "locked") FavoriteButton.Visibility = AlbumButton.Visibility = Visibility.Collapsed;
        ArchiveButton.Visibility = V(k is "timeline" or "favorites" or "archive" or "person" or "search");
        ArchiveButton.Content = k == "archive" ? Tr("Désarchiver", "Unarchive") : Tr("Archiver", "Archive");
        RemoveFromAlbumButton.Visibility = V(k == "album");
        RestoreButton.Visibility = V(k == "trash");
    }

    void OnClearSelection(object sender, RoutedEventArgs e) => selection.Clear();

    /// Lance une action du serveur sur la sélection, puis recharge la frise. Faux si elle a raté (c'est déjà dit).
    async Task<bool> Act(Func<Immich, string[], Task> action, bool reload = true, IEnumerable<string>? only = null)
    {
        var ids = (only ?? selection.Ids).ToArray();
        try
        {
            await action(Immich.Current!, ids);
            selection.Drop(ids); // clic droit sur une photo pas cochée : les photos cochées le restent
            if (reload) Reload();
            else shownBuckets = null; // changé ici sans relire la frise : la prochaine vérification relira tous les mois
            return true;
        }
        catch (SessionExpiredException) when (source.Kind == "locked") { await Dialogs.ErrorAsync(new IrisException(Relocked)); }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
        return false;
    }

    async void OnExport(object sender, RoutedEventArgs e)
    {
        var ids = selection.Ids.ToList();
        if (await Transfer.ExportAsync(ids)) selection.Drop(ids);
    }

    async void OnFavorite(object sender, RoutedEventArgs e) => await FavoriteAsync(selection.Ids.ToList());

    bool AllFavorite(IReadOnlyCollection<string> ids) => source.Kind == "favorites" || ids.Count > 0 && ids.All(favorites.Contains);

    /// Ajoute aux favoris ; si toutes ces photos y sont déjà, les en retire.
    async Task FavoriteAsync(IReadOnlyCollection<string> photos)
    {
        var remove = AllFavorite(photos);
        await Act(async (api, ids) =>
        {
            await api.SetFavoriteAsync(ids, !remove);
            if (remove) favorites.ExceptWith(ids); else favorites.UnionWith(ids);
        }, reload: source.Kind == "favorites", only: photos);
    }

    async void OnArchive(object sender, RoutedEventArgs e) =>
        await Act((api, ids) => api.SetVisibilityAsync(ids, source.Kind == "archive" ? "timeline" : "archive"));

    async void OnRestore(object sender, RoutedEventArgs e) => await Act((api, ids) => api.RestoreAsync(ids));

    async void OnRestoreAll(object sender, RoutedEventArgs e)
    {
        var n = flat.Count;
        if (n == 0) { Say(InfoBarSeverity.Informational, Tr("La corbeille est vide.", "The trash is empty."), brief: true); return; }
        if (!await Dialogs.ConfirmAsync(Tr("Tout restaurer ?", "Restore everything?"), n == 1
                ? Tr("L'élément de la corbeille revient dans ta photothèque.", "The item in the trash goes back to your library.")
                : Tr($"Les {n} éléments de la corbeille reviennent dans ta photothèque.", $"The {n} items in the trash go back to your library."), Tr("Tout restaurer", "Restore all"))) return;
        if (await Act((api, _) => api.RestoreAllAsync(), only: [])) Say(InfoBarSeverity.Success, n == 1 ? Tr("1 élément restauré.", "1 item restored.") : Tr($"{n} éléments restaurés.", $"{n} items restored."), brief: true);
    }

    async void OnEmptyTrash(object sender, RoutedEventArgs e)
    {
        var n = flat.Count;
        if (n == 0) { Say(InfoBarSeverity.Informational, Tr("La corbeille est vide.", "The trash is empty."), brief: true); return; }
        if (!await Dialogs.ConfirmAsync(Tr("Vider la corbeille ?", "Empty the trash?"),
                (n == 1
                    ? Tr("L'élément de la corbeille sera effacé pour de bon du serveur, ici et dans l'appli Immich. Tu ne pourras pas le récupérer.",
                        "The item in the trash will be permanently deleted from the server, here and in the Immich app. You won't be able to get it back.")
                    : Tr($"Les {n} éléments de la corbeille seront effacés pour de bon du serveur, ici et dans l'appli Immich. Tu ne pourras pas les récupérer.",
                        $"The {n} items in the trash will be permanently deleted from the server, here and in the Immich app. You won't be able to get them back."))
                + "\n\n" + Tr("Les photos du dossier verrouillé qui ont été jetées sont effacées aussi, même si tu ne les vois pas forcément ici.",
                    "Trashed photos from the locked folder are deleted too, even if you can't see them here."),
                Tr("Effacer pour de bon", "Delete permanently"), danger: true)) return;
        var count = 0;
        var shown = flat.ToArray();
        if (await Act(async (api, _) =>
            {
                count = await api.EmptyTrashAsync();
                emptied.UnionWith(shown); // avant que la page soit relue
            }, only: []))
            Say(InfoBarSeverity.Success, count == 0 ? Tr("Corbeille vidée : tout était déjà en cours d'effacement.", "Trash emptied: everything was already being deleted.")
                : count == 1 ? Tr("Corbeille vidée : 1 élément effacé pour de bon.", "Trash emptied: 1 item permanently deleted.")
                : Tr($"Corbeille vidée : {count} éléments effacés pour de bon.", $"Trash emptied: {count} items permanently deleted."), brief: true);
    }

    async void OnRemoveFromAlbum(object sender, RoutedEventArgs e) =>
        await Act((api, ids) => api.RemoveFromAlbumAsync(source.Id!, ids));

    async void OnDelete(object sender, RoutedEventArgs e) => await TrashAsync(selection.Ids.ToList());

    async Task TrashAsync(IReadOnlyCollection<string> ids)
    {
        if (source.Kind == "duplicates") { await ResolveAsync(ids); return; }
        var n = ids.Count;
        if (await Dialogs.ConfirmAsync(n == 1 ? Tr("Mettre cet élément à la corbeille ?", "Move this item to the trash?") : Tr($"Mettre ces {n} éléments à la corbeille ?", $"Move these {n} items to the trash?"),
                n == 1 ? Tr("Il reste récupérable 30 jours dans la corbeille d'Immich.", "You can restore it from the Immich trash for 30 days.")
                    : Tr("Ils restent récupérables 30 jours dans la corbeille d'Immich.", "You can restore them from the Immich trash for 30 days."), Tr("Mettre à la corbeille", "Move to trash")))
            await Act((api, x) => api.TrashAsync(x), only: ids);
    }

    // ---- Clic droit sur une photo (ou sur les photos cochées si elle en fait partie) ----

    void OnTileMenuOpening(object? sender, object e)
    {
        var menu = (MenuFlyout)sender!;
        menu.Items.Clear();
        if (menu.Target is not PhotoTile { Id: string id } tile) return;
        List<string> ids = selection.Ids.Contains(id) ? [.. selection.Ids] : [id];
        var many = ids.Count > 1;
        var k = source.Kind;
        void Add(string text, string glyph, Action click, string? keys = null)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        void Line() => menu.Items.Add(new MenuFlyoutSeparator());

        if (!many) Add(Tr("Ouvrir", "Open"), "\uE8A7", () => OpenPhoto(id, tile), Tr("Entrée", "Enter"));
        Add(many ? Tr($"Copier les {ids.Count} photos", $"Copy {ids.Count} photos") : Tr("Copier", "Copy"), "\uE8C8", () => _ = Transfer.CopyAsync(ids), "Ctrl+C");
        if (!many) Add(Tr("Ouvrir avec…", "Open with…"), "\uE7AC", async () => { if (await Transfer.OpenWithAsync(id) is string said) Say(InfoBarSeverity.Informational, said); });
        var shareable = k is not ("trash" or "locked");
        if (shareable) Add(Tr("Partager par un lien…", "Share with a link…"), "\uE71B", () => _ = ShareAsync(ids));
        Add(many ? Tr("Exporter les originaux…", "Export originals…") : Tr("Exporter l'original…", "Export original…"), "\uE896", () => _ = Transfer.ExportAsync(ids));
        if (!many && k is not ("timeline" or "trash" or "archive" or "locked")) Add(Tr("Afficher dans la photothèque", "Show in library"), "\uE8B9", () => RequestShowInTimeline(id));
        Line();
        if (k == "trash")
        {
            Add(Tr("Restaurer", "Restore"), "\uE777", () => _ = Act((api, x) => api.RestoreAsync(x), only: ids));
        }
        else if (k == "locked")
        {
            Add(Tr("Retirer du dossier verrouillé", "Remove from locked folder"), "\uE785", () => _ = Act((api, x) => api.SetVisibilityAsync(x, "timeline"), only: ids));
            Line();
            Add(Tr("Mettre à la corbeille", "Move to trash"), "\uE74D", () => _ = TrashAsync(ids), Tr("Suppr", "Delete"));
        }
        else
        {
            var known = AllFavorite(ids);
            Add(known ? Tr("Retirer des favoris", "Remove from favourites") : Tr("Ajouter aux favoris", "Add to favourites"), known ? "\uEA92" : "\uEB51", () => _ = FavoriteAsync(ids));
            var albums = new MenuFlyoutSubItem { Text = Tr("Ajouter à un album", "Add to album"), Icon = new FontIcon { Glyph = "\uE710" } };
            menu.Items.Add(albums);
            _ = FillAlbumsAsync(albums.Items, ids);
            if (k == "album")
            {
                var moves = new MenuFlyoutSubItem { Text = Tr("Déplacer vers un autre album", "Move to another album"), Icon = new FontIcon { Glyph = "\uE8DE" } };
                menu.Items.Add(moves);
                _ = FillAlbumsAsync(moves.Items, ids, from: source.Id);
            }
            if (k == "album" && !many) Add(Tr("Utiliser comme couverture de l'album", "Use as album cover"), "\uE91B", async () =>
            {
                if (await Act((api, x) => api.EditAlbumAsync(source.Id!, new { albumThumbnailAssetId = x[0] }), reload: false, only: ids)) Say(InfoBarSeverity.Success, Tr("C'est la nouvelle couverture de l'album.", "This is now the album cover."), brief: true);
            });
            if (k == "album") Add(Tr("Retirer de l'album", "Remove from album"), "\uE738", () => _ = Act((api, x) => api.RemoveFromAlbumAsync(source.Id!, x), only: ids));
            Add(Tr("Ajouter une étiquette…", "Add a tag…"), "\uE8EC", () => _ = TagPhotosAsync(ids));
            Add(Tr("Modifier la date…", "Change date…"), "\uE787", () => _ = EditDateAsync(ids));
            Add(Tr("Modifier le lieu…", "Change location…"), "\uE707", () => _ = EditPlaceAsync(ids));
            Add(Tr("Mettre dans le dossier verrouillé…", "Move to locked folder…"), "\uE72E", () => _ = MoveToLockedAsync(ids));
            if (k is "timeline" or "favorites" or "archive" or "person" or "search")
                Add(k == "archive" ? Tr("Désarchiver", "Unarchive") : Tr("Archiver", "Archive"), "\uE7B8",
                    () => _ = Act((api, x) => api.SetVisibilityAsync(x, k == "archive" ? "timeline" : "archive"), only: ids));
            Line();
            Add(Tr("Mettre à la corbeille", "Move to trash"), "\uE74D", () => _ = TrashAsync(ids), Tr("Suppr", "Delete"));
        }
        if (k == "duplicates" && !many && dupGroups.FirstOrDefault(d => d.Assets.Any(a => a.Id == id)) is { } group)
        {
            Line();
            Add(Tr("Garder celle-ci, jeter les autres du groupe", "Keep this one, trash the rest of the group"), "\uE73E", () => _ = ResolveAsync([.. group.Assets.Select(a => a.Id).Where(x => x != id)]));
        }
        if (selection.Active) { Line(); Add(Tr("Tout décocher", "Clear selection"), "\uE711", selection.Clear, Tr("Échap", "Esc")); }
        else { Line(); Add(Tr("Cocher", "Select"), "\uE73E", () => selection.Toggle(id), Tr("Ctrl+clic", "Ctrl+click")); }
    }

    /// L'album ouvert vient d'être supprimé (ou quitté) : la page Albums prend la place, avec ce message.
    public event Action<string>? AlbumGone;

    async void OnAlbumMore(object sender, RoutedEventArgs e)
    {
        var id = source.Id!;
        try
        {
            var album = await Immich.Current!.AlbumAsync(id);
            if (source.Id != id) return; // parti ailleurs entre-temps
            var gone = false;
            var menu = new MenuFlyout();
            GestionAlbum.Fill(menu.Items, album, open: null, a =>
            {
                if (source.Id != id) return;
                source = source with { Title = a.AlbumName, Note = a.Description };
                TitleText.Text = a.AlbumName;
                UpdateBars();
            }, () => gone = true, text => { if (gone) AlbumGone?.Invoke(text); else Say(InfoBarSeverity.Success, text, brief: true); });
            menu.ShowAt(AlbumMoreButton);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    // Lien public d'Immich (comme « Partager » sur le site) copié dans le presse-papiers.
    async Task ShareAsync(IReadOnlyCollection<string> ids)
    {
        if (await Partage.PhotosAsync(ids) is string link) Say(InfoBarSeverity.Success, Tr("Lien de partage copié : ", "Shared link copied: ") + link);
    }

    async void OnShareAlbum(object sender, RoutedEventArgs e)
    {
        if (await Partage.AlbumAsync(source.Id!, source.Title, flat.Count, flat) is string link) Say(InfoBarSeverity.Success, Tr("Lien de l'album copié : ", "Album link copied: ") + link);
    }

    /// Range des photos dans un album, et le dit. from : l'album ouvert, d'où les retirer ensuite (déplacement).
    async Task FileAsync(string album, Func<Immich, string[], Task<string[]>> add, IReadOnlyCollection<string> ids, string? from)
    {
        var refused = 0;
        if (!await Act(async (api, x) =>
            {
                var no = await add(api, x);
                refused = no.Length;
                // On ne retire que ce qui est bien arrivé : une photo refusée reste dans l'album ouvert.
                if (from is not null && x.Except(no).ToArray() is { Length: > 0 } ok) await api.RemoveFromAlbumAsync(from, ok);
            }, reload: from is not null, only: ids)) return;
        var done = ids.Count - refused;
        var verb = from is null ? "rangée" : "déplacée";
        var verbEn = from is null ? "added" : "moved";
        if (refused == 0)
            Say(InfoBarSeverity.Success, Tr((done == 1 ? $"Photo {verb}" : $"{done} photos {verb}s") + $" dans l'album « {album} ».",
                (done == 1 ? $"Photo {verbEn}" : $"{done} photos {verbEn}") + $" to the album “{album}”."), brief: true);
        else
            Say(InfoBarSeverity.Warning, Tr((done == 0 ? $"Aucune photo {verb}" : done == 1 ? $"1 photo {verb}" : $"{done} photos {verb}s") + $" dans l'album « {album} ». "
                    + (refused == 1 ? "1 photo refusée par le serveur" : $"{refused} photos refusées par le serveur")
                    + (from is null ? "." : refused == 1 ? " est restée ici." : " sont restées ici."),
                (done == 0 ? $"No photo {verbEn}" : done == 1 ? $"1 photo {verbEn}" : $"{done} photos {verbEn}") + $" to the album “{album}”. "
                    + (refused == 1 ? "1 photo refused by the server" : $"{refused} photos refused by the server")
                    + (from is null ? "." : " stayed here.")));
    }

    /// Les albums où ranger ces photos (seulement ceux que je peux modifier). from : déplacer depuis cet album, qui n'est pas proposé.
    async Task FillAlbumsAsync(IList<MenuFlyoutItemBase> items, IReadOnlyCollection<string> ids, string? from = null)
    {
        var create = new MenuFlyoutItem { Text = Tr("Nouvel album…", "New album…"), Icon = new FontIcon { Glyph = "\uE710" } };
        create.Click += async (_, _) =>
        {
            var name = await Dialogs.AskAsync(Tr("Nouvel album", "New album"), Tr("Nom de l'album", "Album name"));
            // Créé vide puis rempli : à la création, Immich écarte sans le dire les photos qu'il refuse.
            if (name is not null) await FileAsync(name, async (api, x) => await api.AddToAlbumAsync((await api.CreateAlbumAsync(name, [])).Id, x), ids, from);
        };
        items.Add(create);
        items.Add(new MenuFlyoutSeparator());
        try
        {
            foreach (var album in (await Immich.Current!.AlbumsAsync()).Where(a => a.CanEdit && a.Id != from).OrderBy(a => a.AlbumName))
            {
                var item = new MenuFlyoutItem { Text = album.AlbumName };
                item.Click += async (_, _) => await FileAsync(album.AlbumName, (api, x) => api.AddToAlbumAsync(album.Id, x), ids, from);
                items.Add(item);
            }
        }
        catch (Exception) { items.Add(new MenuFlyoutItem { Text = Tr("Albums indisponibles", "Albums unavailable"), IsEnabled = false }); }
    }

    // Menu « Ajouter à un album » de la barre du haut : rempli à l'ouverture avec les albums du serveur.
    void OnAlbumMenuOpening(object? sender, object e)
    {
        AlbumMenu.Items.Clear();
        _ = FillAlbumsAsync(AlbumMenu.Items, selection.Ids.ToList());
    }

    // ---- Personne : nommer, fusionner ----

    async void OnRename(object sender, RoutedEventArgs e)
    {
        if (await GestionPersonne.RenameAsync(source.Id!, source.Title) is not { } name) return;
        source = source with { Title = name };
        TitleText.Text = name;
    }

    async void OnMerge(object sender, RoutedEventArgs e)
    {
        if (await GestionPersonne.MergeAsync(source.Id!, source.Title) is { } other)
            await LoadAsync(source with { Title = other.Name, Id = other.Id, Query = $"personId={other.Id}&visibility=timeline" }, back);
    }

    /// Une étiquette a été ajoutée à des photos : la page Étiquettes doit être relue.
    public event Action? TagsChanged;

    // ---- Réglette de dates ----

    void DrawYears()
    {
        YearMarks.Children.Clear();
        var h = Scrubber.ActualHeight;
        if (total <= 0 || h <= 0) return;
        string last = "";
        double lastY = double.MinValue;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not HeaderRow header) continue;
            var year = header.Title[^4..];
            if (year == last || !int.TryParse(year, out _)) continue;
            last = year;
            var y = offsets[i] / total * h;
            if (y - lastY < 18) continue; // années trop serrées : on n'écrit que la première
            lastY = y;
            var t = new TextBlock { Text = year, FontSize = 12, Opacity = 0.7 };
            Canvas.SetLeft(t, 10);
            Canvas.SetTop(t, Math.Min(y, h - 16));
            YearMarks.Children.Add(t);
        }
    }

    void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        var frac = Scroller.ScrollableHeight > 0 ? Scroller.VerticalOffset / Scroller.ScrollableHeight : 0;
        ScrubThumb.Translation = new Vector3(0, (float)(frac * Math.Max(0, Scrubber.ActualHeight - 3)), 0);
    }

    void OnScrubPressed(object sender, PointerRoutedEventArgs e)
    {
        scrubbing = Scrubber.CapturePointer(e.Pointer);
        ScrubTo(e);
    }

    void OnScrubMoved(object sender, PointerRoutedEventArgs e)
    {
        if (scrubbing) ScrubTo(e);
    }

    void OnScrubReleased(object sender, PointerRoutedEventArgs e)
    {
        scrubbing = false;
        lastScrub = -1;
        Scrubber.ReleasePointerCaptures();
        Bubble.Visibility = Visibility.Collapsed;
    }

    void ScrubTo(PointerRoutedEventArgs e)
    {
        if (rows.Count == 0 || Scrubber.ActualHeight <= 0) return;
        var y = Math.Clamp(e.GetCurrentPoint(Scrubber).Position.Y, 0, Scrubber.ActualHeight);
        int i = Frise.RowAt(offsets, y / Scrubber.ActualHeight * total);
        BubbleText.Text = monthOf[i];
        Bubble.Visibility = Visibility.Visible;
        Bubble.Translation = new Vector3(0, (float)(y + 4), 0);
        if (i == lastScrub) return;
        lastScrub = i;
        ScrollTo(Repeater.ActualOffset.Y + offsets[i]);
    }
}
