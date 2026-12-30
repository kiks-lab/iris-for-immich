using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Iris;

/// Listes ajoutées en 1.6 : récents, au hasard, gros fichiers, étiquettes, endroit de la carte ;
/// fusion des doublons ; date, lieu et partage protégé depuis le clic droit ; Début/Fin et Ctrl+molette.
public sealed partial class FriseView
{
    Duplicate[] dupGroups = []; // les groupes affichés dans la page Doublons

    void InitExtras()
    {
        // Début / Fin : tout en haut, tout en bas de la frise.
        Key(VirtualKey.Home, VirtualKeyModifiers.None, () => Scroller.ChangeView(null, 0, null));
        Key(VirtualKey.End, VirtualKeyModifiers.None, () => Scroller.ChangeView(null, Scroller.ScrollableHeight, null));
        // Ctrl + molette : vignettes plus grandes ou plus petites (le même réglage que dans Paramètres), n'importe où sur la page.
        // La liste d'abord (sinon elle défilerait), puis ce qui l'entoure : titre, réglette des dates.
        Lists.PointerWheelChanged += OnZoomWheel;
        Whole.PointerWheelChanged += OnZoomWheel;
    }

    void OnZoomWheel(object sender, PointerRoutedEventArgs e)
    {
        if ((e.KeyModifiers & VirtualKeyModifiers.Control) == 0) return;
        e.Handled = true;
        var p = Prefs.Current;
        var h = Math.Clamp(p.RowHeight + (e.GetCurrentPoint(this).Properties.MouseWheelDelta > 0 ? 20 : -20), 120, 360);
        if (h == p.RowHeight) return;
        p.RowHeight = h;
        p.Save(); // la frise se réorganise (Prefs.Changed)
    }

    static string Size(long bytes) => bytes >= 1L << 30
        ? (bytes / 1073741824.0).ToString("0.0", Culture) + Tr(" Go", " GB")
        : (bytes / 1048576.0).ToString("0", Culture) + Tr(" Mo", " MB");

    /// Les plus gros fichiers, pour faire de la place sur le serveur.
    public Task LargeAsync() =>
        ShowListAsync(new FriseSource(Tr("Gros fichiers", "Large files"), "", "large"), null, Tr("Recherche des plus gros fichiers…", "Looking for the largest files…"), async api =>
        {
            var found = await api.FilterAsync(Immich.Library(), order: "fileSizeInBytes", max: 300, exif: true);
            var total = found.Sum(a => a.ExifInfo?.FileSizeInByte ?? 0);
            var count = found.Length == 0 ? Tr("Aucun fichier", "No files") : Tr($"les {found.Length} plus gros : {Size(total)}", found.Length == 1 ? $"the largest: {Size(total)}" : $"the {found.Length} largest: {Size(total)}");
            try
            {
                var disk = await api.StorageAsync();
                count += Tr($" · disque du serveur : {disk.DiskAvailable} libres sur {disk.DiskSize}", $" · server disk: {disk.DiskAvailable} free of {disk.DiskSize}");
            }
            catch (Exception) { } // place du disque indisponible : la liste suffit
            var badges = found.Select(a => a.ExifInfo?.FileSizeInByte is long b ? (a.Type == "VIDEO" ? "▶ " : "") + Size(b) : null).ToArray();
            Month[] blocks = found.Length == 0 ? [] : [ToMonth(Tr("Du plus gros au plus petit", "Largest to smallest"), found, badges)];
            return (blocks, count);
        });

    /// Récents : les photos ouvertes dernièrement sur ce PC (les nouvelles arrivées sont dans Importations).
    public Task RecentAsync() =>
        ShowListAsync(new FriseSource(Tr("Vues récemment", "Recently viewed"), "", "recent"), null, Tr("Chargement…", "Loading…"), async api =>
        {
            var seen = Recents.Load().ToList();
            string[] favorites = []; // cette liste vient du PC : lesquelles sont en favori, seul le serveur le sait
            try
            {
                if (seen.Count > 0) favorites = [.. (await api.FilterAsync(new(Immich.Library()) { ["isFavorite"] = new { eq = true } })).Select(a => a.Id)];
            }
            catch (Exception) { } // sans réponse, le menu proposera « Ajouter »
            Month[] blocks = seen.Count == 0 ? [] :
                [new Month(Tr("Les dernières ouvertes sur ce PC", "Last opened on this PC"), [.. seen.Select(s => s.Id)], [.. seen.Select(s => s.Ratio)],
                    [.. seen.Select(s => Frise.AverageColor(s.Thumbhash))], [.. seen.Select(s => s.Badge)], favorites)];
            return (blocks, seen.Count switch { 0 => Tr("Aucune photo ouverte pour l'instant", "No photos opened yet"), 1 => "1 photo", var n => $"{n} photos" });
        });

