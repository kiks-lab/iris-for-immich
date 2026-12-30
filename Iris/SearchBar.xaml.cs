using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Iris;

public sealed partial class SearchBar : UserControl
{
    /// Une recherche est demandée (la page de la photothèque l'affiche).
    public static event Action<SearchQuery>? Requested;

    /// Lance une recherche depuis ailleurs (boutons de filtres, page Lieux) : la barre se met à jour aussi.
    public static async void Request(SearchQuery q)
    {
        if (q.From > q.To) q = q with { From = q.To, To = q.From }; // « Du » et « Au » inversés : remis dans l'ordre, au lieu de ne rien trouver
        if (q.City is string typed) q = q with { City = await SearchLists.CityAsync(typed) }; // « lyon » → « Lyon »
        Requested?.Invoke(q);
    }

    /// Vide la barre et ses filtres sans lancer de recherche (on quitte la recherche).
    public static void Reset() => Display(new SearchQuery(""));

    /// Montre une recherche dans la barre sans la lancer (retour à une recherche déjà affichée).
    public static void Display(SearchQuery q) => DisplayRequested?.Invoke(q);
    static event Action<SearchQuery>? DisplayRequested;

    public SearchBar()
    {
        InitializeComponent();
        FromBox.CalendarViewStyle = ToBox.CalendarViewStyle = Dialogs.French;
        FromBox.Language = ToBox.Language = Culture.Name;
        Requested += Sync;
        DisplayRequested += Sync;
    }

    /// Petite fenêtre : la case rétrécit, puis le choix à sa gauche s'en va, pour ne pas passer sous les boutons de la fenêtre.
    public void Fit(double window)
    {
        var room = window - 330; // icône, titre, « Filtres » et boutons de la fenêtre
        ModeBox.Visibility = room < 330 ? Visibility.Collapsed : Visibility.Visible;
        Box.Width = Math.Clamp(room < 330 ? room : room - 156, 120, 420);
    }

    public bool FocusBox() => Visibility == Visibility.Visible && Box.Focus(FocusState.Keyboard);

    void OnSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        // Frappe très rapide : Box.Text peut avoir une ou deux lettres de retard sur ce qui est écrit dans la case.
        if (Typed(Box) is var text && text != Box.Text) Box.Text = text;
        Fire();
    }

    /// Ce qui est vraiment écrit dans une case à suggestions.
    public static string Typed(AutoSuggestBox box) => Field(box)?.Text ?? box.Text;

    static TextBox? Field(DependencyObject part)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(part); i++)
            if (VisualTreeHelper.GetChild(part, i) is var child && (child as TextBox ?? Field(child)) is { } found) return found;
        return null;
    }

    void OnApply(object sender, RoutedEventArgs e)
    {
        FiltersFlyout.Hide();
        Fire();
    }

    // Autocomplétion de la ville avec les villes connues du serveur.
    void OnCityTyping(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) sender.ItemsSource = SearchLists.MatchCities(sender.Text);
    }

    SearchQuery last = new(""); // la recherche affichée (vide : aucune)
    List<Person> people = [];   // dans le même ordre que la liste déroulante

    // « Effacer » : les filtres se vident, et la recherche affichée se refait sans eux.
    void OnClear(object sender, RoutedEventArgs e)
    {
        if (last with { Text = "", Mode = "smart" } == new SearchQuery("")) { Sync(last with { Text = Box.Text.Trim(), Mode = Modes[Math.Max(0, ModeBox.SelectedIndex)] }); return; }
        FiltersFlyout.Hide();
        Request(new SearchQuery(last.Text, Mode: last.Mode));
    }

    // Case vidée (croix ou clavier) : les anciens résultats s'en vont, sauf si on retape autre chose tout de suite.
    async void OnTyping(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput || sender.Text.Length > 0 || last.Text.Length == 0) return;
        await Task.Delay(700);
        if (sender.Text.Length == 0 && last.Text.Length > 0) Request(last with { Text = "" });
    }

    void Fire()
    {
        static string? T(string s) => s.Trim().Length > 0 ? s.Trim() : null;
        var q = new SearchQuery(Box.Text.Trim(),
            PersonId: PersonBox.SelectedIndex >= 0 ? people[PersonBox.SelectedIndex].Id : null,
            City: T(CityBox.Text),
            From: FromBox.Date,
            To: ToBox.Date,
            Make: MakeBox.SelectedItem as string,
            Ocr: T(OcrBox.Text),
            Type: TypeBox.SelectedIndex switch { 1 => "IMAGE", 2 => "VIDEO", _ => null },
            Mode: Modes[Math.Max(0, ModeBox.SelectedIndex)]);
        if (!q.IsEmpty) Request(q);
    }

    static readonly string[] Modes = ["smart", "originalFileName", "description", "ocr", "originalPath"];

    // La barre montre toujours la recherche affichée (même lancée par un bouton de filtre).
    async void Sync(SearchQuery q)
    {
        last = q;
        Box.Text = q.Text;
        ModeBox.SelectedIndex = Math.Max(0, Array.IndexOf(Modes, q.Mode));
        CityBox.Text = q.City ?? "";
        OcrBox.Text = q.Ocr ?? "";
        FromBox.Date = q.From;
        ToBox.Date = q.To;
        TypeBox.SelectedIndex = q.Type switch { "IMAGE" => 1, "VIDEO" => 2, _ => 0 };
        var n = new object?[] { q.PersonId, q.City, q.From ?? q.To, q.Make, q.Ocr, q.Type }.Count(v => v is not null);
        FiltersButton.Content = n == 0 ? Tr("Filtres", "Filters") : Tr($"Filtres ({n})", $"Filters ({n})");
        await FillLists();
        if (!ReferenceEquals(last, q)) return; // une autre recherche entre-temps
        PersonBox.SelectedIndex = people.FindIndex(p => p.Id == q.PersonId);
        MakeBox.SelectedItem = q.Make;
    }

    async Task FillLists()
    {
        await SearchLists.LoadAsync();
        if (!people.SequenceEqual(SearchLists.People)) // en gardant le choix en cours
        {
            var id = PersonBox.SelectedIndex >= 0 ? people[PersonBox.SelectedIndex].Id : null;
            people = [.. SearchLists.People];
            PersonBox.ItemsSource = people.Select(p => p.Name).ToList();
            PersonBox.SelectedIndex = people.FindIndex(p => p.Id == id);
        }
        if (MakeBox.ItemsSource is not List<string> makes || !makes.SequenceEqual(SearchLists.Makes))
        {
            var make = MakeBox.SelectedItem;
            MakeBox.ItemsSource = SearchLists.Makes;
            MakeBox.SelectedItem = make;
        }
    }

    // Les listes (personnes, appareils) se remplissent à la première ouverture des filtres.
    async void OnFiltersOpening(object? sender, object e)
    {
        if (Immich.Current is not null) await FillLists();
    }
}
