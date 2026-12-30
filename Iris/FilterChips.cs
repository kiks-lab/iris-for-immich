using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace Iris;

/// Listes connues du serveur pour les filtres (personnes nommées, villes, appareils), chargées une fois.
static class SearchLists
{
    public static List<Person> People { get; private set; } = [];
    public static List<string> Cities { get; private set; } = [];
    public static List<string> Makes { get; private set; } = [];
    static Task? loading;
    static DateTime loaded;    // relues après une minute, ou tout de suite si un nom vient de changer
    static Immich? of;         // les listes de ce compte

    public static void Forget() => loaded = default;

    public static Task LoadAsync()
    {
        if (Immich.Current is null) return Task.CompletedTask;
        if (loading is { IsCompleted: false }) return loading;
        if (ReferenceEquals(of, Immich.Current) && DateTime.UtcNow - loaded < TimeSpan.FromMinutes(1)) return Task.CompletedTask;
        return loading = Load();
    }

    static async Task Load()
    {
        try
        {
            var api = Immich.Current!;
            People = (await api.PeopleAsync()).Where(p => p.Name.Length > 0).OrderBy(p => p.Name).ToList();
            Makes = (await api.SuggestionsAsync("camera-make")).Where(m => m.Length > 0).Order().ToList();
            Cities = (await api.SuggestionsAsync("city")).Where(c => c.Length > 0).Order().ToList();
            (of, loaded) = (api, DateTime.UtcNow);
        }
        catch (Exception) { } // hors ligne : on réessaiera la prochaine fois
    }

    /// La ville connue d'Immich qui correspond au texte tapé, sans tenir compte des majuscules, des accents et des tirets
    /// (Immich, lui, veut le nom exact) ; sinon le texte tel quel.
    public static async Task<string> CityAsync(string typed)
    {
        await LoadAsync();
        var same = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreSymbols;
        return Cities.FirstOrDefault(c => c == typed)
            ?? Cities.FirstOrDefault(c => string.Compare(c, typed, CultureInfo.InvariantCulture, same) == 0) ?? typed;
    }

    public static string? PersonName(string? id) => id is null ? null : People.FirstOrDefault(p => p.Id == id)?.Name ?? Tr("1 personne", "1 person");

