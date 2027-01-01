using Iris;

int fails = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "OK    " : "ÉCHEC ") + what); if (!ok) fails++; }

Langue.En = true;
Check(Pays.Name("Japan") == "Japan", "pays en anglais");
Check(Frise.MonthTitle("2026-12-01") == "December 2026" && Tr("un", "one") == "one", "titre du mois en anglais");
Check(Tr(0, "photo", "photos", "photo", "photos") == "photos" && Tr(1, "photo", "photos", "photo", "photos") == "photo", "pluriel anglais");
Langue.En = false;
Check(Tr(0, "photo", "photos", "photo", "photos") == "photo" && Tr(2, "photo", "photos", "photo", "photos") == "photos", "pluriel français");
Check(Frise.MonthTitle("2026-12-01") == "Décembre 2026", "titre du mois");
Check(Frise.MonthTitle("1994-06-01T00:00:00.000Z") == "Juin 1994", "titre du mois, ancien format de date");

// ThumbHash : clair (l = 63, p = q = 32) → presque blanc ; sombre (l = 0) → noir ; absent → gris.
string Hash(int l, int p, int q) { int h = l | p << 6 | q << 12; return Convert.ToBase64String([(byte)h, (byte)(h >> 8), (byte)(h >> 16), 0, 0]); }
var white = Frise.AverageColor(Hash(63, 32, 32));
Check((white >> 16) > 240 && (white >> 8 & 255) > 240 && (white & 255) > 240, "couleur moyenne claire");
Check(Frise.AverageColor(Hash(0, 32, 32)) < 0x080808, "couleur moyenne sombre");
Check(Frise.AverageColor(null) == 0x808080 && Frise.AverageColor("pas du base64!") == 0x808080, "couleur par défaut");

// Frise : 2 mois de formats variés, largeur 1000, cible 220, écart 3.
var rnd = new Random(1);
Month M(string t, int n) => new(t, Enumerable.Range(0, n).Select(i => t + i).ToArray(),
    Enumerable.Range(0, n).Select(_ => new[] { 1.5, 0.75, 1.0, 1.78, 0.0, double.NaN, 9.0 }[rnd.Next(7)]).ToArray(),
    new uint[n], new string?[n]);
var months = new[] { M("a", 57), M("b", 3) };
var rows = Frise.Layout(months, 1000, 220, 3);
var photos = rows.OfType<PhotoRow>().ToList();
Check(rows.OfType<HeaderRow>().Count() == 2, "un titre par mois");
Check(photos.SelectMany(r => r.Cells).Select(c => c.Id).SequenceEqual(months.SelectMany(m => m.Ids)), "chaque photo une fois, dans l'ordre");
var full = photos.Where(r => r.RowHeight < 220).ToList();
Check(full.Count > 0 && full.All(r => Math.Abs(r.Cells.Sum(c => c.Width) + 3 * (r.Cells.Length - 1) - 1000) < 0.01), "lignes pleines justifiées à la largeur");
Check(photos.All(r => r.RowHeight > 50 && r.RowHeight <= 220), "hauteurs de ligne raisonnables");

Check(Frise.Duration(false, 12_400) == "0:12" && Frise.Duration(false, 3_723_000) == "1:02:03" && Frise.Duration(true, 5000) is null, "durée des vidéos");

// Garder la photo du haut quand la frise se recharge.
Check(Frise.RowAt([0, 64, 200], 63) == 0 && Frise.RowAt([0, 64, 200], 64) == 1 && Frise.RowAt([0, 64, 200], 999) == 2 && Frise.RowAt([0, 64, 200], -5) == 0, "ligne à une hauteur");
string[] old = ["a", "b", "c", "d"];
Check(Frise.Nearest(old, 1, _ => true) == "b" && Frise.Nearest(old, 1, x => x != "b") == "c" && Frise.Nearest(old, 3, x => x == "a") == "a" && Frise.Nearest(old, 1, _ => false) is null, "photo du haut disparue : sa voisine");

// Vérification automatique : ne redemander que les mois changés.
Check(Frise.Same([("12", 5), ("11", 3), ("10", 2)], [("2027-01", 1), ("12", 4), ("11", 3), ("10", 2)]).SequenceEqual([-1, -1, 1, 2]), "mois gardés : mêmes date et nombre");
Check(Frise.Same([("12", 5), ("11", 3)], [("12", 6), ("11", 2)]).SequenceEqual([-1, -1]) && Frise.Same([], [("12", 5)]).SequenceEqual([-1]), "une photo de plus et une de moins : les deux mois sont vus");

