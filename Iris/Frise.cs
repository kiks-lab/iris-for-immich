using System.Globalization;
using System.Text.RegularExpressions;

namespace Iris;

// Calculs de la frise, sans interface : vérifiés par le projet Iris.Verif.

// Badges : durée affichée sur les vidéos (« 0:12 »), null pour une photo. Favorites : celles du mois qui sont en favori.
public record Month(string Title, string[] Ids, double[] Ratios, uint[] Colors, string?[]? Badges, string[]? Favorites = null);
public readonly record struct Cell(string Id, double Width, uint Color, string? Badge);
public abstract record Row(double Height);
public sealed record HeaderRow(string Title) : Row(Frise.HeaderHeight);
public sealed record PhotoRow(Cell[] Cells, double RowHeight) : Row(RowHeight);

public static class Frise
{
    public const double HeaderHeight = 64;

    /// « 2026-12-01 » → « Décembre 2026 ».
    public static string MonthTitle(string timeBucket)
    {
        var t = DateTime.ParseExact(timeBucket[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM yyyy", Culture);
        return char.ToUpper(t[0], Culture) + t[1..];
    }

    /// Couleur moyenne d'un ThumbHash (0xRRGGBB), affichée tant que la vignette n'est pas arrivée.
    public static uint AverageColor(string? thumbhash)
    {
        if (string.IsNullOrEmpty(thumbhash)) return 0x808080;
        byte[] h;
        try { h = Convert.FromBase64String(thumbhash); } catch (FormatException) { return 0x808080; }
        if (h.Length < 3) return 0x808080;
        int header = h[0] | h[1] << 8 | h[2] << 16;
        double l = (header & 63) / 63.0, p = (header >> 6 & 63) / 31.5 - 1, q = (header >> 12 & 63) / 31.5 - 1;
        double b = l - 2.0 / 3 * p, r = (3 * l - b + q) / 2, g = r - q;
        static uint C(double v) => (uint)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return C(r) << 16 | C(g) << 8 | C(b);
    }

    /// Lignes justifiées comme Google Photos : on remplit chaque ligne jusqu'à la largeur,
    /// sa hauteur s'ajuste autour de « target ». La dernière ligne d'un mois n'est pas étirée.
    public static List<Row> Layout(IReadOnlyList<Month> months, double width, double target, double gap)
    {
        var rows = new List<Row>();
        var line = new List<int>();
        foreach (var m in months)
        {
            rows.Add(new HeaderRow(m.Title));
            double sum = 0;
            for (int i = 0; i < m.Ids.Length; i++)
            {
                line.Add(i);
                sum += Ratio(m.Ratios[i]);
                double h = (width - gap * (line.Count - 1)) / sum;
                if (h <= target) { rows.Add(Make(m, line, h)); line.Clear(); sum = 0; }
            }
            if (line.Count > 0) { rows.Add(Make(m, line, target)); line.Clear(); }
        }
        return rows;
    }

    /// Pour chaque mois du serveur : la place du même mois, avec autant de photos, dans la frise affichée ; -1 s'il est nouveau ou changé.
    public static int[] Same(IReadOnlyList<(string Key, int Count)> shown, IReadOnlyList<(string Key, int Count)> now)
    {
        var at = new Dictionary<(string, int), int>();
        for (int i = 0; i < shown.Count; i++) at[shown[i]] = i;
        return [.. now.Select(b => at.GetValueOrDefault(b, -1))];
    }

    /// La ligne qui se trouve à la hauteur y (tops : le haut de chaque ligne).
    public static int RowAt(double[] tops, double y)
    {
        int i = Array.BinarySearch(tops, y);
        return i >= 0 ? i : Math.Max(0, ~i - 1);
    }

    /// La photo « from » de l'ancienne liste si elle existe encore, sinon sa plus proche voisine ; null s'il n'en reste aucune.
    public static string? Nearest(IReadOnlyList<string> old, int from, Func<string, bool> exists)
    {
        for (int k = 0; from + k < old.Count || from - k >= 0; k++)
        {
            if (from + k < old.Count && exists(old[from + k])) return old[from + k];
            if (from - k >= 0 && exists(old[from - k])) return old[from - k];
        }
        return null;
    }

    // Panoramas et formats inconnus bornés pour garder des lignes lisibles.
    static double Ratio(double r) => double.IsFinite(r) && r > 0 ? Math.Clamp(r, 0.4, 3) : 1;

    static PhotoRow Make(Month m, List<int> line, double h) =>
        new(line.Select(i => new Cell(m.Ids[i], Ratio(m.Ratios[i]) * h, m.Colors[i], m.Badges?[i])).ToArray(), h);

    /// Décalage horaire d'une photo à cette date (« UTC+9 », « Asia/Tokyo »…) ; celui de ce PC si Immich ne le connaît pas.
    public static TimeSpan OffsetOf(string? zone, DateTime local)
    {
        zone = zone?.Trim() ?? "";
        if (Regex.Match(zone, @"^(?:UTC|GMT)?([+-])(\d{1,2})(?::?(\d{2}))?$") is { Success: true } m)
        {
            var t = new TimeSpan(int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0, 0);
            if (t <= TimeSpan.FromHours(14)) return m.Groups[1].Value == "-" ? -t : t;
        }
        return (zone.Length > 0 && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var known) ? known : TimeZoneInfo.Local).GetUtcOffset(local);
    }

    /// Marque et modèle, sans répéter la marque quand le modèle la contient déjà (« Canon » + « Canon EOS R6 »).
    public static string? Camera(string? make, string? model)
    {
        make = make?.Trim() ?? "";
        model = model?.Trim() ?? "";
        var brand = make.Split(' ')[0]; // « NIKON CORPORATION » + « NIKON D750 »
        var all = brand.Length > 0 && model.StartsWith(brand, StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}".Trim();
        return all.Length > 0 ? all : null;
    }

    /// Durée d'une vidéo en millisecondes → « 0:12 » ou « 1:02:03 ».
    public static string? Duration(bool isImage, double? ms)
    {
        if (isImage || ms is not double d) return null;
        var t = TimeSpan.FromMilliseconds(d);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
