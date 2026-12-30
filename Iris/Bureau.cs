using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Iris;

/// Intégration au bureau Windows : une seule Iris à la fois, icône près de l'horloge (zone de notification),
/// « fermer » qui garde Iris en fond pour la sauvegarde, lancement avec Windows.
static partial class Bureau
{
    // ---- Une seule Iris : la 2e réveille la 1re puis se ferme ----

    static Mutex? mutex;
    static EventWaitHandle? wake;
    const string MutexName = @"Local\Iris.Instance", WakeName = @"Local\Iris.Afficher";

    /// Faux si une autre Iris tourne déjà : elle vient d'être réveillée, celle-ci doit se fermer.
    public static bool TryBeFirst()
    {
        mutex = new Mutex(false, MutexName);
        for (int i = 0; i < 100; i++)
        {
            try { if (mutex.WaitOne(i == 0 ? 0 : 200)) return true; }
            catch (AbandonedMutexException) { return true; } // l'ancienne Iris s'est fermée sans rendre la main
            if (EventWaitHandle.TryOpenExisting(WakeName, out var other)) { other.Set(); other.Dispose(); return false; }
            // Elle n'écoute pas : elle démarre, ou finit de se fermer (« Enregistrer et relancer »). On attend, 20 secondes au plus :
            // si elle plante en se fermant (vu les 11 et 24/12/2026), Windows la retient plus de 7 secondes.
        }
        return false;
    }