// Fichiers d'état : remplacés d'un coup ; une écriture ratée laisse l'ancien entier.
var dir = Directory.CreateTempSubdirectory("iris-verif").FullName;
var state = Path.Combine(dir, "etat.json");
Fichiers.Write(state, "ancien, bien plus long");
Fichiers.Write(state, "été");
Check(File.ReadAllText(state) == "été" && File.ReadAllBytes(state).Length == 5 && Directory.GetFiles(dir).Length == 1, "fichier d'état remplacé, sans reste");
Fichiers.Write(state, "trop tard", () => false);
var failed = false;
using (File.Open(state, FileMode.Open, FileAccess.Read, FileShare.Read))
    try { Fichiers.Write(state, "nouveau"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
Check(failed && File.ReadAllText(state) == "été" && Directory.GetFiles(dir).Length == 1, "écriture ratée ou annulée : l'ancien reste entier");
Parallel.For(0, 40, i => Fichiers.Write(state, new string((char)('a' + i % 26), 5000)));
Check(File.ReadAllText(state) is { Length: 5000 } t5 && t5.Distinct().Count() == 1 && Directory.GetFiles(dir).Length == 1, "écritures en même temps : une seule, entière");
Directory.Delete(dir, true);

// Changer la date garde le fuseau de la photo.
var noel = new DateTime(2025, 12, 25, 10, 0, 0);
var ete = new DateTime(2025, 7, 14, 10, 0, 0);
Check(Frise.OffsetOf("UTC+9", noel) == TimeSpan.FromHours(9) && Frise.OffsetOf("UTC-3:30", noel) == new TimeSpan(-3, -30, 0) && Frise.OffsetOf("+05:45", noel) == new TimeSpan(5, 45, 0), "fuseau écrit en heures");
Check(Frise.OffsetOf("Asia/Tokyo", noel) == TimeSpan.FromHours(9) && Frise.OffsetOf("Europe/Paris", ete) == TimeSpan.FromHours(2) && Frise.OffsetOf("Europe/Paris", noel) == TimeSpan.FromHours(1) && Frise.OffsetOf("UTC", ete) == TimeSpan.Zero, "fuseau par son nom, heure d'été comprise");
Check(Frise.OffsetOf(null, noel) == TimeZoneInfo.Local.GetUtcOffset(noel) && Frise.OffsetOf("n'importe quoi", noel) == TimeZoneInfo.Local.GetUtcOffset(noel), "fuseau inconnu : celui du PC");

// Appareil et pays, tels qu'on les lit dans les informations.
Check(Frise.Camera("Canon", "Canon EOS R6") == "Canon EOS R6" && Frise.Camera("NIKON CORPORATION", "NIKON D750") == "NIKON D750", "marque pas répétée");
Check(Frise.Camera("SONY", "ILCE-7M4") == "SONY ILCE-7M4" && Frise.Camera("Google", null) == "Google" && Frise.Camera(null, "X100") == "X100" && Frise.Camera(null, " ") is null, "marque et modèle");
Check(Pays.Name("Japan") == "Japon" && Pays.Name("United States of America") == "États-Unis" && Pays.Name("Russian Federation") == "Russie", "pays en français");
Check(Pays.Name("France") == "France" && Pays.Name("Atlantide") == "Atlantide" && Pays.Name(null) is null, "pays inconnu ou identique : tel quel");

// Adresse du serveur telle qu'on la tape.
Check(Adresse.Clean("nas.local:2283") == "http://nas.local:2283" && Adresse.Clean(" NAS:2283/ ") == "http://NAS:2283" && Adresse.Clean("192.168.1.10:2283") == "http://192.168.1.10:2283", "adresse de la maison : http");
Check(Adresse.Clean("localhost:2283/api") == "http://localhost:2283" && Adresse.Clean("[fd00::1]:2283") == "http://[fd00::1]:2283" && Adresse.Clean("immich.fritz.box") == "http://immich.fritz.box", "autres adresses de la maison");
Check(Adresse.Clean("photos.exemple.fr") == "https://photos.exemple.fr" && Adresse.Clean("4photos.fr") == "https://4photos.fr" && Adresse.Clean("http://photos.exemple.fr") == "http://photos.exemple.fr", "adresse publique : https, sauf si on écrit http");
Check(Adresse.Clean("  ") is null && Adresse.Clean("ftp://nas") is null && Adresse.Clean("pas une adresse") is null, "adresse illisible");

// Maison ou non, http permis ou non, réponse d'Immich ou d'un portail.
Check(Adresse.IsHome("http://192.168.1.10:2283") && Adresse.IsHome("http://nas.local") && !Adresse.IsHome("http://photos.exemple.fr"), "adresse de maison ou publique");
string[] mine = ["maison"];
Check(Adresse.Allowed("https", false, null, mine) && Adresse.Allowed("http", true, null, mine) && Adresse.Allowed("http", false, "maison", mine), "envoi permis : https, ce PC, réseau reconnu");
Check(!Adresse.Allowed("http", false, "hotel", mine) && !Adresse.Allowed("http", false, null, mine) && !Adresse.Allowed("http", false, "", [""]), "envoi refusé : réseau inconnu ou sans nom");
Check(Adresse.IsPong("{\"res\":\"pong\"}") && !Adresse.IsPong("<html>Bienvenue à l'hôtel</html>") && !Adresse.IsPong("{}") && !Adresse.IsPong("[\"pong\"]") && !Adresse.IsPong("{\"res\":1}"), "réponse du ping : Immich seulement");

// Vidéo par morceaux, avec un faux serveur qui comprend les demandes partielles (206) ou non (200).
var file = new byte[3 * Morceaux.Block + 1234];
rnd.NextBytes(file);
foreach (var partial in new[] { true, false })
{
    var requests = 0;
    using var video = await Morceaux.OpenAsync((from, _) =>
    {
        requests++;
        var res = new HttpResponseMessage(partial ? System.Net.HttpStatusCode.PartialContent : System.Net.HttpStatusCode.OK)
            { Content = new ByteArrayContent(partial ? file[(int)from..] : file) };
        if (partial) res.Content.Headers.ContentRange = new(from, file.Length - 1, file.Length);
        return Task.FromResult(res);
    }, default);
    var good = video.Size == file.Length;
    foreach (var (at, count) in new[] { (0, 100), (50, Morceaux.Block), (3 * Morceaux.Block, 5000), (10, 100), (2 * Morceaux.Block - 7, 20), (file.Length - 5, 50) })
    {
        var into = new byte[count];
        var n = await video.ReadAsync(at, into, default);
        good &= n == Math.Min(count, file.Length - at) && into.AsSpan(0, n).SequenceEqual(file.AsSpan(at, n));
    }
    Check(good && requests <= 3, partial ? "vidéo par morceaux, avec sauts" : "vidéo : serveur qui renvoie tout (200)");
}

Console.WriteLine(fails == 0 ? "Tout est bon." : $"{fails} vérification(s) en échec.");
return fails;
