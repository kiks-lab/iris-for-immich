using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Iris;

/// Une ligne de texte trouvée dans une photo ; Box en fractions de l'image (0 à 1).
record TextZone(string Text, Rect Box);

/// Lire le texte d'une photo, comme Google Lens. D'abord ce qu'Immich a déjà lu sur le serveur (rien à calculer ici) ;
/// sinon Windows le lit sur ce PC, seulement quand on le demande (moteur intégré à Windows, rien à installer).
static class Lecture
{
    public static async Task<(List<TextZone> Zones, string Source)> ReadAsync(string id, CancellationToken ct)
    {
        var api = Immich.Current!;
        try
        {
            var boxes = await api.OcrAsync(id);
            if (boxes.Length > 0) return ([.. boxes.Select(b => new TextZone(b.Text, Bounds(b)))], Tr("lu par Immich", "read by Immich"));
        }
        catch (HttpRequestException) { } // pas d'OCR sur ce serveur : Windows prend le relais
        return (await LocalAsync(await api.ImageAsync(id, "preview", ct)), Tr("lu par Windows sur ce PC", "read by Windows on this PC"));
    }

    static Rect Bounds(OcrBox b)
    {
        double[] xs = [b.X1, b.X2, b.X3, b.X4], ys = [b.Y1, b.Y2, b.Y3, b.Y4];
        return new Rect(xs.Min(), ys.Min(), xs.Max() - xs.Min(), ys.Max() - ys.Min());
    }

    /// L'OCR de Windows (Windows.Media.Ocr), dans la langue de Windows, sur l'aperçu de la photo.
    public static async Task<List<TextZone>> LocalAsync(byte[] image)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages()
            ?? throw new IrisException(Tr("La lecture de texte de Windows n'est pas installée pour ta langue (Paramètres → Heure et langue → Langue).", "Windows text recognition isn't installed for your language (Settings → Time & language → Language & region)."));
        using var stream = new MemoryStream(image);
        var decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());
        var scale = Math.Min(1.0, OcrEngine.MaxImageDimension / (double)Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var size = new BitmapTransform { ScaledWidth = (uint)(decoder.PixelWidth * scale), ScaledHeight = (uint)(decoder.PixelHeight * scale) };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, size,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var result = await engine.RecognizeAsync(bitmap);
        double w = bitmap.PixelWidth, h = bitmap.PixelHeight;
        return [.. result.Lines.Where(l => l.Words.Count > 0).Select(l =>
        {
            var r = l.Words.Select(x => x.BoundingRect).ToList();
            double left = r.Min(x => x.X), top = r.Min(x => x.Y);
            double right = r.Max(x => x.X + x.Width), bottom = r.Max(x => x.Y + x.Height);
            return new TextZone(l.Text, new Rect(left / w, top / h, (right - left) / w, (bottom - top) / h));
        })];
    }
}

/// Dans la visionneuse : le texte de la photo encadré, un clic copie une ligne.
public sealed partial class Viewer
{
    List<TextZone> zones = [];
    (Border Box, TextZone Zone)? chosen;
    int textGen;
    static readonly SolidColorBrush Veil = new(Windows.UI.Color.FromArgb(48, 255, 255, 255));

    bool TextOpen => TextLayer.Visibility == Visibility.Visible;

    void OnTextToggled(object sender, RoutedEventArgs e)
    {
        if (TextButton.IsChecked == true) _ = OpenTextAsync();
        else CloseText();
    }

    void OnTextMenu(object sender, RoutedEventArgs e) => _ = OpenTextAsync();

    void OnTextKey(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e) =>
        Shortcut(e, () => { if (TextOpen) CloseText(); else _ = OpenTextAsync(); });