    /// Types de médias : vidéos, ou photos animées (Live Photos, photos animées du Pixel).
    public Task MediaAsync(string title, string kind, Dictionary<string, object> extra) =>
        ShowListAsync(new FriseSource(title, "", kind), null, Tr("Recherche…", "Searching…"), async api =>
        {
            var filter = new Dictionary<string, object>(Immich.Library());
            foreach (var (k, v) in extra) filter[k] = v;
            var found = await api.FilterAsync(filter);
            return (ByDate(found), found.Length == 1 ? Tr("1 élément", "1 item") : Tr($"{found.Length} éléments", $"{found.Length} items"));
        });

    /// Ajoute une étiquette (existante ou nouvelle) aux photos.
    async Task TagPhotosAsync(IReadOnlyCollection<string> ids)
    {
        try
        {
            var api = Immich.Current!;
            var known = (await api.TagsAsync()).Select(t => t.Value).OrderBy(v => v, StringComparer.Create(Culture, true)).ToList();
            var title = ids.Count == 1 ? Tr("Ajouter une étiquette", "Add a tag") : Tr($"Ajouter une étiquette à {ids.Count} photos", $"Add a tag to {ids.Count} photos");
            if (await Dialogs.TagNameAsync(title, known) is not string name) return;
            var tag = (await api.UpsertTagsAsync([name])).FirstOrDefault(t => t.Value.Equals(name, StringComparison.CurrentCultureIgnoreCase))
                ?? throw new IrisException(Tr("Étiquette non créée par le serveur.", "The server didn't create the tag."));
            await api.TagAssetsAsync([tag.Id], ids);
            TagsChanged?.Invoke();
            selection.Drop(ids);
            Say(InfoBarSeverity.Success, Tr($"Étiquette « {tag.Value} » ajoutée.", $"Tag “{tag.Value}” added."), brief: true);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    /// 250 photos tirées au sort (F5 ou Rafraîchir : nouveau tirage).
    public Task RandomAsync() =>
        ShowListAsync(new FriseSource(Tr("Au hasard", "Shuffle"), "", "random"), null, Tr("Tirage au sort…", "Shuffling…"), async api =>
        {
            var found = await api.RandomAsync(250);
            Month[] blocks = found.Length == 0 ? [] : [ToMonth(Tr("Un nouveau tirage avec F5", "Press F5 to shuffle again"), found)];
            return (blocks, found.Length == 1 ? "1 photo" : $"{found.Length} photos");
        });

    /// Effacées par « Vider la corbeille » : Immich les montre encore à la corbeille tant que sa tâche de fond n'est pas passée.
    readonly HashSet<string> emptied = [];

    /// La corbeille, ce qui vient d'être jeté d'abord (la frise d'Immich, elle, ne connaît que la date de prise de vue).
    public Task TrashListAsync() =>
        ShowListAsync(new FriseSource(Tr("Corbeille", "Trash"), "", "trash"), null, Tr("Chargement…", "Loading…"), async api =>
        {
            static string Day(int ago) => new DateTimeOffset(DateTime.Today.AddDays(-ago)).UtcDateTime.ToString("o");
            (string Title, object When)[] parts =
            [
                (Tr("Jetées aujourd'hui", "Deleted today"), new { gte = Day(0) }), (Tr("Jetées hier", "Deleted yesterday"), new { gte = Day(1), lt = Day(0) }),
                (Tr("Jetées ces 7 derniers jours", "Deleted in the last 7 days"), new { gte = Day(7), lt = Day(1) }), (Tr("Jetées avant", "Deleted earlier"), new { lt = Day(7) }),
            ];
            var found = await Task.WhenAll(parts.Select(p => api.FilterAsync(new(Immich.Library()) { ["trashedAt"] = p.When }, max: 20000)));
            found = [.. found.Select(f => f.Where(a => !emptied.Contains(a.Id)).ToArray())];
            var count = found.Sum(f => f.Length);
            Month[] blocks = [.. parts.Zip(found).Where(x => x.Second.Length > 0).Select(x => ToMonth(x.First.Title, x.Second))];
            return (blocks, count switch { 0 => Tr("Vide", "Empty"), 1 => Tr("1 élément", "1 item"), _ => Tr($"{count.ToString("N0", Culture)} éléments", $"{count.ToString("N0", Culture)} items") });
        });

    /// Les photos d'une étiquette (tag).
    public Task TagAsync(Tag tag, Action back) =>
        ShowListAsync(new FriseSource(tag.Value, "", "tag", tag.Id), null, Tr("Recherche…", "Searching…"), async api =>
        {
            var filter = new Dictionary<string, object>(Immich.Library()) { ["tagIds"] = new { all = new[] { tag.Id } } };
            var found = await api.FilterAsync(filter);
            return (ByDate(found), found.Length == 1 ? "1 photo" : $"{found.Length} photos");
        }, back);

    /// Les photos qui ressemblent à une photo (recherche intelligente d'Immich) : elle d'abord, puis les plus proches.
    public Task SimilarAsync(string id, string name, Action back) =>
        ShowListAsync(new FriseSource(Tr("Photos qui ressemblent à ", "Photos similar to ") + name, "", "similar"), null, Tr("Recherche des photos qui ressemblent…", "Looking for similar photos…"), async api =>
        {
            var found = await api.SimilarAsync(id);
            Month[] blocks = found.Length == 0 ? [] : [ToMonth(Tr("Les plus proches", "Closest matches"), found)];
            return (blocks, found.Length <= 1 ? Tr("Aucune autre photo ne ressemble à celle-ci", "No other photo looks like this one") : Tr($"les {found.Length - 1} plus proches", found.Length == 2 ? "the closest one" : $"the {found.Length - 1} closest"));
        }, back);

    /// Les photos d'un endroit de la carte (300 au plus, demandées une par une au serveur).
    public Task SpotAsync(string title, IReadOnlyList<string> ids, Action back) =>
        ShowListAsync(new FriseSource(title, "", "spot"), null, Tr("Chargement des photos…", "Loading photos…"), async api =>
        {
            var found = new Asset?[ids.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, ids.Count), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, _) =>
            {
                try { found[i] = await api.AssetAsync(ids[i]); }
                catch (Exception) { } // photo supprimée entre-temps
            });
            var ok = found.OfType<Asset>().OrderByDescending(a => a.LocalDateTime, StringComparer.Ordinal).ToArray();
            return (ByDate(ok), ok.Length == 1 ? "1 photo" : $"{ok.Length} photos");
        }, back);

