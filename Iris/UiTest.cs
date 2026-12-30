using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Iris;

/// Test de l'interface sans souris, en lecture seule : Iris.exe --uitest.
/// Parcourt les pages, lance des recherches, ouvre une photo, puis écrit uitest.log et se ferme.
public sealed partial class LibraryPage
{
    internal async Task SelfTestAsync()
    {
        var log = new List<string> { $"Test interface Iris {Nouveautes.Version} du {DateTime.Now:yyyy-MM-dd HH:mm:ss}" };
        var errorsBefore = ErrorCount();
        var sw = Stopwatch.StartNew();
        void Note(string step, string what) => log.Add($"{sw.Elapsed.TotalSeconds,6:0.0} s  {step} : {what}");
        var shots = Path.Combine(Immich.DataDir, "uitest");
        Directory.CreateDirectory(shots);
        foreach (var f in Directory.GetFiles(shots, "*.png")) File.Delete(f);
        int shot = 0;
        // Capture de la fenêtre telle qu'Iris la dessine (marche même écran verrouillé).
        async Task Snap(string name)
        {
            try
            {
                await Task.Delay(1200); // laisser arriver les vignettes
                var root = (UIElement)MainWindow.Instance.Content;
                var rtb = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                await rtb.RenderAsync(root);
                var pixels = (await rtb.GetPixelsAsync()).ToArray();
                var file = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(shots)
                    .AsTask().ContinueWith(t => t.Result.CreateFileAsync($"{++shot:00} {name}.png", Windows.Storage.CreationCollisionOption.ReplaceExisting).AsTask()).Unwrap();
                using var stream = await file.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
                var enc = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
                enc.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    (uint)rtb.PixelWidth, (uint)rtb.PixelHeight, 96, 96, pixels);
                await enc.FlushAsync();
            }
            catch (Exception ex) { Note("capture " + name, "ÉCHEC " + ex.Message); }
        }
        async Task Wait(Func<bool> done, int seconds = 30)
        {
            var end = DateTime.Now.AddSeconds(seconds);
            await Task.Delay(300);
            while (!done() && DateTime.Now < end) await Task.Delay(200);
        }
        try
        {
            await Wait(() => !Frise.Busy, 60);
            Note("photothèque", Frise.Describe());
            await Snap("photothèque");
            await SearchLists.LoadAsync();
            var city = SearchLists.Cities.FirstOrDefault(c => c == "Lyon") ?? SearchLists.Cities.FirstOrDefault();

            async Task Search(string name, SearchQuery q)
            {
                SearchBar.Request(q);
                await Wait(() => !Frise.Busy);
                Note("recherche " + name, Frise.Describe());
                await Snap("recherche " + name.Replace("«", "").Replace("»", "").Trim());
            }
            if (city is not null)
            {
                await Search("ville", new("", City: city));
                await Search("ville + vidéos", new("", City: city, Type: "VIDEO"));
            }
            await Search("contexte « plage »", new("plage"));
            await Search("nom de fichier « IMG »", new("IMG", Mode: "originalFileName"));
            await Search("filtres effacés", new("", Mode: "smart"));

            foreach (var (tag, view) in new (string, CardsView)[] { ("places", Places), ("people", People), ("albums", Albums) })
            {
                Show(tag);
                await Wait(() => view.Count > 0);
                Note(tag, view.Describe());
                await Snap(tag);
            }
            if (Places.Count > 0)
            {
                Places.OpenFirst();
                await Wait(() => !Frise.Busy);
                Note("lieu ouvert", Frise.Describe());
            }
            Show("duplicates");
            await Wait(() => !Frise.Busy, 60);
            Note("doublons", Frise.Describe());
            await Snap("doublons");
            Show("favorites");
            await Wait(() => !Frise.Busy);
            if (Frise.AllIds.Count > 0)
            {
                var fav = Frise.AllIds[^1];
                FriseView.RequestShowInTimeline(fav);
                await Wait(() => !Frise.Busy);
                await Task.Delay(1500);
                Note("afficher dans la photothèque", Frise.Describe() + " · " + Frise.VisibleAround(fav));
                await Snap("afficher dans la photothèque");
            }
            foreach (var tag in new[] { "favorites", "archive", "trash", "timeline" })
            {
                Show(tag);
                await Wait(() => !Frise.Busy);
                if (tag == "timeline") await Wait(() => Frise.MemoriesShown, 10);
                Note(tag, Frise.Describe());
            }
            var viewer = MainWindow.Instance.Viewer;
            if (Frise.AllIds.Count > 1)
            {
                viewer.Open(Frise.AllIds, 0, null);
                await Task.Delay(2500);
                Note("visionneuse", viewer.Describe());
                await Snap("visionneuse");
                viewer.Next();
                await Task.Delay(2500);
                Note("photo suivante", viewer.Describe());
                viewer.CloseIfOpen();
            }
            ShowOnly(Settings);
            await Settings.LoadAsync();
            Note("paramètres", "chargés");
            await Snap("paramètres");
        }
        catch (Exception ex) { Note("ÉCHEC", ex.ToString()); }
        Note("erreurs.log", $"{ErrorCount() - errorsBefore} nouvelle(s) erreur(s)");
        File.WriteAllLines(Path.Combine(Immich.DataDir, "uitest.log"), log);
        Application.Current.Exit();
    }

    static int ErrorCount()
    {
        var f = Path.Combine(Immich.DataDir, "erreurs.log");
        return File.Exists(f) ? File.ReadAllLines(f).Count(l => l.Length > 19 && l[4] == '-' && l[13] == ':') : 0;
    }
}

