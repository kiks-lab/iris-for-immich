using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Iris;

/// Éditeur de retouche, comme Photos de Windows : cadre à poignées (ou cadre tracé à la souris, au choix dans
/// Paramètres), formats, pivoter, retourner, réinitialiser, puis Enregistrer.
/// Ce qu'Immich 3.x attend (lu dans son code) : le recadrage d'abord, en pixels de l'original (orientation EXIF
/// comprise), puis les miroirs, puis une seule rotation horaire (0, 90, 180 ou 270). L'original reste intact.
/// Ici, le cadre est tenu en fractions (0 à 1) de l'image telle qu'elle s'affiche, et ramené sur l'original à l'enregistrement.
public sealed partial class Viewer
{
    Asset? current;               // la photo affichée
    int angle;                    // rotation horaire : 0, 90, 180, 270
    bool flipH, flipV;            // miroirs, appliqués à l'original avant la rotation
    Rect crop = new(0, 0, 1, 1);  // le cadre, en fractions de l'image affichée
    double ratio;                 // format imposé (largeur / hauteur à l'écran) ; 0 = libre
    int origW, origH;             // taille de l'original, orientation comprise
    bool hadEdits, editing, drawMode;
    Rect shown;                   // l'image à l'écran, dans le calque du cadre
    int drag = -1;                // poignée tenue : 0 à 7 (coins et côtés), 8 = déplacer, 9 = tracer
    Point dragStart;
    Rect cropStart;
    bool ratioSilent;
    Rectangle[] shade = [], lines = [];
    Border[] handles = [];
    Border? frame;

    // Formats proposés ; les paires portrait/paysage s'échangent quand on pivote.
    static readonly (string Label, double Value)[] Ratios =
        [(Tr("Libre", "Free"), 0), ("Original", -1), (Tr("Carré", "Square"), 1), ("4:3", 4 / 3.0), ("3:4", 3 / 4.0), ("3:2", 1.5), ("2:3", 2 / 3.0), ("16:9", 16 / 9.0), ("9:16", 9 / 16.0)];

    void OnEditToggled(object sender, RoutedEventArgs e)
    {
        if (EditButton.IsChecked == true) _ = OpenEditorAsync();
        else CloseEditor();
    }

    void OnEditMenu(object sender, RoutedEventArgs e)
    {
        EditButton.IsChecked = true;
        _ = OpenEditorAsync();
    }

    bool EditorOpen => Editor.Visibility == Visibility.Visible;