    /// Doublons : la fusion officielle d'Immich. Les photos cochées partent à la corbeille ; les autres photos
    /// du groupe restent et récupèrent les infos des copies (albums, favori…). Un groupe coché en entier garde sa meilleure photo.
    async Task ResolveAsync(IReadOnlyCollection<string> ids)
    {
        var chosen = ids.ToHashSet();
        int whole = 0;
        var groups = new List<(string, string[] Keep, string[] Trash)>();
        foreach (var g in dupGroups.Where(g => g.Assets.Any(a => chosen.Contains(a.Id))))
        {
            var all = g.Assets.Select(a => a.Id).ToArray();
            var kept = all.Where(id => !chosen.Contains(id)).ToArray();
            if (kept.Length == 0) { whole++; kept = Best(g); }
            if (kept.Length < all.Length) groups.Add((g.DuplicateId, kept, all.Except(kept).ToArray()));
        }
        var trash = groups.Sum(g => g.Trash.Length);
        var keep = groups.Sum(g => g.Keep.Length);
        if (trash == 0) return;
        if (!await Dialogs.ConfirmAsync(trash == 1 ? Tr("Mettre 1 copie à la corbeille ?", "Move 1 copy to the trash?") : Tr($"Mettre {trash} copies à la corbeille ?", $"Move {trash} copies to the trash?"),
                (whole == 0 ? "" : whole == 1 ? Tr("Un groupe était coché en entier : Iris y garde la photo conseillée par Immich. ", "One group was fully ticked: Iris keeps the photo Immich suggests. ")
                    : Tr($"{whole} groupes étaient cochés en entier : Iris garde dans chacun la photo conseillée par Immich. ", $"{whole} groups were fully ticked: in each one Iris keeps the photo Immich suggests. ")) +
                Tr((keep == 1 ? "1 photo reste et récupère" : $"{keep} photos restent et récupèrent") + (trash == 1 ? " les infos de la copie" : " les infos des copies") + " (albums, favori…). " +
                        (trash == 1 ? "La copie reste récupérable" : "Les copies restent récupérables") + " 30 jours dans la corbeille.",
                    (keep == 1 ? "1 photo stays and gets" : $"{keep} photos stay and get") + (trash == 1 ? " the copy's details" : " the details of the copies") + " (albums, favourite…). " +
                        (trash == 1 ? "The copy can be recovered" : "The copies can be recovered") + " from the trash for 30 days."),
                Tr("Fusionner", "Merge"))) return;
        await Act(async (api, _) =>
        {
            for (int i = 0; i < groups.Count; i += 200) await api.ResolveDuplicatesAsync(groups.Skip(i).Take(200));
        }, only: ids);
    }

    void OnLockClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => _ = Verrou.LockAsync(leavePage: true);

