using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using Windows.Storage.Pickers;

namespace Iris;

/// Un fichier dans la file d'envoi. backup : mis là par la sauvegarde de dossiers (elle le retrouve seule au prochain lancement).
public sealed partial class UploadItem(string path, bool backup = false) : INotifyPropertyChanged
{
    string status = Waiting;
    // Les états montrés à l'écran. La langue est fixée au lancement : ils servent aussi à les comparer.
    public static string Waiting => Tr("En attente", "Waiting");
    public static string Sent => Tr("Envoyée", "Uploaded");
    public static string AlreadyThere => Tr("Déjà sur le serveur", "Already on the server");
    public string FilePath { get; } = path;
    public bool Backup { get; } = backup;
    /// La photo sur le serveur, une fois envoyée (ou reconnue) : un clic l'affiche dans la photothèque.
    public string? AssetId { get; set; }
    public string Name => Path.GetFileName(FilePath);
    public string Status
    {
        get => status;
        set { status = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status))); }
    }
    public static string InTrash => Tr("Déjà dans Immich, à la corbeille : clique pour la restaurer", "Already in Immich, in the trash: click to restore");
    internal static string UnreadablePrefix => Tr("Illisible", "Unreadable");
    internal static string ErrorPrefix => Tr("Erreur", "Error");
    internal static string StoppedPrefix => Tr("Arrêté", "Stopped");
    public bool Done => status == Sent || status == AlreadyThere || status == InTrash;
    public bool Unreadable => status.StartsWith(UnreadablePrefix);
    public bool Failed => Unreadable || status.StartsWith(ErrorPrefix) || status.StartsWith(StoppedPrefix);
    /// Peut quitter la liste : fini, raté, ou pas encore commencé (un fichier de la sauvegarde, lui, y reviendrait tout seul).
    public bool Removable => Done || Failed || !Backup && status == Waiting;
    /// Refusé par le serveur (trop gros, format…) : inutile de réessayer tout seul.
    public bool Refused { get; set; }
    public int Cuts { get; set; } // envois coupés en route
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// La file d'envoi vers Immich : fichiers et dossiers glissés ou choisis, doublons sautés.
/// Serveur injoignable : la file attend et repart seule. Utilisée seulement depuis le fil de l'interface.
static class Uploader
{
    static readonly HashSet<string> Extensions =
    [
        // Tout ce qu'Immich accepte, sauf .svg, .psd et .ts (des dessins et du code, pas des photos).
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".heic", ".heif", ".hif", ".webp", ".gif", ".tif", ".tiff", ".bmp", ".avif", ".jxl", ".jp2", ".mpo", ".insp",
        ".3fr", ".ari", ".arw", ".cap", ".cin", ".cr2", ".cr3", ".crw", ".dcr", ".dng", ".erf", ".fff", ".iiq", ".k25", ".kdc", ".mrw", ".nef", ".nrw",
        ".orf", ".ori", ".pef", ".raf", ".raw", ".rw2", ".rwl", ".sr2", ".srf", ".srw", ".x3f",
        ".mp4", ".mov", ".m4v", ".avi", ".mkv", ".3gp", ".3gpp", ".webm", ".mts", ".m2ts", ".m2t", ".mpg", ".mpeg", ".mpe", ".wmv", ".flv", ".insv", ".mxf", ".vob",
    ];
    static readonly HashSet<string> Silent = [".ini", ".db", ".ds_store", ".xmp", ".thm", ".lnk"]; // laissés de côté sans le dire
    static string Waiting => UploadItem.Waiting;
    static string Checking => Tr("Vérification…", "Checking…");
    static string Sending => Tr("Envoi…", "Uploading…");
    public static readonly ObservableCollection<UploadItem> Items = [];
    static bool running;
    static CancellationTokenSource stop = new(); // annulé à la déconnexion
    static string? owner;                        // le compte à qui appartient la file
    static readonly string PendingFile = Path.Combine(Immich.DataDir, "envois.json");
    record Pending(string Email, List<string> Files);

    /// Photos choisies à la main qui ne sont pas encore parties (la sauvegarde, elle, reprend toujours seule).
    public static int Remaining => Items.Count(i => !i.Backup && !i.Done && !i.Failed);

