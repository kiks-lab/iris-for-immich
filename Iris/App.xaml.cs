using System.Text.Json;
using Microsoft.UI.Xaml;

namespace Iris;

public partial class App : Application
{
    Window? window;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool SetProcessPreferredUILanguages(uint flags, string languages, out uint count); // 8 : noms de langues, liste finie par deux zéros

    public App()
    {
        // Les textes fournis par Windows (« Paramètres » du menu, « Copier », « Fermer »…) dans la langue d'Iris, quelle que soit celle du PC.
        try { Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = En ? "en-US" : "fr-FR"; }
        catch (Exception ex) { Log.Write(ex); }
        SetProcessPreferredUILanguages(8, En ? "en-US\0" : "fr-FR\0", out _); // « Activé » des interrupteurs, menus Copier/Coller : pris par Windows ailleurs que ci-dessus
        InitializeComponent();
        // Une erreur imprévue ne ferme plus Iris : elle est notée dans erreurs.log pour être corrigée.
        UnhandledException += (_, e) => { Log.Write(e.Exception); e.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write(e.Exception); e.SetObserved(); };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var argv = Environment.GetCommandLineArgs();
        if (argv.Contains("--autotest"))
        {
            await Autotest.RunAsync();
            Exit();
            return;
        }
        // Une seule Iris : un 2e lancement réveille celle qui tourne déjà (même cachée près de l'horloge).
        if (!argv.Contains("--uitest") && !Bureau.TryBeFirst())
        {
            Exit();
            return;
        }
        // Lancée par Windows au démarrage : Iris reste cachée près de l'horloge (la sauvegarde tourne).
        bool atStartup;
        try { atStartup = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.StartupTask; }
        catch (Exception) { atStartup = false; }
        window = new MainWindow();
        Bureau.Listen(window.DispatcherQueue);
        if (atStartup)
        {
            Bureau.EnsureIcon();
            window.AppWindow.Hide();
        }
        else window.Activate();
    }
}

/// Journal des erreurs : %LOCALAPPDATA%\Iris\erreurs.log
/// (version installée : %LOCALAPPDATA%\Packages\kiks-lab.Iris_…\LocalCache\Local\Iris\erreurs.log).
static class Log
{
    public static void Write(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Immich.DataDir);
            File.AppendAllText(Path.Combine(Immich.DataDir, "erreurs.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {ex}\n\n");
        }
        catch { } // le journal ne doit jamais faire planter Iris
    }
}

/// Réglages d'affichage, gardés dans %LOCALAPPDATA%\Iris\affichage.json.
public sealed class Prefs
{
    static readonly string File_ = Path.Combine(Immich.DataDir, "affichage.json");
    public double RowHeight { get; set; } = 220;   // hauteur des lignes de la frise (taille des vignettes)
    public bool NewestFirst { get; set; } = true;   // tri : plus récentes d'abord
    public bool ShowMemories { get; set; } = true;  // souvenirs en ronds au-dessus de la frise
    public bool AutoRefresh { get; set; } = true;   // nouvelles photos d'un autre appareil affichées seules
    public int RefreshSeconds { get; set; } = 10;   // délai entre deux vérifications
    public string LastSeenVersion { get; set; } = ""; // pour montrer les nouveautés une fois par version
    public List<string> BackupFolders { get; set; } = []; // dossiers du PC envoyés tout seuls vers Immich
    public bool BackupHomeOnly { get; set; } = true;       // sauvegarde seulement par l'adresse de la maison
    public bool KeepInTray { get; set; } = false;          // fermer la fenêtre garde Iris près de l'horloge
    public string CropMode { get; set; } = "poignees";      // recadrage : « poignees » (comme Windows) ou « tracer »
    public List<string> PinnedAlbums { get; set; } = [];    // albums épinglés dans le menu de gauche, dans l'ordre
    public string AlbumSort { get; set; } = "recent";       // page Albums : « recent », « nom » ou « photos »

    public static Prefs Current { get; } = Load();

    static Prefs Load()
    {
        try { return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(File_)) ?? new(); }
        catch { return new(); } // pas encore de réglages : valeurs par défaut
    }

    public void Save()
    {
        Directory.CreateDirectory(Immich.DataDir);
        File.WriteAllText(File_, JsonSerializer.Serialize(this));
        Changed?.Invoke();
    }

    public static event Action? Changed;
}