public sealed partial class FriseView
{
    internal bool Busy => LoadingPanel.Visibility == Visibility.Visible;
    internal string VisibleAround(string id)
    {
        var i = rows.FindIndex(r => r is PhotoRow p && p.Cells.Any(c => c.Id == id));
        if (i < 0) return "photo absente de la frise";
        var top = Scroller.VerticalOffset - Repeater.ActualOffset.Y;
        var inView = offsets[i] >= top && offsets[i] + rows[i].Height <= top + Scroller.ViewportHeight;
        return $"ligne {i} ({monthOf[i]}), {(inView ? "visible à l'écran" : "HORS de l'écran")}";
    }
    internal bool MemoriesShown => MemoriesPanel.Visibility == Visibility.Visible;
    internal IReadOnlyList<string> AllIds => months.SelectMany(m => m.Ids).ToList();
    internal string Describe() =>
        $"« {TitleText.Text} » {CountText.Text} · {months.Length} blocs, {months.Sum(m => m.Ids.Length)} photos, {rows.Count} lignes"
        + (MemoriesPanel.Visibility == Visibility.Visible ? $" · {Memories.Children.Count} souvenirs" : "")
        + (Chips.Visibility == Visibility.Visible ? $" · filtres [{Chips.Describe()}]" : "")
        + (Message.IsOpen ? $" · MESSAGE « {Message.Message} »" : "");
}

public sealed partial class FilterChips
{
    internal string Describe() => string.Join(" | ", Children.OfType<ContentControl>().Select(c => c.Content?.ToString()));
}

public sealed partial class CardsView
{
    internal int Count => (repeater.ItemsSource as IReadOnlyList<Card>)?.Count ?? 0;
    internal string Describe() => $"« {title.Text} » {Count} cartes : " + string.Join(", ", ((repeater.ItemsSource as IReadOnlyList<Card>) ?? []).Take(6).Select(c => c.Title))
        + (message.IsOpen ? $" · MESSAGE « {message.Message} »" : "");
    internal void OpenFirst() { if (repeater.ItemsSource is IReadOnlyList<Card> { Count: > 0 } cards) Opened?.Invoke(cards[0]); }
}

public sealed partial class Viewer
{
    internal void Next() => Move(1);
    internal string Describe() =>
        $"{index + 1}/{ids.Count} · {DateText.Text} · {PlaceText.Text} · image {(Photo.Source is null ? "absente" : "affichée")}"
        + (isVideo ? " · vidéo" : "") + $" · {Info.Children.Count} blocs d'infos · pellicule {Strip.Children.Count} vignettes";
}
