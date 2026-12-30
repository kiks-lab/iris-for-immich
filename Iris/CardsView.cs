using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Iris;

/// Une carte de la liste des albums ou des personnes.
public record Card(string Id, string Title, string Subtitle, string? ImageId, bool Face);

/// Liste en grille de cartes : les albums (carrés) ou les personnes (ronds).
public sealed partial class CardsView : Grid
{
    readonly TextBlock title = new() { Style = (Style)Application.Current.Resources["TitleTextBlockStyle"] };
    readonly StackPanel header = new() { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(28, 20, 28, 12) };
    readonly ItemsRepeater repeater = new();
    readonly UniformGridLayout layout = new() { MinRowSpacing = 20, MinColumnSpacing = 16 };
    readonly ProgressRing ring = new() { IsActive = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly InfoBar message = new() { Severity = InfoBarSeverity.Error, IsClosable = true, Margin = new Thickness(28, 0, 28, 24), VerticalAlignment = VerticalAlignment.Top };

    public event Action<Card>? Opened;

    /// Menu du clic droit d'une carte (null : pas de menu).
    public Action<Card, MenuFlyout>? FillMenu;
    /// F2 (renommer) ou Suppr sur une carte ; null : rien.
    public Action<Card>? RenameKey, DeleteKey;
    readonly MenuFlyout empty = new(); // clic droit à côté des cartes : les boutons du haut de la page
    TextBlock? note;
    readonly ScrollViewer scroller;

    /// Une ligne d'explication sous le titre.
    public void SetNote(string text)
    {
        if (note is null)
        {
            note = new TextBlock { Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, -6, 28, 12) };
            SetRow(note, 1);
            RowDefinitions.Insert(1, new RowDefinition { Height = GridLength.Auto });
            foreach (var child in Children.OfType<FrameworkElement>().Where(c => GetRow(c) >= 1)) SetRow(child, GetRow(child) + 1);
            SetRow(note, 1);
            Children.Add(note);
        }
        note.Text = text;
    }

