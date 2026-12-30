using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Iris;

static class Menus
{
    public static MenuFlyoutItem Add(IList<MenuFlyoutItemBase> items, string text, string glyph, Action click, string? keys = null)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        if (keys is not null) item.KeyboardAcceleratorTextOverride = keys;
        item.Click += (_, _) => click();
        items.Add(item);
        return item;
    }
}

/// Ce qu'on peut faire d'un album : pareil au clic droit sur sa carte et dans l'album ouvert (bouton « … »).
/// changed : l'album après le changement ; gone : il n'est plus là ; say : ce qui vient d'être fait.
static class GestionAlbum
{
    /// Des albums ont changé (nom, contenu, épingle, disparition) : la page Albums et le menu de gauche se relisent.
    /// Toujours appelé avant le message, que la relecture effacerait.
    public static event Action? Changed;

    public static void Fill(IList<MenuFlyoutItemBase> items, Album a, Action? open, Action<Album> changed, Action gone, Action<string> say)
    {
        if (open is not null)
        {
            Menus.Add(items, "Ouvrir", "\uE8A7", open, "Entrée");
            items.Add(new MenuFlyoutSeparator());
        }
        if (a.CanEdit)
        {
            Menus.Add(items, "Renommer…", "\uE8AC", () => _ = RenameAsync(a, changed, say), open is null ? null : "F2");
            Menus.Add(items, "Modifier la description…", "\uE70F", () => _ = DescribeAsync(a, changed, say));
        }
        var pinned = Prefs.Current.PinnedAlbums.Contains(a.Id);
        Menus.Add(items, pinned ? "Désépingler" : "Épingler dans le menu de gauche", pinned ? "\uE77A" : "\uE718", () => Pin(a, say));
        items.Add(new MenuFlyoutSeparator());
        if (a.CanEdit)
            Menus.Add(items, "Partager par un lien…", "\uE71B", async () =>
            {
                if (await Partage.AlbumAsync(a.Id, a.AlbumName, a.AssetCount, new[] { a.AlbumThumbnailAssetId }.OfType<string>()) is string link) say("Lien de l'album copié : " + link);
            });
        if (a.AssetCount > 0) Menus.Add(items, "Exporter tout l'album…", "\uE896", () => _ = ExportAsync(a));
        Menus.Add(items, "Dupliquer…", "\uE8C8", () => _ = DuplicateAsync(a, say));
        Menus.Add(items, "Fusionner dans un autre album…", "\uE8B7", () => _ = MergeAsync([a], say, gone));
        items.Add(new MenuFlyoutSeparator());
        Menus.Add(items, a.IsMine ? "Supprimer l'album…" : "Quitter l'album…", a.IsMine ? "\uE74D" : "\uF3B1", () => _ = RemoveAsync(a, gone, say), open is null ? null : "Suppr");
    }

