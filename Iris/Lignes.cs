using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace Iris;

/// Les photos cochées d'une frise.
sealed class Selection
{
    public readonly HashSet<string> Ids = [];
    public event Action? Changed;
    public bool Active => Ids.Count > 0;
    string? anchor; // dernière photo cochée, point de départ de Maj+clic

    /// Toutes les photos entre deux, dans l'ordre de la frise (donné par la frise).
    public Func<string, string, IEnumerable<string>>? RangeOf;

    public void Toggle(string id)
    {
        if (!Ids.Remove(id)) Ids.Add(id);
        anchor = id;
        Changed?.Invoke();
    }

    /// Maj+clic : coche toute la plage depuis la dernière photo cochée.
    public void SelectRange(string id)
    {
        if (anchor is null || RangeOf is null) { Toggle(id); return; }
        foreach (var i in RangeOf(anchor, id)) Ids.Add(i);
        anchor = id;
        Changed?.Invoke();
    }

    public void SelectAll(IEnumerable<string> ids)
    {
        Ids.UnionWith(ids);
        Changed?.Invoke();
    }

    /// Ces photos ont été traitées : elles ne sont plus cochées (les autres le restent).
    public void Drop(IEnumerable<string> ids)
    {
        var before = Ids.Count;
        Ids.ExceptWith(ids);
        if (Ids.Count == 0) anchor = null;
        if (Ids.Count != before) Changed?.Invoke();
    }

    /// Après un chargement : on ne garde cochées que les photos encore affichées (jamais d'action sur une photo invisible).
    public void Keep(Func<string, bool> shown)
    {
        if (anchor is not null && !shown(anchor)) anchor = null;
        if (Ids.RemoveWhere(i => !shown(i)) > 0) Changed?.Invoke();
    }

    public void Clear()
    {
        anchor = null;
        if (Ids.Count == 0) return;
        Ids.Clear();
        Changed?.Invoke();
    }
}

/// Fabrique les lignes de la frise et les recycle quand elles sortent de l'écran.
sealed partial class RowFactory(Action<string, UIElement> open, Selection selection, MenuFlyout menu, double gap) : IElementFactory
{
    readonly Stack<RowView> pool = new();

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        var view = pool.Count > 0 ? pool.Pop() : new RowView(open, selection, menu, gap);
        view.Show((Row)args.Data);
        return view;
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        var view = (RowView)args.Element;
        view.Clear();
        pool.Push(view);
    }
}

/// Place les lignes à leur hauteur exacte, connue d'avance. (Le StackLayout de Windows devine la hauteur des lignes pas encore
/// affichées : après un rechargement, il se trompait d'endroit et la photothèque restait vide.)
sealed partial class RowsLayout : VirtualizingLayout
{
    double[] tops = [];
    double total;

    /// À appeler juste avant de donner les nouvelles lignes au ItemsRepeater.
    public void Set(double[] tops, double total) => (this.tops, this.total) = (tops, total);

    // Les lignes demandées à la dernière mesure : ce sont elles, et elles seules, qu'on place ensuite.
    readonly List<(UIElement Line, double Top)> shown = [];

    // Nouvelle liste : on rend toutes les lignes, sinon le ItemsRepeater ressert les anciennes (avec les photos d'avant).
    protected override void OnItemsChangedCore(VirtualizingLayoutContext context, object source, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    {
        foreach (var (line, _) in shown) context.RecycleElement(line);
        shown.Clear();
        base.OnItemsChangedCore(context, source, args);
    }

    protected override Size MeasureOverride(VirtualizingLayoutContext context, Size available)
    {
        shown.Clear();
        var width = double.IsFinite(available.Width) ? available.Width : 0;
        if (tops.Length == 0 || context.ItemCount != tops.Length) return new Size(width, total);
        var r = context.RealizationRect;
        for (int i = Frise.RowAt(tops, r.Top); i < tops.Length && tops[i] <= r.Bottom; i++)
        {
            var line = context.GetOrCreateElementAt(i);
            line.Measure(new Size(width, double.PositiveInfinity));
            shown.Add((line, tops[i]));
        }
        return new Size(width, total);
    }

    protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size final)
    {
        foreach (var (line, top) in shown) line.Arrange(new Rect(0, top, final.Width, line.DesiredSize.Height));
        return final;
    }
}

static class Clavier
{
    /// Le curseur du clavier est-il dans cette partie de la page ?
    public static bool In(UIElement part)
    {
        if (part.XamlRoot is null) return false;
        for (var e = FocusManager.GetFocusedElement(part.XamlRoot) as DependencyObject; e is not null; e = VisualTreeHelper.GetParent(e))
            if (ReferenceEquals(e, part)) return true;
        return false;
    }
}