    /// Villes qui contiennent le texte tapé, celles qui commencent par lui d'abord.
    public static List<string>? MatchCities(string text)
    {
        var t = text.Trim();
        return t.Length == 0 ? null
            : Cities.Where(c => c.Contains(t, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(c => !c.StartsWith(t, StringComparison.CurrentCultureIgnoreCase)).Take(12).ToList();
    }
}

/// Boutons de filtres sous le titre d'une recherche (comme sur le site d'Immich) :
/// Personnes, Lieu, Date, Média, Appareil, Texte dans l'image. Chaque choix relance la recherche.
public sealed partial class FilterChips : StackPanel
{
    SearchQuery q = new("");

    public FilterChips()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
    }

    public async void Show(SearchQuery query)
    {
        q = query;
        Build();
        await SearchLists.LoadAsync();
        if (ReferenceEquals(q, query)) Build(); // les listes sont arrivées : noms et menus complets
    }

    static void Apply(SearchQuery n) => SearchBar.Request(n);

    void Build()
    {
        Children.Clear();
        Add(Tr("Personnes", "People"), SearchLists.PersonName(q.PersonId), PersonFlyout, q with { PersonId = null });
        Add(Tr("Lieu", "Place"), q.City, CityFlyout, q with { City = null });
        Add("Date", DateLabel(), DateFlyout, q with { From = null, To = null });
        Add(Tr("Média", "Media"), q.Type switch { "IMAGE" => "Photos", "VIDEO" => Tr("Vidéos", "Videos"), _ => null }, MediaFlyout, q with { Type = null });
        Add(Tr("Appareil", "Camera"), q.Make, MakeFlyout, q with { Make = null });
        Add(Tr("Texte dans l'image", "Text in image"), q.Ocr, OcrFlyout, q with { Ocr = null });
        if (q with { Text = "", Mode = "smart" } != new SearchQuery(""))
        {
            var clear = new HyperlinkButton { Content = Tr("Effacer les filtres", "Clear filters"), VerticalAlignment = VerticalAlignment.Center };
            clear.Click += (_, _) => Apply(new SearchQuery(q.Text, Mode: q.Mode));
            Children.Add(clear);
        }
    }

    string? DateLabel() => (q.From, q.To) switch
    {
        (null, null) => null,
        ({ } f, null) => Tr("depuis le ", "since ") + f.ToString("d MMM yyyy", Culture),
        (null, { } t) => Tr("jusqu'au ", "until ") + t.ToString("d MMM yyyy", Culture),
        ({ } f, { } t) => $"{f.ToString("d MMM yyyy", Culture)} → {t.ToString("d MMM yyyy", Culture)}",
    };

    void Add(string label, string? value, Func<FlyoutBase> flyout, SearchQuery without)
    {
        var b = new DropDownButton
        {
            Content = value is null ? label : Tr($"{label} : {value}", $"{label}: {value}"),
            Flyout = flyout(),
        };
        if (value is not null)
        {
            b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            AddRemove(b.Flyout, without);
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, Tr("Filtre " + label, label + " filter"));
        Children.Add(b);
    }

    // Un filtre actif se retire depuis son propre menu.
    static void AddRemove(FlyoutBase f, SearchQuery without)
    {
        if (f is MenuFlyout m)
        {
            m.Items.Insert(0, new MenuFlyoutSeparator());
            m.Items.Insert(0, Item(Tr("Retirer ce filtre", "Remove this filter"), () => Apply(without)));
        }
        else if (f is Flyout { Content: StackPanel p })
        {
            var remove = new Button { Content = Tr("Retirer ce filtre", "Remove this filter") };
            remove.Click += (_, _) => { f.Hide(); Apply(without); };
            p.Children.Add(remove);
        }
    }

    static MenuFlyoutItem Item(string text, Action click)
    {
        var i = new MenuFlyoutItem { Text = text };
        i.Click += (_, _) => click();
        return i;
    }

    FlyoutBase PersonFlyout()
    {
        var box = new TextBox { PlaceholderText = Tr("Chercher un nom", "Search for a name") };
        var list = new ListView { MaxHeight = 360, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None };
        var f = new Flyout();
        void Fill() => list.ItemsSource = SearchLists.People.Where(p => p.Name.Contains(box.Text.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .Select(p => p.Name).ToList();
        box.TextChanged += (_, _) => Fill();
        list.ItemClick += (_, e) =>
        {
            var p = SearchLists.People.First(p => p.Name == (string)e.ClickedItem);
            f.Hide();
            Apply(q with { PersonId = p.Id });
        };
        Fill();
        f.Content = Panel(box, list);
        return f;
    }

    FlyoutBase CityFlyout()
    {
        var box = new AutoSuggestBox { PlaceholderText = Tr("ex. Paris", "e.g. Paris"), QueryIcon = new SymbolIcon(Symbol.Find), Text = q.City ?? "" };
        var f = new Flyout();
        box.TextChanged += (s, e) => { if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) s.ItemsSource = SearchLists.MatchCities(s.Text); };
        box.QuerySubmitted += (s, e) =>
        {
            var city = (e.ChosenSuggestion as string ?? SearchBar.Typed(s)).Trim();
            if (city.Length == 0) return;
            f.Hide();
            Apply(q with { City = city });
        };
        f.Content = Panel(box);
        return f;
    }

    FlyoutBase DateFlyout()
    {
        var from = Dialogs.Calendar(Tr("Du", "From"), q.From);
        var to = Dialogs.Calendar(Tr("Au", "To"), q.To);
        from.Width = to.Width = 146;
        (from.PlaceholderText, to.PlaceholderText) = (Tr("début", "start"), Tr("fin", "end"));
        var ok = new Button { Content = Tr("Appliquer", "Apply"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var f = new Flyout();
        ok.Click += (_, _) =>
        {
            if (from.Date is null && to.Date is null) return;
            f.Hide();
            Apply(q with { From = from.Date, To = to.Date });
        };
        var dates = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        dates.Children.Add(from);
        dates.Children.Add(to);
        f.Content = Panel(dates, ok);
        return f;
    }

    FlyoutBase MediaFlyout()
    {
        var m = new MenuFlyout();
        m.Items.Add(Item("Photos", () => Apply(q with { Type = "IMAGE" })));
        m.Items.Add(Item(Tr("Vidéos", "Videos"), () => Apply(q with { Type = "VIDEO" })));
        return m;
    }

    FlyoutBase MakeFlyout()
    {
        var m = new MenuFlyout();
        foreach (var make in SearchLists.Makes) m.Items.Add(Item(make, () => Apply(q with { Make = make })));
        if (m.Items.Count == 0) m.Items.Add(new MenuFlyoutItem { Text = Tr("Aucun appareil connu", "No known camera"), IsEnabled = false });
        return m;
    }

    FlyoutBase OcrFlyout()
    {
        var box = new TextBox { PlaceholderText = Tr("ex. facture", "e.g. invoice"), Text = q.Ocr ?? "" };
        var f = new Flyout();
        void Go()
        {
            if (box.Text.Trim().Length == 0) return;
            f.Hide();
            Apply(q with { Ocr = box.Text.Trim() });
        }
        box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Go(); } };
        var ok = new Button { Content = Tr("Rechercher", "Search"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        ok.Click += (_, _) => Go();
        f.Content = Panel(box, ok);
        return f;
    }

    static StackPanel Panel(params UIElement[] items)
    {
        var p = new StackPanel { Spacing = 10, Width = 300 };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }
}