    public static async Task RenameAsync(Album a, Action<Album> changed, Action<string> say)
    {
        if (!a.CanEdit) { say($"« {a.AlbumName} » est partagé avec toi : tu peux le voir, pas le renommer."); return; }
        if (await Dialogs.AskAsync("Renommer l'album", "Nom de l'album", a.AlbumName) is not { } name || name == a.AlbumName) return;
        try
        {
            await Immich.Current!.EditAlbumAsync(a.Id, new { albumName = name });
            Changed?.Invoke();
            changed(a with { AlbumName = name });
            say($"« {a.AlbumName} » s'appelle maintenant « {name} ».");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    static async Task DescribeAsync(Album a, Action<Album> changed, Action<string> say)
    {
        if (await Dialogs.LongTextAsync($"Description de « {a.AlbumName} »", "Visible en haut de l'album, ici et dans Immich", a.Description ?? "") is not { } text || text == (a.Description ?? "")) return;
        try
        {
            await Immich.Current!.EditAlbumAsync(a.Id, new { description = text.Length > 0 ? text : null });
            Changed?.Invoke();
            changed(a with { Description = text });
            say(text.Length > 0 ? "Description enregistrée." : "Description retirée.");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    static void Pin(Album a, Action<string> say)
    {
        var list = Prefs.Current.PinnedAlbums;
        var was = list.Remove(a.Id);
        if (!was) list.Add(a.Id);
        try { Prefs.Current.Save(); }
        catch (Exception ex) { Log.Write(ex); }
        Changed?.Invoke();
        say(was ? $"« {a.AlbumName} » n'est plus dans le menu de gauche." : $"« {a.AlbumName} » est épinglé sous « Albums », dans le menu de gauche.");
    }

    static Task ExportAsync(Album a) => ExportAsync([a]);

    /// Les originaux d'un ou plusieurs albums, chaque photo une seule fois.
    public static async Task ExportAsync(IReadOnlyList<Album> list)
    {
        try
        {
            var ids = new HashSet<string>();
            foreach (var a in list) ids.UnionWith(await Immich.Current!.IdsAsync("albumId=" + a.Id));
            if (ids.Count == 0) throw new IrisException(list.Count == 1 ? "Cet album est vide." : "Ces albums sont vides.");
            await Transfer.ExportAsync(ids);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    /// Ajoute par paquets de 500 ; renvoie les photos refusées par Immich.
    static async Task<List<string>> AddAsync(string albumId, IEnumerable<string> ids)
    {
        var refused = new List<string>();
        foreach (var pack in ids.Chunk(500)) refused.AddRange(await Immich.Current!.AddToAlbumAsync(albumId, pack));
        return refused;
    }

    static string Photos(int n) => n == 1 ? "1 photo" : $"{n} photos";

    /// « A », « B » et « C » ; au-delà de 5 : les 5 premiers « et 3 autres ».
    static string Names(IReadOnlyList<Album> list)
    {
        var names = list.Take(5).Select(a => $"« {a.AlbumName} »").ToList();
        if (list.Count > 5) return string.Join(", ", names) + (list.Count == 6 ? " et 1 autre" : $" et {list.Count - 5} autres");
        return names.Count == 1 ? names[0] : string.Join(", ", names.SkipLast(1)) + " et " + names[^1];
    }

    static async Task DuplicateAsync(Album a, Action<string> say)
    {
        if (await Dialogs.AskAsync("Dupliquer l'album", "Nom de la copie", a.AlbumName + " (copie)") is not { } name) return;
        var made = false;
        try
        {
            var api = Immich.Current!;
            var ids = await api.IdsAsync("albumId=" + a.Id);
            var copy = await api.CreateAlbumAsync(name, []);
            made = true;
            var refused = (await AddAsync(copy.Id, ids)).Count;
            if (a.Description is { Length: > 0 } text) await api.EditAlbumAsync(copy.Id, new { description = text });
            Changed?.Invoke();
            say($"Album « {name} » créé avec {Photos(ids.Count - refused)}." + (refused > 0 ? $" Immich en a refusé {refused}." : ""));
        }
        catch (Exception ex)
        {
            if (made) Changed?.Invoke(); // la copie existe, peut-être incomplète : elle se voit
            await Dialogs.ErrorAsync(ex);
        }
    }

    static bool busy; // une seule action sur plusieurs albums à la fois

    /// Vrai si c'est fait (même en partie) ; faux si annulé.
    public static async Task<bool> RemoveManyAsync(IReadOnlyList<Album> list, Action<string> say)
    {
        if (busy) return false;
        busy = true;
        try
        {
            var mine = list.Count(a => a.IsMine);
            var others = list.Count - mine;
            var text = Names(list) + ".\n\n"
                + (others == 0 ? "Ils sont supprimés, avec leurs liens de partage, aussi chez les personnes avec qui tu les partages."
                    : mine == 0 ? "Ils appartiennent à d'autres : tu les quittes, et tu ne les verras plus sauf si on te réinvite."
                    : (mine == 1 ? "1 est à toi : il est supprimé, avec ses liens de partage. " : $"{mine} sont à toi : ils sont supprimés, avec leurs liens de partage. ")
                        + (others == 1 ? "1 est à quelqu'un d'autre : tu le quittes." : $"{others} sont à d'autres : tu les quittes."))
                + " Les photos restent dans ta photothèque. On ne peut pas revenir en arrière.";
            var (title, button) = others == 0 ? ($"Supprimer ces {list.Count} albums ?", "Supprimer les albums")
                : mine == 0 ? ($"Quitter ces {list.Count} albums ?", "Quitter les albums")
                : ($"Supprimer ou quitter ces {list.Count} albums ?", "Supprimer et quitter");
            if (!await Dialogs.ConfirmAsync(title, text, button, danger: true)) return false; // Ctrl+A, Suppr, Entrée ne doit pas tout enlever
            var failed = new List<Album>();
            Exception? error = null;
            foreach (var a in list)
            {
                try
                {
                    if (a.IsMine) await Immich.Current!.DeleteAlbumAsync(a.Id);
                    else await Immich.Current!.LeaveAlbumAsync(a.Id, a.Me!.User.Id);
                }
                catch (Exception ex) { Log.Write(ex); failed.Add(a); error = ex; }
            }
            Changed?.Invoke();
            var done = list.Count - failed.Count;
            if (done > 0) say((done == 1 ? "1 album retiré." : $"{done} albums retirés.") + " Les photos sont toujours là.");
            if (error is not null)
                await Dialogs.ErrorAsync(error is SessionExpiredException ? error : new IrisException($"Pas retiré : {Names(failed)}. {Erreur.Text(error)}"));
            return true;
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); return false; }
        finally { busy = false; }
    }

    /// Verse des albums dans un autre. Un album source ne disparaît que si toutes ses photos sont passées et qu'il est à moi.
    /// Un seul album : on choisit parmi tous les autres ; plusieurs : lequel d'entre eux reçoit les autres.
    public static async Task<bool> MergeAsync(IReadOnlyList<Album> list, Action<string> say, Action? gone = null)
    {
        if (busy) return false;
        busy = true;
        try
        {
            var api = Immich.Current!;
            var among = list.Count > 1 ? list : (await api.AlbumsAsync()).Where(a => a.Id != list[0].Id)
                .OrderBy(a => a.AlbumName, StringComparer.Create(new CultureInfo("fr-FR"), true)).ToList();
            var targets = among.Where(a => a.CanEdit).ToList();
            if (targets.Count == 0) throw new IrisException("Aucun album où tu peux ajouter des photos.");
            var i = await Dialogs.PickAsync(list.Count == 1 ? $"Fusionner « {list[0].AlbumName} » dans…" : "Fusionner dans quel album ?", targets.Select(a => a.AlbumName).ToList());
            if (i < 0) return false;
            var into = targets[i];
            var sources = list.Where(a => a.Id != into.Id).ToList();
            var leaving = sources.Where(a => a.IsMine).ToList();
            var staying = sources.Where(a => !a.IsMine).ToList();
            var text = $"Les photos de {Names(sources)} sont ajoutées à « {into.AlbumName} »."
                + (leaving.Count == 0 ? "" : $"\n\n{Names(leaving)} {(leaving.Count == 1 ? "disparaît, avec sa description et ses liens de partage" : "disparaissent, avec leurs descriptions et leurs liens de partage")}. Les photos ne sont pas supprimées.")
                + (staying.Count == 0 ? "" : $"\n\n{Names(staying)} {(staying.Count == 1 ? "est à quelqu'un d'autre : il reste" : "sont à d'autres : ils restent")}.");
            if (!await Dialogs.ConfirmAsync($"Fusionner dans « {into.AlbumName} » ?", text, "Fusionner")) return false;
            say("Fusion en cours…");
            var notes = new List<string>();
            var added = 0;
            var removed = false;
            Exception? error = null;
            foreach (var a in sources)
            {
                try
                {
                    var ids = await api.IdsAsync("albumId=" + a.Id);
                    var refused = (await AddAsync(into.Id, ids)).Count;
                    added++;
                    if (refused > 0) notes.Add($"« {a.AlbumName} » reste : Immich a refusé {Photos(refused)}.");
                    else if (ids.Count < a.AssetCount) notes.Add($"« {a.AlbumName} » reste : Iris n'a pas pu lire toutes ses photos."); // jamais supprimé sans être sûr
                    else if (a.IsMine) { await api.DeleteAlbumAsync(a.Id); removed = true; }
                }
                catch (SessionExpiredException) { throw; }
                catch (Exception ex) { Log.Write(ex); notes.Add($"« {a.AlbumName} » reste, à cause d'une erreur."); error = ex; }
            }
            Changed?.Invoke();
            if (removed && list.Count == 1) gone?.Invoke();
            if (added > 0 || notes.Count > 0)
                say(string.Join(" ", notes.Prepend(added == 0 ? "" : $"Les photos de {(sources.Count == 1 ? $"« {sources[0].AlbumName} »" : $"{added} albums")} sont dans « {into.AlbumName} ».")).Trim());
            if (error is not null) await Dialogs.ErrorAsync(error);
            return true;
        }
        catch (Exception ex) { Changed?.Invoke(); await Dialogs.ErrorAsync(ex); return false; }
        finally { busy = false; }
    }

    /// Des photos glissées depuis Iris et lâchées ici sont ajoutées à l'album. Les fichiers de l'Explorateur passent leur chemin (envoi).
    public static void AcceptPhotos(FrameworkElement target, Func<Album?> album, Action<string> say)
    {
        target.AllowDrop = true;
        static string[] Ids(DataPackageView data) => (data.Properties["iris"] as string ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        static string? Refusal(Album a, string[] ids) => ids.Any(Thumbs.Private.Contains) ? "Les photos du dossier verrouillé ne vont dans aucun album"
            : !a.CanEdit ? $"« {a.AlbumName} » : tu peux seulement le regarder" : null;
        target.DragOver += (_, e) =>
        {
            if (!e.DataView.Properties.ContainsKey("iris") || album() is not { } a) return;
            e.Handled = true;
            var no = Refusal(a, Ids(e.DataView));
            e.AcceptedOperation = no is null ? DataPackageOperation.Copy : DataPackageOperation.None;
            e.DragUIOverride.Caption = no ?? $"Ajouter à « {a.AlbumName} »";
        };
        target.Drop += async (_, e) =>
        {
            if (!e.DataView.Properties.ContainsKey("iris") || album() is not { } a) return;
            e.Handled = true;
            var ids = Ids(e.DataView);
            if (ids.Length == 0 || Refusal(a, ids) is not null) return;
            try
            {
                var refused = (await AddAsync(a.Id, ids)).Count;
                var n = ids.Length - refused;
                Changed?.Invoke();
                say(n == 0 ? $"Immich a refusé {(refused == 1 ? "la photo" : "les photos")} : rien n'est ajouté à « {a.AlbumName} »."
                    : (n == 1 ? "Photo rangée" : $"{n} photos rangées") + $" dans l'album « {a.AlbumName} »." + (refused > 0 ? $" Immich en a refusé {refused}." : ""));
            }
            catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
        };
    }

    public static async Task RemoveAsync(Album a, Action gone, Action<string> say)
    {
        var which = Partage.Preview($"« {a.AlbumName} »" + a.AssetCount switch { 0 => " · vide", 1 => " · 1 élément", var n => $" · {n} éléments" },
            new[] { a.AlbumThumbnailAssetId }.OfType<string>(), 0);
        var ok = a.IsMine
            ? await Dialogs.ConfirmAsync("Supprimer cet album ?", "Les photos restent dans ta photothèque : seul l'album disparaît, avec ses liens de partage. On ne peut pas revenir en arrière."
                + (a.AlbumUsers is { Length: > 1 } ? " Il disparaît aussi chez les personnes avec qui tu le partages." : ""), "Supprimer l'album", which)
            : await Dialogs.ConfirmAsync("Quitter cet album ?", "Il appartient à quelqu'un d'autre : tu ne le verras plus, sauf si cette personne te réinvite.", "Quitter l'album", which);
        if (!ok) return;
        try
        {
            if (a.IsMine) await Immich.Current!.DeleteAlbumAsync(a.Id);
            else await Immich.Current!.LeaveAlbumAsync(a.Id, a.Me!.User.Id);
            Changed?.Invoke();
            gone();
            say(a.IsMine ? $"Album « {a.AlbumName} » supprimé. Ses photos sont toujours dans ta photothèque." : $"Tu as quitté l'album « {a.AlbumName} ».");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }
}

/// Nommer, fusionner, masquer : pareil au clic droit sur une personne et sur sa page.
static class GestionPersonne
{
    /// Le nouveau nom, ou null (annulé, ou raté : c'est déjà dit).
    public static async Task<string?> RenameAsync(string id, string current)
    {
        if (await Dialogs.AskAsync("Nommer cette personne", "Prénom", current == "Sans nom" ? "" : current) is not { } name) return null;
        try
        {
            await Immich.Current!.RenamePersonAsync(id, name);
            SearchLists.Forget();
            return name;
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); return null; }
    }

    /// La personne qui a reçu les photos, ou null.
    public static async Task<Person?> MergeAsync(string id, string name)
    {
        try
        {
            var others = (await Immich.Current!.PeopleAsync()).Where(p => p.Name.Length > 0 && p.Id != id).OrderBy(p => p.Name).ToList();
            if (others.Count == 0) throw new IrisException("Aucune autre personne n'a de nom : nomme d'abord celle avec qui la fusionner.");
            var i = await Dialogs.PickAsync($"Fusionner « {name} » avec…", others.Select(p => p.Name).ToList());
            if (i < 0) return null;
            if (!await Dialogs.ConfirmAsync($"Fusionner « {name} » avec « {others[i].Name} » ?",
                    $"Toutes les photos de « {name} » passent à « {others[i].Name} ». On ne peut pas revenir en arrière.", "Fusionner")) return null;
            await Immich.Current!.MergePersonAsync(others[i].Id, id);
            SearchLists.Forget();
            return others[i];
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); return null; }
    }

    public static async Task<bool> HideAsync(string id, bool hidden)
    {
        try
        {
            await Immich.Current!.HidePersonAsync(id, hidden);
            SearchLists.Forget();
            return true;
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); return false; }
    }
}

/// Les clés API du compte (Paramètres) : les voir, en créer, changer leur nom et leurs droits, les supprimer.
/// Immich ne montre le secret d'une clé qu'à sa création ; Iris ne le garde nulle part.
sealed partial class ClesView : StackPanel
{
    static readonly CultureInfo Fr = new("fr-FR");

    /// Les droits d'Immich 3.4, regroupés par usage.
    static readonly (string Text, string[] Rights)[] Uses =
    [
        ("Voir et télécharger les photos", ["asset.read", "asset.view", "asset.download", "asset.statistics", "timeline.read", "timeline.download", "memory.read", "map.read"]),
        ("Envoyer des photos", ["asset.upload"]),
        ("Modifier les photos (date, lieu, favoris, retouches)", ["asset.update", "asset.edit.get", "asset.edit.create", "asset.edit.delete"]),
        ("Supprimer des photos", ["asset.delete"]),
        ("Voir les albums", ["album.read", "album.statistics", "album.download"]),
        ("Créer et modifier des albums", ["album.create", "album.update", "albumAsset.create", "albumAsset.delete"]),
        ("Supprimer des albums", ["album.delete"]),
        ("Voir les personnes", ["person.read", "person.statistics", "face.read"]),
        ("Nommer et fusionner les personnes", ["person.update", "person.merge", "person.reassign"]),
        ("Voir les étiquettes", ["tag.read"]),
        ("Créer, poser et supprimer des étiquettes", ["tag.create", "tag.update", "tag.asset", "tag.delete"]),
        ("Voir les liens de partage", ["sharedLink.read"]),
        ("Créer, modifier et révoquer des liens de partage", ["sharedLink.create", "sharedLink.update", "sharedLink.delete"]),
        ("Voir le compte et l'état du serveur", ["user.read", "server.about", "server.storage", "server.statistics"]),
    ];

    readonly StackPanel list = new() { Spacing = 8 };
    readonly TextBlock info = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Visibility = Visibility.Collapsed };

    public ClesView()
    {
        Spacing = 8;
        Children.Add(new TextBlock
        {
            Text = "Une clé API laisse une autre appli ou un script entrer dans ton Immich sans ton mot de passe. Iris n'en a pas besoin : en supprimer une coupe seulement ce qui s'en sert.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.7,
        });
        Children.Add(list);
        var create = new Button { Content = "Nouvelle clé…" };
        create.Click += async (_, _) => await CreateAsync();
        Children.Add(create);
        Children.Add(info);
    }

    void Say(string text)
    {
        info.Text = text;
        info.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public async Task LoadAsync()
    {
        try
        {
            var keys = (await Immich.Current!.ApiKeysAsync()).OrderByDescending(k => k.CreatedAt, StringComparer.Ordinal).ToList();
            list.Children.Clear();
            if (keys.Count == 0) list.Children.Add(new TextBlock { Text = "Aucune clé.", Opacity = 0.6 });
            foreach (var key in keys) list.Children.Add(Row(key));
        }
        catch (Exception ex)
        {
            if (!await MainWindow.Instance.LeaveIfExpiredAsync(ex)) Say("Impossible de lire les clés. " + Erreur.Text(ex));
        }
    }

    static string Access(ApiKey key)
    {
        if (key.Permissions.Contains("all")) return "accès à tout";
        var uses = Uses.Where(u => u.Rights.Any(key.Permissions.Contains))
            .Select(u => u.Text.ToLower(Fr) + (u.Rights.All(key.Permissions.Contains) ? "" : " (en partie)")).ToList();
        var others = key.Permissions.Except(Uses.SelectMany(u => u.Rights)).Count();
        if (others > 0) uses.Add(uses.Count == 0 ? (others == 1 ? "1 droit" : $"{others} droits") : (others == 1 ? "1 autre droit" : $"{others} autres droits"));
        return string.Join(", ", uses);
    }

    Grid Row(ApiKey key)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 8, 8, 8), CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = key.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var day = DateTimeOffset.TryParse(key.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? $"créée le {d.ToLocalTime().ToString("d MMMM yyyy", Fr)} · " : "";
        text.Children.Add(new TextBlock { Text = day + Access(key), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        grid.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var menu = new MenuFlyout();
        void Act(string label, string glyph, Func<Task> click)
        {
            var b = new Button { Content = label };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"{label.TrimEnd('…')} la clé {key.Name}");
            b.Click += async (_, _) => await click();
            buttons.Children.Add(b);
            Menus.Add(menu.Items, label, glyph, () => _ = click());
        }
        Act("Modifier…", "\uE70F", () => EditAsync(key));
        Act("Supprimer…", "\uE74D", () => DeleteAsync(key));
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        grid.ContextFlyout = menu;
        return grid;
    }

    async Task CreateAsync()
    {
        if (await AskAsync(null) is not { } wanted) return;
        try
        {
            var secret = await Immich.Current!.CreateApiKeyAsync(wanted.Name, wanted.Rights);
            await ShowSecretAsync(wanted.Name, secret);
            await LoadAsync();
            Say($"Clé « {wanted.Name} » créée.");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    async Task EditAsync(ApiKey key)
    {
        if (await AskAsync(key) is not { } wanted) return;
        try
        {
            await Immich.Current!.EditApiKeyAsync(key.Id, wanted.Name, wanted.Rights);
            await LoadAsync();
            Say($"Clé « {wanted.Name} » modifiée. Son code secret n'a pas changé.");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    async Task DeleteAsync(ApiKey key)
    {
        if (!await Dialogs.ConfirmAsync($"Supprimer la clé « {key.Name} » ?", "L'appli ou le script qui s'en sert n'aura plus accès à ton Immich, tout de suite. On ne peut pas la récupérer.", "Supprimer")) return;
        try
        {
            await Immich.Current!.DeleteApiKeyAsync(key.Id);
            await LoadAsync();
            Say($"Clé « {key.Name} » supprimée.");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    /// Nom et droits d'une clé (nouvelle si key est null). Les droits qu'Iris ne sait pas nommer sont gardés tels quels.
    static async Task<(string Name, string[] Rights)?> AskAsync(ApiKey? key)
    {
        string[] had = key?.Permissions ?? Uses[0].Rights; // une clé neuve ne peut d'abord que voir
        var name = new TextBox { Header = "Nom (à quoi elle sert)", PlaceholderText = "ex. Sauvegarde du NAS", Text = key?.Name ?? "" };
        var access = new RadioButtons { Header = "Ce qu'elle peut faire", Items = { "Tout, comme ton compte", "Seulement ce qui est coché" }, SelectedIndex = had.Contains("all") ? 0 : 1 };
        var warning = new TextBlock { Text = "Avec cette clé, on peut tout faire, même supprimer tes photos : ne la donne qu'à une appli de confiance.", TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"] };
        var boxes = Uses.Select(u => new CheckBox
        {
            Content = new TextBlock { Text = u.Text, TextWrapping = TextWrapping.Wrap },
            IsChecked = u.Rights.All(had.Contains) ? true : u.Rights.Any(had.Contains) ? null : false, // null : une partie seulement
        }).ToList();
        var others = had.Where(r => r != "all" && !Uses.Any(u => u.Rights.Contains(r))).ToArray();
        var choices = new StackPanel();
        foreach (var b in boxes) choices.Children.Add(b);
        if (others.Length > 0)
            choices.Children.Add(new TextBlock { Text = (others.Length == 1 ? "1 autre droit, gardé tel quel : " : $"{others.Length} autres droits, gardés tels quels : ") + string.Join(", ", others),
                FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        var stack = new StackPanel { Spacing = 12, Width = 400, Padding = new Thickness(0, 0, 16, 0) };
        stack.Children.Add(name);
        stack.Children.Add(access);
        stack.Children.Add(warning);
        stack.Children.Add(choices);
        string[] Rights() => access.SelectedIndex == 0 ? ["all"]
            : [.. Uses.Zip(boxes).SelectMany(x => x.Second.IsChecked switch { true => x.First.Rights, null => x.First.Rights.Where(had.Contains), _ => [] }), .. others];
        var dialog = Dialogs.Make(key is null ? "Nouvelle clé API" : "Modifier la clé", new ScrollViewer { Content = stack, MaxHeight = 460 }, key is null ? "Créer la clé" : "Enregistrer");
        void Check()
        {
            var all = access.SelectedIndex == 0;
            warning.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
            choices.Visibility = all ? Visibility.Collapsed : Visibility.Visible;
            dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0 && Rights().Length > 0;
        }
        name.TextChanged += (_, _) => Check();
        access.SelectionChanged += (_, _) => Check();
        foreach (var b in boxes) b.Click += (_, _) => Check();
        Check();
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? (name.Text.Trim(), Rights()) : null;
    }

    /// Le secret d'une clé neuve : montré une seule fois, et copié hors de l'historique du presse-papiers.
    static async Task ShowSecretAsync(string name, string secret)
    {
        var stack = new StackPanel { Spacing = 12, MinWidth = 360 };
        stack.Children.Add(new TextBlock { Text = $"Voici le code secret de « {name} ». Immich ne le remontrera jamais : copie-le maintenant dans l'appli qui en a besoin.", TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBox { Text = secret, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas") });
        var dialog = Dialogs.Make("Clé créée", stack, "Copier");
        dialog.CloseButtonText = "Fermer";
        dialog.PrimaryButtonClick += (d, e) =>
        {
            e.Cancel = true; // la fenêtre reste ouverte : on voit que c'est copié
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(secret);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, new() { IsAllowedInHistory = false, IsRoamable = false });
            d.PrimaryButtonText = "Copié";
        };
        await dialog.ShowAsync();
    }
}