    readonly StackPanel bar = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(28, 0, 28, 12), Visibility = Visibility.Collapsed }; // 2e ligne : chercher et trier, ou les actions des cartes cochées
    readonly StackPanel tools = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    readonly StackPanel picked = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
    readonly TextBlock none = new() { Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28, 8, 28, 0), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    string heading = "";

    // ---- Cartes cochées (seulement si la page le demande) : on retient les identifiants, jamais les contrôles, qui sont recyclés. ----
    readonly HashSet<string> chosen = [];
    string? anchor; // Maj+clic coche de celle-ci jusqu'à l'autre
    Func<int, string>? counted;
    (string Text, string Glyph, Action<IReadOnlyList<Card>> Do, string? Keys)[] actions = [];
    /// Complète chaque carte à sa création (ex. recevoir des photos) ; la fonction donne la carte montrée en ce moment.
    public Action<Button, Func<Card?>>? Setup;

    public bool Checkable => counted is not null;
    public int CheckedCount => chosen.Count;
    public bool IsChecked(string id) => chosen.Contains(id);
    IReadOnlyList<Card> Cards => repeater.ItemsSource as IReadOnlyList<Card> ?? [];
    IReadOnlyList<Card> Chosen => Cards.Where(c => chosen.Contains(c.Id)).ToList();

    /// Permet de cocher des cartes. count : le titre quand il y en a de cochées ; keys « Suppr » : l'action de cette touche.
    public void EnableChecking(Func<int, string> count, params (string Text, string Glyph, Action<IReadOnlyList<Card>> Do, string? Keys)[] what)
    {
        counted = count;
        actions = what;
        foreach (var (text, _, act, _) in what) Add(text, () => act(Chosen));
        Add(Tr("Tout décocher", "Clear selection"), UncheckAll);
        bar.Visibility = Visibility.Visible;
        Key(Windows.System.VirtualKey.A, Windows.System.VirtualKeyModifiers.Control, () => { chosen.UnionWith(Cards.Select(c => c.Id)); UpdateChecks(); return true; });
        Key(Windows.System.VirtualKey.Escape, Windows.System.VirtualKeyModifiers.None, () => { if (chosen.Count == 0) return false; UncheckAll(); return true; });

        void Add(string text, Action click)
        {
            var b = new Button { Content = text };
            b.Click += (_, _) => click();
            picked.Children.Add(b);
        }
        void Key(Windows.System.VirtualKey key, Windows.System.VirtualKeyModifiers modifiers, Func<bool> act)
        {
            var k = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            k.Invoked += (_, e) =>
            {
                if (Visibility != Visibility.Visible || MainWindow.Instance.Viewer.Visibility == Visibility.Visible
                    || FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or AutoSuggestBox) return;
                e.Handled = act();
            };
            KeyboardAccelerators.Add(k);
        }
    }

    /// Un contrôle sous le titre (chercher, trier).
    public void AddTool(FrameworkElement tool)
    {
        tools.Children.Add(tool);
        bar.Visibility = Visibility.Visible;
    }

    public void Toggle(string id)
    {
        if (!chosen.Remove(id)) chosen.Add(id);
        anchor = id;
        UpdateChecks();
    }

    public void CheckRange(string id)
    {
        var list = Cards.Select(c => c.Id).ToList();
        int from = anchor is null ? -1 : list.IndexOf(anchor), to = list.IndexOf(id);
        if (from < 0 || to < 0) { Toggle(id); return; }
        chosen.UnionWith(list.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1));
        UpdateChecks();
    }

    public void UncheckAll()
    {
        chosen.Clear();
        UpdateChecks();
    }

    void UpdateChecks()
    {
        var on = chosen.Count > 0;
        title.Text = on ? counted!(chosen.Count) : heading;
        foreach (var b in header.Children.OfType<Button>()) b.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        picked.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        tools.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(repeater); i++) (VisualTreeHelper.GetChild(repeater, i) as CardButton)?.Refresh();
    }

    /// Le menu du clic droit sur une carte cochée quand plusieurs le sont.
    public void FillChosenMenu(MenuFlyout menu)
    {
        foreach (var (text, glyph, act, keys) in actions) Menus.Add(menu.Items, text, glyph, () => act(Chosen), keys);
        menu.Items.Add(new MenuFlyoutSeparator());
        Menus.Add(menu.Items, Tr("Tout décocher", "Clear selection"), "\uE711", UncheckAll, Tr("Échap", "Esc"));
    }

    /// Suppr quand des cartes sont cochées.
    public bool DeleteChosen()
    {
        if (chosen.Count == 0 || actions.FirstOrDefault(a => a.Keys == Tr("Suppr", "Delete")).Do is not { } act) return false;
        act(Chosen);
        return true;
    }

    /// Affiche ces cartes (déjà lues) ; celles qui n'y sont plus sont décochées.
    public void Display(IReadOnlyList<Card> cards)
    {
        // Rien de neuf : on ne touche à rien (ni clignotement, ni retour en haut).
        if (repeater.ItemsSource is not IReadOnlyList<Card> old || !old.SequenceEqual(cards)) repeater.ItemsSource = cards;
        if (counted is null) return;
        chosen.IntersectWith(cards.Select(c => c.Id));
        UpdateChecks();
    }

    /// Un mot à la place des cartes quand il n'y en a aucune ; null : rien.
    public void SetEmpty(string? text)
    {
        none.Text = text ?? "";
        none.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public CardsView()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        header.Children.Add(title);
        bar.Children.Add(tools);
        bar.Children.Add(picked);
        var top = new StackPanel();
        top.Children.Add(header);
        top.Children.Add(bar);
        Children.Add(top);
        repeater.Layout = layout;
        repeater.Margin = new Thickness(28, 0, 28, 28);
        repeater.ItemTemplate = new CardFactory(card => Opened?.Invoke(card), this);
        var retry = new Button { Content = Tr("Réessayer", "Try again") };
        retry.Click += (_, _) => _ = ReloadAsync();
        message.ActionButton = retry;
        OnF5(this, () => _ = ReloadAsync());
        scroller = new ScrollViewer { Content = repeater, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) }; // transparent : le vide reçoit le clic droit
        SetRow(scroller, 1);
        SetRow(ring, 1);
        SetRow(message, 1);
        Children.Add(scroller);
        SetRow(none, 1);
        Children.Add(none);
        Children.Add(ring);
        Children.Add(message);
    }

    /// Un bouton à droite du titre (ex. « Nouvel album »).
    public Button AddHeaderButton(string text, Action onClick, string? glyph = null)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => onClick();
        header.Children.Add(b);
        if (glyph is not null)
        {
            Menus.Add(empty.Items, text, glyph, onClick);
            scroller.ContextFlyout = empty;
        }
        return b;
    }

    int said;
    /// Dit ce qui vient d'être fait ; le message s'en va tout seul.
    public async void Say(string text)
    {
        var n = ++said;
        message.Severity = InfoBarSeverity.Success;
        message.VerticalAlignment = VerticalAlignment.Bottom; // en bas : il ne cache pas les cartes du haut
        message.ActionButton.Visibility = Visibility.Collapsed;
        message.Message = text;
        message.IsOpen = true;
        await Task.Delay(8000);
        if (n == said) message.IsOpen = false;
    }

    /// Comme un clic sur la carte.
    public void Open(Card card) => Opened?.Invoke(card);

    /// F5 relit la page (si c'est elle qu'on regarde).
    public static void OnF5(FrameworkElement page, Action reload)
    {
        page.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        var f5 = new KeyboardAccelerator { Key = Windows.System.VirtualKey.F5 };
        f5.Invoked += (_, e) =>
        {
            if (page.Visibility != Visibility.Visible || MainWindow.Instance.Viewer.Visibility == Visibility.Visible) return;
            e.Handled = true;
            reload();
        };
        page.KeyboardAccelerators.Add(f5);
    }

    Func<Task>? again;
    int generation;
    Task ReloadAsync() => again?.Invoke() ?? Task.CompletedTask;

    /// Charge et affiche les cartes ; celles d'avant restent à l'écran en attendant. round : vignettes rondes (personnes).
    public async Task LoadAsync(string text, Func<Task<IReadOnlyList<Card>>> load, bool round)
    {
        again = () => LoadAsync(text, load, round);
        var g = ++generation;
        heading = text;
        title.Text = chosen.Count > 0 ? counted!(chosen.Count) : text;
        layout.MinItemWidth = round ? 132 : 188;
        layout.MinItemHeight = round ? 0 : 252; // la place de deux lignes de titre, même si la 1re carte n'en a qu'une
        message.IsOpen = false;
        ring.IsActive = repeater.ItemsSource is null;
        try
        {
            var cards = await load();
            if (g != generation) return;
            Display(cards);
            LoadedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            if (g != generation || await MainWindow.Instance.LeaveIfExpiredAsync(ex)) return;
            said++;
            message.Severity = InfoBarSeverity.Error;
            message.VerticalAlignment = VerticalAlignment.Top;
            message.ActionButton.Visibility = Visibility.Visible;
            message.Message = ex is IrisException ? ex.Message : Tr("Impossible de charger la liste. ", "Couldn't load the list. ") + Erreur.Text(ex);
            message.IsOpen = true;
        }
        finally { if (g == generation) ring.IsActive = false; }
    }

    /// Quand la liste a été lue pour la dernière fois ; MinValue : à relire.
    public DateTime LoadedAt { get; set; }
}

