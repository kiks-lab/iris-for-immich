using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Iris;

/// Petites fenêtres de question (confirmer, taper un nom, choisir dans une liste).
static class Dialogs
{
    public static ContentDialog Make(string title, object content, string primary) => new()
    {
        Title = title,
        Content = content,
        PrimaryButtonText = primary,
        CloseButtonText = "Annuler",
        DefaultButton = ContentDialogButton.Primary,
        XamlRoot = MainWindow.Instance.Content.XamlRoot,
        RequestedTheme = Theme,
    };

    /// Clair ou sombre, comme la fenêtre en ce moment : sinon une question garderait le thème qu'avait Windows à l'ouverture d'Iris.
    public static ElementTheme Theme => ((FrameworkElement)MainWindow.Instance.Content).ActualTheme;

    /// which : ce dont on parle (une photo, un lien…), montré au-dessus du texte.
    /// danger : action irréversible, Entrée annule. no : le bouton du refus, si « Annuler » ne va pas.
    public static async Task<bool> ConfirmAsync(string title, string text, string primary, UIElement? which = null, bool danger = false, string? no = null)
    {
        var stack = new StackPanel { Spacing = 12 };
        if (which is not null) stack.Children.Add(which);
        stack.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var dialog = Make(title, stack, primary);
        if (danger) dialog.DefaultButton = ContentDialogButton.Close;
        if (no is not null) dialog.CloseButtonText = no;
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// Avant d'envoyer en http : vrai si c'est permis, ou si l'utilisateur dit oui (le réseau est alors retenu).
    public static async Task<bool> TrustAsync(string url)
    {
        var v = await Reseau.CheckAsync(new Uri(url));
        if (v.Ok) return true;
        if (v.Network is not { Length: > 0 } network) return false; // hors ligne, ou réseau sans nom : rien ne partira
        var home = Adresse.IsHome(url);
        if (!await ConfirmAsync(home ? "Tu es bien chez toi ?" : "Adresse sans chiffrement",
            home ? $"{url} n'est pas chiffrée : sur un réseau qui n'est pas le tien, ton mot de passe et tes photos pourraient être lus."
                : $"{url} est une adresse publique sans chiffrement : ton mot de passe et tes photos peuvent être lus en chemin. Utilise plutôt une adresse en https.",
            home ? "Oui, je suis chez moi" : "Continuer quand même", danger: true, no: home ? "Non" : null)) return false; // Entrée ne dit jamais oui
        Reseau.Trust(network);
        return true;
    }

    public static async Task<string?> AskAsync(string title, string placeholder, string initial = "")
    {
        var box = new TextBox { PlaceholderText = placeholder, Text = initial };
        var dialog = Make(title, box, "OK");
        dialog.Opened += (_, _) => box.SelectAll(); // renommer : taper remplace l'ancien nom
        void Check() => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0; // vide, « OK » ne ferait rien
        box.TextChanged += (_, _) => Check();
        Check();
        return await dialog.ShowAsync() == ContentDialogResult.Primary && box.Text.Trim() is { Length: > 0 } text ? text : null;
    }

    /// Un texte de plusieurs lignes, qui peut être vide ; null si annulé.
    public static async Task<string?> LongTextAsync(string title, string placeholder, string initial)
    {
        var box = new TextBox { PlaceholderText = placeholder, Text = initial, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 120, MinWidth = 360 };
        return await Make(title, box, "Enregistrer").ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim().ReplaceLineEndings("\n") : null;
    }

    public static async Task<int> PickAsync(string title, IReadOnlyList<string> choices)
    {
        var list = new ComboBox { ItemsSource = choices, PlaceholderText = "Choisir…", MinWidth = 280 };
        var dialog = Make(title, list, "OK");
        dialog.IsPrimaryButtonEnabled = false; // tant que rien n'est choisi
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? list.SelectedIndex : -1;
    }

    /// « localDateTime » d'Immich (heure locale de la photo, écrite comme de l'UTC) → date avec le fuseau de ce PC.
    public static DateTimeOffset LocalTime(string localDateTime)
    {
        var d = DateTime.SpecifyKind(DateTime.Parse(localDateTime, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal), DateTimeKind.Unspecified);
        return new DateTimeOffset(d, TimeZoneInfo.Local.GetUtcOffset(d));
    }

    /// Un calendrier en français, qui commence la semaine le lundi, quelle que soit la langue que Windows donne à Iris.
    public static CalendarDatePicker Calendar(string header, DateTimeOffset? date) => new()
        { Header = header, Date = date, Language = "fr-FR", FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday, CalendarViewStyle = French };

    /// Pour la page qui s'ouvre sous la case (les mois, les jours) : elle ne suit pas la langue de la case.
    public static readonly Style French = new(typeof(CalendarView)) { BasedOn = (Style)Application.Current.Resources["DefaultCalendarViewStyle"], Setters = { new Setter(FrameworkElement.LanguageProperty, "fr-FR") } };

    /// Choisir un jour et une heure (corriger la date d'une photo).
    /// initial null : rien n'est rempli, et on ne peut enregistrer qu'après avoir choisi le jour et l'heure.
    /// Rend l'heure telle qu'on la lit sur place, sans fuseau.
    public static async Task<DateTime?> DateAsync(string title, DateTimeOffset? initial, string? note = null)
    {
        var day = Calendar("Jour", initial);
        day.MinWidth = 260;
        var time = new TimePicker { Language = "fr-FR", SelectedTime = initial?.TimeOfDay, Header = "Heure", ClockIdentifier = "24HourClock" };
        var stack = new StackPanel { Spacing = 12 };
        if (note is not null) stack.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(day);
        stack.Children.Add(time);
        var dialog = Make(title, stack, "Enregistrer");
        void Check() => dialog.IsPrimaryButtonEnabled = day.Date is not null && time.SelectedTime is not null;
        day.DateChanged += (_, _) => Check();
        time.SelectedTimeChanged += (_, _) => Check();
        Check();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || day.Date is not { } d || time.SelectedTime is not { } t) return null;
        return d.Date + t;
    }