    /// Des envois attendent encore sur le disque (Iris fermée, session expirée) : ils reprendront à la connexion.
    public static bool HasPending => File.Exists(PendingFile);

    /// La file a avancé, attend le serveur, ou a des échecs à réessayer.
    public static event Action? Changed;

    /// Des photos sont arrivées sur le serveur : la frise se recharge.
    public static event Action? Finished;

    /// Pourquoi la file attend (serveur injoignable), ou null.
    public static string? Note { get; private set; }

    public static bool IsMedia(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// Ce qui n'a pas été pris au dernier ajout (« 3 fichiers laissés de côté… »), ou null.
    public static string? Skipped { get; set; }

    static string? Describe(List<string> others)
    {
        others.RemoveAll(f => Silent.Contains(Path.GetExtension(f).ToLowerInvariant()));
        if (others.Count == 0) return null;
        var kinds = others.Select(f => Path.GetExtension(f).ToLowerInvariant()).Select(e => e.Length > 0 ? e : Tr("sans extension", "no extension")).Distinct().Order().ToList();
        var list = string.Join(", ", kinds.Take(8)) + (kinds.Count > 8 ? "…" : "");
        return Tr($"Iris n'envoie que les photos et les vidéos : {(others.Count == 1 ? "1 fichier laissé" : $"{others.Count} fichiers laissés")} de côté ({list}).",
            $"Iris only uploads photos and videos: {(others.Count == 1 ? "1 file left" : $"{others.Count} files left")} out ({list}).");
    }

    /// Ajoute des fichiers ou des dossiers (avec leurs sous-dossiers) ; renvoie les photos et vidéos ajoutées à la file.
    public static List<UploadItem> Add(IEnumerable<string> paths, bool backup = false)
    {
        // Un sous-dossier interdit d'accès est sauté, sans bloquer le reste.
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.None };
        var chosen = paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", all) : [p]).ToList();
        if (!backup) Skipped = Describe(chosen.Where(f => !IsMedia(f)).ToList());
        var added = chosen.Where(IsMedia).Select(f => new UploadItem(f, backup)).ToList();
        var files = added.Select(i => i.FilePath).ToHashSet();
        foreach (var old in Items.Where(i => i.Failed && files.Contains(i.FilePath)).ToList()) Items.Remove(old); // nouvel essai du même fichier
        foreach (var item in added) Items.Add(item);
        Save();
        Changed?.Invoke();
        _ = RunAsync();
        return added;
    }

    /// Relance tout ce qui a échoué.
    public static void Retry()
    {
        foreach (var item in Items.Where(i => i.Failed).ToList())
        {
            item.Refused = false;
            item.Cuts = 0;
            item.Status = Waiting;
        }
        Changed?.Invoke();
        _ = RunAsync();
    }

    /// Une fois connecté : reprend les envois restés en route (Iris fermée, session expirée), seulement pour le même compte.
    public static void Resume()
    {
        var me = Immich.Current!.Email;
        if (owner is not null && owner != me) Stop();
        owner = me;
        if (Items.Count > 0) { Retry(); return; }
        try
        {
            if (JsonSerializer.Deserialize<Pending>(File.ReadAllText(PendingFile)) is { } p && p.Email == me) Add(p.Files);
        }
        catch (Exception) { } // rien en attente
    }

    /// Déconnexion : plus rien ne part, la file est vidée.
    public static void Stop()
    {
        stop.Cancel();
        stop = new();
        foreach (var item in Items.Where(i => !i.Done && !i.Failed).ToList()) item.Status = Tr("Arrêté : déconnexion", "Stopped: signed out"); // prévient la sauvegarde
        Items.Clear();
        Save();
        Changed?.Invoke();
    }

    /// Note sur le disque ce qui reste à envoyer, pour le reprendre si Iris se ferme.
    public static void Save()
    {
        try
        {
            var files = Items.Where(i => !i.Backup && !i.Done && !i.Refused && !i.Unreadable).Select(i => i.FilePath).ToList();
            if (files.Count == 0) { File.Delete(PendingFile); return; }
            Directory.CreateDirectory(Immich.DataDir);
            Fichiers.Write(PendingFile, JsonSerializer.Serialize(new Pending(owner!, files)));
        }
        catch (Exception ex) { Log.Write(ex); }
    }