/// Une ligne : soit le titre d'un mois, soit une rangée de photos.
sealed partial class RowView : Grid
{
    readonly Action<string, UIElement> open;
    readonly Selection selection;
    readonly MenuFlyout menu;
    readonly TextBlock title = new()
    {
        Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 8),
    };
    readonly StackPanel line;

    public RowView(Action<string, UIElement> open, Selection selection, MenuFlyout menu, double gap)
    {
        this.open = open;
        this.selection = selection;
        this.menu = menu;
        line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap };
        Children.Add(title);
        Children.Add(line);
    }

    public void Show(Row row)
    {
        Height = row.Height;
        if (row is HeaderRow header)
        {
            title.Text = header.Title;
            title.Visibility = Visibility.Visible;
            line.Visibility = Visibility.Collapsed;
            return;
        }
        title.Visibility = Visibility.Collapsed;
        line.Visibility = Visibility.Visible;
        var cells = ((PhotoRow)row).Cells;
        while (line.Children.Count < cells.Length) line.Children.Add(new PhotoTile(open, selection) { ContextFlyout = menu });
        while (line.Children.Count > cells.Length)
        {
            ((PhotoTile)line.Children[^1]).Retire();
            line.Children.RemoveAt(line.Children.Count - 1);
        }
        for (int i = 0; i < cells.Length; i++) ((PhotoTile)line.Children[i]).Show(cells[i], row.Height);
    }

    public void Clear()
    {
        foreach (var t in line.Children) ((PhotoTile)t).Clear();
    }

    public PhotoTile? Tile(string id) => line.Children.OfType<PhotoTile>().FirstOrDefault(t => t.Id == id);
}