    /// Choisir un lieu : une ville connue d'Immich, ou des coordonnées collées (« 48.8566, 2.3522 »).
    public static async Task<(double Lat, double Lon)?> PlaceAsync(string title)
    {
        var box = new TextBox { PlaceholderText = "Ville, ou coordonnées : 48.8566, 2.3522", MinWidth = 360 };
        var list = new ListView { Height = 200 }; // les villes trouvées ; dans la fenêtre, pour ne pas recouvrir « Enregistrer »
        var info = new TextBlock { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(box);
        stack.Children.Add(info);
        stack.Children.Add(list);
        var dialog = Make(title, stack, "Enregistrer");
        Place[] found = [];
        int gen = 0;
        (double, double)? Chosen() => Coordinates(box.Text) ?? (list.SelectedIndex >= 0 ? (found[list.SelectedIndex].Latitude, found[list.SelectedIndex].Longitude) : null);
        void Fill(Place[] places)
        {
            list.ItemsSource = null;
            found = places;
            list.ItemsSource = found.Select(p => string.Join(", ", new[] { p.Name, p.Admin2Name, p.Admin1Name }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())).ToList();
        }
        // Tant qu'aucun lieu n'est choisi, « Enregistrer » reste gris : il ne ferait rien.
        void Check() => dialog.IsPrimaryButtonEnabled = Chosen() is not null;
        list.SelectionChanged += (_, _) => Check();
        Check();
        box.TextChanged += async (_, _) =>
        {
            var g = ++gen;
            var text = box.Text.Trim();
            var typed = Coordinates(text);
            info.Text = typed is { } c ? FormattableString.Invariant($"Coordonnées : {c.Item1:0.#####}, {c.Item2:0.#####}") : "";
            list.SelectedIndex = -1;
            Check();
            if (typed is not null || text.Length < 2) { Fill([]); return; }
            await Task.Delay(300); // on attend la fin de la frappe
            if (g != gen) return;
            Place[] places;
            try { places = await Immich.Current!.PlacesAsync(text); }
            catch (Exception ex) { if (g == gen) info.Text = "Recherche impossible. " + Erreur.Text(ex); return; }
            if (g != gen) return;
            Fill(places);
            info.Text = found.Length == 0 ? "Aucun lieu de ce nom : essaie une ville proche, ou des coordonnées." : "Choisis dans la liste :";
            // Une seule ville porte exactement ce nom : déjà choisie.
            bool Same(Place p) => string.Compare(p.Name, text, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0;
            if (found.Count(Same) == 1) list.SelectedIndex = Array.FindIndex(found, Same);
        };
        box.KeyDown += (_, e) => // Entrée : prend la première de la liste ; une 2e fois, enregistre
        {
            if (e.Key != Windows.System.VirtualKey.Enter || Chosen() is not null || found.Length == 0) return;
            e.Handled = true;
            list.SelectedIndex = 0;
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? Chosen() : null;
    }

    /// « 48.8566, 2.3522 », « 48,8566 ; 2,3522 » ou « 48.8566 2.3522 » → latitude, longitude.
    static (double, double)? Coordinates(string text)
    {
        var t = text.Trim();
        string[] parts = t.Contains(';') ? t.Split(';') : t.Contains(", ") ? t.Split(", ") : t.Contains(' ') ? t.Split(' ', StringSplitOptions.RemoveEmptyEntries) : t.Split(',');
        if (parts.Length != 2) return null;
        static double? Num(string x) => double.TryParse(x.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        return Num(parts[0]) is double lat && Num(parts[1]) is double lon && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180 ? (lat, lon) : null;
    }

    /// Toujours demandé avant de créer un lien de partage : mot de passe (facultatif), durée, et ce que les visiteurs voient.
    /// what : ce qui est partagé ; who : qui le verra.
    public static async Task<ShareOptions?> ShareOptionsAsync(UIElement what, string who)
    {
        var password = new PasswordBox { Header = "Mot de passe (facultatif)" };
        var expiry = new ComboBox { Header = "Le lien marche", ItemsSource = new[] { "Toujours", "1 jour", "7 jours", "30 jours" }, SelectedIndex = 2, MinWidth = 200 };
        var stack = new StackPanel { Spacing = 12 };
        // Immich lie les deux : sans les informations, pas de téléchargement (l'original contient aussi le lieu).
        var details = new CheckBox { Content = new TextBlock { Text = "Montrer le lieu et la date, et permettre de télécharger l'original", TextWrapping = TextWrapping.Wrap }, IsChecked = true };
        stack.Children.Add(what);
        stack.Children.Add(new TextBlock { Text = who, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(password);
        stack.Children.Add(expiry);
        stack.Children.Add(details);
        if (await Make("Partager par un lien", stack, "Créer le lien").ShowAsync() != ContentDialogResult.Primary) return null;
        DateTimeOffset? expires = expiry.SelectedIndex switch
        {
            1 => DateTimeOffset.Now.AddDays(1),
            2 => DateTimeOffset.Now.AddDays(7),
            3 => DateTimeOffset.Now.AddDays(30),
            _ => null,
        };
        return new ShareOptions(password.Password.Length > 0 ? password.Password : null, expires, details.IsChecked == true);
    }

    /// Modifier un lien de partage : description, nouveau mot de passe, durée. null si annulé ; sinon seulement ce qui change.
    public static async Task<Dictionary<string, object?>?> EditShareAsync(string description, bool hasPassword, bool allowUpload)
    {
        var desc = new TextBox { Header = "Description (visible par ceux qui ouvrent le lien)", Text = description };
        var password = new PasswordBox { Header = hasPassword ? "Nouveau mot de passe (vide : on garde l'actuel)" : "Mot de passe (facultatif)" };
        var open = new CheckBox { Content = "Retirer le mot de passe" };
        open.Checked += (_, _) => { password.Password = ""; password.IsEnabled = false; };
        open.Unchecked += (_, _) => password.IsEnabled = true;
        var expiry = new ComboBox { Header = "Le lien marche", ItemsSource = new[] { "Sans changement", "Toujours", "Encore 1 jour", "Encore 7 jours", "Encore 30 jours" }, SelectedIndex = 0, MinWidth = 220 };
        var stack = new StackPanel { Spacing = 12, MinWidth = 360 };
        stack.Children.Add(desc);
        stack.Children.Add(password);
        if (hasPassword) stack.Children.Add(open);
        stack.Children.Add(expiry);
        var upload = new CheckBox { Content = "Les visiteurs peuvent envoyer des fichiers", IsChecked = allowUpload };
        if (allowUpload) stack.Children.Add(upload); // liens créés avant Iris 1.9.2 : on peut seulement l'enlever
        if (await Make("Modifier le lien", stack, "Enregistrer").ShowAsync() != ContentDialogResult.Primary) return null;
        var changes = new Dictionary<string, object?>();
        if (desc.Text != description) changes["description"] = desc.Text;
        if (open.IsChecked == true) changes["password"] = null;
        else if (password.Password.Length > 0) changes["password"] = password.Password;
        if (allowUpload && upload.IsChecked != true) changes["allowUpload"] = false;
        if (expiry.SelectedIndex > 0)
            changes["expiresAt"] = expiry.SelectedIndex switch
            {
                2 => DateTimeOffset.Now.AddDays(1).UtcDateTime.ToString("o"),
                3 => DateTimeOffset.Now.AddDays(7).UtcDateTime.ToString("o"),
                4 => DateTimeOffset.Now.AddDays(30).UtcDateTime.ToString("o"),
                _ => null, // toujours
            };
        return changes.Count == 0 ? null : changes;
    }

    /// Nom d'une étiquette : une existante (proposée en tapant) ou une nouvelle.
    public static async Task<string?> TagNameAsync(string title, IReadOnlyList<string> known)
    {
        var box = new AutoSuggestBox { PlaceholderText = "Nom de l'étiquette (ex. Vacances 2026)", MinWidth = 340 };
        box.TextChanged += (s, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var t = s.Text.Trim();
            s.ItemsSource = t.Length == 0 ? null : known.Where(k => k.Contains(t, StringComparison.CurrentCultureIgnoreCase)).Take(12).ToList();
        };
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(box);
        stack.Children.Add(new TextBlock { Text = "Une nouvelle étiquette est créée si elle n'existe pas.", FontSize = 12, Opacity = 0.7 });
        var dialog = Make(title, stack, "Ajouter");
        dialog.IsPrimaryButtonEnabled = false;
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var name = box.Text.Trim();
        return name.Length > 0 ? name : null;
    }

    /// Code du dossier verrouillé (6 chiffres, le même que dans l'appli Immich).
    public static async Task<string?> PinAsync(string? hint)
    {
        var box = new PasswordBox { PlaceholderText = "Code à 6 chiffres", MaxLength = 6, MinWidth = 220 };
        var stack = new StackPanel { Spacing = 8 };
        if (hint is not null)
            stack.Children.Add(new TextBlock { Text = hint, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] });
        stack.Children.Add(box);
        stack.Children.Add(new TextBlock { Text = "Le même code que dans l'appli Immich. Iris reverrouille le dossier dès que tu quittes la page.", FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        var dialog = Make("Dossier verrouillé", stack, "Déverrouiller");
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        dialog.IsPrimaryButtonEnabled = false; // code incomplet : la question se fermait, sans ouvrir le dossier ni dire pourquoi
        box.PasswordChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Password.Length == 6;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var pin = box.Password.Trim();
        return pin.Length > 0 ? pin : null;
    }

    /// Choisir le code du dossier verrouillé (la première fois) : 6 chiffres, tapés deux fois.
    public static async Task<string?> NewPinAsync()
    {
        string? error = null;
        while (true)
        {
            var first = new PasswordBox { Header = "Choisis un code de 6 chiffres", MaxLength = 6 };
            var again = new PasswordBox { Header = "Retape-le", MaxLength = 6 };
            var stack = new StackPanel { Spacing = 10, MaxWidth = 380 };
            if (error is not null)
                stack.Children.Add(new TextBlock { Text = error, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] });
            stack.Children.Add(first);
            stack.Children.Add(again);
            stack.Children.Add(new TextBlock
            {
                Text = "Ce code protège ton dossier verrouillé, dans Iris et dans l'appli Immich. Garde-le bien : sans lui (ni ton mot de passe Immich), le dossier ne s'ouvre plus.",
                FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
            });
            if (await Make("Créer le code du dossier verrouillé", stack, "Créer").ShowAsync() != ContentDialogResult.Primary) return null;
            var pin = first.Password;
            if (pin.Length != 6 || !pin.All(char.IsAsciiDigit)) { error = "Le code doit faire exactement 6 chiffres."; continue; }
            if (pin != again.Password) { error = "Les deux codes ne sont pas pareils."; continue; }
            return pin;
        }
    }

    /// Montre l'erreur d'une action sans fermer l'appli.
    public static async Task ErrorAsync(Exception ex)
    {
        if (await Verrou.ExpiredAsync()) return; // le dossier verrouillé s'est refermé tout seul : c'est le code qu'il faut
        if (await MainWindow.Instance.LeaveIfExpiredAsync(ex)) return;
        await new ContentDialog
        {
            Title = "Ça n'a pas marché",
            Content = Erreur.Text(ex),
            CloseButtonText = "OK",
            XamlRoot = MainWindow.Instance.Content.XamlRoot,
            RequestedTheme = Theme,
        }.ShowAsync();
    }
}
