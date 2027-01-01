using System.Text.Json;
using Microsoft.UI.Dispatching;

namespace Iris;

/// Sauvegarde de dossiers du PC : les nouvelles photos et vidéos partent seules vers Immich, par la file des Envois
/// (empreinte, doublons sautés). Vérification peu après le démarrage, toutes les 5 minutes, et 15 s après
/// l'arrivée ou la modification d'un fichier dans un dossier suivi. Par défaut, seulement par l'adresse de la maison.
/// Utilisée seulement depuis le fil de l'interface (sauf la recherche des fichiers, faite à part).
static class Sauvegarde
{
    static readonly string StateFile = Path.Combine(Immich.DataDir, "sauvegarde.json");
    static Dictionary<string, string> done = [];             // fichier → « taille|date » : déjà sur le serveur
    static readonly HashSet<string> queued = [];              // dans la file des Envois en ce moment
    static readonly Dictionary<string, string> refused = [];  // refusés par le serveur (réessayés si le fichier change)
    const string AccountKey = "?compte";                      // dans « done » : à quel compte l'état appartient (« ? » : jamais un fichier)
    static bool sentSome;                                     // depuis la dernière vérification
    static readonly List<FileSystemWatcher> watchers = [];
    static DispatcherQueue? ui;
    static DispatcherQueueTimer? every, soon, save;
    static bool scanning;

    /// Où en est la sauvegarde (affiché dans Paramètres).
    public static string Status { get; private set; } = Tr("Pas encore vérifiée.", "Not checked yet.");
    public static Action? StatusShown;

