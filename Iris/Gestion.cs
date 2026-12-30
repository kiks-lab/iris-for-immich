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
            Menus.Add(items, Tr("Ouvrir", "Open"), "\uE8A7", open, Tr("Entrée", "Enter"));
            items.Add(new MenuFlyoutSeparator());
        }
        if (a.CanEdit)
        {
            Menus.Add(items, Tr("Renommer…", "Rename…"), "\uE8AC", () => _ = RenameAsync(a, changed, say), open is null ? null : "F2");
            Menus.Add(items, Tr("Modifier la description…", "Edit description…"), "\uE70F", () => _ = DescribeAsync(a, changed, say));
        }
        var pinned = Prefs.Current.PinnedAlbums.Contains(a.Id);
        Menus.Add(items, pinned ? Tr("Désépingler", "Unpin") : Tr("Épingler dans le menu de gauche", "Pin to the left menu"), pinned ? "\uE77A" : "\uE718", () => Pin(a, say));
        items.Add(new MenuFlyoutSeparator());
        if (a.CanEdit)
            Menus.Add(items, Tr("Partager par un lien…", "Share with a link…"), "\uE71B", async () =>
            {
                if (await Partage.AlbumAsync(a.Id, a.AlbumName, a.AssetCount, new[] { a.AlbumThumbnailAssetId }.OfType<string>()) is string link) say(Tr("Lien de l'album copié : ", "Album link copied: ") + link);
            });
        if (a.AssetCount > 0) Menus.Add(items, Tr("Exporter tout l'album…", "Export the whole album…"), "\uE896", () => _ = ExportAsync(a));
        Menus.Add(items, Tr("Dupliquer…", "Duplicate…"), "\uE8C8", () => _ = DuplicateAsync(a, say));
        Menus.Add(items, Tr("Fusionner dans un autre album…", "Merge into another album…"), "\uE8B7", () => _ = MergeAsync([a], say, gone));
        items.Add(new MenuFlyoutSeparator());
        Menus.Add(items, a.IsMine ? Tr("Supprimer l'album…", "Delete album…") : Tr("Quitter l'album…", "Leave album…"), a.IsMine ? "\uE74D" : "\uF3B1", () => _ = RemoveAsync(a, gone, say), open is null ? null : Tr("Suppr", "Delete"));
    }

    public static async Task RenameAsync(Album a, Action<Album> changed, Action<string> say)
    {
        if (!a.CanEdit) { say(Tr($"« {a.AlbumName} » est partagé avec toi : tu peux le voir, pas le renommer.", $"“{a.AlbumName}” is shared with you: you can view it, not rename it.")); return; }
        if (await Dialogs.AskAsync(Tr("Renommer l'album", "Rename album"), Tr("Nom de l'album", "Album name"), a.AlbumName) is not { } name || name == a.AlbumName) return;
        try
        {
            await Immich.Current!.EditAlbumAsync(a.Id, new { albumName = name });
            Changed?.Invoke();
            changed(a with { AlbumName = name });
            say(Tr($"« {a.AlbumName} » s'appelle maintenant « {name} ».", $"“{a.AlbumName}” is now called “{name}”."));
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    static async Task DescribeAsync(Album a, Action<Album> changed, Action<string> say)
    {
        if (await Dialogs.LongTextAsync(Tr($"Description de « {a.AlbumName} »", $"Description of “{a.AlbumName}”"), Tr("Visible en haut de l'album, ici et dans Immich", "Shown at the top of the album, here and in Immich"), a.Description ?? "") is not { } text || text == (a.Description ?? "")) return;
        try
        {
            await Immich.Current!.EditAlbumAsync(a.Id, new { description = text.Length > 0 ? text : null });
            Changed?.Invoke();
            changed(a with { Description = text });
            say(text.Length > 0 ? Tr("Description enregistrée.", "Description saved.") : Tr("Description retirée.", "Description removed."));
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
        say(was ? Tr($"« {a.AlbumName} » n'est plus dans le menu de gauche.", $"“{a.AlbumName}” is no longer in the left menu.") : Tr($"« {a.AlbumName} » est épinglé sous « Albums », dans le menu de gauche.", $"“{a.AlbumName}” is pinned under “Albums” in the left menu."));
    }

    static Task ExportAsync(Album a) => ExportAsync([a]);

    /// Les originaux d'un ou plusieurs albums, chaque photo une seule fois.
    public static async Task ExportAsync(IReadOnlyList<Album> list)
    {
        try
        {
            var ids = new HashSet<string>();
            foreach (var a in list) ids.UnionWith(await Immich.Current!.IdsAsync("albumId=" + a.Id));
            if (ids.Count == 0) throw new IrisException(list.Count == 1 ? Tr("Cet album est vide.", "This album is empty.") : Tr("Ces albums sont vides.", "These albums are empty."));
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

    /// « A », « B » et « C » (en anglais “A”, “B” and “C”) ; au-delà de 5 : les 5 premiers « et 3 autres ».
    static string Names(IReadOnlyList<Album> list)
    {
        var names = list.Take(5).Select(a => Tr($"« {a.AlbumName} »", $"“{a.AlbumName}”")).ToList();
        if (list.Count > 5) return string.Join(", ", names) + (list.Count == 6 ? Tr(" et 1 autre", " and 1 other") : Tr($" et {list.Count - 5} autres", $" and {list.Count - 5} others"));
        return names.Count == 1 ? names[0] : string.Join(", ", names.SkipLast(1)) + Tr(" et ", " and ") + names[^1];
    }

    static async Task DuplicateAsync(Album a, Action<string> say)
    {
        if (await Dialogs.AskAsync(Tr("Dupliquer l'album", "Duplicate album"), Tr("Nom de la copie", "Name of the copy"), a.AlbumName + Tr(" (copie)", " (copy)")) is not { } name) return;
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
            say(Tr($"Album « {name} » créé avec {Photos(ids.Count - refused)}.", $"Album “{name}” created with {Photos(ids.Count - refused)}.") + (refused > 0 ? Tr($" Immich en a refusé {refused}.", $" Immich refused {refused}.") : ""));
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
                + (others == 0 ? Tr("Ils sont supprimés, avec leurs liens de partage, aussi chez les personnes avec qui tu les partages.", "They will be deleted, with their shared links, also for the people you share them with.")
                    : mine == 0 ? Tr("Ils appartiennent à d'autres : tu les quittes, et tu ne les verras plus sauf si on te réinvite.", "They belong to other people: you will leave them, and won't see them again unless you are invited back.")
                    : (mine == 1 ? Tr("1 est à toi : il est supprimé, avec ses liens de partage. ", "1 is yours: it will be deleted, with its shared links. ") : Tr($"{mine} sont à toi : ils sont supprimés, avec leurs liens de partage. ", $"{mine} are yours: they will be deleted, with their shared links. "))
                        + (others == 1 ? Tr("1 est à quelqu'un d'autre : tu le quittes.", "1 belongs to someone else: you will leave it.") : Tr($"{others} sont à d'autres : tu les quittes.", $"{others} belong to other people: you will leave them.")))
                + Tr(" Les photos restent dans ta photothèque. On ne peut pas revenir en arrière.", " The photos stay in your library. This can't be undone.");
            var (title, button) = others == 0 ? (Tr($"Supprimer ces {list.Count} albums ?", $"Delete these {list.Count} albums?"), Tr("Supprimer les albums", "Delete albums"))
                : mine == 0 ? (Tr($"Quitter ces {list.Count} albums ?", $"Leave these {list.Count} albums?"), Tr("Quitter les albums", "Leave albums"))
                : (Tr($"Supprimer ou quitter ces {list.Count} albums ?", $"Delete or leave these {list.Count} albums?"), Tr("Supprimer et quitter", "Delete and leave"));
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
            if (done > 0) say((done == 1 ? Tr("1 album retiré.", "1 album removed.") : Tr($"{done} albums retirés.", $"{done} albums removed.")) + Tr(" Les photos sont toujours là.", " The photos are still there."));
            if (error is not null)
                await Dialogs.ErrorAsync(error is SessionExpiredException ? error : new IrisException(Tr($"Pas retiré : {Names(failed)}. {Erreur.Text(error)}", $"Not removed: {Names(failed)}. {Erreur.Text(error)}")));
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
                .OrderBy(a => a.AlbumName, StringComparer.Create(Culture, true)).ToList();
            var targets = among.Where(a => a.CanEdit).ToList();
            if (targets.Count == 0) throw new IrisException(Tr("Aucun album où tu peux ajouter des photos.", "No album you can add photos to."));
            var i = await Dialogs.PickAsync(list.Count == 1 ? Tr($"Fusionner « {list[0].AlbumName} » dans…", $"Merge “{list[0].AlbumName}” into…") : Tr("Fusionner dans quel album ?", "Merge into which album?"), targets.Select(a => a.AlbumName).ToList());
            if (i < 0) return false;
            var into = targets[i];
            var sources = list.Where(a => a.Id != into.Id).ToList();
            var leaving = sources.Where(a => a.IsMine).ToList();
            var staying = sources.Where(a => !a.IsMine).ToList();
            var text = Tr($"Les photos de {Names(sources)} sont ajoutées à « {into.AlbumName} ».", $"The photos from {Names(sources)} will be added to “{into.AlbumName}”.")
                + (leaving.Count == 0 ? "" : Tr($"\n\n{Names(leaving)} {(leaving.Count == 1 ? "disparaît, avec sa description et ses liens de partage" : "disparaissent, avec leurs descriptions et leurs liens de partage")}. Les photos ne sont pas supprimées.",
                    $"\n\n{Names(leaving)} will disappear, with {(leaving.Count == 1 ? "its description and shared links" : "their descriptions and shared links")}. The photos are not deleted."))
                + (staying.Count == 0 ? "" : Tr($"\n\n{Names(staying)} {(staying.Count == 1 ? "est à quelqu'un d'autre : il reste" : "sont à d'autres : ils restent")}.",
                    $"\n\n{Names(staying)} {(staying.Count == 1 ? "belongs to someone else: it stays" : "belong to other people: they stay")}."));
            if (!await Dialogs.ConfirmAsync(Tr($"Fusionner dans « {into.AlbumName} » ?", $"Merge into “{into.AlbumName}”?"), text, Tr("Fusionner", "Merge"))) return false;
            say(Tr("Fusion en cours…", "Merging…"));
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
                    if (refused > 0) notes.Add(Tr($"« {a.AlbumName} » reste : Immich a refusé {Photos(refused)}.", $"“{a.AlbumName}” stays: Immich refused {Photos(refused)}."));
                    else if (ids.Count < a.AssetCount) notes.Add(Tr($"« {a.AlbumName} » reste : Iris n'a pas pu lire toutes ses photos.", $"“{a.AlbumName}” stays: Iris couldn't read all its photos.")); // jamais supprimé sans être sûr
                    else if (a.IsMine) { await api.DeleteAlbumAsync(a.Id); removed = true; }
                }
                catch (SessionExpiredException) { throw; }
                catch (Exception ex) { Log.Write(ex); notes.Add(Tr($"« {a.AlbumName} » reste, à cause d'une erreur.", $"“{a.AlbumName}” stays because of an error.")); error = ex; }
            }
            Changed?.Invoke();
            if (removed && list.Count == 1) gone?.Invoke();
            if (added > 0 || notes.Count > 0)
                say(string.Join(" ", notes.Prepend(added == 0 ? "" : Tr($"Les photos de {(sources.Count == 1 ? $"« {sources[0].AlbumName} »" : $"{added} albums")} sont dans « {into.AlbumName} ».", $"The photos from {(sources.Count == 1 ? $"“{sources[0].AlbumName}”" : $"{added} albums")} are in “{into.AlbumName}”."))).Trim());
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
        static string? Refusal(Album a, string[] ids) => ids.Any(Thumbs.Private.Contains) ? Tr("Les photos du dossier verrouillé ne vont dans aucun album", "Photos from the locked folder can't go in an album")
            : !a.CanEdit ? Tr($"« {a.AlbumName} » : tu peux seulement le regarder", $"“{a.AlbumName}”: you can only view it") : null;
        target.DragOver += (_, e) =>
        {
            if (!e.DataView.Properties.ContainsKey("iris") || album() is not { } a) return;
            e.Handled = true;
            var no = Refusal(a, Ids(e.DataView));
            e.AcceptedOperation = no is null ? DataPackageOperation.Copy : DataPackageOperation.None;
            e.DragUIOverride.Caption = no ?? Tr($"Ajouter à « {a.AlbumName} »", $"Add to “{a.AlbumName}”");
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
                say(n == 0 ? Tr($"Immich a refusé {(refused == 1 ? "la photo" : "les photos")} : rien n'est ajouté à « {a.AlbumName} ».", $"Immich refused the {(refused == 1 ? "photo" : "photos")}: nothing was added to “{a.AlbumName}”.")
                    : Tr((n == 1 ? "Photo rangée" : $"{n} photos rangées") + $" dans l'album « {a.AlbumName} ».", (n == 1 ? "Photo" : $"{n} photos") + $" added to the album “{a.AlbumName}”.")
                        + (refused > 0 ? Tr($" Immich en a refusé {refused}.", $" Immich refused {refused}.") : ""));
            }
            catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
        };
    }

    public static async Task RemoveAsync(Album a, Action gone, Action<string> say)
    {
        var which = Partage.Preview(Tr($"« {a.AlbumName} »", $"“{a.AlbumName}”") + a.AssetCount switch { 0 => Tr(" · vide", " · empty"), 1 => Tr(" · 1 élément", " · 1 item"), var n => Tr($" · {n} éléments", $" · {n} items") },
            new[] { a.AlbumThumbnailAssetId }.OfType<string>(), 0);
        var ok = a.IsMine
            ? await Dialogs.ConfirmAsync(Tr("Supprimer cet album ?", "Delete this album?"), Tr("Les photos restent dans ta photothèque : seul l'album disparaît, avec ses liens de partage. On ne peut pas revenir en arrière.", "The photos stay in your library: only the album disappears, with its shared links. This can't be undone.")
                + (a.AlbumUsers is { Length: > 1 } ? Tr(" Il disparaît aussi chez les personnes avec qui tu le partages.", " It also disappears for the people you share it with.") : ""), Tr("Supprimer l'album", "Delete album"), which)
            : await Dialogs.ConfirmAsync(Tr("Quitter cet album ?", "Leave this album?"), Tr("Il appartient à quelqu'un d'autre : tu ne le verras plus, sauf si cette personne te réinvite.", "It belongs to someone else: you won't see it again unless that person invites you back."), Tr("Quitter l'album", "Leave album"), which);
        if (!ok) return;
        try
        {
            if (a.IsMine) await Immich.Current!.DeleteAlbumAsync(a.Id);
            else await Immich.Current!.LeaveAlbumAsync(a.Id, a.Me!.User.Id);
            Changed?.Invoke();
            gone();
            say(a.IsMine ? Tr($"Album « {a.AlbumName} » supprimé. Ses photos sont toujours dans ta photothèque.", $"Album “{a.AlbumName}” deleted. Its photos are still in your library.") : Tr($"Tu as quitté l'album « {a.AlbumName} ».", $"You left the album “{a.AlbumName}”."));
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
        if (await Dialogs.AskAsync(Tr("Nommer cette personne", "Name this person"), Tr("Prénom", "First name"), current == Tr("Sans nom", "Unnamed") ? "" : current) is not { } name) return null;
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
            if (others.Count == 0) throw new IrisException(Tr("Aucune autre personne n'a de nom : nomme d'abord celle avec qui la fusionner.", "No one else has a name yet: first name the person to merge with."));
            var i = await Dialogs.PickAsync(Tr($"Fusionner « {name} » avec…", $"Merge “{name}” with…"), others.Select(p => p.Name).ToList());
            if (i < 0) return null;
            if (!await Dialogs.ConfirmAsync(Tr($"Fusionner « {name} » avec « {others[i].Name} » ?", $"Merge “{name}” with “{others[i].Name}”?"),
                    Tr($"Toutes les photos de « {name} » passent à « {others[i].Name} ». On ne peut pas revenir en arrière.", $"All photos of “{name}” move to “{others[i].Name}”. This can't be undone."), Tr("Fusionner", "Merge"))) return null;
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
    /// Les droits d'Immich 3.4, regroupés par usage.
    static readonly (string Text, string[] Rights)[] Uses =
    [
        (Tr("Voir et télécharger les photos", "View and download photos"), ["asset.read", "asset.view", "asset.download", "asset.statistics", "timeline.read", "timeline.download", "memory.read", "map.read"]),
        (Tr("Envoyer des photos", "Upload photos"), ["asset.upload"]),
        (Tr("Modifier les photos (date, lieu, favoris, retouches)", "Edit photos (date, place, favourites, edits)"), ["asset.update", "asset.edit.get", "asset.edit.create", "asset.edit.delete"]),
        (Tr("Supprimer des photos", "Delete photos"), ["asset.delete"]),
        (Tr("Voir les albums", "View albums"), ["album.read", "album.statistics", "album.download"]),
        (Tr("Créer et modifier des albums", "Create and edit albums"), ["album.create", "album.update", "albumAsset.create", "albumAsset.delete"]),
        (Tr("Supprimer des albums", "Delete albums"), ["album.delete"]),
        (Tr("Voir les personnes", "View people"), ["person.read", "person.statistics", "face.read"]),
        (Tr("Nommer et fusionner les personnes", "Name and merge people"), ["person.update", "person.merge", "person.reassign"]),
        (Tr("Voir les étiquettes", "View tags"), ["tag.read"]),
        (Tr("Créer, poser et supprimer des étiquettes", "Create, apply and delete tags"), ["tag.create", "tag.update", "tag.asset", "tag.delete"]),
        (Tr("Voir les liens de partage", "View shared links"), ["sharedLink.read"]),
        (Tr("Créer, modifier et révoquer des liens de partage", "Create, edit and revoke shared links"), ["sharedLink.create", "sharedLink.update", "sharedLink.delete"]),
        (Tr("Voir le compte et l'état du serveur", "View the account and server status"), ["user.read", "server.about", "server.storage", "server.statistics"]),
    ];

    readonly StackPanel list = new() { Spacing = 8 };
    readonly TextBlock info = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Visibility = Visibility.Collapsed };

    public ClesView()
    {
        Spacing = 8;
        Children.Add(new TextBlock
        {
            Text = Tr("Une clé API laisse une autre appli ou un script entrer dans ton Immich sans ton mot de passe. Iris n'en a pas besoin : en supprimer une coupe seulement ce qui s'en sert.",
                "An API key lets another app or script into your Immich without your password. Iris doesn't need one: deleting a key only cuts off whatever uses it."),
            TextWrapping = TextWrapping.Wrap, Opacity = 0.7,
        });
        Children.Add(list);
        var create = new Button { Content = Tr("Nouvelle clé…", "New key…") };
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
            if (keys.Count == 0) list.Children.Add(new TextBlock { Text = Tr("Aucune clé.", "No keys."), Opacity = 0.6 });
            foreach (var key in keys) list.Children.Add(Row(key));
        }
        catch (Exception ex)
        {
            if (!await MainWindow.Instance.LeaveIfExpiredAsync(ex)) Say(Tr("Impossible de lire les clés. ", "Couldn't read the keys. ") + Erreur.Text(ex));
        }
    }

    static string Access(ApiKey key)
    {
        if (key.Permissions.Contains("all")) return Tr("accès à tout", "full access");
        var uses = Uses.Where(u => u.Rights.Any(key.Permissions.Contains))
            .Select(u => u.Text.ToLower(Culture) + (u.Rights.All(key.Permissions.Contains) ? "" : Tr(" (en partie)", " (partly)"))).ToList();
        var others = key.Permissions.Except(Uses.SelectMany(u => u.Rights)).Count();
        if (others > 0) uses.Add(uses.Count == 0 ? (others == 1 ? Tr("1 droit", "1 permission") : Tr($"{others} droits", $"{others} permissions")) : (others == 1 ? Tr("1 autre droit", "1 other permission") : Tr($"{others} autres droits", $"{others} other permissions")));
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
        var day = DateTimeOffset.TryParse(key.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? Tr($"créée le {d.ToLocalTime().ToString("d MMMM yyyy", Culture)} · ", $"created {d.ToLocalTime().ToString("d MMMM yyyy", Culture)} · ") : "";
        text.Children.Add(new TextBlock { Text = day + Access(key), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        grid.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var menu = new MenuFlyout();
        void Act(string label, string glyph, Func<Task> click)
        {
            var b = new Button { Content = label };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, Tr($"{label.TrimEnd('…')} la clé {key.Name}", $"{label.TrimEnd('…')} key {key.Name}"));
            b.Click += async (_, _) => await click();
            buttons.Children.Add(b);
            Menus.Add(menu.Items, label, glyph, () => _ = click());
        }
        Act(Tr("Modifier…", "Edit…"), "\uE70F", () => EditAsync(key));
        Act(Tr("Supprimer…", "Delete…"), "\uE74D", () => DeleteAsync(key));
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
            Say(Tr($"Clé « {wanted.Name} » créée.", $"Key “{wanted.Name}” created."));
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
            Say(Tr($"Clé « {wanted.Name} » modifiée. Son code secret n'a pas changé.", $"Key “{wanted.Name}” updated. Its secret hasn't changed."));
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    async Task DeleteAsync(ApiKey key)
    {
        if (!await Dialogs.ConfirmAsync(Tr($"Supprimer la clé « {key.Name} » ?", $"Delete the key “{key.Name}”?"), Tr("L'appli ou le script qui s'en sert n'aura plus accès à ton Immich, tout de suite. On ne peut pas la récupérer.", "The app or script using it will lose access to your Immich immediately. It can't be recovered."), Tr("Supprimer", "Delete"))) return;
        try
        {
            await Immich.Current!.DeleteApiKeyAsync(key.Id);
            await LoadAsync();
            Say(Tr($"Clé « {key.Name} » supprimée.", $"Key “{key.Name}” deleted."));
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    /// Nom et droits d'une clé (nouvelle si key est null). Les droits qu'Iris ne sait pas nommer sont gardés tels quels.
    static async Task<(string Name, string[] Rights)?> AskAsync(ApiKey? key)
    {
        string[] had = key?.Permissions ?? Uses[0].Rights; // une clé neuve ne peut d'abord que voir
        var name = new TextBox { Header = Tr("Nom (à quoi elle sert)", "Name (what it's for)"), PlaceholderText = Tr("ex. Sauvegarde du NAS", "e.g. NAS backup"), Text = key?.Name ?? "" };
        var access = new RadioButtons { Header = Tr("Ce qu'elle peut faire", "What it can do"), Items = { Tr("Tout, comme ton compte", "Everything, like your account"), Tr("Seulement ce qui est coché", "Only what is ticked") }, SelectedIndex = had.Contains("all") ? 0 : 1 };
        var warning = new TextBlock { Text = Tr("Avec cette clé, on peut tout faire, même supprimer tes photos : ne la donne qu'à une appli de confiance.", "This key can do anything, even delete your photos: only give it to an app you trust."), TextWrapping = TextWrapping.Wrap,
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
            choices.Children.Add(new TextBlock { Text = (others.Length == 1 ? Tr("1 autre droit, gardé tel quel : ", "1 other permission, kept as it is: ") : Tr($"{others.Length} autres droits, gardés tels quels : ", $"{others.Length} other permissions, kept as they are: ")) + string.Join(", ", others),
                FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        var stack = new StackPanel { Spacing = 12, Width = 400, Padding = new Thickness(0, 0, 16, 0) };
        stack.Children.Add(name);
        stack.Children.Add(access);
        stack.Children.Add(warning);
        stack.Children.Add(choices);
        string[] Rights() => access.SelectedIndex == 0 ? ["all"]
            : [.. Uses.Zip(boxes).SelectMany(x => x.Second.IsChecked switch { true => x.First.Rights, null => x.First.Rights.Where(had.Contains), _ => [] }), .. others];
        var dialog = Dialogs.Make(key is null ? Tr("Nouvelle clé API", "New API key") : Tr("Modifier la clé", "Edit key"), new ScrollViewer { Content = stack, MaxHeight = 460 }, key is null ? Tr("Créer la clé", "Create key") : Tr("Enregistrer", "Save"));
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
        stack.Children.Add(new TextBlock { Text = Tr($"Voici le code secret de « {name} ». Immich ne le remontrera jamais : copie-le maintenant dans l'appli qui en a besoin.", $"Here is the secret for “{name}”. Immich will never show it again: copy it now into the app that needs it."), TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBox { Text = secret, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas") });
        var dialog = Dialogs.Make(Tr("Clé créée", "Key created"), stack, Tr("Copier", "Copy"));
        dialog.CloseButtonText = Tr("Fermer", "Close");
        dialog.PrimaryButtonClick += (d, e) =>
        {
            e.Cancel = true; // la fenêtre reste ouverte : on voit que c'est copié
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(secret);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, new() { IsAllowedInHistory = false, IsRoamable = false });
            d.PrimaryButtonText = Tr("Copié", "Copied");
        };
        await dialog.ShowAsync();
    }
}
