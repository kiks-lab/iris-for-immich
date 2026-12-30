using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Iris;

/// Page Paramètres : compte et serveur, bibliothèque, affichage, cache, fonctions d'Immich.
public sealed partial class SettingsView : UserControl
{
    static readonly Dictionary<string, string> FeatureNames = new()
    {
        ["smartSearch"] = Tr("Recherche intelligente (texte libre)", "Smart search (free text)"),
        ["facialRecognition"] = Tr("Reconnaissance des visages", "Face recognition"),
        ["duplicateDetection"] = Tr("Détection des doublons", "Duplicate detection"),
        ["map"] = Tr("Carte", "Map"),
        ["reverseGeocoding"] = Tr("Noms des lieux", "Place names"),
        ["ocr"] = Tr("Lecture du texte dans les images", "Text recognition in images"),
        ["trash"] = Tr("Corbeille", "Trash"),
        ["search"] = Tr("Recherche", "Search"),
        ["sidecar"] = Tr("Fichiers XMP", "XMP files"),
        ["oauth"] = Tr("Connexion OAuth", "OAuth sign-in"),
        ["passwordLogin"] = Tr("Connexion par mot de passe", "Password sign-in"),
    };
    readonly StackPanel page = new() { Spacing = 8, Padding = new Thickness(28, 20, 28, 28), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };

    public event Action? LogoutRequested;

    public SettingsView() => Content = new ScrollViewer { Content = page };

    int turn; // la dernière ouverture de la page : une ouverture d'avant, encore en attente, n'y écrit plus rien

