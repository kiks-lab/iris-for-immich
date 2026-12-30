using System.Net;

namespace Iris;

/// L'adresse d'un serveur, telle qu'on la tape. Vérifié par le projet Iris.Verif.
public static class Adresse
{
    // Les noms donnés par une box ou un réseau de maison : jamais une adresse publique, et presque toujours sans https.
    static readonly string[] HomeNames = [".local", ".lan", ".home", ".internal", ".localdomain", ".localhost", ".home.arpa", ".fritz.box"];

    /// Adresse tapée → adresse propre : « 192.168.1.10:2283 » et « nas.local:2283 » → http://…, « photos.exemple.fr » → https://…
    /// null si elle est vide ou illisible.
    public static string? Clean(string text)
    {
        var s = text.Trim().TrimEnd('/');
        if (s.EndsWith("/api", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        if (s.Length == 0) return null;
        if (!s.Contains("://")) s = (IsHome(s) ? "http://" : "https://") + s;
        return Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") ? s : null;
    }

    /// La décision : https toujours ; http seulement vers ce PC ou par un réseau reconnu.
    public static bool Allowed(string scheme, bool thisPc, string? network, ICollection<string> trusted) =>
        scheme == "https" || thisPc || (network is { Length: > 0 } && trusted.Contains(network));

    /// Vraiment la réponse d'Immich à « ping », pas la page d'un portail d'hôtel.
    public static bool IsPong(string body)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(body);
            return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && json.RootElement.TryGetProperty("res", out var res) && res.ValueKind == System.Text.Json.JsonValueKind.String && res.GetString() == "pong";
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    // Chiffres (192.168.1.10, [fd00::1]), nom sans point (« nas », « localhost ») ou nom de maison (« nas.local »).
    public static bool IsHome(string typed) =>
        Uri.TryCreate("http://" + (typed.Contains("://") ? typed[(typed.IndexOf("://") + 3)..] : typed), UriKind.Absolute, out var u)
        && (IPAddress.TryParse(u.Host, out _) || !u.Host.Contains('.') || HomeNames.Any(n => u.Host.EndsWith(n, StringComparison.OrdinalIgnoreCase)));
}