    async Task OpenEditorAsync()
    {
        if (current is not { } a || isVideo || editing) { EditButton.IsChecked = false; return; }
        CloseText();
        var ext = System.IO.Path.GetExtension(a.OriginalFileName).ToLowerInvariant();
        if (ext is ".gif" or ".svg") { EditButton.IsChecked = false; PlaceText.Text = Tr("Immich ne sait pas retoucher les GIF et les SVG.", "Immich can't edit GIF and SVG files."); return; }
        StopSlideshow();
        Zoomer.ChangeView(0, 0, 1, true);
        drawMode = Prefs.Current.CropMode == "tracer";
        BuildOverlay();
        if (RatioBox.Items.Count == 0) foreach (var r in Ratios) RatioBox.Items.Add(r.Label);
        ratioSilent = true;
        RatioBox.SelectedIndex = 0;
        ratioSilent = false;
        ratio = 0;
        angle = 0;
        flipH = flipV = false;
        crop = new Rect(0, 0, 1, 1);
        origW = origH = 0; // tant que tout n'est pas chargé, aucun bouton n'agit
        hadEdits = false;
        EditSave.IsEnabled = false;
        EditImage.Source = null;
        EditInfo.Text = drawMode ? Tr("Trace le cadre sur la photo avec la souris.", "Draw the crop frame on the photo with the mouse.") : Tr("Tire les poignées blanches pour recadrer ; glisse le cadre pour le déplacer.", "Drag the white handles to crop; drag the frame to move it.");
        Editor.Visibility = Visibility.Visible;
        Wake();
        EditRing.IsActive = true;
        DrawCrop();
        try
        {
            var api = Immich.Current!;
            // L'image sans retouche (on y remet les retouches déjà faites, pour les ajuster).
            var bitmap = await Thumbs.ToBitmapAsync(await api.ImageAsync(a.Id, "preview", default, original: true));
            if (current?.Id != a.Id || !EditorOpen) return;
            // Taille de l'original : celle de l'EXIF, tournée si l'aperçu est dans l'autre sens (orientation de l'appareil).
            double ew = a.ExifInfo?.ExifImageWidth ?? 0, eh = a.ExifInfo?.ExifImageHeight ?? 0;
            if (ew <= 0 || eh <= 0) { CloseEditor(); PlaceText.Text = Tr("Taille d'origine inconnue : Immich ne peut pas retoucher cette photo.", "Original size unknown: Immich can't edit this photo."); return; }
            if (bitmap.PixelWidth != bitmap.PixelHeight && ew != eh && (ew > eh) != (bitmap.PixelWidth > bitmap.PixelHeight)) (ew, eh) = (eh, ew);
            var steps = await api.EditsAsync(a.Id);
            if (current?.Id != a.Id || !EditorOpen) return;
            origW = (int)ew;
            origH = (int)eh;
            EditImage.Source = bitmap;
            EditSave.IsEnabled = true;
            hadEdits = steps.Count > 0;
            Rect? first = null;
            foreach (var s in steps)
            {
                var p = s.Parameters;
                switch (s.Action)
                {
                    case "crop":
                        first = new Rect(p.GetProperty("x").GetDouble() / origW, p.GetProperty("y").GetDouble() / origH,
                            p.GetProperty("width").GetDouble() / origW, p.GetProperty("height").GetDouble() / origH);
                        break;
                    case "rotate":
                        angle = (angle + p.GetProperty("angle").GetInt32()) % 360;
                        break;
                    case "mirror":
                        ScreenFlip(p.GetProperty("axis").GetString() == "horizontal", moveCrop: false);
                        break;
                }
            }
            if (first is { } f) crop = Clamp(Map(f, Forward));
            LayoutEditor();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            if (current?.Id != a.Id) return;
            CloseEditor();
            PlaceText.Text = Tr("Immich n'a pas d'aperçu de cette photo : il ne peut pas la retoucher.", "Immich has no preview of this photo: it can't edit it.");
        }
        catch (Exception ex) { CloseEditor(); await Dialogs.ErrorAsync(ex); }
        finally { EditRing.IsActive = false; }
    }

    void CloseEditor()
    {
        Editor.Visibility = Visibility.Collapsed;
        PlaceBars();
        EditImage.Source = null;
        drag = -1;
        EditButton.IsChecked = false;
    }

    void OnEditCancel(object sender, RoutedEventArgs e) => CloseEditor();

    void OnEditAreaSizeChanged(object sender, SizeChangedEventArgs e) => LayoutEditor();

    // Place l'image (tournée, retournée) au mieux dans la zone, puis le cadre.
    void LayoutEditor()
    {
        double cw = EditArea.ActualWidth, ch = EditArea.ActualHeight;
        if (cw <= 0 || ch <= 0 || origW <= 0 || origH <= 0) return;
        var turned = angle is 90 or 270;
        var aspect = turned ? (double)origH / origW : (double)origW / origH; // largeur / hauteur à l'écran
        double dw = cw, dh = cw / aspect;
        if (dh > ch) { dh = ch; dw = ch * aspect; }
        double iw = turned ? dh : dw, ih = turned ? dw : dh; // taille avant rotation (elle se fait autour du centre)
        EditImage.Width = iw;
        EditImage.Height = ih;
        Canvas.SetLeft(EditImage, (cw - iw) / 2);
        Canvas.SetTop(EditImage, (ch - ih) / 2);
        EditTransform.ScaleX = flipH ? -1 : 1;
        EditTransform.ScaleY = flipV ? -1 : 1;
        EditTransform.Rotation = angle;
        shown = new Rect((cw - dw) / 2, (ch - dh) / 2, dw, dh);
        DrawCrop();
    }

    // ---- Repères : original (fractions) ↔ image affichée (fractions) ----

