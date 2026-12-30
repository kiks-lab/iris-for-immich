using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Iris;

/// La description d'une photo, modifiable dans ses informations. Enregistrée sur le serveur pendant qu'on tape
/// (après une seconde de pause), puis quand on quitte le champ, la photo ou Iris.
sealed class Description
{
    readonly Immich api = Immich.Current!;
    readonly string id;
    readonly SemaphoreSlim turn = new(1); // un enregistrement à la fois, dans l'ordre
    string saved;
    int typed;

    public TextBox Box { get; }

    public Description(string id, string text)
    {
        this.id = id;
        saved = Lines(text);
        Box = new TextBox { PlaceholderText = Tr("Ajouter une description", "Add a description"), Text = saved, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        Box.TextChanged += async (_, _) =>
        {
            var n = ++typed;
            await Task.Delay(1000);
            if (n == typed) await SaveAsync(tell: false); // raté : on réessaie en quittant le champ, et là on le dit
        };
        Box.LostFocus += async (_, _) => await SaveAsync();
    }

    // Windows sépare les lignes par « \r », Immich par « \n » : sans ça, une description sur plusieurs lignes paraît toujours modifiée.
    static string Lines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    public async Task SaveAsync(bool tell = true)
    {
        Exception? failed = null;
        await turn.WaitAsync();
        try
        {
            var text = Lines(Box.Text);
            if (text == saved) return;
            await api.SetDescriptionAsync(id, text);
            saved = text;
        }
        catch (Exception ex) { failed = ex; }
        finally { turn.Release(); }
        if (failed is not null && tell) await Dialogs.ErrorAsync(failed);
    }

    /// Iris se ferme : on attend l'envoi, deux secondes au plus.
    public void SaveNow()
    {
        var text = Lines(Box.Text);
        if (text == saved) return;
        try { Task.Run(() => api.SetDescriptionAsync(id, text)).Wait(TimeSpan.FromSeconds(2)); }
        catch (Exception ex) { Log.Write(ex); }
    }
}
