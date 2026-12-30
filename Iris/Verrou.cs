namespace Iris;

/// Le dossier verrouillé d'Immich (photos en visibilité « locked ») : elles disparaissent de la photothèque, des albums,
/// des souvenirs et des recherches, et ne se voient qu'après le code (le même que dans l'appli Immich).
/// Iris reverrouille dès qu'on quitte la page ou qu'on ferme la fenêtre, et ne garde aucune trace de ces photos
/// sur le PC : ni vignette sur le disque, ni original, ni « vues récemment ». Fil de l'interface seulement.
static class Verrou
{
    /// La session a été déverrouillée par Iris (le serveur la reverrouille aussi seul au bout de quelques minutes).
    public static bool Unlocked { get; private set; }

    /// Verrouillé par le bouton « Verrouiller » ou en cachant Iris : la page du dossier doit se fermer.
    public static event Action? Locked;

    /// Le serveur l'a refermé tout seul : la page doit cacher ses photos et redemander le code.
    public static event Action? Expired;
    static DateTime check; // quand redemander au serveur s'il est encore ouvert

    // Immich ouvre pour 15 minutes, puis prolonge de 5 à chaque demande : vérifier plus souvent l'empêcherait de se refermer.
    static bool Open(int minutes)
    {
        Unlocked = true;
        check = DateTime.UtcNow.AddMinutes(minutes).AddSeconds(5);
        return true;
    }

    /// À appeler de temps en temps quand la page du dossier est affichée.
    public static Task TickAsync() => Unlocked && DateTime.UtcNow > check ? ExpiredAsync() : Task.CompletedTask;

    /// Vrai si le dossier était ouvert et que le serveur l'a refermé tout seul (la page redemande alors le code).
    public static async Task<bool> ExpiredAsync()
    {
        if (!Unlocked) return false;
        try
        {
            if ((await Immich.Current!.AuthStatusAsync()).IsElevated) return !Open(5);
        }
        catch (Exception) { return false; } // serveur injoignable : on ne sait pas
        if (!Unlocked) return true; // déjà constaté pendant l'attente
        await LockAsync();
        Expired?.Invoke();
        return true;
    }

    /// Demande le code (ou le fait choisir la première fois). Vrai si le dossier peut s'afficher.
    public static async Task<bool> UnlockAsync(string? hint = null)
    {
        var api = Immich.Current!;
        await api.ConnectAsync();
        var status = await api.AuthStatusAsync();
        if (status.IsElevated) return Open(5);
        if (!status.PinCode)
        {
            if (await Dialogs.NewPinAsync() is not string pin) return false;
            await api.SetupPinAsync(pin);
            return await api.TryUnlockAsync(pin) && Open(15);
        }
        for (int i = 0; i < 5; i++)
        {
            if (await Dialogs.PinAsync(hint) is not string pin) return false;
            if (await api.TryUnlockAsync(pin)) return Open(15);
            hint = Tr("Code incorrect. Réessaie.", "Wrong PIN. Try again.");
        }
        return false;
    }

    /// Reverrouille et efface du PC ce qui vient du dossier. leavePage : la page du dossier se ferme.
    public static async Task LockAsync(bool leavePage = false)
    {
        var wasOpen = Unlocked;
        Unlocked = false;
        Transfer.ForgetCopy();
        Wipe([.. Thumbs.Private]);
        Thumbs.Private.Clear();
        if (wasOpen)
        {
            try { await Immich.Current!.LockAsync(); }
            catch (Exception) { } // hors ligne : le serveur reverrouille seul au bout de quelques minutes
        }
        if (leavePage && wasOpen) Locked?.Invoke();
    }

    /// Efface du PC tout ce qui vient de ces photos : vignettes (mémoire et disque), originaux, « vues récemment ».
    public static void Wipe(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            Thumbs.Forget(id);
            Transfer.ForgetOriginal(id);
            Recents.Remove(id);
        }
    }
}