/// Une photo de la frise : sa couleur moyenne tout de suite, la vignette en fondu dès qu'elle arrive.
/// Rond à cocher en haut à gauche (au survol, ou dès qu'une photo est cochée), comme Google Photos.
sealed partial class PhotoTile : Grid
{
    static readonly Brush Accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
    static readonly Brush Shade = new SolidColorBrush(ColorHelper.FromArgb(70, 0, 0, 0));
    readonly Border frame = new() { BorderThickness = new Thickness(3), Visibility = Visibility.Collapsed };
    readonly FontIcon tick = new() { Glyph = "\uE73E", FontSize = 12, Foreground = new SolidColorBrush(Colors.White), Visibility = Visibility.Collapsed };
    readonly Border check = new()
    {
        Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(6),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Colors.White), Visibility = Visibility.Collapsed,
    };
    readonly Selection selection;
    bool hover;
    readonly Image image = new()
    {
        Stretch = Stretch.UniformToFill,
        Opacity = 0,
        OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) },
    };
    readonly TextBlock badge = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 6, 4),
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Colors.White),
    };
    readonly Action<string, UIElement> open;
    CancellationTokenSource? cts;
    string? id;

    public string? Id => id;

    public PhotoTile(Action<string, UIElement> open, Selection selection)
    {
        this.open = open;
        this.selection = selection;
        frame.BorderBrush = Accent;
        check.Child = tick;
        Children.Add(image);
        Children.Add(badge);
        Children.Add(frame);
        Children.Add(check);
        check.Tapped += (_, e) => { e.Handled = true; Focus(FocusState.Pointer); ToggleSelected(); };
        PointerEntered += (_, _) => { hover = true; Refresh(); };
        PointerExited += (_, _) => { hover = false; Refresh(); };
        selection.Changed += Refresh;
        // Glisser la photo (ou les photos cochées) vers le bureau ou un dossier : copie des originaux.
        CanDrag = true;
        // Rien n'est téléchargé pendant le geste : les fichiers sont fournis au lâcher (plus de blocage).
        DragStarting += (_, e) =>
        {
            if (id is null) { e.Cancel = true; return; }
            e.AllowedOperations = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            Transfer.SetDragData(e.Data, selection.Ids.Contains(id) ? [.. selection.Ids] : [id]);
        };
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        AutomationProperties.SetName(this, "Photo");
        IsTabStop = true; // clavier : Tab jusqu'à la photo, Entrée pour l'ouvrir
        UseSystemFocusVisuals = true;
        Tapped += (_, _) =>
        {
            static bool Down(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down);
            if (id is null) return;
            Focus(FocusState.Pointer); // sinon le clic met le curseur du clavier tout en haut de la page, sur les souvenirs
            if (Down(VirtualKey.Shift)) selection.SelectRange(id);
            else if (Down(VirtualKey.Control) || selection.Active) ToggleSelected();
            else Invoke();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) Invoke();
            else if (e.Key == VirtualKey.Space) { e.Handled = true; ToggleSelected(); }
        };
    }

    public void Invoke()
    {
        if (id is not null) open(id, this);
    }

    void ToggleSelected()
    {
        if (id is not null) selection.Toggle(id);
    }

    void Refresh()
    {
        var selected = id is not null && selection.Ids.Contains(id);
        frame.Visibility = tick.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        check.Visibility = hover || selection.Active ? Visibility.Visible : Visibility.Collapsed;
        check.Background = selected ? Accent : Shade;
    }

    // Lecteur d'écran (Narrateur) : la photo se présente comme un bouton qu'on peut activer.
    protected override AutomationPeer OnCreateAutomationPeer() => new TilePeer(this);

    sealed partial class TilePeer(PhotoTile owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override object GetPatternCore(PatternInterface pattern) =>
            pattern == PatternInterface.Invoke ? this : base.GetPatternCore(pattern);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        public void Invoke() => owner.Invoke();
    }

    public async void Show(Cell cell, double height)
    {
        Width = cell.Width;
        Height = height;
        if (id == cell.Id) return;
        Clear();
        id = cell.Id;
        var plain = cell.Badge?.Contains(' ') == true; // taille de fichier (« 1,4 Go », « ▶ 2,1 Go ») : affichée telle quelle
        badge.Text = cell.Badge is null ? "" : plain ? cell.Badge! : "▶ " + cell.Badge;
        AutomationProperties.SetName(this, cell.Badge is null ? "Photo" : plain ? Tr("Fichier de ", "File, ") + cell.Badge!.TrimStart('▶', ' ') : Tr("Vidéo de ", "Video, ") + cell.Badge);
        Refresh();
        Background = new SolidColorBrush(ColorHelper.FromArgb(255, (byte)(cell.Color >> 16), (byte)(cell.Color >> 8), (byte)cell.Color));
        var ct = (cts = new CancellationTokenSource()).Token;
        for (var wait = 3; ; wait = Math.Min(60, wait * 2)) // photo tout juste arrivée : redemandée au bout de 3 s, puis de moins en moins souvent
        {
            try
            {
                var bitmap = await Thumbs.ToBitmapAsync(await Thumbs.GetAsync(cell.Id, ct));
                if (ct.IsCancellationRequested) return;
                if (missing is not null) missing.Visibility = Visibility.Collapsed;
                image.Source = bitmap;
                image.Opacity = 1;
                return;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound && !ct.IsCancellationRequested) { }
            catch (Exception) { return; } // sortie de l'écran, hors ligne, ou vignette illisible : la couleur moyenne reste affichée
            // Immich n'a pas d'aperçu (il le prépare encore, ou ne sait pas le faire, comme pour certains .hif) : on le dit, au lieu d'un carré gris.
            var soon = await Thumbs.JustArrivedAsync(cell.Id);
            if (ct.IsCancellationRequested) return;
            ShowMissing(soon ? Tr("Aperçu en cours…", "Preparing preview…") : Tr("Pas d'aperçu", "No preview"));
            if (!soon) return;
            try { await Task.Delay(TimeSpan.FromSeconds(wait), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    StackPanel? missing;

    void ShowMissing(string text)
    {
        if (missing is null)
        {
            missing = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 };
            missing.Children.Add(new FontIcon { Glyph = "\uEB9F", FontSize = 22, Foreground = badge.Foreground });
            missing.Children.Add(new TextBlock { FontSize = 12, Foreground = badge.Foreground, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            Children.Insert(1, missing);
        }
        ((TextBlock)missing.Children[1]).Text = text;
        missing.Visibility = Visibility.Visible;
    }

    /// La vignette ne resservira pas : sans ça, la sélection la garderait en mémoire pour toujours.
    public void Retire()
    {
        Clear();
        selection.Changed -= Refresh;
    }

    public void Clear()
    {
        cts?.Cancel();
        cts = null;
        id = null;
        image.Source = null;
        image.Opacity = 0;
        if (missing is not null) missing.Visibility = Visibility.Collapsed;
    }
}

/// Vignettes : en mémoire, puis sur le disque (%LOCALAPPDATA%\Iris\vignettes), puis depuis le serveur.
/// Utilisé seulement depuis le fil de l'interface.
static class Thumbs
{
    const int MemoryMax = 4000;               // ~60 Mo de petites images webp
    const long DiskMax = 2L * 1024 * 1024 * 1024; // 2 Go
    public static readonly string Dir = Path.Combine(Immich.DataDir, "vignettes-2");
    static readonly Dictionary<string, byte[]> cache = [];

    /// Photos du dossier verrouillé : leurs vignettes restent en mémoire seulement, jamais sur le disque.
    public static readonly HashSet<string> Private = [];
    static readonly Queue<string> order = new();

    /// face = true : la vignette d'une personne (visage) au lieu d'une photo.
    public static async Task<byte[]> GetAsync(string id, CancellationToken ct, bool face = false)
    {
        var key = face ? "p:" + id : id;
        if (cache.TryGetValue(key, out var bytes)) return bytes;
        if (!Guid.TryParse(id, out _)) throw new ArgumentException(Tr("identifiant invalide", "invalid ID")); // l'id devient un nom de fichier
        var file = face ? Path.Combine(Dir, "visages", id + ".jpg") : Path.Combine(Dir, id[..2], id + ".webp");
        var secret = !face && Private.Contains(id);
        // La même vignette est parfois demandée de deux endroits à la fois (la photo en grand et sa case dans la bande du bas) :
        // le fichier que l'autre est en train d'écrire ne doit pas faire perdre l'image.
        if (!secret && File.Exists(file))
            try { bytes = await File.ReadAllBytesAsync(file, ct); } catch (IOException) { }
        if (bytes is null)
        {
            bytes = await Immich.Current!.ThumbnailAsync(id, face, ct);
            if (!secret) // dossier verrouillé : rien sur le disque
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                try { await File.WriteAllBytesAsync(file, bytes, CancellationToken.None); } catch (IOException) { }
            }
        }
        if (cache.TryAdd(key, bytes))
        {
            order.Enqueue(key);
            if (order.Count > MemoryMax) cache.Remove(order.Dequeue());
        }
        return bytes;
    }

    // Quand les photos sans aperçu sont arrivées sur le serveur : demandé une seule fois par photo.
    static readonly Dictionary<string, DateTime> arrivals = [];

    /// Photo sans aperçu : est-elle arrivée depuis moins d'une heure ? Immich est alors sans doute en train de le préparer.
    public static async Task<bool> JustArrivedAsync(string id)
    {
        if (Private.Contains(id)) return false; // redemander empêcherait le dossier verrouillé de se refermer tout seul
        if (!arrivals.TryGetValue(id, out var at))
        {
            try { at = arrivals[id] = DateTimeOffset.TryParse((await Immich.Current!.AssetAsync(id)).CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.UtcDateTime : default; }
            catch (Exception) { return false; }
        }
        return DateTime.UtcNow - at < TimeSpan.FromHours(1);
    }

    /// Oublie tout ce qui est en mémoire (déconnexion).
    public static void Reset()
    {
        arrivals.Clear();
        cache.Clear();
        order.Clear();
        Private.Clear();
    }

    public static async Task<BitmapImage> ToBitmapAsync(byte[] bytes)
    {
        using var memory = new MemoryStream(bytes);
        return await ToBitmapAsync(memory);
    }

    public static async Task<BitmapImage> ToBitmapAsync(Stream from)
    {
        using var stream = from.AsRandomAccessStream();
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    /// Photo retouchée : on oublie son ancienne vignette (en mémoire et sur le disque).
    public static void Forget(string id)
    {
        cache.Remove(id);
        if (!Guid.TryParse(id, out _)) return;
        try { File.Delete(Path.Combine(Dir, id[..2], id + ".webp")); }
        catch (Exception) { } // fichier déjà absent ou occupé : il sera remplacé plus tard
    }

    /// Au démarrage : si le cache dépasse 2 Go, on efface les vignettes les plus anciennes.
    public static void Prune()
    {
        // Jusqu'à la 1.9.1, le cache gardait les photos sans leurs retouches : on repart à neuf, une seule fois.
        try { Directory.Delete(Path.Combine(Immich.DataDir, "vignettes"), true); } catch (Exception) { } // déjà fait
        if (!Directory.Exists(Dir)) return;
        var files = new DirectoryInfo(Dir).GetFiles("*", SearchOption.AllDirectories).OrderBy(f => f.LastWriteTimeUtc).ToList();
        long size = files.Sum(f => f.Length);
        foreach (var f in files)
        {
            if (size <= DiskMax * 3 / 4) break;
            size -= f.Length;
            f.Delete();
        }
    }
}