    static async Task RunAsync()
    {
        if (running) return;
        running = true;
        int sent = 0;
        var ct = stop.Token;
        try
        {
            var api = Immich.Current!;
            while (Items.Any(i => i.Status == Waiting))
            {
                try
                {
                    await api.ConnectAsync();
                    Note = null;
                    Changed?.Invoke();
                    await SendBatchAsync(api, () => sent++, ct);
                }
                catch (Exception ex) when (Erreur.IsNetwork(ex) && !ct.IsCancellationRequested)
                {
                    foreach (var item in Items.Where(i => i.Status == Checking || i.Status == Sending)) item.Status = Waiting;
                    Note = Tr("Le serveur ne répond pas : l'envoi reprendra tout seul dès son retour.", "The server is not responding: the upload will resume by itself when it is back.");
                    Changed?.Invoke();
                    await Task.Delay(TimeSpan.FromSeconds(10), ct);
                }
                ct.ThrowIfCancellationRequested();
                Save();
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { } // déconnexion : la file est déjà vidée
        catch (Exception ex)
        {
            foreach (var item in Items.Where(i => i.Status == Waiting || i.Status == Checking || i.Status == Sending)) item.Status = Tr("Arrêté : ", "Stopped: ") + Erreur.Text(ex);
            _ = MainWindow.Instance.LeaveIfExpiredAsync(ex); // la file, elle, attend la reconnexion
        }
        finally
        {
            running = false;
            Note = null;
            Save();
            Changed?.Invoke();
            if (sent > 0 && !ct.IsCancellationRequested) Finished?.Invoke();
        }
        if (Items.Any(i => i.Status == Waiting)) _ = RunAsync(); // ajoutés pendant l'arrêt
    }

    // Un lot de 20 : empreintes, puis une seule question au serveur pour les doublons, puis les envois un par un.
    static async Task SendBatchAsync(Immich api, Action onSent, CancellationToken ct)
    {
        var batch = Items.Where(i => i.Status == Waiting).Take(20).ToList();
        foreach (var item in batch) item.Status = Checking;
        var sha1 = new Dictionary<string, string>();
        foreach (var item in batch)
        {
            try
            {
                // Immich accepterait un fichier vide, et garderait une photo qui ne s'ouvre jamais.
                if (new FileInfo(item.FilePath).Length == 0) throw new IrisException(Tr("le fichier est vide", "the file is empty"));
                sha1[item.FilePath] = await Task.Run(() => Sha1Async(item.FilePath, ct), ct);
            }
            catch (Exception) when (ct.IsCancellationRequested) { throw; } // déconnexion : le fichier n'a rien
            catch (Exception ex) { item.Status = Unreadable(ex); }
        }
        if (sha1.Count == 0) return; // tout le lot était illisible
        var known = await api.AlreadyOnServerAsync(sha1);
        foreach (var item in batch.Where(i => sha1.ContainsKey(i.FilePath)))
        {
            if (known.TryGetValue(item.FilePath, out var existing)) { item.AssetId = existing.Id; item.Status = existing.Trashed ? UploadItem.InTrash : UploadItem.AlreadyThere; continue; }
            ct.ThrowIfCancellationRequested();
            item.Status = Sending;
            try
            {
                var (isNew, id) = await api.UploadAsync(item.FilePath, ct);
                item.AssetId = id;
                item.Status = isNew ? UploadItem.Sent : UploadItem.AlreadyThere;
                onSent();
            }
            catch (SessionExpiredException) { throw; }
            catch (Exception) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (Erreur.IsNetwork(ex))
            {
                if (++item.Cuts < 3) throw; // coupure : tout le lot attend et repart
                item.Status = Tr("Erreur : l'envoi a été coupé 3 fois de suite", "Error: the upload was cut off 3 times in a row");
            }
            catch (IrisException ex) { item.Refused = true; item.Status = Tr("Erreur : ", "Error: ") + ex.Message; }
            catch (Exception ex) { item.Status = Unreadable(ex); } // fichier parti ou bloqué entre-temps
        }
    }

    static string Unreadable(Exception ex) => Tr("Illisible : ", "Unreadable: ") + ex switch
    {
        FileNotFoundException or DirectoryNotFoundException => Tr("le fichier n'est plus là", "the file is no longer there"),
        UnauthorizedAccessException => Tr("Windows refuse l'accès au fichier", "Windows denies access to the file"),
        IOException => Tr("le fichier est utilisé par une autre appli", "the file is in use by another app"),
        _ => Erreur.Text(ex),
    };

    // À lancer hors du fil de l'interface : un fichier déjà en mémoire se lit sans jamais rendre la main.
    static async Task<string> Sha1Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA1.HashDataAsync(stream, ct)).ToLowerInvariant();
    }