    public static void Start(DispatcherQueue queue)
    {
        ui = queue;
        try { done = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(StateFile)) ?? []; }
        catch { done = []; } // première fois
        every = queue.CreateTimer();
        every.Interval = TimeSpan.FromMinutes(5);
        every.Tick += (_, _) => _ = ScanAsync();
        every.Start();
        soon = queue.CreateTimer();
        soon.Interval = TimeSpan.FromSeconds(15);
        soon.IsRepeating = false;
        soon.Tick += (_, _) => _ = ScanAsync();
        save = queue.CreateTimer();
        save.Interval = TimeSpan.FromSeconds(5);
        save.IsRepeating = false;
        save.Tick += (_, _) => Save();
        Watch();
        soon.Start();
    }

    /// À rappeler quand la liste des dossiers change (Paramètres).
    public static void Watch()
    {
        foreach (var w in watchers) w.Dispose();
        watchers.Clear();
        foreach (var folder in Prefs.Current.BackupFolders.Where(Directory.Exists))
        {
            try
            {
                var w = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    // DirectoryName : un dossier entier déposé ou renommé.
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                w.Created += OnChanged;
                w.Renamed += OnChanged;
                // Modifié sur place : les photos et vidéos seulement (un journal écrit sans arrêt repousserait toujours la vérification).
                w.Changed += (s, e) => { if (Uploader.IsMedia(e.FullPath)) OnChanged(s, e); };
                w.EnableRaisingEvents = true;
                watchers.Add(w);
            }
            catch (Exception ex) { Log.Write(ex); } // dossier illisible : il sera vérifié au prochain tour
        }
    }

    // Événement venu d'un autre fil : on revient sur celui de l'interface, et on attend 15 s de calme.
    static void OnChanged(object sender, FileSystemEventArgs e) => ui?.TryEnqueue(() => { soon?.Stop(); soon?.Start(); });

    static void Say(string text)
    {
        Status = text;
        StatusShown?.Invoke();
    }

    /// Cherche les fichiers nouveaux ou modifiés et les met dans la file des Envois.
    public static async Task ScanAsync()
    {
        if (scanning || Immich.Current is not { } api) return;
        if (Prefs.Current.BackupFolders.Count == 0) { Say(Tr("Aucun dossier suivi.", "No backed-up folders.")); return; }
        scanning = true;
        try
        {
            await api.ConnectAsync();
            if (Prefs.Current.BackupHomeOnly && !api.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                Say(api.Skipped ? UnknownNetwork : Tr("En pause : Iris passe par l'adresse publique (la sauvegarde attend l'adresse de la maison).", "Paused: Iris is using the public address (backup waits for the home address)."));
                return;
            }
            // Autre compte ou autre serveur : ce qui était « déjà envoyé » ne l'est pas ici.
            if (done.TryGetValue(AccountKey, out var account) && account != api.Account) { done.Clear(); refused.Clear(); }
            done[AccountKey] = api.Account;
            sentSome = false;
            var known = new Dictionary<string, string>(done);
            var folders = Prefs.Current.BackupFolders.ToList();
            var (found, missing) = await Task.Run(() => (FindNew(folders, known), folders.Where(f => !Directory.Exists(f)).ToList()));
            int waiting = 0, no = 0;
            var fresh = new Dictionary<string, string>();
            foreach (var (file, stamp) in found)
            {
                if (queued.Contains(file)) waiting++;
                else if (refused.TryGetValue(file, out var s) && s == stamp) no++;
                else fresh[file] = stamp;
            }
            // « À jour » seulement si tout est vraiment sur le serveur.
            var text = new List<string>();
            if (missing.Count > 0) text.Add(Tr($"Dossier introuvable, rien n'y est sauvegardé (renommé, déplacé ou débranché ?) : {string.Join(", ", missing)}.", $"Folder not found, nothing in it is backed up (renamed, moved or unplugged?): {string.Join(", ", missing)}."));
            if (fresh.Count > 0) text.Add(Tr($"{Files(fresh.Count)} dans la file des Envois à {DateTime.Now:HH:mm}.", $"{Files(fresh.Count)} added to Uploads at {DateTime.Now:HH:mm}."));
            if (waiting > 0) text.Add(Tr($"{Files(waiting)} en cours d'envoi.", $"{Files(waiting)} being uploaded."));
            if (no > 0) text.Add(Tr($"{Files(no)} {(no == 1 ? "pas sauvegardé, refusé" : "pas sauvegardés, refusés")} par le serveur (détail dans Envois).", $"{Files(no)} not backed up, refused by the server (details in Uploads)."));
            Say(text.Count > 0 ? string.Join(" ", text) : Tr($"À jour (vérifié à {DateTime.Now:HH:mm}).", $"Up to date (checked at {DateTime.Now:HH:mm})."));
            if (fresh.Count == 0) return;
            foreach (var item in Uploader.Add(fresh.Keys, backup: true))
            {
                var stamp = fresh[item.FilePath];
                queued.Add(item.FilePath);
                item.PropertyChanged += (_, _) => OnItem(item, stamp);
            }
        }
        catch (Exception ex) { Say(api.Skipped && Erreur.IsNetwork(ex) ? UnknownNetwork : Tr("Vérification impossible. ", "Couldn't check. ") + Erreur.Text(ex)); }
        finally { scanning = false; }
    }

    static string UnknownNetwork => Tr("En pause : réseau inconnu (la sauvegarde attend l'adresse de la maison). Si tu es chez toi, fais confiance à ce réseau.", "Paused: unknown network (backup waits for the home address). If you are at home, trust this network.");

    static string Files(int n) => n == 1 ? Tr("1 fichier", "1 file") : Tr($"{n} fichiers", $"{n} files");

    static void OnItem(UploadItem item, string stamp)
    {
        if (item.Done)
        {
            queued.Remove(item.FilePath);
            done[item.FilePath] = stamp;
            sentSome = true;
            save?.Stop();
            save?.Start();
        }
        else if (item.Failed)
        {
            queued.Remove(item.FilePath);
            if (item.Refused) refused[item.FilePath] = stamp; // les autres échecs repartent à la prochaine vérification
        }
        else queued.Add(item.FilePath);
        // File finie : on revérifie tout de suite si ça avance ; si rien ne passe, au prochain tour (5 minutes).
        if (queued.Count == 0 && sentSome) { soon?.Stop(); soon?.Start(); }
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Immich.DataDir);
            Fichiers.Write(StateFile, JsonSerializer.Serialize(done));
        }
        catch (Exception ex) { Log.Write(ex); }
    }

    // Hors du fil de l'interface : les photos et vidéos nouvelles ou modifiées (finies d'écrire depuis 10 s).
    static Dictionary<string, string> FindNew(List<string> folders, Dictionary<string, string> known)
    {
        var result = new Dictionary<string, string>();
        var settled = DateTime.UtcNow.AddSeconds(-10);
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }); }
            catch (Exception) { continue; }
            foreach (var f in files)
            {
                if (!Uploader.IsMedia(f)) continue;
                try
                {
                    var info = new FileInfo(f);
                    if (info.Length == 0 || info.LastWriteTimeUtc > settled) continue;
                    var stamp = $"{info.Length}|{info.LastWriteTimeUtc.Ticks}";
                    if (known.TryGetValue(f, out var s) && s == stamp) continue;
                    result[f] = stamp;
                }
                catch (Exception) { } // fichier disparu entre-temps
            }
        }
        return result;
    }
}
