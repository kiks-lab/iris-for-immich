using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Iris;

public sealed partial class MainWindow : Window
{
    public static MainWindow Instance { get; private set; } = null!;
    public Viewer Viewer => ViewerOverlay;

    // Ctrl+F : aller à la recherche.
    void OnFindKey(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = Search.FocusBox();
    }

    string? askedNetwork;                           // le réseau dont parle le bandeau
    readonly HashSet<string> toldNetworks = [];     // déjà signalés depuis le lancement

    // publicWorks : Iris marche par une autre adresse, le bandeau ne se montre alors qu'une fois par réseau.
    void OnNetwork(string? network, bool publicWorks)
    {
        var first = network is not null && toldNetworks.Add(network);
        if (network is null || Immich.Current is null || (publicWorks && !first && !(NetworkBar.IsOpen && askedNetwork == network)))
        {
            NetworkBar.IsOpen = false;
            return;
        }
        askedNetwork = network;
        NetworkBar.Message = network.Length > 0 && publicWorks ? Tr("Réseau inconnu : Iris passe par l'adresse publique. Si tu es chez toi, fais confiance à ce réseau.", "Unknown network: Iris is using the public address. If you are at home, trust this network.")
            : Reseau.Why(network);
        NetworkButton.Visibility = network.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        NetworkBar.IsClosable = publicWorks; // sinon c'est l'écran « hors ligne » : la question reste
        NetworkBar.IsOpen = true;
    }

    async void OnTrustNetwork(object sender, RoutedEventArgs e)
    {
        NetworkBar.IsOpen = false;
        if (askedNetwork is not { } network || Immich.Current is not { } api) return;
        toldNetworks.Remove(network);
        Reseau.Trust(network);
        try
        {
            await api.ConnectAsync();
            (RootFrame.Content as LibraryPage)?.Retry();
            await Sauvegarde.ScanAsync();
        }
        catch (Exception ex) { Log.Write(ex); } // le serveur ne répond pas : Iris réessaiera seule
    }

    CancellationTokenSource? work;
    int workTurn; // le dernier message affiché, pour ne pas en retirer un plus récent
    void OnStopWork(object sender, RoutedEventArgs e) { if (work is not null) work.Cancel(); else WorkPanel.Visibility = Visibility.Collapsed; }

    /// Dit au même endroit comment le travail s'est fini. Le message part tout seul au bout de 10 secondes.
    public async void WorkEnded(string text)
    {
        var turn = ++workTurn;
        WorkText.Text = text;
        WorkButton.Content = Tr("Fermer", "Close");
        WorkBar.Visibility = Visibility.Collapsed;
        WorkPanel.Visibility = Visibility.Visible;
        await Task.Delay(10000);
        if (turn == workTurn) WorkPanel.Visibility = Visibility.Collapsed;
    }

    /// Fait un travail un peu long en montrant où il en est, avec un bouton « Arrêter ». Un seul à la fois.
    /// run reçoit de quoi le dire (le texte, et la part faite de 0 à 1) et le signal d'arrêt.
    public async Task WorkAsync(Func<Action<string, double>, CancellationToken, Task> run)
    {
        if (work is not null) throw new IrisException(Tr("Un export est déjà en cours : attends qu'il finisse, ou arrête-le.", "An export is already running: wait for it to finish, or stop it."));
        using var stop = work = new CancellationTokenSource();
        workTurn++;
        WorkBar.Value = 0;
        WorkBar.Visibility = Visibility.Visible;
        WorkButton.Content = Tr("Arrêter", "Stop");
        WorkText.Text = "";
        WorkPanel.Visibility = Visibility.Visible;
        try { await run((text, part) => { WorkText.Text = text; WorkBar.Value = part; }, stop.Token); }
        finally { work = null; WorkPanel.Visibility = Visibility.Collapsed; }
    }

    /// Retour à la page de connexion. expired : la session ne vaut plus rien, mais l'adresse et l'e-mail restent remplis,
    /// et la file d'envoi attend la reconnexion.
    public void ShowLogin(bool expired)
    {
        Viewer.CloseIfOpen();
        _ = Verrou.LockAsync();
        if (expired) Immich.Expire(); else Immich.Forget();
        NetworkBar.IsOpen = false;
        RootFrame.Navigate(typeof(LoginPage));
    }

    /// Vrai si l'erreur vient d'une session expirée : on est alors passé à la page de connexion.
    public async Task<bool> LeaveIfExpiredAsync(Exception ex)
    {
        if (ex is not SessionExpiredException) return false;
        if (Immich.Current is not { } api) return true; // déjà parti
        try { await api.AuthStatusAsync(); return false; } // la session marche : c'est le dossier verrouillé qui s'est refermé
        catch (SessionExpiredException) { }
        catch (Exception) { return false; } // serveur injoignable entre-temps : on ne sait pas
        if (Immich.Current == api) ShowLogin(expired: true);
        return true;
    }

    public MainWindow()
    {
        Instance = this;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.SizeChanged += (_, e) => Search.Fit(e.NewSize.Width);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Iris.ico"));
        if (AppWindow.Presenter is OverlappedPresenter p) p.Maximize();
        // Plein écran (F11) : la photo seule, sans la barre du haut.
        AppWindow.Changed += (s, e) =>
        {
            if (e.DidPresenterChange) AppTitleBar.Visibility = s.Presenter.Kind == AppWindowPresenterKind.FullScreen ? Visibility.Collapsed : Visibility.Visible;
        };
        _ = Task.Run(Thumbs.Prune);
        _ = Task.Run(Transfer.PruneOriginals);

        var ui = DispatcherQueue; // le choix de l'adresse peut finir sur un autre fil
        Immich.NetworkChosen += (network, works) => ui.TryEnqueue(() => OnNetwork(network, works));

        // La recherche n'a de sens qu'une fois connecté.
        RootFrame.Navigated += (_, e) => Search.Visibility = e.SourcePageType == typeof(LibraryPage) ? Visibility.Visible : Visibility.Collapsed;
        RootFrame.Navigate(Immich.Resume() is null ? typeof(LoginPage) : typeof(LibraryPage));

        // Sauvegarde des dossiers du PC, et fenêtre qui se cache près de l'horloge au lieu de se fermer (si choisi).
        Sauvegarde.Start(DispatcherQueue);
        if (Prefs.Current.KeepInTray) Bureau.EnsureIcon();
        AppWindow.Closing += (s, e) =>
        {
            if (Bureau.Quitting) return;
            if (!Prefs.Current.KeepInTray)
            {
                if (Uploader.Remaining == 0) { Viewer.SaveDescriptionNow(); return; }
                e.Cancel = true;
                Bureau.Quit(); // demande d'abord : des photos ne sont pas encore parties
                return;
            }
            e.Cancel = true;
            Viewer.CloseIfOpen();
            _ = Verrou.LockAsync(leavePage: true); // Iris cachée : le dossier verrouillé se referme
            Bureau.EnsureIcon();
            s.Hide();
        };
        Closed += (_, _) =>
        {
            Bureau.StopListening();
            _ = Verrou.LockAsync(); // efface tout de suite les traces du dossier verrouillé
            Bureau.RemoveIcon();
        };
    }
}
