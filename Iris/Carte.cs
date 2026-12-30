using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace Iris;

/// La carte des photos : fond de carte OpenStreetMap (sans clé ; tuiles gardées 30 jours sur le PC comme le demande
/// la politique d'OpenStreetMap, assombries en mode sombre), une bulle par groupe de photos proches,
/// avec une vignette et le nombre de photos. Glisser pour se déplacer, molette ou double-clic pour zoomer.
/// Clic sur une bulle : ses photos (300 au plus), sa ville si elle en a beaucoup, sinon on zoome dessus.
public sealed partial class MapView : Grid
{
    const int TileSize = 256;

    /// Demande d'afficher une photo sur la carte (lien « Voir sur la carte » de la photo en grand).
    public static event Action<MapMarker>? ShowRequested;
    public static void RequestShow(MapMarker photo) => ShowRequested?.Invoke(photo);

    /// Les photos d'une bulle (titre, identifiants), ou une ville entière.
    public event Action<string, IReadOnlyList<string>>? SpotOpened;
    public event Action<string>? CityOpened;

    sealed class Group
    {
        public readonly List<MapMarker> Items = [];
        public double SumX, SumY;
        public (double X, double Y)? Shown; // la place exacte de la photo marquée, si elle est dans cette bulle
        public double X => Shown?.X ?? SumX / Items.Count;
        public double Y => Shown?.Y ?? SumY / Items.Count;
    }

