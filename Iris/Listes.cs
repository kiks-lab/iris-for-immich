using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Iris;

/// Listes ajoutées en 1.6 : récents, au hasard, gros fichiers, étiquettes, endroit de la carte ;
/// fusion des doublons ; date, lieu et partage protégé depuis le clic droit ; Début/Fin et Ctrl+molette.
public sealed partial class FriseView
{
    static readonly CultureInfo Fr = new("fr-FR");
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
        ? (bytes / 1073741824.0).ToString("0.0", Fr) + " Go"
        : (bytes / 1048576.0).ToString("0", Fr) + " Mo";

    /// Les plus gros fichiers, pour faire de la place sur le serveur.
    public Task LargeAsync() =>
        ShowListAsync(new FriseSource("Gros fichiers", "", "large"), null, "Recherche des plus gros fichiers…", async api =>
        {
            var found = await api.FilterAsync(Immich.Library(), order: "fileSizeInBytes", max: 300, exif: true);
            var total = found.Sum(a => a.ExifInfo?.FileSizeInByte ?? 0);
            var count = found.Length == 0 ? "Aucun fichier" : $"les {found.Length} plus gros : {Size(total)}";
            try
            {
                var disk = await api.StorageAsync();
                count += $" · disque du serveur : {disk.DiskAvailable} libres sur {disk.DiskSize}";
            }
            catch (Exception) { } // place du disque indisponible : la liste suffit
            var badges = found.Select(a => a.ExifInfo?.FileSizeInByte is long b ? (a.Type == "VIDEO" ? "▶ " : "") + Size(b) : null).ToArray();
            Month[] blocks = found.Length == 0 ? [] : [ToMonth("Du plus gros au plus petit", found, badges)];
            return (blocks, count);
        });

    /// Récents : les photos ouvertes dernièrement sur ce PC (les nouvelles arrivées sont dans Importations).
    public Task RecentAsync() =>
        ShowListAsync(new FriseSource("Vues récemment", "", "recent"), null, "Chargement…", async api =>
        {
            var seen = Recents.Load().ToList();
            string[] favorites = []; // cette liste vient du PC : lesquelles sont en favori, seul le serveur le sait
            try
            {
                if (seen.Count > 0) favorites = [.. (await api.FilterAsync(new(Immich.Library()) { ["isFavorite"] = new { eq = true } })).Select(a => a.Id)];
            }
            catch (Exception) { } // sans réponse, le menu proposera « Ajouter »
            Month[] blocks = seen.Count == 0 ? [] :
                [new Month("Les dernières ouvertes sur ce PC", [.. seen.Select(s => s.Id)], [.. seen.Select(s => s.Ratio)],
                    [.. seen.Select(s => Frise.AverageColor(s.Thumbhash))], [.. seen.Select(s => s.Badge)], favorites)];
            return (blocks, seen.Count switch { 0 => "Aucune photo ouverte pour l'instant", 1 => "1 photo", var n => $"{n} photos" });
        });

    /// Types de médias : vidéos, ou photos animées (Live Photos, photos animées du Pixel).
    public Task MediaAsync(string title, string kind, Dictionary<string, object> extra) =>
        ShowListAsync(new FriseSource(title, "", kind), null, "Recherche…", async api =>
        {
            var filter = new Dictionary<string, object>(Immich.Library());
            foreach (var (k, v) in extra) filter[k] = v;
            var found = await api.FilterAsync(filter);
            return (ByDate(found), found.Length == 1 ? "1 élément" : $"{found.Length} éléments");
        });