    /// La 1re Iris écoute les réveils (2e lancement depuis le menu Démarrer).
    public static void Listen(DispatcherQueue ui)
    {
        wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeName);
        new Thread(() =>
        {
            while (wake.WaitOne() && !closing) ui.TryEnqueue(ShowMain);
            wake.Dispose();
        }) { IsBackground = true, Name = "Réveil d'Iris" }.Start();
    }

    static volatile bool closing;

    /// Iris se ferme : elle ne répond plus aux réveils, et une Iris lancée maintenant prendra sa place.
    public static void StopListening()
    {
        if (closing) return;
        closing = true;
        wake?.Set();
    }

    // ---- Fenêtre ----

    /// Vrai pendant « Quitter » (l'icône ne retient plus la fermeture).
    public static bool Quitting { get; private set; }

    public static void ShowMain()
    {
        var w = MainWindow.Instance;
        w.AppWindow.Show();
        w.Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(w));
    }

    static bool asking;

    public static async void Quit()
    {
        if (asking) return;
        if (Uploader.Remaining is > 0 and var n)
        {
            ShowMain();
            asking = true;
            try
            {
                if (!await Dialogs.ConfirmAsync(Tr("Fermer Iris pendant l'envoi ?", "Close Iris while uploading?"),
                        Tr((n == 1 ? "1 photo n'est pas encore partie" : $"{n} photos ne sont pas encore parties") + ". L'envoi reprendra à la prochaine ouverture d'Iris.",
                            (n == 1 ? "1 photo hasn't been uploaded yet" : $"{n} photos haven't been uploaded yet") + ". Uploading will resume next time you open Iris."),
                        Tr("Fermer Iris", "Close Iris"))) return;
            }
            catch (Exception ex) { Log.Write(ex); } // une autre question est déjà ouverte : on ferme, l'envoi reprendra
            finally { asking = false; }
        }
        Uploader.Save();
        Quitting = true;
        StopListening();
        MainWindow.Instance.Viewer.SaveDescriptionNow();
        await Task.WhenAny(Verrou.LockAsync(), Task.Delay(1500)); // Exit n'attend rien : on referme le dossier verrouillé avant
        RemoveIcon();
        Application.Current.Exit();
    }

    // ---- Icône près de l'horloge (API Shell_NotifyIcon de Windows) ----

    const int WM_APP_TRAY = 0x8000 + 1, WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;
    const int NIM_ADD = 0, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2, MF_STRING = 0, MF_SEPARATOR = 0x800;
    static IntPtr hwnd, icon;
    static WndProc? proc; // gardé en vie tant que la fenêtre existe

    public static bool HasIcon => hwnd != IntPtr.Zero;

    public static void EnsureIcon()
    {
        if (hwnd != IntPtr.Zero) return;
        try
        {
            proc = OnMessage;
            var cls = new WNDCLASS { lpfnWndProc = proc, hInstance = GetModuleHandle(null), lpszClassName = "Iris.Icone" };
            RegisterClass(ref cls); // déjà enregistrée : sans gravité
            hwnd = CreateWindowEx(0, "Iris.Icone", "Iris", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, cls.hInstance, IntPtr.Zero);
            var file = Path.Combine(AppContext.BaseDirectory, "Assets", "Iris.ico");
            icon = LoadImage(IntPtr.Zero, file, 1, GetSystemMetrics(49), GetSystemMetrics(50), 0x10); // icône 16 px, depuis le fichier
            var data = Data();
            data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            data.uCallbackMessage = WM_APP_TRAY;
            data.hIcon = icon;
            data.szTip = "Iris";
            Shell_NotifyIcon(NIM_ADD, ref data);
        }
        catch (Exception ex) { Log.Write(ex); hwnd = IntPtr.Zero; }
    }

    public static void RemoveIcon()
    {
        if (hwnd == IntPtr.Zero) return;
        var data = Data();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        DestroyWindow(hwnd);
        hwnd = IntPtr.Zero;
    }

    static NOTIFYICONDATA Data() => new() { cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = hwnd, uID = 1, szTip = "", szInfo = "", szInfoTitle = "" };

    static IntPtr OnMessage(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == WM_APP_TRAY)
        {
            var e = (int)(l.ToInt64() & 0xFFFF);
            if (e == WM_LBUTTONUP) ShowMain();
            else if (e is WM_RBUTTONUP or WM_CONTEXTMENU) Menu();
            return IntPtr.Zero;
        }
        return DefWindowProc(h, msg, w, l);
    }

    static void Menu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, MF_STRING, 1, Tr("Ouvrir Iris", "Open Iris"));
        AppendMenu(menu, MF_STRING, 2, Tr("Sauvegarder maintenant", "Back up now"));
        AppendMenu(menu, MF_SEPARATOR, 0, "");
        AppendMenu(menu, MF_STRING, 3, Tr("Quitter Iris", "Quit Iris"));
        GetCursorPos(out var p);
        SetForegroundWindow(hwnd); // sinon le menu ne se ferme pas quand on clique ailleurs
        var choice = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, p.X, p.Y, 0, hwnd, IntPtr.Zero);
        DestroyMenu(menu);
        switch (choice)
        {
            case 1: ShowMain(); break;
            case 2: _ = Sauvegarde.ScanAsync(); break;
            case 3: Quit(); break;
        }
    }

    // ---- Lancement avec Windows (version installée seulement : tâche de démarrage du paquet) ----

    const string StartupId = "IrisDemarrage";

    /// null : impossible ici (version de développement non installée).
    public static async Task<bool?> StartsWithWindowsAsync()
    {
        try
        {
            var task = await Windows.ApplicationModel.StartupTask.GetAsync(StartupId);
            return task.State is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
        }
        catch (Exception) { return null; }
    }

    /// Renvoie l'état obtenu (Windows peut refuser si l'utilisateur l'a désactivé dans le Gestionnaire des tâches).
    public static async Task<bool> SetStartsWithWindowsAsync(bool on)
    {
        var task = await Windows.ApplicationModel.StartupTask.GetAsync(StartupId);
        if (!on) { task.Disable(); return false; }
        var state = await task.RequestEnableAsync();
        return state is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
    }

    // ---- Appels Windows ----

    delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASS
    {
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    struct POINT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClass(ref WNDCLASS cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
}