    readonly Grid surface = new();
    readonly Brush night = new SolidColorBrush(Colors.Black), day = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 226, 226, 222)); // sous les tuiles
    readonly Canvas tiles = new(), bubbles = new();
    readonly TextBlock count = new() { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4), Opacity = 0.7 };
    readonly ProgressRing ring = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly InfoBar message = new() { Severity = InfoBarSeverity.Error, IsClosable = true, Margin = new Thickness(28, 8, 28, 0), VerticalAlignment = VerticalAlignment.Top };
    readonly RectangleGeometry clip = new();
    readonly Dictionary<(int Z, int X, int Y), Image> tileViews = [];
    readonly Dictionary<Group, FrameworkElement> bubbleViews = [];
    MapMarker[] markers = [];
    List<Group> groups = [];
    int zoom = 5;
    double cx, cy; // centre de la vue, en pixels du monde au zoom actuel
    bool loaded, fitPending;
    (double Lat, double Lon)? pendingCenter;
    MapMarker? shown; // la photo marquée « Cette photo »
    Point? press;
    bool dragging;
    double startX, startY;

    public MapView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(28, 20, 28, 12) };
        header.Children.Add(new TextBlock { Text = Tr("Carte", "Map"), Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] });
        header.Children.Add(count);
        header.Children.Add(Small("", Tr("Zoomer", "Zoom in"), () => ZoomBy(1, Center())));
        header.Children.Add(Small("", Tr("Dézoomer", "Zoom out"), () => ZoomBy(-1, Center())));
        header.Children.Add(Small("", Tr("Toutes les photos", "All photos"), () => { if (loaded) FitAll(); }));
        Children.Add(header);

        surface.Clip = clip;
        surface.Children.Add(tiles);
        surface.Children.Add(bubbles);
        var credit = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(160, 0, 0, 0)), Padding = new Thickness(6, 2, 6, 2),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new HyperlinkButton
            {
                Content = Tr("© les contributeurs d'OpenStreetMap", "© OpenStreetMap contributors"), FontSize = 10, Padding = new Thickness(0), MinHeight = 0,
                Foreground = new SolidColorBrush(Colors.White), NavigateUri = new Uri("https://www.openstreetmap.org/copyright"),
            },
        };
        surface.Children.Add(credit);
        SetRow(surface, 1);
        SetRow(ring, 1);
        SetRow(message, 1);
        Children.Add(surface);
        Children.Add(ring);
        Children.Add(message);
        var retry = new Button { Content = Tr("Réessayer", "Try again") };
        retry.Click += (_, _) => _ = LoadAsync();
        message.ActionButton = retry;
        CardsView.OnF5(this, () => _ = LoadAsync());

        surface.SizeChanged += (_, _) =>
        {
            clip.Rect = new Rect(0, 0, surface.ActualWidth, surface.ActualHeight);
            if ((fitPending || pendingCenter is not null) && surface.ActualWidth > 0) ApplyPending();
            else Render();
        };
        surface.PointerPressed += OnPressed;
        surface.PointerMoved += OnMoved;
        surface.PointerReleased += OnReleased;
        surface.PointerCanceled += (_, _) => { press = null; dragging = false; };
        surface.PointerCaptureLost += (_, _) => { press = null; dragging = false; };
        surface.PointerWheelChanged += (_, e) =>
        {
            var pt = e.GetCurrentPoint(surface);
            ZoomBy(pt.Properties.MouseWheelDelta > 0 ? 1 : -1, pt.Position);
            e.Handled = true;
        };
        surface.DoubleTapped += (_, e) => ZoomBy(1, e.GetPosition(surface));
    }

    static Button Small(string glyph, string tip, Action click)
    {
        var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, VerticalAlignment = VerticalAlignment.Bottom, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        ToolTipService.SetToolTip(b, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    Point Center() => new(surface.ActualWidth / 2, surface.ActualHeight / 2);

    /// Charge les positions des photos. La carte déjà affichée reste où elle est, avec les nouvelles photos (« Toutes les photos » recentre).
    public async Task LoadAsync()
    {
        ring.IsActive = !loaded;
        message.IsOpen = false;
        try
        {
            await Immich.Current!.ConnectAsync();
            var found = await Immich.Current.MapMarkersAsync();
            if (loaded && found.SequenceEqual(markers)) return;
            var first = !loaded;
            markers = found;
            loaded = true;
            count.Text = markers.Length == 1 ? Tr("1 photo géolocalisée", "1 geotagged photo") : Tr($"{markers.Length.ToString("N0", Culture)} photos géolocalisées", $"{markers.Length.ToString("N0", Culture)} geotagged photos");
            if (!first && pendingCenter is null && !fitPending) { Regroup(); Render(); return; }
            if (pendingCenter is null) fitPending = true;
            ApplyPending();
        }
        catch (Exception ex)
        {
            if (await MainWindow.Instance.LeaveIfExpiredAsync(ex)) return;
            message.Message = ex is IrisException ? ex.Message : Tr("Impossible de charger la carte. ", "Couldn't load the map. ") + Erreur.Text(ex);
            message.IsOpen = true;
        }
        finally { ring.IsActive = false; }
    }

    /// Centre la carte sur une photo (photo en grand → « Voir sur la carte ») et la marque, sauf si mark est faux.
    public void CenterOn(MapMarker photo, bool mark)
    {
        shown = mark ? photo : null;
        pendingCenter = (photo.Lat, photo.Lon);
        fitPending = false;
        ApplyPending();
    }

    /// Retire la marque « Cette photo ».
    public void Unmark()
    {
        if (shown is null) return;
        shown = null;
        Regroup();
        Render();
    }

    void ApplyPending()
    {
        if (surface.ActualWidth <= 0 || !loaded) { fitPending |= pendingCenter is null; return; }
        if (pendingCenter is { } p)
        {
            zoom = 15;
            (cx, cy) = Project(p.Lat, p.Lon, zoom);
            pendingCenter = null;
            fitPending = false;
            Regroup();
            Render();
        }
        else if (fitPending) FitAll();
    }

    /// Toutes les photos à l'écran.
    void FitAll()
    {
        fitPending = false;
        if (markers.Length == 0) { zoom = 5; (cx, cy) = Project(46.6, 2.4, zoom); Regroup(); Render(); return; } // la France
        double minLat = markers.Min(m => m.Lat), maxLat = markers.Max(m => m.Lat);
        double minLon = markers.Min(m => m.Lon), maxLon = markers.Max(m => m.Lon);
        double w = Math.Max(100, surface.ActualWidth - 80), h = Math.Max(100, surface.ActualHeight - 80);
        zoom = 2;
        for (int z = 16; z >= 2; z--)
        {
            var (x0, y0) = Project(maxLat, minLon, z);
            var (x1, y1) = Project(minLat, maxLon, z);
            if (x1 - x0 <= w && y1 - y0 <= h) { zoom = z; break; }
        }
        var (ax, ay) = Project(maxLat, minLon, zoom);
        var (bx, by) = Project(minLat, maxLon, zoom);
        cx = (ax + bx) / 2;
        cy = (ay + by) / 2;
        Regroup();
        Render();
    }

    static (double X, double Y) Project(double lat, double lon, int z)
    {
        var size = TileSize * Math.Pow(2, z);
        var s = Math.Sin(Math.Clamp(lat, -85.05, 85.05) * Math.PI / 180);
        return ((lon + 180) / 360 * size, (0.5 - Math.Log((1 + s) / (1 - s)) / (4 * Math.PI)) * size);
    }

    // Les photos proches (même case de 72 px au zoom actuel) forment une bulle.
    void Regroup()
    {
        const double cell = 72;
        var grid = new Dictionary<(long, long), Group>();
        // Une photo archivée n'est pas parmi celles que donne Immich : on l'ajoute si c'est elle qu'on montre.
        foreach (var m in shown is { } s && !markers.Any(k => k.Id == s.Id) ? markers.Append(s) : markers)
        {
            var (x, y) = Project(m.Lat, m.Lon, zoom);
            var key = ((long)(x / cell), (long)(y / cell));
            if (!grid.TryGetValue(key, out var g)) grid[key] = g = new Group();
            g.Items.Add(m);
            g.SumX += x;
            g.SumY += y;
            if (m.Id == shown?.Id) g.Shown = (x, y);
        }
        groups = [.. grid.Values];
        foreach (var v in bubbleViews.Values) bubbles.Children.Remove(v);
        bubbleViews.Clear();
    }

    void Render()
    {
        double w = surface.ActualWidth, h = surface.ActualHeight;
        if (w <= 0 || h <= 0 || !loaded) return;
        var n = 1 << zoom;
        var world = (double)TileSize * n;
        cy = world > h ? Math.Clamp(cy, h / 2, world - h / 2) : world / 2;
        double left = cx - w / 2, top = cy - h / 2;

        // Fond de carte : les tuiles visibles (la carte se répète vers l'est et l'ouest).
        var dark = ActualTheme != ElementTheme.Light;
        if (surface.Background != (dark ? night : day)) surface.Background = dark ? night : day;
        var keep = new HashSet<(int Z, int X, int Y)>();
        int tx0 = (int)Math.Floor(left / TileSize), tx1 = (int)Math.Floor((left + w) / TileSize);
        int ty0 = Math.Max(0, (int)Math.Floor(top / TileSize)), ty1 = Math.Min(n - 1, (int)Math.Floor((top + h) / TileSize));
        for (int ty = ty0; ty <= ty1; ty++)
            for (int tx = tx0; tx <= tx1; tx++)
            {
                var key = (zoom, tx, ty);
                keep.Add(key);
                if (!tileViews.TryGetValue(key, out var img))
                {
                    var wx = ((tx % n) + n) % n;
                    img = new Image();
                    tileViews[key] = img;
                    tiles.Children.Add(img);
                    _ = TileAsync(img, key, wx, dark);
                }
                Place(img, 1, tx * TileSize - left, ty * TileSize - top, TileSize);
            }
        // Les tuiles du zoom d'avant restent dessous, étirées, jusqu'à ce que toutes les nouvelles soient là : pas de carte noire.
        var ready = keep.All(k => tileViews[k].Source is not null);
        foreach (var (k, img) in tileViews.Where(t => !keep.Contains(t.Key)).ToList())
        {
            double size = TileSize * Math.Pow(2, zoom - k.Z), x = k.X * size - left, y = k.Y * size - top;
            if (!ready && k.Z != zoom && Math.Abs(k.Z - zoom) <= 5 && img.Source is not null && x < w && y < h && x + size > 0 && y + size > 0)
            {
                Place(img, 0, x, y, size);
                continue;
            }
            tiles.Children.Remove(img);
            tileViews.Remove(k);
        }

        // Bulles visibles seulement (les autres sont retirées pour rester léger).
        foreach (var g in groups)
        {
            double sx = g.X - left, sy = g.Y - top;
            var visible = sx > -40 && sx < w + 40 && sy > -40 && sy < h + 40;
            if (!visible)
            {
                if (bubbleViews.Remove(g, out var old)) bubbles.Children.Remove(old);
                continue;
            }
            if (!bubbleViews.TryGetValue(g, out var view))
            {
                view = Bubble(g);
                bubbleViews[g] = view;
                bubbles.Children.Add(view);
            }
            Canvas.SetLeft(view, sx - view.Width / 2);
            Canvas.SetTop(view, sy - 32);
        }
    }

    static void Place(Image tile, int layer, double x, double y, double size)
    {
        tile.Width = tile.Height = size;
        Canvas.SetLeft(tile, x);
        Canvas.SetTop(tile, y);
        Canvas.SetZIndex(tile, layer);
    }

    // ---- Tuiles OpenStreetMap ----
    // Politique d'OpenStreetMap : une application qui se nomme (User-Agent), un cache local (7 jours au moins),
    // pas de téléchargement en masse, et l'attribution visible sur la carte.
    static readonly HttpClient tileHttp = MakeTileClient();
    static readonly SemaphoreSlim tileSlots = new(4);
    public static readonly string TileDir = Path.Combine(Immich.DataDir, "carte");

    static HttpClient MakeTileClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        string version;
        try
        {
            var v = Windows.ApplicationModel.Package.Current.Id.Version; // hors paquet : lève une erreur
            version = $"{v.Major}.{v.Minor}.{v.Build}";
        }
        catch (Exception) { version = typeof(MapView).Assembly.GetName().Version?.ToString(3) ?? "0"; }
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"Iris/{version} (client non officiel pour Immich; +https://github.com/kiks-lab/iris-for-immich)");
        return h;
    }

    async Task TileAsync(Image target, (int Z, int X, int Y) key, int x, bool dark) // x : la tuile du monde (key.X continue au-delà du bord)
    {
        bool Wanted() => tileViews.TryGetValue(key, out var current) && current == target; // faux : la tuile a quitté l'écran
        try
        {
            var bytes = await TileBytesAsync(key.Z, x, key.Y, dark, Wanted);
            if (bytes is null || !Wanted()) return;
            target.Source = await Thumbs.ToBitmapAsync(bytes);
            if (tileViews.Keys.Any(k => k.Z != zoom)) Render(); // la dernière arrivée retire celles du zoom d'avant
        }
        catch (Exception) { } // hors ligne ou tuile refusée : la case garde la tuile du zoom d'avant, ou reste noire
    }

    static async Task<byte[]?> TileBytesAsync(int z, int x, int y, bool dark, Func<bool> wanted)
    {
        var plain = Path.Combine(TileDir, z.ToString(), x.ToString(), y + ".png");
        var file = dark ? Path.Combine(TileDir, z.ToString(), x.ToString(), y + "-sombre.png") : plain;
        if (File.Exists(file) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-30)) return await File.ReadAllBytesAsync(file);
        byte[] png;
        if (File.Exists(plain) && File.GetLastWriteTimeUtc(plain) > DateTime.UtcNow.AddDays(-30)) png = await File.ReadAllBytesAsync(plain);
        else
        {
            await tileSlots.WaitAsync();
            try
            {
                if (!wanted()) return null; // plusieurs zooms de suite : celles d'avant ne font plus attendre les bonnes
                png = await tileHttp.GetByteArrayAsync($"https://tile.openstreetmap.org/{z}/{x}/{y}.png");
            }
            finally { tileSlots.Release(); }
            if (Immich.Current is null) return null; // déconnexion entre-temps : rien ne revient sur le PC
            Directory.CreateDirectory(Path.GetDirectoryName(plain)!);
            await File.WriteAllBytesAsync(plain, png);
        }
        if (!dark) return png;
        var darkPng = await Darken(png);
        await File.WriteAllBytesAsync(file, darkPng);
        return darkPng;
    }

    // Mode sombre : couleurs inversées puis teinte tournée de 180° (l'eau reste bleue, les parcs verts), un peu assombries.
    static async Task<byte[]> Darken(byte[] png)
    {
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(new MemoryStream(png).AsRandomAccessStream());
        var data = await decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Straight,
            new Windows.Graphics.Imaging.BitmapTransform(), Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
            Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        var px = data.DetachPixelData();
        static byte C(double v) => (byte)Math.Clamp(v * 0.85, 0, 255);
        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            double b = 255 - px[i], g = 255 - px[i + 1], r = 255 - px[i + 2];
            px[i + 2] = C(-0.574 * r + 1.43 * g + 0.144 * b);
            px[i + 1] = C(0.426 * r + 0.43 * g + 0.144 * b);
            px[i] = C(0.426 * r + 1.43 * g - 0.856 * b);
        }
        using var output = new MemoryStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, output.AsRandomAccessStream());
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Straight,
            decoder.PixelWidth, decoder.PixelHeight, 96, 96, px);
        await encoder.FlushAsync();
        return output.ToArray();
    }

    // La bulle de la photo marquée montre cette photo, avec un cadre de couleur et « Cette photo » dessous, devant les autres.
    FrameworkElement Bubble(Group g)
    {
        var mark = g.Shown is not null;
        var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var image = new Image { Stretch = Stretch.UniformToFill };
        var box = new Border
        {
            Width = mark ? 64 : 56, Height = mark ? 64 : 56, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(mark ? 4 : 2),
            BorderBrush = mark ? accent : new SolidColorBrush(Colors.White), Child = image,
            Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var bubble = new Grid { Width = 64, Height = 64, Background = new SolidColorBrush(Colors.Transparent) };
        bubble.Children.Add(box);
        if (g.Items.Count > 1)
            bubble.Children.Add(new Border
            {
                Background = accent, CornerRadius = new CornerRadius(9),
                Padding = new Thickness(6, 1, 6, 1), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = g.Items.Count.ToString("N0", Culture), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White) },
            });
        var root = new StackPanel { Width = mark ? 120 : 64, Spacing = 2 };
        root.Children.Add(bubble);
        if (mark)
        {
            root.Children.Add(new Border
            {
                Background = accent, CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock { Text = Tr("Cette photo", "This photo"), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"] },
            });
            Canvas.SetZIndex(root, 1);
        }
        var place = Place(g);
        ToolTipService.SetToolTip(root, (place ?? "Photos") + " · " + (g.Items.Count == 1 ? "1 photo" : $"{g.Items.Count} photos"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, (mark ? Tr("Cette photo, ", "This photo, ") : "") + (place ?? "Photos"));
        root.Tapped += (_, e) => { e.Handled = true; Open(g); };
        _ = Thumb(image, mark ? shown!.Id : g.Items[0].Id);
        return root;
    }

    static async Task Thumb(Image target, string id)
    {
        try { target.Source = await Thumbs.ToBitmapAsync(await Thumbs.GetAsync(id, default)); }
        catch (Exception) { } // pas de vignette : la case grise reste
    }

    // Une seule ville dans la bulle : son nom ; sinon le pays commun ; sinon rien.
    static string? Place(Group g)
    {
        var cities = g.Items.Select(m => m.City).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
        if (cities.Count == 1) return cities[0];
        var countries = g.Items.Select(m => m.Country).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
        return countries.Count == 1 ? Pays.Name(countries[0]) : null;
    }

    void Open(Group g)
    {
        var cities = g.Items.Select(m => m.City).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
        if (g.Items.Count <= 300) { SpotOpened?.Invoke(Place(g) ?? Tr("Photos à cet endroit", "Photos at this place"), [.. g.Items.Select(m => m.Id)]); return; }
        if (cities.Count == 1) { CityOpened?.Invoke(cities[0]!); return; }   // toute la ville, par la recherche
        if (zoom < 16)
        {
            var z = Math.Min(16, zoom + 2);
            var f = Math.Pow(2, z - zoom);
            cx = g.X * f;
            cy = g.Y * f;
            zoom = z;
            Regroup();
            Render();
            return;
        }
        SpotOpened?.Invoke(Place(g) ?? Tr("Photos à cet endroit", "Photos at this place"), [.. g.Items.Take(300).Select(m => m.Id)]);
    }

    void ZoomBy(int delta, Point at)
    {
        if (!loaded) return;
        var z = Math.Clamp(zoom + delta, 2, 18);
        if (z == zoom) return;
        double w = surface.ActualWidth, h = surface.ActualHeight;
        // Le point sous la souris reste au même endroit.
        double wx = cx - w / 2 + at.X, wy = cy - h / 2 + at.Y;
        var f = Math.Pow(2, z - zoom);
        cx = wx * f - at.X + w / 2;
        cy = wy * f - at.Y + h / 2;
        zoom = z;
        Regroup();
        Render();
    }

    void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(surface);
        if (!p.Properties.IsLeftButtonPressed) return;
        press = p.Position;
        startX = cx;
        startY = cy;
        dragging = false;
    }

    void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (press is not { } p0) return;
        var p = e.GetCurrentPoint(surface);
        if (!p.Properties.IsLeftButtonPressed) { press = null; return; }
        var q = p.Position;
        if (!dragging && Math.Abs(q.X - p0.X) + Math.Abs(q.Y - p0.Y) < 6) return;
        if (!dragging) { dragging = true; surface.CapturePointer(e.Pointer); }
        cx = startX - (q.X - p0.X);
        cy = startY - (q.Y - p0.Y);
        Render();
    }

    void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        press = null;
        if (!dragging) return;
        dragging = false;
        surface.ReleasePointerCapture(e.Pointer);
    }
}