    /// Ajoute une étiquette (existante ou nouvelle) aux photos.
    async Task TagPhotosAsync(IReadOnlyCollection<string> ids)
    {
        try
        {
            var api = Immich.Current!;
            var known = (await api.TagsAsync()).Select(t => t.Value).OrderBy(v => v, StringComparer.Create(Fr, true)).ToList();
            var title = ids.Count == 1 ? "Ajouter une étiquette" : $"Ajouter une étiquette à {ids.Count} photos";
            if (await Dialogs.TagNameAsync(title, known) is not string name) return;
            var tag = (await api.UpsertTagsAsync([name])).FirstOrDefault(t => t.Value.Equals(name, StringComparison.CurrentCultureIgnoreCase))
                ?? throw new IrisException("Étiquette non créée par le serveur.");
            await api.TagAssetsAsync([tag.Id], ids);
            TagsChanged?.Invoke();
            selection.Drop(ids);
            Say(InfoBarSeverity.Success, $"Étiquette « {tag.Value} » ajoutée.", brief: true);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    /// 250 photos tirées au sort (F5 ou Rafraîchir : nouveau tirage).
    public Task RandomAsync() =>
        ShowListAsync(new FriseSource("Au hasard", "", "random"), null, "Tirage au sort…", async api =>
        {
            var found = await api.RandomAsync(250);
            Month[] blocks = found.Length == 0 ? [] : [ToMonth("Un nouveau tirage avec F5", found)];
            return (blocks, found.Length == 1 ? "1 photo" : $"{found.Length} photos");
        });

    /// Effacées par « Vider la corbeille » : Immich les montre encore à la corbeille tant que sa tâche de fond n'est pas passée.
    readonly HashSet<string> emptied = [];

    /// La corbeille, ce qui vient d'être jeté d'abord (la frise d'Immich, elle, ne connaît que la date de prise de vue).
    public Task TrashListAsync() =>
        ShowListAsync(new FriseSource("Corbeille", "", "trash"), null, "Chargement…", async api =>
        {
            static string Day(int ago) => new DateTimeOffset(DateTime.Today.AddDays(-ago)).UtcDateTime.ToString("o");
            (string Title, object When)[] parts =
            [
                ("Jetées aujourd'hui", new { gte = Day(0) }), ("Jetées hier", new { gte = Day(1), lt = Day(0) }),
                ("Jetées ces 7 derniers jours", new { gte = Day(7), lt = Day(1) }), ("Jetées avant", new { lt = Day(7) }),
            ];
            var found = await Task.WhenAll(parts.Select(p => api.FilterAsync(new(Immich.Library()) { ["trashedAt"] = p.When }, max: 20000)));
            found = [.. found.Select(f => f.Where(a => !emptied.Contains(a.Id)).ToArray())];
            var count = found.Sum(f => f.Length);
            Month[] blocks = [.. parts.Zip(found).Where(x => x.Second.Length > 0).Select(x => ToMonth(x.First.Title, x.Second))];
            return (blocks, count switch { 0 => "Vide", 1 => "1 élément", _ => $"{count:N0} éléments" });
        });

    /// Les photos d'une étiquette (tag).
    public Task TagAsync(Tag tag, Action back) =>
        ShowListAsync(new FriseSource(tag.Value, "", "tag", tag.Id), null, "Recherche…", async api =>
        {
            var filter = new Dictionary<string, object>(Immich.Library()) { ["tagIds"] = new { all = new[] { tag.Id } } };
            var found = await api.FilterAsync(filter);
            return (ByDate(found), found.Length == 1 ? "1 photo" : $"{found.Length} photos");
        }, back);

    /// Les photos qui ressemblent à une photo (recherche intelligente d'Immich) : elle d'abord, puis les plus proches.
    public Task SimilarAsync(string id, string name, Action back) =>
        ShowListAsync(new FriseSource("Photos qui ressemblent à " + name, "", "similar"), null, "Recherche des photos qui ressemblent…", async api =>
        {
            var found = await api.SimilarAsync(id);
            Month[] blocks = found.Length == 0 ? [] : [ToMonth("Les plus proches", found)];
            return (blocks, found.Length <= 1 ? "Aucune autre photo ne ressemble à celle-ci" : $"les {found.Length - 1} plus proches");
        }, back);

    /// Les photos d'un endroit de la carte (300 au plus, demandées une par une au serveur).
    public Task SpotAsync(string title, IReadOnlyList<string> ids, Action back) =>
        ShowListAsync(new FriseSource(title, "", "spot"), null, "Chargement des photos…", async api =>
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
        if (!await Dialogs.ConfirmAsync(trash == 1 ? "Mettre 1 copie à la corbeille ?" : $"Mettre {trash} copies à la corbeille ?",
                (whole == 0 ? "" : whole == 1 ? "Un groupe était coché en entier : Iris y garde la photo conseillée par Immich. "
                    : $"{whole} groupes étaient cochés en entier : Iris garde dans chacun la photo conseillée par Immich. ") +
                (keep == 1 ? "1 photo reste et récupère" : $"{keep} photos restent et récupèrent") + (trash == 1 ? " les infos de la copie" : " les infos des copies") + " (albums, favori…). " +
                (trash == 1 ? "La copie reste récupérable" : "Les copies restent récupérables") + " 30 jours dans la corbeille.", "Fusionner")) return;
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
        if (!await Dialogs.ConfirmAsync(n == 1 ? "Mettre cette photo dans le dossier verrouillé ?" : $"Mettre ces {n} photos dans le dossier verrouillé ?",
                (n == 1 ? "Elle disparaît" : "Elles disparaissent") + " de la photothèque, des albums, des souvenirs et des recherches, ici et dans l'appli Immich. " +
                (n == 1 ? "On ne la voit" : "On ne les voit") + " plus qu'avec ton code, dans « Dossier verrouillé ».", "Continuer")) return;
        try
        {
            var wasOpen = Verrou.Unlocked;
            if (!await Verrou.UnlockAsync()) return;
            await Immich.Current!.SetVisibilityAsync(ids, "locked");
            Verrou.Wipe(ids);
            if (!wasOpen) await Verrou.LockAsync();
            selection.Drop(ids);
            Reload();
            Say(InfoBarSeverity.Success, n == 1 ? "Photo mise dans le dossier verrouillé." : $"{n} photos mises dans le dossier verrouillé.", brief: true);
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
        var title = ids.Count == 1 ? "Date de la photo" : $"Date de ces {ids.Count} photos";
        var note = ids.Count == 1 ? null : "Elles prendront toutes la même date, à la place de la leur.";
        if (await Dialogs.DateAsync(title, initial, note) is not { } when) return;
        await Act((api, x) => api.SetDateAsync(x, when), only: ids);
    }

    async Task EditPlaceAsync(IReadOnlyCollection<string> ids)
    {
        var title = ids.Count == 1 ? "Lieu de la photo" : $"Lieu de ces {ids.Count} photos";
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
