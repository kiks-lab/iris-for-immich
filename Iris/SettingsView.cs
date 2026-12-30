using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Iris;

/// Page Paramètres : compte et serveur, bibliothèque, affichage, cache, fonctions d'Immich.
public sealed partial class SettingsView : UserControl
{
    static readonly Dictionary<string, string> FeatureNames = new()
    {
        ["smartSearch"] = "Recherche intelligente (texte libre)",
        ["facialRecognition"] = "Reconnaissance des visages",
        ["duplicateDetection"] = "Détection des doublons",
        ["map"] = "Carte",
        ["reverseGeocoding"] = "Noms des lieux",
        ["ocr"] = "Lecture du texte dans les images",
        ["trash"] = "Corbeille",
        ["search"] = "Recherche",
        ["sidecar"] = "Fichiers XMP",
        ["oauth"] = "Connexion OAuth",
        ["passwordLogin"] = "Connexion par mot de passe",
    };
    readonly StackPanel page = new() { Spacing = 8, Padding = new Thickness(28, 20, 28, 28), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };

    public event Action? LogoutRequested;

    public SettingsView() => Content = new ScrollViewer { Content = page };

    int turn; // la dernière ouverture de la page : une ouverture d'avant, encore en attente, n'y écrit plus rien

    public async Task LoadAsync()
    {
        var mine = ++turn;
        page.Children.Clear();
        page.Children.Add(new TextBlock { Text = "Paramètres", Style = (Style)Application.Current.Resources["TitleTextBlockStyle"], Margin = new Thickness(0, 0, 0, 8) });
        var api = Immich.Current!;
        var prefs = Prefs.Current;

        // Affichage (réglages d'Iris, appliqués tout de suite)
        Section("Affichage");
        var size = new Slider { Header = "Taille des vignettes", Minimum = 120, Maximum = 360, StepFrequency = 20, Value = prefs.RowHeight, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left };
        size.ValueChanged += (_, e) => { prefs.RowHeight = e.NewValue; prefs.Save(); };
        page.Children.Add(size);
        var order = new RadioButtons { Header = "Ordre de la frise", SelectedIndex = prefs.NewestFirst ? 0 : 1, Items = { "Plus récentes d'abord", "Plus anciennes d'abord" } };
        order.SelectionChanged += (_, _) => { prefs.NewestFirst = order.SelectedIndex == 0; prefs.Save(); };
        page.Children.Add(order);
        page.Children.Add(Toggle("Souvenirs du jour au-dessus de la frise", prefs.ShowMemories, v => prefs.ShowMemories = v));
        page.Children.Add(Toggle("Mettre la frise à jour toute seule (photos ajoutées ou supprimées ailleurs)", prefs.AutoRefresh, v => prefs.AutoRefresh = v));
        int[] delays = [5, 10, 30, 60];
        var delay = new ComboBox { Header = "Vérifier toutes les", ItemsSource = new[] { "5 secondes", "10 secondes", "30 secondes", "1 minute" },
            SelectedIndex = Math.Max(0, Array.IndexOf(delays, prefs.RefreshSeconds)) };
        delay.SelectionChanged += (_, _) => { prefs.RefreshSeconds = delays[delay.SelectedIndex]; prefs.Save(); };
        page.Children.Add(delay);

        // Cache
        Section("Cache sur ce PC");
        var cacheText = Text(CacheText());
        page.Children.Add(cacheText);
        var clear = new Button { Content = "Vider le cache des vignettes" };
        clear.Click += (_, _) =>
        {
            try { Directory.Delete(Thumbs.Dir, true); } catch (Exception) { } // déjà vide
            cacheText.Text = CacheText();
        };
        var clearOriginals = new Button { Content = "Vider le cache des originaux" };
        clearOriginals.Click += (_, _) => { Transfer.ClearOriginals(); cacheText.Text = CacheText(); };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(clear);
        row.Children.Add(clearOriginals);
        page.Children.Add(row);

        // Retouche
        Section("Retouche");
        var cropMode = new RadioButtons { Header = "Pour recadrer une photo" };
        cropMode.Items.Add("Tirer les poignées d'un cadre (comme Photos de Windows)");
        cropMode.Items.Add("Tracer le cadre à la souris");
        cropMode.SelectedIndex = prefs.CropMode == "tracer" ? 1 : 0;
        cropMode.SelectionChanged += (_, _) => { prefs.CropMode = cropMode.SelectedIndex == 1 ? "tracer" : "poignees"; prefs.Save(); };
        page.Children.Add(cropMode);

        // Sauvegarde de dossiers du PC et bureau Windows
        Section("Sauvegarde de dossiers");
        page.Children.Add(Text("Les nouvelles photos et vidéos de ces dossiers (et de leurs sous-dossiers) partent seules vers Immich, " +
            "par la file des Envois. Celles déjà sur le serveur sont reconnues et sautées.", 0.7));
        var folders = new StackPanel { Spacing = 4 };
        void ShowFolders()
        {
            folders.Children.Clear();
            if (prefs.BackupFolders.Count == 0) folders.Children.Add(Text("Aucun dossier suivi.", 0.6));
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
                Act("Ouvrir", "\uE838", async () =>
                {
                    if (Directory.Exists(f)) await Windows.System.Launcher.LaunchFolderPathAsync(f);
                    else await Dialogs.ErrorAsync(new IrisException("Ce dossier n'existe plus (ou son disque n'est pas branché). « Remplacer… » permet d'en choisir un autre."));
                });
                Act("Remplacer…", "\uE8AB", async () =>
                {
                    if (await Transfer.PickFolderAsync() is not string other || prefs.BackupFolders.Contains(other, StringComparer.OrdinalIgnoreCase)) return;
                    prefs.BackupFolders[prefs.BackupFolders.IndexOf(f)] = other;
                    prefs.Save();
                    Sauvegarde.Watch();
                    ShowFolders();
                    _ = Sauvegarde.ScanAsync();
                });
                Act("Retirer", "\uE711", () => { prefs.BackupFolders.Remove(f); prefs.Save(); Sauvegarde.Watch(); ShowFolders(); _ = Sauvegarde.ScanAsync(); }); // relu : l'état ne parle plus de ce dossier
                row.ContextFlyout = menu;
                row.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                folders.Children.Add(row);
            }
        }
        ShowFolders();
        page.Children.Add(folders);
        var add = new Button { Content = "Ajouter un dossier…" };
        add.Click += async (_, _) =>
        {
            if (await Transfer.PickFolderAsync() is not string folder || prefs.BackupFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
            prefs.BackupFolders.Add(folder);
            prefs.Save();
            Sauvegarde.Watch();
            ShowFolders();
            _ = Sauvegarde.ScanAsync();
        };
        var now = new Button { Content = "Vérifier maintenant" };
        now.Click += (_, _) => _ = Sauvegarde.ScanAsync();
        var backupButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        backupButtons.Children.Add(add);
        backupButtons.Children.Add(now);
        page.Children.Add(backupButtons);
        page.Children.Add(Toggle("Seulement à la maison (par l'adresse de la maison : rapide, et sans la limite de 100 Mo)",
            prefs.BackupHomeOnly, v => prefs.BackupHomeOnly = v));
        var status = Text(Sauvegarde.Status, 0.7);
        Sauvegarde.StatusShown = () => status.Text = Sauvegarde.Status;
        page.Children.Add(status);

        Section("Bureau Windows");
        page.Children.Add(Toggle("Fermer la fenêtre garde Iris près de l'horloge (la sauvegarde continue)", prefs.KeepInTray, v =>
        {
            prefs.KeepInTray = v;
            if (v) Bureau.EnsureIcon(); else Bureau.RemoveIcon();
        }));
        var startup = new ToggleSwitch { Header = "Lancer Iris avec Windows (cachée près de l'horloge)" };
        page.Children.Add(startup);
        var startupInfo = Text("", 0.6);
        page.Children.Add(startupInfo);
        var startsNow = await Bureau.StartsWithWindowsAsync();
        if (mine != turn) return;
        if (startsNow is null) { startup.IsEnabled = false; startupInfo.Text = "Seulement dans la version installée d'Iris."; }
        else
        {
            startup.IsOn = startsNow.Value;
            startup.Toggled += async (_, _) =>
            {
                try
                {
                    var on = await Bureau.SetStartsWithWindowsAsync(startup.IsOn);
                    if (startup.IsOn && !on) startupInfo.Text = "Windows a refusé : réactive Iris dans Paramètres Windows → Applications → Démarrage.";
                    else startupInfo.Text = "";
                }
                catch (Exception ex) { startupInfo.Text = "Impossible. " + Erreur.Text(ex); }
            };
        }

        Section("Iris");
        page.Children.Add(Text($"Version {Nouveautes.Version}"));
        var news = new Button { Content = "Voir les nouveautés" };
        news.Click += async (_, _) => await Nouveautes.ShowAsync();
        page.Children.Add(news);

        // Compte et serveur
        Section("Compte et serveur");
        page.Children.Add(Text($"Connecté en tant que {api.Email}"));
        page.Children.Add(Text($"Serveur : {api.Url}" + (api.Version.Length > 0 ? $" (Immich {api.Version})" : "")
            + (api.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? " : adresse de la maison" : " : adresse publique")));
        // L'adresse de la maison : plus rapide, et sans la limite de 100 Mo des adresses publiques derrière Cloudflare.
        var homeBox = new TextBox
        {
            Header = "Adresse à la maison (plus rapide ; permet d'envoyer les vidéos de plus de 100 Mo)",
            PlaceholderText = "ex. 192.168.1.10:2283", MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left,
            Text = api.Urls.FirstOrDefault(u => u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ?? "",
        };
        var homeInfo = Text("", 0.7);
        var saveHome = new Button { Content = "Enregistrer et relancer Iris" };
        saveHome.Click += async (_, _) =>
        {
            var url = Adresse.Clean(homeBox.Text);
            if (homeBox.Text.Trim().Length > 0 && url is null) { homeInfo.Text = "Adresse illisible : écris par exemple 192.168.1.10:2283."; return; }
            saveHome.IsEnabled = false; // une seule question à la fois
            try
            {
                if (url is not null) await Dialogs.TrustAsync(url);
                if (url is not null && await Immich.ProblemAsync(url) is { } problem) { homeInfo.Text = problem; return; }
            }
            finally { saveHome.IsEnabled = true; }
            if (!Immich.SaveHome(url)) { homeInfo.Text = "Il faut garder au moins une adresse."; return; }
            Microsoft.Windows.AppLifecycle.AppInstance.Restart("");
            homeInfo.Text = "Enregistré : relance Iris pour utiliser la nouvelle adresse."; // si Windows n'a pas pu relancer
        };
        page.Children.Add(homeBox);
        page.Children.Add(saveHome);
        page.Children.Add(homeInfo);
        static string Count() => $"Réseaux de confiance : {Reseau.Networks.Length}";
        var trustedText = Text(Count());
        var forget = new Button { Content = "Oublier ces réseaux" };
        forget.Click += (_, _) => { Reseau.Forget(); trustedText.Text = Count(); };
        page.Children.Add(trustedText);
        page.Children.Add(forget);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var web = new HyperlinkButton { Content = "Ouvrir Immich dans le navigateur" };
        web.Click += async (_, _) =>
        {
            try { await api.ConnectAsync(); await Windows.System.Launcher.LaunchUriAsync(new Uri(api.Url)); }
            catch (Exception ex) { homeInfo.Text = Erreur.Text(ex); }
        };
        buttons.Children.Add(web);
        var logout = new Button { Content = "Se déconnecter" };
        logout.Click += (_, _) => LogoutRequested?.Invoke();
        buttons.Children.Add(logout);
        page.Children.Add(buttons);

        Section("Clés API");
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
            Section("Bibliothèque");
            page.Children.Add(Text($"{stats.Images:N0} photos et {stats.Videos:N0} vidéos ({stats.Total:N0} au total)"));
            Section("Fonctions d'Immich sur ton serveur");
            foreach (var (key, on) in features)
                if (FeatureNames.TryGetValue(key, out var name))
                    page.Children.Add(Text((on ? "✓  " : "—  ") + name, on ? 1 : 0.5));
        }
        catch (Exception ex)
        {
            if (await MainWindow.Instance.LeaveIfExpiredAsync(ex) || mine != turn) return;
            page.Children.Add(Text("Serveur injoignable : informations du serveur indisponibles.", 0.6));
        }
    }

    static string CacheText()
    {
        var dir = new DirectoryInfo(Thumbs.Dir);
        var bytes = dir.Exists ? dir.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
        return $"Vignettes : {bytes / 1048576.0:0} Mo (2 Go au plus). Originaux gardés pour glisser et copier : {Transfer.OriginalsSize() / 1048576.0:0} Mo (5 Go au plus). Les plus anciens partent d'eux-mêmes.";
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