    /// Met des photos dans le dossier verrouillé (code demandé), puis efface leurs traces sur le PC.
    async Task MoveToLockedAsync(IReadOnlyCollection<string> ids)
    {
        var n = ids.Count;
        if (!await Dialogs.ConfirmAsync(n == 1 ? Tr("Mettre cette photo dans le dossier verrouillé ?", "Move this photo to the locked folder?") : Tr($"Mettre ces {n} photos dans le dossier verrouillé ?", $"Move these {n} photos to the locked folder?"),
                Tr((n == 1 ? "Elle disparaît" : "Elles disparaissent") + " de la photothèque, des albums, des souvenirs et des recherches, ici et dans l'appli Immich. " +
                        (n == 1 ? "On ne la voit" : "On ne les voit") + " plus qu'avec ton code, dans « Dossier verrouillé ».",
                    (n == 1 ? "It disappears" : "They disappear") + " from the library, albums, memories and searches, here and in the Immich app. " +
                        "You can only see " + (n == 1 ? "it" : "them") + " with your PIN, in “Locked folder”."), Tr("Continuer", "Continue"))) return;
        try
        {
            var wasOpen = Verrou.Unlocked;
            if (!await Verrou.UnlockAsync()) return;
            await Immich.Current!.SetVisibilityAsync(ids, "locked");
            Verrou.Wipe(ids);
            if (!wasOpen) await Verrou.LockAsync();
            selection.Drop(ids);
            Reload();
            Say(InfoBarSeverity.Success, n == 1 ? Tr("Photo mise dans le dossier verrouillé.", "Photo moved to the locked folder.") : Tr($"{n} photos mises dans le dossier verrouillé.", $"{n} photos moved to the locked folder."), brief: true);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    async Task EditDateAsync(IReadOnlyCollection<string> ids)
    {
        DateTimeOffset? initial = null; // plusieurs photos, ou date inconnue : à choisir, jamais « maintenant » d'office
        if (ids.Count == 1)
        {
            try { initial = Dialogs.LocalTime((await Immich.Current!.AssetAsync(ids.First())).LocalDateTime); }
            catch (Exception) { } // date inconnue
        }
        var title = ids.Count == 1 ? Tr("Date de la photo", "Photo date") : Tr($"Date de ces {ids.Count} photos", $"Date of these {ids.Count} photos");
        var note = ids.Count == 1 ? null : Tr("Elles prendront toutes la même date, à la place de la leur.", "They will all get this date instead of their own.");
        if (await Dialogs.DateAsync(title, initial, note) is not { } when) return;
        await Act((api, x) => api.SetDateAsync(x, when), only: ids);
    }

    async Task EditPlaceAsync(IReadOnlyCollection<string> ids)
    {
        var title = ids.Count == 1 ? Tr("Lieu de la photo", "Photo location") : Tr($"Lieu de ces {ids.Count} photos", $"Location of these {ids.Count} photos");
        if (await Dialogs.PlaceAsync(title) is not { } p) return;
        await Act((api, x) => api.SetLocationAsync(x, p.Lat, p.Lon), only: ids);
    }
}

/// Les photos ouvertes dernièrement sur ce PC (100 au plus), pour la page Récents. Fil de l'interface seulement.
static class Recents
{
    public record Seen(string Id, double Ratio, string? Thumbhash, string? Badge);
    static readonly string File_ = Path.Combine(Immich.DataDir, "recents.json");
    static List<Seen>? items;

    public static List<Seen> Load()
    {
        if (items is not null) return items;
        try { items = JsonSerializer.Deserialize<List<Seen>>(File.ReadAllText(File_)) ?? []; }
        catch { items = []; } // pas encore de fichier
        return items;
    }

    public static void Add(Asset a)
    {
        var list = Load();
        list.RemoveAll(s => s.Id == a.Id);
        var ratio = a.Width is double w && a.Height is double h && h > 0 ? w / h : 1;
        list.Insert(0, new Seen(a.Id, ratio, a.Thumbhash, Frise.Duration(a.Type != "VIDEO", a.Duration)));
        if (list.Count > 100) list.RemoveRange(100, list.Count - 100);
        Save(list);
    }

    public static void Remove(string id)
    {
        var list = Load();
        if (list.RemoveAll(s => s.Id == id) > 0) Save(list);
    }

    public static void Clear()
    {
        items = [];
        try { File.Delete(File_); } catch (Exception) { } // déjà absent
    }

    static void Save(List<Seen> list)
    {
        try
        {
            Directory.CreateDirectory(Immich.DataDir);
            File.WriteAllText(File_, JsonSerializer.Serialize(list));
        }
        catch (Exception) { } // liste non enregistrée : pas grave
    }
}