    public static void Remove(UploadItem item)
    {
        if (!item.Removable) return; // parti pendant que le menu était ouvert
        Items.Remove(item);
        Save();
        Changed?.Invoke();
    }

    public static void ClearDone()
    {
        foreach (var item in Items.Where(i => i.Done).ToList()) Items.Remove(item);
    }
}

/// Sélecteurs de fichiers de Windows et export des originaux.
static class Transfer
{
    static T Bind<T>(T picker)
    {
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Instance));
        return picker;
    }

    public static async Task<string?> PickFolderAsync()
    {
        var picker = Bind(new FolderPicker());
        picker.FileTypeFilter.Add("*");
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    public static async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var picker = Bind(new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary });
        picker.FileTypeFilter.Add("*");
        return (await picker.PickMultipleFilesAsync()).Select(f => f.Path).ToList();
    }

    /// Exporte les originaux dans un dossier choisi, puis ouvre ce dossier dans l'Explorateur. Faux si c'est annulé ou raté.
    public static async Task<bool> ExportAsync(IReadOnlyCollection<string> ids)
    {
        var folder = await PickFolderAsync();
        if (folder is null) return false;
        var done = 0;
        try
        {
            var api = Immich.Current!;
            await MainWindow.Instance.WorkAsync(async (show, stop) =>
            {
                void Show(double part) => show(ids.Count == 1 ? Tr($"Export : {part:P0}", $"Export: {part.ToString("P0", Culture)}") : Tr($"Export : {done + 1} sur {ids.Count}", $"Export: {done + 1} of {ids.Count}"), (done + part) / ids.Count);
                foreach (var id in ids)
                {
                    Show(0);
                    var file = done;
                    await api.DownloadOriginalAsync(id, folder, stop, new Progress<double>(p => { if (file == done) Show(p); }));
                    done++;
                }
            });
            System.Diagnostics.Process.Start("explorer.exe", $"\"{folder}\"");
            return true;
        }
        catch (OperationCanceledException) { Tell(Tr("Export arrêté : ", "Export stopped: ")); return false; } // « Arrêter » : ce qui est déjà exporté reste
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync(ex);
            if (done > 0) Tell(Tr("Export interrompu : ", "Export interrupted: "));
            return false;
        }

        void Tell(string what)
        {
            var name = Path.GetFileName(folder) is { Length: > 0 } last ? last : folder;
            MainWindow.Instance.WorkEnded(what + (done == 0 ? Tr("aucun fichier n'est sorti.", "no file was saved.")
                : done == 1 ? Tr($"1 fichier sur {ids.Count} est dans « {name} ».", $"1 of {ids.Count} files is in “{name}”.")
                : Tr($"{done} fichiers sur {ids.Count} sont dans « {name} ».", $"{done} of {ids.Count} files are in “{name}”.")));
        }
    }

    // Cache des originaux (comme Nextcloud) : chaque original téléchargé une fois reste sur le PC,
    // pour glisser, copier ou ouvrir une photo tout de suite la fois suivante. 5 Go au plus.
    // Dans la version installée, on prend le dossier de cache officiel du paquet : son vrai chemin est lisible
    // par les autres applis (Discord, Explorateur…).
    static readonly string CacheRoot = FindCacheRoot();
    const long CacheMax = 5L * 1024 * 1024 * 1024;
    static readonly Dictionary<string, Task<string>> pending = [];

    static string FindCacheRoot()
    {
        try { return Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, "originaux-2"); }
        catch { return Path.Combine(Immich.DataDir, "originaux-2"); } // version non installée (développement)
    }

    /// Chemin de l'original sur le PC : téléchargé une seule fois (même si on le demande plusieurs fois en même temps).
    public static Task<string> OriginalPathAsync(string id)
    {
        if (!Guid.TryParse(id, out _)) throw new ArgumentException(Tr("identifiant de photo invalide", "invalid photo ID")); // l'id devient un dossier
        var dir = Path.Combine(CacheRoot, id);
        if (Directory.Exists(dir) && Directory.GetFiles(dir).FirstOrDefault(f => !f.EndsWith(".part")) is string done)
            return Task.FromResult(done);
        lock (pending)
        {
            if (pending.TryGetValue(id, out var running)) return running;
            var task = DownloadAsync(id, dir);
            pending[id] = task;
            return task;
        }
    }

    static async Task<string> DownloadAsync(string id, string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir, "*.part")) File.Delete(old); // reste d'un téléchargement coupé
            return await Immich.Current!.DownloadOriginalAsync(id, dir, default);
        }
        finally { lock (pending) pending.Remove(id); }
    }

    /// Les originaux en fichiers Windows (glisser, copier, ouvrir avec).
    public static async Task<List<Windows.Storage.IStorageItem>> OriginalsAsync(IEnumerable<string> ids)
    {
        var files = new List<Windows.Storage.IStorageItem>();
        foreach (var id in ids) files.Add(await Windows.Storage.StorageFile.GetFileFromPathAsync(await OriginalPathAsync(id)));
        return files;
    }

    /// Prépare un glisser vers une autre appli sans rien bloquer : les fichiers ne sont fournis (et téléchargés si besoin)
    /// qu'au moment où l'appli d'arrivée les demande, c'est-à-dire au lâcher.
    public static void SetDragData(Windows.ApplicationModel.DataTransfer.DataPackage data, IReadOnlyList<string> ids)
    {
        data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        data.SetDataProvider(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems, async request =>
        {
            var deferral = request.GetDeferral();
            try { request.SetData(await OriginalsAsync(ids)); }
            catch (Exception ex) { Log.Write(ex); }
            finally { deferral.Complete(); }
        });
        data.Properties.Add("iris", string.Join(',', ids)); // pour ne pas renvoyer ces photos si on les relâche dans Iris ; sur un album : les y ajouter
        foreach (var id in ids.Take(20)) _ = Prefetch(id); // on commence le téléchargement dès le début du geste
    }

    /// Efface l'original gardé sur le PC (photo mise dans le dossier verrouillé, ou retouchée).
    public static void ForgetOriginal(string id)
    {
        if (!Guid.TryParse(id, out _)) return;
        try { var dir = Path.Combine(CacheRoot, id); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (Exception) { } // fichier ouvert ailleurs : il partira avec le ménage du cache
    }

    /// Télécharge l'original en avance, sans rien signaler en cas d'échec.
    public static async Task Prefetch(string id)
    {
        try { await OriginalPathAsync(id); } catch (Exception) { } // réessayé au moment où on en aura vraiment besoin
    }

    /// Au démarrage : si le cache des originaux dépasse 5 Go, on efface les plus anciens.
    public static void PruneOriginals()
    {
        try { Directory.Delete(CacheRoot[..^2], true); } catch (Exception) { } // ancien cache, sans les retouches (jusqu'à la 1.9.1)
        if (!Directory.Exists(CacheRoot)) return;
        var dirs = new DirectoryInfo(CacheRoot).GetDirectories().Select(d => (d, size: d.EnumerateFiles().Sum(f => f.Length)))
            .OrderBy(x => x.d.LastWriteTimeUtc).ToList();
        long total = dirs.Sum(x => x.size);
        foreach (var (d, size) in dirs)
        {
            if (total <= CacheMax * 3 / 4) break;
            total -= size;
            d.Delete(true);
        }
    }

    public static long OriginalsSize() =>
        Directory.Exists(CacheRoot) ? new DirectoryInfo(CacheRoot).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;

    public static void ClearOriginals()
    {
        try { Directory.Delete(CacheRoot, true); } catch (Exception) { } // déjà vide, ou un fichier encore ouvert ailleurs
    }

    /// Un fichier du dossier verrouillé, gardé sur le PC seulement tant que le dossier est ouvert.
    public static bool IsSecret(string path) =>
        path.StartsWith(CacheRoot, StringComparison.OrdinalIgnoreCase) && Thumbs.Private.Contains(Path.GetFileName(Path.GetDirectoryName(path))!);

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    static uint? secretCopy; // le presse-papiers contient des photos du dossier verrouillé, mises là par Iris

    /// Dossier verrouillé refermé : ses photos quittent aussi le presse-papiers (si rien d'autre n'a été copié depuis).
    public static void ForgetCopy()
    {
        if (secretCopy is not { } mine) return;
        secretCopy = null;
        try { if (GetClipboardSequenceNumber() == mine) Windows.ApplicationModel.DataTransfer.Clipboard.Clear(); }
        catch (Exception ex) { Log.Write(ex); }
    }

    /// Copier (Ctrl+C) : les fichiers, et l'image elle-même s'il n'y en a qu'une (pour la coller dans une discussion).
    public static async Task CopyAsync(IReadOnlyCollection<string> ids)
    {
        var secret = ids.Any(Thumbs.Private.Contains);
        var closed = Tr("Le dossier verrouillé s'est refermé avant la fin de la copie : rien n'a été copié.", "The locked folder closed before the copy finished: nothing was copied.");
        try
        {
            var files = await OriginalsAsync(ids);
            if (secret && !Verrou.Unlocked) { foreach (var id in ids) ForgetOriginal(id); throw new IrisException(closed); }
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetStorageItems(files);
            if (files.Count == 1 && files[0] is Windows.Storage.StorageFile f && f.ContentType.StartsWith("image/"))
                data.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromFile(f));
            if (!secret) { Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data); return; }
            // Dossier verrouillé : ni dans l'historique du presse-papiers (Win+V), ni sur les autres appareils.
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(data, new() { IsAllowedInHistory = false, IsRoamable = false });
            secretCopy = GetClipboardSequenceNumber();
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(secret && !Verrou.Unlocked ? new IrisException(closed) : ex); }
    }

    /// Ouvrir avec… : Windows propose ses applis (Paint, Photos, GIMP…). Elles reçoivent une copie rangée dans Images\Iris :
    /// ce qu'on y enregistre reste là (dans le cache d'Iris, ce travail se perdait). Renvoie où elle est, à dire à l'écran.
    public static async Task<string?> OpenWithAsync(string id)
    {
        try
        {
            var path = await OriginalPathAsync(id);
            var secret = Thumbs.Private.Contains(id); // dossier verrouillé : pas de copie qui traîne sur le PC
            if (!secret) path = await Task.Run(() => WorkingCopy(path));
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            var options = Bind(new Windows.System.LauncherOptions { DisplayApplicationPicker = true });
            if (!await Windows.System.Launcher.LaunchFileAsync(file, options)) return null;
            return secret ? Tr("Dossier verrouillé : ce que tu modifies dans l'autre appli n'est pas gardé.", "Locked folder: changes you make in the other app are not kept.")
                : Tr($"Copie ouverte : Images\\Iris\\{Path.GetFileName(path)}. Ce que tu y enregistres reste là ; glisse-la dans Iris pour l'envoyer dans Immich.",
                    $"Copy opened: Pictures\\Iris\\{Path.GetFileName(path)}. What you save to it stays there; drag it into Iris to upload it to Immich.");
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); return null; }
    }

    // La copie de travail d'un original ; une copie déjà modifiée n'est jamais remplacée (on en fait une autre, numérotée).
    static string WorkingCopy(string original)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Iris");
        Directory.CreateDirectory(folder);
        var source = new FileInfo(original);
        for (int n = 1; ; n++)
        {
            var copy = new FileInfo(Path.Combine(folder, n == 1 ? source.Name : $"{Path.GetFileNameWithoutExtension(source.Name)} ({n}){source.Extension}"));
            if (!copy.Exists) { source.CopyTo(copy.FullName); return copy.FullName; }
            if (copy.Length == source.Length && copy.LastWriteTimeUtc == source.LastWriteTimeUtc) return copy.FullName;
        }
    }
}