    async Task OpenTextAsync()
    {
        if (isVideo || ids.Count == 0) { TextButton.IsChecked = false; return; }
        CloseEditor();
        TextButton.IsChecked = true;
        var gen = ++textGen;
        var ct = cts?.Token ?? default;
        zones = [];
        chosen = null;
        TextLayer.Children.Clear();
        TextLayer.Visibility = TextBar.Visibility = Visibility.Visible;
        Wake();
        SearchTextButton.IsEnabled = false;
        TextInfo.Text = Tr("Lecture du texte…", "Reading text…");
        try
        {
            var (found, source) = await Lecture.ReadAsync(ids[index], ct);
            if (gen != textGen) return;
            zones = found;
            DrawZones();
            TextInfo.Text = found.Count == 0 ? Tr("Aucun texte trouvé dans cette photo.", "No text found in this photo.")
                : Tr($"{found.Count} ligne{(found.Count > 1 ? "s" : "")} de texte, {source}. Clique sur une ligne pour la copier.",
                    $"{found.Count} line{(found.Count == 1 ? "" : "s")} of text, {source}. Click a line to copy it.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (gen == textGen) TextInfo.Text = Tr("Lecture impossible. ", "Couldn't read the text. ") + Erreur.Text(ex); }
    }

    void CloseText()
    {
        textGen++;
        TextButton.IsChecked = false;
        TextLayer.Visibility = TextBar.Visibility = Visibility.Collapsed;
        PlaceBars();
        TextLayer.Children.Clear();
        zones = [];
        chosen = null;
    }

    // Les cadres suivent l'image (Stretch=Uniform, centrée dans PhotoBox) ; le zoom les agrandit avec elle.
    void DrawZones()
    {
        TextLayer.Children.Clear();
        chosen = null;
        SearchTextButton.IsEnabled = false;
        double ratio = Photo.Source is BitmapImage { PixelWidth: > 0, PixelHeight: > 0 } bmp ? (double)bmp.PixelWidth / bmp.PixelHeight
            : Photo.ActualHeight > 0 ? Photo.ActualWidth / Photo.ActualHeight : 0;
        double bw = PhotoBox.Width, bh = PhotoBox.Height;
        if (ratio <= 0 || double.IsNaN(bw) || double.IsNaN(bh)) return;
        double w = Math.Min(bw, bh * ratio), h = w / ratio, x0 = (bw - w) / 2, y0 = (bh - h) / 2;
        var accent = new SolidColorBrush((Windows.UI.Color)Application.Current.Resources["SystemAccentColor"]);
        foreach (var z in zones)
        {
            var box = new Border
            {
                Width = z.Box.Width * w + 6, Height = z.Box.Height * h + 6, CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1.5), BorderBrush = accent, Background = Veil,
            };
            Canvas.SetLeft(box, x0 + z.Box.X * w - 3);
            Canvas.SetTop(box, y0 + z.Box.Y * h - 3);
            ToolTipService.SetToolTip(box, z.Text);
            AutomationProperties.SetName(box, z.Text);
            box.Tapped += (_, e) => { e.Handled = true; ChooseZone(box, z); };
            box.DoubleTapped += (_, e) => e.Handled = true; // viser une ligne ne zoome pas
            TextLayer.Children.Add(box);
        }
    }

    void ChooseZone(Border box, TextZone z)
    {
        if (chosen is { } old) old.Box.Background = Veil;
        chosen = (box, z);
        var c = (Windows.UI.Color)Application.Current.Resources["SystemAccentColor"];
        box.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(110, c.R, c.G, c.B));
        CopyText(z.Text);
        SearchTextButton.IsEnabled = true;
        var copied = z.Text.Length <= 60 ? z.Text : z.Text[..57] + "…";
        TextInfo.Text = Tr($"Copié : « {copied} »", $"Copied: “{copied}”");
    }

    void OnCopyAllText(object sender, RoutedEventArgs e)
    {
        if (zones.Count == 0) return;
        // Ordre de lecture : de haut en bas par rangées, puis de gauche à droite.
        var lines = zones.OrderBy(z => Math.Round((z.Box.Y + z.Box.Height / 2) * 40)).ThenBy(z => z.Box.X).Select(z => z.Text);
        CopyText(string.Join(Environment.NewLine, lines));
        TextInfo.Text = Tr($"Tout le texte est copié ({zones.Count} ligne{(zones.Count > 1 ? "s" : "")}).", $"All the text is copied ({zones.Count} line{(zones.Count == 1 ? "" : "s")}).");
    }

    // La ligne choisie, cherchée dans le texte de toutes les photos (recherche « Texte dans l'image »).
    void OnSearchText(object sender, RoutedEventArgs e)
    {
        if (chosen is { } c && c.Zone.Text.Trim().Length > 0) SearchBar.Request(new SearchQuery(c.Zone.Text.Trim(), Mode: "ocr"));
    }

    static void CopyText(string text)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
    }
}
