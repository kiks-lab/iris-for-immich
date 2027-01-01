namespace Iris;

/// Les petits fichiers d'état d'Iris (réglages, files, frise) : écrits à côté puis mis en place d'un coup.
/// Iris ou le PC coupé au milieu : l'ancien fichier reste entier.
public static class Fichiers
{
    static readonly Lock one = new(); // une écriture à la fois : le fichier « .tmp » n'est jamais partagé

    /// still : revérifié juste avant d'écrire (l'état a pu changer pendant l'attente) ; faux, rien n'est écrit.
    public static void Write(string path, string text, Func<bool>? still = null)
    {
        lock (one)
        {
            if (still?.Invoke() == false) return;
            var tmp = path + ".tmp";
            try
            {
                using (var file = File.Create(tmp))
                {
                    file.Write(System.Text.Encoding.UTF8.GetBytes(text));
                    file.Flush(flushToDisk: true); // vraiment sur le disque avant de remplacer l'ancien
                }
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception)
            {
                try { File.Delete(tmp); } catch (Exception) { } // l'erreur d'écriture compte plus que celle-ci
                throw;
            }
        }
    }

    /// Attend la fin d'une écriture en cours : le fichier ne revient pas après avoir été effacé.
    public static void Delete(string path)
    {
        lock (one) File.Delete(path);
    }
}