    public async Task LoadAsync()
    {
        var mine = ++turn;
        page.Children.Clear();
        page.Children.Add(new TextBlock { Text = Tr("Paramètres", "Settings"), Style = (Style)Application.Current.Resources["TitleTextBlockStyle"], Margin = new Thickness(0, 0, 0, 8) });
        var api = Immich.Current!;
        var prefs = Prefs.Current;

        // Affichage (réglages d'Iris, appliqués tout de suite)
        Section(Tr("Affichage", "Display"));
        var size = new Slider { Header = Tr("Taille des vignettes", "Thumbnail size"), Minimum = 120, Maximum = 360, StepFrequency = 20, Value = prefs.RowHeight, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left };
        size.ValueChanged += (_, e) => { prefs.RowHeight = e.NewValue; prefs.Save(); };
        page.Children.Add(size);
        var order = new RadioButtons { Header = Tr("Ordre de la frise", "Timeline order"), SelectedIndex = prefs.NewestFirst ? 0 : 1, Items = { Tr("Plus récentes d'abord", "Newest first"), Tr("Plus anciennes d'abord", "Oldest first") } };
        order.SelectionChanged += (_, _) => { prefs.NewestFirst = order.SelectedIndex == 0; prefs.Save(); };
        page.Children.Add(order);
        page.Children.Add(Toggle(Tr("Souvenirs du jour au-dessus de la frise", "Today's memories above the timeline"), prefs.ShowMemories, v => prefs.ShowMemories = v));
        page.Children.Add(Toggle(Tr("Mettre la frise à jour toute seule (photos ajoutées ou supprimées ailleurs)", "Keep the timeline up to date automatically (photos added or deleted elsewhere)"), prefs.AutoRefresh, v => prefs.AutoRefresh = v));
        int[] delays = [5, 10, 30, 60];
        var delay = new ComboBox { Header = Tr("Vérifier toutes les", "Check every"), ItemsSource = new[] { Tr("5 secondes", "5 seconds"), Tr("10 secondes", "10 seconds"), Tr("30 secondes", "30 seconds"), "1 minute" },
            SelectedIndex = Math.Max(0, Array.IndexOf(delays, prefs.RefreshSeconds)) };
        delay.SelectionChanged += (_, _) => { prefs.RefreshSeconds = delays[delay.SelectedIndex]; prefs.Save(); };
        page.Children.Add(delay);

        // Cache
        Section(Tr("Cache sur ce PC", "Cache on this PC"));
        var cacheText = Text(CacheText());
        page.Children.Add(cacheText);
        var clear = new Button { Content = Tr("Vider le cache des vignettes", "Clear thumbnail cache") };
        clear.Click += (_, _) =>
        {
            try { Directory.Delete(Thumbs.Dir, true); } catch (Exception) { } // déjà vide
            cacheText.Text = CacheText();
        };
        var clearOriginals = new Button { Content = Tr("Vider le cache des originaux", "Clear originals cache") };
        clearOriginals.Click += (_, _) => { Transfer.ClearOriginals(); cacheText.Text = CacheText(); };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(clear);
        row.Children.Add(clearOriginals);
        page.Children.Add(row);

        // Retouche
        Section(Tr("Retouche", "Editing"));
        var cropMode = new RadioButtons { Header = Tr("Pour recadrer une photo", "To crop a photo") };
        cropMode.Items.Add(Tr("Tirer les poignées d'un cadre (comme Photos de Windows)", "Drag the handles of a frame (like Windows Photos)"));
        cropMode.Items.Add(Tr("Tracer le cadre à la souris", "Draw the frame with the mouse"));
        cropMode.SelectedIndex = prefs.CropMode == "tracer" ? 1 : 0;
        cropMode.SelectionChanged += (_, _) => { prefs.CropMode = cropMode.SelectedIndex == 1 ? "tracer" : "poignees"; prefs.Save(); };
        page.Children.Add(cropMode);

        // Sauvegarde de dossiers du PC et bureau Windows
        Section(Tr("Sauvegarde de dossiers", "Folder backup"));
        page.Children.Add(Text(Tr("Les nouvelles photos et vidéos de ces dossiers (et de leurs sous-dossiers) partent seules vers Immich, " +
            "par la file des Envois. Celles déjà sur le serveur sont reconnues et sautées.",
            "New photos and videos in these folders (and their subfolders) are sent to Immich automatically, through Uploads. " +
            "Those already on the server are recognised and skipped."), 0.7));
        var folders = new StackPanel { Spacing = 4 };
        void ShowFolders()
        {
            folders.Children.Clear();
            if (prefs.BackupFolders.Count == 0) folders.Children.Add(Text(Tr("Aucun dossier suivi.", "No backed-up folders."), 0.6));
            foreach (var f in prefs.BackupFolders.ToList())
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var path = new TextBlock { Text = f, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
                ToolTipService.SetToolTip(path, f);
                row.Children.Add(path);
                var menu = new MenuFlyout(); // clic droit : les mêmes choix
                void Act(string label, string glyph, Action click)
                {
                    var b = new Button { Content = label };
                    b.Click += (_, _) => click();
                    row.Children.Add(b);
                    Menus.Add(menu.Items, label, glyph, click);
                }
                Act(Tr("Ouvrir", "Open"), "\uE838", async () =>
                {
                    if (Directory.Exists(f)) await Windows.System.Launcher.LaunchFolderPathAsync(f);
                    else await Dialogs.ErrorAsync(new IrisException(Tr("Ce dossier n'existe plus (ou son disque n'est pas branché). « Remplacer… » permet d'en choisir un autre.", "This folder no longer exists (or its drive isn't plugged in). Use “Replace…” to choose another one.")));
                });
                Act(Tr("Remplacer…", "Replace…"), "\uE8AB", async () =>
                {
                    if (await Transfer.PickFolderAsync() is not string other || prefs.BackupFolders.Contains(other, StringComparer.OrdinalIgnoreCase)) return;
                    prefs.BackupFolders[prefs.BackupFolders.IndexOf(f)] = other;
                    prefs.Save();
                    Sauvegarde.Watch();
                    ShowFolders();
                    _ = Sauvegarde.ScanAsync();
                });
                Act(Tr("Retirer", "Remove"), "\uE711", () => { prefs.BackupFolders.Remove(f); prefs.Save(); Sauvegarde.Watch(); ShowFolders(); _ = Sauvegarde.ScanAsync(); }); // relu : l'état ne parle plus de ce dossier
                row.ContextFlyout = menu;
                row.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                folders.Children.Add(row);
            }
        }
        ShowFolders();
        page.Children.Add(folders);
        var add = new Button { Content = Tr("Ajouter un dossier…", "Add a folder…") };
        add.Click += async (_, _) =>
        {
            if (await Transfer.PickFolderAsync() is not string folder || prefs.BackupFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
            prefs.BackupFolders.Add(folder);
            prefs.Save();
            Sauvegarde.Watch();
            ShowFolders();
            _ = Sauvegarde.ScanAsync();
        };
        var now = new Button { Content = Tr("Vérifier maintenant", "Check now") };
        now.Click += (_, _) => _ = Sauvegarde.ScanAsync();
        var backupButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        backupButtons.Children.Add(add);
        backupButtons.Children.Add(now);
        page.Children.Add(backupButtons);
        page.Children.Add(Toggle(Tr("Seulement à la maison (par l'adresse de la maison : rapide, et sans la limite de 100 Mo)", "Only at home (through the home address: fast, and without the 100 MB limit)"),
            prefs.BackupHomeOnly, v => prefs.BackupHomeOnly = v));
        var status = Text(Sauvegarde.Status, 0.7);
        Sauvegarde.StatusShown = () => status.Text = Sauvegarde.Status;
        page.Children.Add(status);

        Section(Tr("Bureau Windows", "Windows desktop"));
        page.Children.Add(Toggle(Tr("Fermer la fenêtre garde Iris près de l'horloge (la sauvegarde continue)", "Closing the window keeps Iris near the clock (backup continues)"), prefs.KeepInTray, v =>
        {
            prefs.KeepInTray = v;
            if (v) Bureau.EnsureIcon(); else Bureau.RemoveIcon();
        }));
        var startup = new ToggleSwitch { Header = Tr("Lancer Iris avec Windows (cachée près de l'horloge)", "Start Iris with Windows (hidden near the clock)") };
        page.Children.Add(startup);
        var startupInfo = Text("", 0.6);
        page.Children.Add(startupInfo);
        var startsNow = await Bureau.StartsWithWindowsAsync();
        if (mine != turn) return;
        if (startsNow is null) { startup.IsEnabled = false; startupInfo.Text = Tr("Seulement dans la version installée d'Iris.", "Only in the installed version of Iris."); }
        else
        {
            startup.IsOn = startsNow.Value;
            startup.Toggled += async (_, _) =>
            {
                try
                {
                    var on = await Bureau.SetStartsWithWindowsAsync(startup.IsOn);
                    if (startup.IsOn && !on) startupInfo.Text = Tr("Windows a refusé : réactive Iris dans Paramètres Windows → Applications → Démarrage.", "Windows refused: turn Iris back on in Windows Settings → Apps → Startup.");
                    else startupInfo.Text = "";
                }
                catch (Exception ex) { startupInfo.Text = Tr("Impossible. ", "Not possible. ") + Erreur.Text(ex); }
            };
        }

        Section("Iris");
        page.Children.Add(Text($"Version {Nouveautes.Version}"));
        // Toujours dans les deux langues : on doit s'y retrouver même si Iris est dans la mauvaise.
        string[] codes = ["", "en", "fr"];
        var language = new ComboBox { Header = "Language / Langue" };
        foreach (var name in new[] { "Windows", "English", "Français" }) language.Items.Add(name);
        language.SelectedIndex = Array.IndexOf(codes, Choice);
        var languageInfo = Text("", 0.7);
        language.SelectionChanged += (_, _) =>
        {
            try { Langue.Save(codes[language.SelectedIndex]); }
            catch (Exception ex) { languageInfo.Text = Erreur.Text(ex); return; }
            Microsoft.Windows.AppLifecycle.AppInstance.Restart("");
            languageInfo.Text = Tr("Enregistré : relance Iris pour changer de langue.", "Saved: restart Iris to change the language."); // si Windows n'a pas pu relancer
        };
        page.Children.Add(language);
        page.Children.Add(languageInfo);
        var news = new Button { Content = Tr("Voir les nouveautés", "See what's new") };
        news.Click += async (_, _) => await Nouveautes.ShowAsync();
        page.Children.Add(news);

        // Compte et serveur
        Section(Tr("Compte et serveur", "Account and server"));
        page.Children.Add(Text(Tr($"Connecté en tant que {api.Email}", $"Signed in as {api.Email}")));
        page.Children.Add(Text(Tr($"Serveur : {api.Url}", $"Server: {api.Url}") + (api.Version.Length > 0 ? $" (Immich {api.Version})" : "")
            + (api.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Tr(" : adresse de la maison", ": home address") : Tr(" : adresse publique", ": public address"))));
        // L'adresse de la maison : plus rapide, et sans la limite de 100 Mo des adresses publiques derrière Cloudflare.
        var homeBox = new TextBox
        {
            Header = Tr("Adresse à la maison (plus rapide ; permet d'envoyer les vidéos de plus de 100 Mo)", "Home address (faster; lets you upload videos over 100 MB)"),
            PlaceholderText = Tr("ex. 192.168.1.10:2283", "e.g. 192.168.1.10:2283"), MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left,
            Text = api.Urls.FirstOrDefault(u => u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ?? "",
        };
        var homeInfo = Text("", 0.7);
        var saveHome = new Button { Content = Tr("Enregistrer et relancer Iris", "Save and restart Iris") };
        saveHome.Click += async (_, _) =>
        {
            var url = Adresse.Clean(homeBox.Text);
            if (homeBox.Text.Trim().Length > 0 && url is null) { homeInfo.Text = Tr("Adresse illisible : écris par exemple 192.168.1.10:2283.", "Unreadable address: type for example 192.168.1.10:2283."); return; }
            saveHome.IsEnabled = false; // une seule question à la fois
            try
            {
                if (url is not null) await Dialogs.TrustAsync(url);
                if (url is not null && await Immich.ProblemAsync(url) is { } problem) { homeInfo.Text = problem; return; }
            }
            finally { saveHome.IsEnabled = true; }
            if (!Immich.SaveHome(url)) { homeInfo.Text = Tr("Il faut garder au moins une adresse.", "You need to keep at least one address."); return; }
            Microsoft.Windows.AppLifecycle.AppInstance.Restart("");
            homeInfo.Text = Tr("Enregistré : relance Iris pour utiliser la nouvelle adresse.", "Saved: restart Iris to use the new address."); // si Windows n'a pas pu relancer
        };
        page.Children.Add(homeBox);
        page.Children.Add(saveHome);
        page.Children.Add(homeInfo);
        static string Count() => Tr($"Réseaux de confiance : {Reseau.Networks.Length}", $"Trusted networks: {Reseau.Networks.Length}");
        var trustedText = Text(Count());
        var forget = new Button { Content = Tr("Oublier ces réseaux", "Forget these networks") };
        forget.Click += (_, _) => { Reseau.Forget(); trustedText.Text = Count(); };
        page.Children.Add(trustedText);
        page.Children.Add(forget);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var web = new HyperlinkButton { Content = Tr("Ouvrir Immich dans le navigateur", "Open Immich in the browser") };
        web.Click += async (_, _) =>
        {
            try { await api.ConnectAsync(); await Windows.System.Launcher.LaunchUriAsync(new Uri(api.Url)); }
            catch (Exception ex) { homeInfo.Text = Erreur.Text(ex); }
        };
        buttons.Children.Add(web);
        var logout = new Button { Content = Tr("Se déconnecter", "Sign out") };
        logout.Click += (_, _) => LogoutRequested?.Invoke();
        buttons.Children.Add(logout);
        page.Children.Add(buttons);

        Section(Tr("Clés API", "API keys"));
        var keys = new ClesView();
        page.Children.Add(keys);
        _ = keys.LoadAsync();

        // Ce que le serveur sait faire, et la bibliothèque
        try
        {
            await api.ConnectAsync();
            var stats = await api.StatisticsAsync();
            var features = await api.FeaturesAsync();
            if (mine != turn) return;
            Section(Tr("Bibliothèque", "Library"));
            page.Children.Add(Text(Tr($"{stats.Images.ToString("N0", Culture)} photos et {stats.Videos.ToString("N0", Culture)} vidéos ({stats.Total.ToString("N0", Culture)} au total)", $"{stats.Images.ToString("N0", Culture)} photos and {stats.Videos.ToString("N0", Culture)} videos ({stats.Total.ToString("N0", Culture)} in total)")));
            Section(Tr("Fonctions d'Immich sur ton serveur", "Immich features on your server"));
            foreach (var (key, on) in features)
                if (FeatureNames.TryGetValue(key, out var name))
                    page.Children.Add(Text((on ? "✓  " : "—  ") + name, on ? 1 : 0.5));
        }
        catch (Exception ex)
        {
            if (await MainWindow.Instance.LeaveIfExpiredAsync(ex) || mine != turn) return;
            page.Children.Add(Text(Tr("Serveur injoignable : informations du serveur indisponibles.", "Server unreachable: server information unavailable."), 0.6));
        }
    }

    static string CacheText()
    {
        var dir = new DirectoryInfo(Thumbs.Dir);
        var bytes = dir.Exists ? dir.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
        return Tr($"Vignettes : {bytes / 1048576.0:0} Mo (2 Go au plus). Originaux gardés pour glisser et copier : {Transfer.OriginalsSize() / 1048576.0:0} Mo (5 Go au plus). Les plus anciens partent d'eux-mêmes.",
            $"Thumbnails: {bytes / 1048576.0:0} MB (2 GB at most). Originals kept for drag and copy: {Transfer.OriginalsSize() / 1048576.0:0} MB (5 GB at most). The oldest are removed automatically.");
    }

    void Section(string title) => page.Children.Add(new TextBlock
    {
        Text = title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 18, 0, 2),
    });

    static TextBlock Text(string text, double opacity = 1) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity, IsTextSelectionEnabled = true };

    static ToggleSwitch Toggle(string header, bool value, Action<bool> set)
    {
        var t = new ToggleSwitch { Header = header, IsOn = value };
        t.Toggled += (_, _) => { set(t.IsOn); Prefs.Current.Save(); };
        return t;
    }
}