/// Fabrique les cartes visibles et les recycle.
sealed partial class CardFactory(Action<Card> open, CardsView owner) : IElementFactory
{
    readonly Stack<CardButton> pool = new();

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        var b = pool.Count > 0 ? pool.Pop() : new CardButton(open, owner);
        b.Show((Card)args.Data);
        return b;
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        var b = (CardButton)args.Element;
        b.Clear();
        pool.Push(b);
    }
}

/// Une carte : un bouton (clavier, Narrateur et survol fournis par Windows) avec l'image, le nom et une ligne de détail.
sealed partial class CardButton : Button
{
    readonly Image image = new() { Stretch = Stretch.UniformToFill };
    readonly FontIcon empty = new() { FontSize = 32, Opacity = 0.35 }; // sous l'image : visible s'il n'y en a pas
    readonly Border box = new() { Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"] };
    readonly TextBlock name = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock detail = new() { FontSize = 12, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis };
    CancellationTokenSource? cts;
    Card? card;
    readonly CardsView owner;
    readonly FontIcon tick = new() { Glyph = "\uE73E", FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
    readonly Border check = new() // la coche ronde, comme sur les photos
    {
        Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(6),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White), Visibility = Visibility.Collapsed,
    };
    readonly Border frame = new() { BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(8), Visibility = Visibility.Collapsed,
        BorderBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] };
    static readonly Brush Shade = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(70, 0, 0, 0));
    bool hover, onTick; // onTick : le clic en cours a commencé sur la coche

    public CardButton(Action<Card> open, CardsView owner)
    {
        this.owner = owner;
        check.Child = tick;
        check.PointerPressed += (_, _) => onTick = true;
        PointerEntered += (_, _) => { hover = true; onTick = false; Refresh(); };
        PointerExited += (_, _) => { hover = false; Refresh(); };
        GotFocus += (_, _) => Refresh();
        LostFocus += (_, _) => Refresh();
        // Espace coche ; Entrée ouvre toujours (le clic, lui, coche dès qu'une carte est cochée).
        PreviewKeyDown += (_, e) =>
        {
            onTick = false;
            if (!owner.Checkable || card is null) return;
            if (e.Key == Windows.System.VirtualKey.Space) { e.Handled = true; if (!e.KeyStatus.WasKeyDown) owner.Toggle(card.Id); }
            else if (e.Key == Windows.System.VirtualKey.Enter && owner.CheckedCount > 0) { e.Handled = true; open(card); }
        };
        PreviewKeyUp += (_, e) => { if (owner.Checkable && e.Key == Windows.System.VirtualKey.Space) e.Handled = true; };
        owner.Setup?.Invoke(this, () => card);
        if (owner.FillMenu is not null)
        {
            var menu = new MenuFlyout();
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                if (card is not null)
                {
                    if (owner.CheckedCount > 1 && owner.IsChecked(card.Id)) owner.FillChosenMenu(menu);
                    else owner.FillMenu?.Invoke(card, menu);
                }
                Focus(FocusState.Pointer); // menu refermé : F2 et Suppr visent cette carte
            };
            ContextFlyout = menu;
        }
        KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Delete && owner.DeleteChosen()) { e.Handled = true; return; }
            var act = e.Key switch { Windows.System.VirtualKey.F2 => owner.RenameKey, Windows.System.VirtualKey.Delete => owner.DeleteKey, _ => null };
            if (act is null || card is null) return;
            e.Handled = true;
            act(card);
        };
        Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
        Padding = new Thickness(6);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Top;
        var cover = new Grid();
        cover.Children.Add(empty);
        cover.Children.Add(image);
        cover.Children.Add(frame);
        cover.Children.Add(check);
        box.Child = cover;
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(box);
        stack.Children.Add(name);
        stack.Children.Add(detail);
        Content = stack;
        Click += (_, _) =>
        {
            var tapped = onTick;
            onTick = false;
            if (card is null) return;
            static bool Down(Windows.System.VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (!owner.Checkable) open(card);
            else if (Down(Windows.System.VirtualKey.Shift)) owner.CheckRange(card.Id);
            else if (tapped || Down(Windows.System.VirtualKey.Control) || owner.CheckedCount > 0) owner.Toggle(card.Id);
            else open(card);
        };
    }

    /// Coche, cadre et nom lu par le Narrateur.
    public void Refresh()
    {
        if (card is null || !owner.Checkable) return;
        var on = owner.IsChecked(card.Id);
        check.Visibility = hover || owner.CheckedCount > 0 || FocusState == FocusState.Keyboard ? Visibility.Visible : Visibility.Collapsed;
        frame.Visibility = tick.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        check.Background = on ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : Shade;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, on ? card.Title + Tr(", coché", ", selected") : card.Title);
    }

    public async void Show(Card c)
    {
        card = c;
        name.Text = c.Title;
        (name.TextWrapping, name.MaxLines) = c.Face ? (TextWrapping.NoWrap, 1) : (TextWrapping.Wrap, 2);
        ToolTipService.SetToolTip(name, c.Title); // plus long que ça : en entier sous la souris
        empty.Glyph = c.Face ? "\uE77B" : "\uEB9F";
        detail.Text = c.Subtitle;
        detail.Visibility = c.Subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        box.Width = box.Height = c.Face ? 120 : 176;
        box.CornerRadius = new CornerRadius(c.Face ? 60 : 8);
        name.HorizontalAlignment = detail.HorizontalAlignment = c.Face ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, c.Title);
        Refresh();
        image.Source = null;
        cts?.Cancel();
        if (c.ImageId is null) return;
        var ct = (cts = new CancellationTokenSource()).Token;
        try
        {
            var bitmap = await Thumbs.ToBitmapAsync(await Thumbs.GetAsync(c.ImageId, ct, c.Face));
            if (!ct.IsCancellationRequested) image.Source = bitmap;
        }
        catch (Exception) { } // pas de vignette : la case grise reste
    }

    public void Clear()
    {
        cts?.Cancel();
        card = null;
        hover = onTick = false;
        image.Source = null;
    }
}