    Point Forward(Point p)
    {
        double x = flipH ? 1 - p.X : p.X, y = flipV ? 1 - p.Y : p.Y;
        return angle switch { 90 => new(1 - y, x), 180 => new(1 - x, 1 - y), 270 => new(y, 1 - x), _ => new(x, y) };
    }

    Point Backward(Point q)
    {
        var (x, y) = angle switch { 90 => (q.Y, 1 - q.X), 180 => (1 - q.X, 1 - q.Y), 270 => (1 - q.Y, q.X), _ => (q.X, q.Y) };
        return new(flipH ? 1 - x : x, flipV ? 1 - y : y);
    }

    static Rect Map(Rect r, Func<Point, Point> f)
    {
        var a = f(new Point(r.Left, r.Top));
        var b = f(new Point(r.Right, r.Bottom));
        return new Rect(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
    }

    static Rect Clamp(Rect r)
    {
        double l = Math.Clamp(r.Left, 0, 1), t = Math.Clamp(r.Top, 0, 1);
        return new Rect(new Point(l, t), new Point(Math.Clamp(r.Right, l, 1), Math.Clamp(r.Bottom, t, 1)));
    }

    // ---- Boutons ----

    void OnRotateLeft(object sender, RoutedEventArgs e) => Rotate(270);
    void OnRotateRight(object sender, RoutedEventArgs e) => Rotate(90);

    void Rotate(int by)
    {
        if (origW <= 0) return;
        angle = (angle + by) % 360;
        // Le cadre tourne avec l'image (point (u, v) → (1 − v, u) pour un quart de tour horaire).
        crop = Clamp(Map(crop, by == 90 ? q => new Point(1 - q.Y, q.X) : q => new Point(q.Y, 1 - q.X)));
        if (ratio > 0) ratio = 1 / ratio; // « Original » aussi
        if (ratio > 0 && RatioBox.SelectedIndex >= 3)
        {
            ratioSilent = true;
            RatioBox.SelectedIndex += RatioBox.SelectedIndex % 2 == 1 ? 1 : -1; // 4:3 ↔ 3:4, 3:2 ↔ 2:3, 16:9 ↔ 9:16
            ratioSilent = false;
        }
        LayoutEditor();
    }

    void OnFlipHorizontal(object sender, RoutedEventArgs e) { if (origW <= 0) return; ScreenFlip(true, moveCrop: true); LayoutEditor(); }
    void OnFlipVertical(object sender, RoutedEventArgs e) { if (origW <= 0) return; ScreenFlip(false, moveCrop: true); LayoutEditor(); }

    // Retourner ce qu'on voit à l'écran. Après un quart de tour, un miroir gauche-droite à l'écran
    // est un miroir haut-bas sur l'original (et inversement).
    void ScreenFlip(bool horizontal, bool moveCrop)
    {
        var onOriginalH = angle is 90 or 270 ? !horizontal : horizontal;
        if (onOriginalH) flipH = !flipH; else flipV = !flipV;
        if (moveCrop) crop = Map(crop, horizontal ? q => new Point(1 - q.X, q.Y) : q => new Point(q.X, 1 - q.Y));
    }

    void OnEditReset(object sender, RoutedEventArgs e)
    {
        angle = 0;
        flipH = flipV = false;
        crop = new Rect(0, 0, 1, 1);
        ratioSilent = true;
        RatioBox.SelectedIndex = 0;
        ratioSilent = false;
        ratio = 0;
        LayoutEditor();
    }

    void OnRatioChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ratioSilent || RatioBox.SelectedIndex < 0 || shown.Width <= 0 || origW <= 0) return;
        var v = Ratios[RatioBox.SelectedIndex].Value;
        ratio = v < 0 ? shown.Width / shown.Height : v;
        if (ratio <= 0) { DrawCrop(); return; }
        // Le plus grand cadre de ce format, centré sur le cadre actuel.
        var rf = ratio * shown.Height / shown.Width;
        double w = Math.Min(1, rf), h = w / rf;
        double cx = crop.X + crop.Width / 2, cy = crop.Y + crop.Height / 2;
        crop = new Rect(Math.Clamp(cx - w / 2, 0, 1 - w), Math.Clamp(cy - h / 2, 0, 1 - h), w, h);
        DrawCrop();
    }

    async void OnEditSave(object sender, RoutedEventArgs e)
    {
        if (current is not { } a || editing || origW <= 0) return;
        var full = crop.X < 0.002 && crop.Y < 0.002 && crop.Right > 0.998 && crop.Bottom > 0.998;
        var edits = new List<object>();
        if (!full)
        {
            var o = Map(crop, Backward);
            var x = Math.Clamp((int)Math.Round(o.X * origW), 0, origW - 1);
            var y = Math.Clamp((int)Math.Round(o.Y * origH), 0, origH - 1);
            var w = Math.Clamp((int)Math.Round(o.Width * origW), 1, origW - x);
            var h = Math.Clamp((int)Math.Round(o.Height * origH), 1, origH - y);
            edits.Add(new { action = "crop", parameters = new { x, y, width = w, height = h } }); // toujours en premier
        }
        if (flipH) edits.Add(new { action = "mirror", parameters = new { axis = "horizontal" } });
        if (flipV) edits.Add(new { action = "mirror", parameters = new { axis = "vertical" } });
        if (angle != 0) edits.Add(new { action = "rotate", parameters = new { angle } });
        if (edits.Count == 0 && !hadEdits) { CloseEditor(); return; }
        editing = true;
        EditSave.IsEnabled = false;
        EditRing.IsActive = true;
        EditInfo.Text = Tr("Enregistrement…", "Saving…");
        try
        {
            var api = Immich.Current!;
            var old = await api.ImageAsync(a.Id, "preview", default);
            if (edits.Count == 0) await api.ClearEditsAsync(a.Id);
            else await api.SetEditsAsync(a.Id, edits);
            CloseEditor();
            _ = AfterEditAsync(a.Id, old); // sans attendre : on peut continuer à regarder ou retoucher
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
        finally
        {
            editing = false;
            EditSave.IsEnabled = true;
            EditRing.IsActive = false;
        }
    }

    /// Immich refait l'aperçu juste après (tâche de fond) : on le recharge jusqu'à ce qu'il change (20 s au plus).
    async Task AfterEditAsync(string id, byte[] old)
    {
        changed = true; // la frise se recharge en fermant la photo
        PlaceText.Text = Tr("Retouche enregistrée : l'image se met à jour…", "Edit saved: the picture is updating…");
        var api = Immich.Current!;
        for (int k = 0; k < 10; k++)
        {
            await Task.Delay(2000);
            try
            {
                var now = await api.ImageAsync(id, "preview", default);
                if (now.AsSpan().SequenceEqual(old)) continue;
                break;
            }
            catch (Exception) { } // aperçu pas encore prêt : on réessaie
        }
        // Seulement maintenant : avant, on aurait remis en cache l'image d'avant la retouche.
        Thumbs.Forget(id);
        Transfer.ForgetOriginal(id);
        if (Visibility != Visibility.Visible) Changed?.Invoke(); // photo refermée entre-temps : la frise reprend la bonne vignette
        else if (current?.Id == id && !EditorOpen) _ = ShowAsync(animate: false);
    }

    // ---- Le cadre : ombre autour, bord, grille des tiers, poignées ----

    void BuildOverlay()
    {
        if (frame is not null) return;
        var dim = new SolidColorBrush(Windows.UI.Color.FromArgb(150, 0, 0, 0));
        var thin = new SolidColorBrush(Windows.UI.Color.FromArgb(110, 255, 255, 255));
        shade = [.. Enumerable.Range(0, 4).Select(_ => new Rectangle { Fill = dim, IsHitTestVisible = false })];
        lines = [.. Enumerable.Range(0, 4).Select(_ => new Rectangle { Fill = thin, IsHitTestVisible = false })];
        frame = new Border { BorderBrush = new SolidColorBrush(Colors.White), BorderThickness = new Thickness(1.5), IsHitTestVisible = false };
        handles = [.. Enumerable.Range(0, 8).Select(_ => new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(3), IsHitTestVisible = false,
            Background = new SolidColorBrush(Colors.White), BorderBrush = new SolidColorBrush(Colors.Black), BorderThickness = new Thickness(1),
        })];
        foreach (var r in shade) CropCanvas.Children.Add(r);
        CropCanvas.Children.Add(frame);
        foreach (var r in lines) CropCanvas.Children.Add(r);
        foreach (var h in handles) CropCanvas.Children.Add(h);
    }

    static void Put(FrameworkElement e, double x, double y, double w, double h)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        e.Width = Math.Max(0, w);
        e.Height = Math.Max(0, h);
    }

    Rect PixelCrop() => new(shown.X + crop.X * shown.Width, shown.Y + crop.Y * shown.Height, crop.Width * shown.Width, crop.Height * shown.Height);

    // Coins et milieux des côtés : 0 haut-gauche, 1 haut, 2 haut-droite, 3 droite, 4 bas-droite, 5 bas, 6 bas-gauche, 7 gauche.
    static Point[] HandlePoints(Rect r) =>
    [
        new(r.Left, r.Top), new(r.Left + r.Width / 2, r.Top), new(r.Right, r.Top), new(r.Right, r.Top + r.Height / 2),
        new(r.Right, r.Bottom), new(r.Left + r.Width / 2, r.Bottom), new(r.Left, r.Bottom), new(r.Left, r.Top + r.Height / 2),
    ];

    bool HandleShown(int i) => !drawMode && (ratio <= 0 || i % 2 == 0); // format imposé : les coins seulement

    void DrawCrop()
    {
        if (frame is null) return;
        var visible = shown.Width > 0 && origW > 0 && !(drawMode && crop is { X: 0, Y: 0, Width: 1, Height: 1 });
        var r = visible ? PixelCrop() : new Rect(0, 0, 0, 0);
        var s = visible ? shown : new Rect(0, 0, 0, 0);
        Put(shade[0], s.X, s.Y, s.Width, r.Y - s.Y);
        Put(shade[1], s.X, r.Bottom, s.Width, s.Bottom - r.Bottom);
        Put(shade[2], s.X, r.Y, r.X - s.X, r.Height);
        Put(shade[3], r.Right, r.Y, s.Right - r.Right, r.Height);
        Put(frame, r.X, r.Y, r.Width, r.Height);
        Put(lines[0], r.X + r.Width / 3, r.Y, 1, r.Height);
        Put(lines[1], r.X + 2 * r.Width / 3, r.Y, 1, r.Height);
        Put(lines[2], r.X, r.Y + r.Height / 3, r.Width, 1);
        Put(lines[3], r.X, r.Y + 2 * r.Height / 3, r.Width, 1);
        var points = HandlePoints(r);
        for (int i = 0; i < 8; i++)
        {
            handles[i].Visibility = visible && HandleShown(i) ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(handles[i], points[i].X - 7);
            Canvas.SetTop(handles[i], points[i].Y - 7);
        }
    }

    // ---- Souris ----

    void OnCropPressed(object sender, PointerRoutedEventArgs e)
    {
        if (editing || shown.Width <= 0 || origW <= 0) return;
        var p = e.GetCurrentPoint(CropCanvas).Position;
        drag = -1;
        if (drawMode) { if (shown.Contains(p)) drag = 9; }
        else
        {
            var r = PixelCrop();
            var points = HandlePoints(r);
            for (int i = 0; i < 8 && drag < 0; i++)
                if (HandleShown(i) && Math.Abs(p.X - points[i].X) <= 14 && Math.Abs(p.Y - points[i].Y) <= 14) drag = i;
            if (drag < 0 && r.Contains(p)) drag = 8;
        }
        if (drag < 0) return;
        dragStart = p;
        cropStart = crop;
        CropCanvas.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    void OnCropMoved(object sender, PointerRoutedEventArgs e)
    {
        if (drag < 0) return;
        var p = e.GetCurrentPoint(CropCanvas).Position;
        double dx = (p.X - dragStart.X) / shown.Width, dy = (p.Y - dragStart.Y) / shown.Height;
        var c = cropStart;
        if (drag == 8)
            crop = new Rect(Math.Clamp(c.X + dx, 0, 1 - c.Width), Math.Clamp(c.Y + dy, 0, 1 - c.Height), c.Width, c.Height);
        else if (drag == 9)
        {
            double sx = Math.Clamp((dragStart.X - shown.X) / shown.Width, 0, 1), sy = Math.Clamp((dragStart.Y - shown.Y) / shown.Height, 0, 1);
            double ex = Math.Clamp((p.X - shown.X) / shown.Width, 0, 1), ey = Math.Clamp((p.Y - shown.Y) / shown.Height, 0, 1);
            var free = new Rect(new Point(Math.Min(sx, ex), Math.Min(sy, ey)), new Point(Math.Max(sx, ex), Math.Max(sy, ey)));
            var corner = (ex >= sx, ey >= sy) switch { (true, true) => 4, (false, true) => 6, (true, false) => 2, _ => 0 };
            crop = ratio > 0 && free.Width > 0 ? KeepRatio(free, corner) : free;
        }
        else crop = Resize(c, drag, dx, dy);
        DrawCrop();
    }

    void OnCropReleased(object sender, PointerRoutedEventArgs e)
    {
        if (drag < 0) return;
        drag = -1;
        CropCanvas.ReleasePointerCapture(e.Pointer);
        if (crop.Width < 0.02 || crop.Height < 0.02) crop = new Rect(0, 0, 1, 1); // simple clic : rien
        DrawCrop();
    }

    void OnCropCaptureLost(object sender, PointerRoutedEventArgs e) => drag = -1;

    Rect Resize(Rect c, int h, double dx, double dy)
    {
        const double min = 0.04;
        double l = c.Left, t = c.Top, r = c.Right, b = c.Bottom;
        if (h is 0 or 6 or 7) l = Math.Clamp(l + dx, 0, r - min);
        if (h is 2 or 3 or 4) r = Math.Clamp(r + dx, l + min, 1);
        if (h is 0 or 1 or 2) t = Math.Clamp(t + dy, 0, b - min);
        if (h is 4 or 5 or 6) b = Math.Clamp(b + dy, t + min, 1);
        var free = new Rect(new Point(l, t), new Point(r, b));
        return ratio > 0 && h % 2 == 0 ? KeepRatio(free, h) : free;
    }

    // Format imposé : la hauteur suit la largeur, depuis le coin opposé à la poignée tenue, sans sortir de l'image.
    Rect KeepRatio(Rect c, int h)
    {
        var rf = ratio * shown.Height / shown.Width; // largeur / hauteur, en fractions
        double ax = h is 0 or 6 ? c.Right : c.Left, ay = h is 0 or 2 ? c.Bottom : c.Top;
        double maxW = h is 0 or 6 ? ax : 1 - ax, maxH = h is 0 or 2 ? ay : 1 - ay;
        double w = Math.Max(c.Width, 0.04), hh = w / rf;
        if (hh > maxH) { hh = maxH; w = hh * rf; }
        if (w > maxW) { w = maxW; hh = w / rf; }
        return new Rect(h is 0 or 6 ? ax - w : ax, h is 0 or 2 ? ay - hh : ay, w, hh);
    }

    // ---- Date, lieu (menu du clic droit) ----

    async void OnEditDate(object sender, RoutedEventArgs e)
    {
        if (current is not { } a) return;
        if (await Dialogs.DateAsync(Tr("Date de la photo", "Photo date"), Dialogs.LocalTime(a.LocalDateTime)) is not { } when) return;
        try
        {
            await Immich.Current!.SetDateAsync([a.Id], when);
            changed = true;
            _ = ShowAsync(animate: false);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }

    async void OnEditPlace(object sender, RoutedEventArgs e)
    {
        if (current is not { } a) return;
        if (await Dialogs.PlaceAsync(Tr("Lieu de la photo", "Photo location")) is not { } p) return;
        try
        {
            await Immich.Current!.SetLocationAsync([a.Id], p.Lat, p.Lon);
            changed = true;
            _ = ShowAsync(animate: false);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync(ex); }
    }
}
