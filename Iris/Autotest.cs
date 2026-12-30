using System.Diagnostics;

namespace Iris;

/// Vérification automatique des appels au serveur, en lecture seule (rien n'est modifié dans Immich).
/// Lancement : Iris.exe --autotest ; résultat dans autotest.log, à côté de erreurs.log.
static class Autotest
{
    public static async Task RunAsync()
    {
        var lines = new List<string> { $"Autotest Iris {Nouveautes.Version} du {DateTime.Now:yyyy-MM-dd HH:mm:ss}" };
        int ok = 0, ko = 0;
        async Task Check(string name, Func<Task<string>> test)
        {
            var sw = Stopwatch.StartNew();
            try { var r = await test(); ok++; lines.Add($"OK    {name} ({sw.ElapsedMilliseconds} ms) : {r}"); }
            catch (Exception ex) { ko++; lines.Add($"ÉCHEC {name} ({sw.ElapsedMilliseconds} ms) : {ex.GetType().Name} {ex.Message}"); }
        }

        var api = Immich.Resume();
        if (api is null) lines.Add("ÉCHEC pas de session enregistrée");
        else
        {
            await Check("connexion", async () => { await api.ConnectAsync(); return api.Url; });
            Bucket[] buckets = [];
            await Check("frise : mois", async () => { buckets = await api.BucketsAsync("visibility=timeline"); return $"{buckets.Length} mois, {buckets.Sum(b => b.Count)} éléments"; });
            await Check("frise : 1er mois", async () => (await api.BucketAsync("visibility=timeline", buckets[0].TimeBucket)).Id.Length + " éléments");
            await Check("frise : ordre ancien", async () => (await api.BucketsAsync("visibility=timeline&order=asc"))[0].TimeBucket);
            await Check("favoris", async () => (await api.BucketsAsync("isFavorite=true&visibility=timeline")).Sum(b => b.Count) + " favoris");
            await Check("archive", async () => (await api.BucketsAsync("visibility=archive")).Sum(b => b.Count) + " archivés");
            await Check("corbeille", async () => (await api.BucketsAsync("isTrashed=true")).Sum(b => b.Count) + " à la corbeille");
            Asset[] cities = [];
            await Check("lieux", async () => { cities = await api.CitiesAsync(); return $"{cities.Length} villes : " + string.Join(", ", cities.Take(5).Select(c => c.ExifInfo?.City)); });
            string[] makes = [];
            await Check("appareils", async () => { makes = await api.SuggestionsAsync("camera-make"); return string.Join(", ", makes.Take(5)); });
            await Check("villes (suggestions)", async () => (await api.SuggestionsAsync("city")).Length + " villes");
            List<Person> people = [];
            await Check("personnes", async () => { people = await api.PeopleAsync(); return $"{people.Count} visages, {people.Count(p => p.Name.Length > 0)} nommés"; });
            await Check("albums", async () => (await api.AlbumsAsync()).Length + " albums");
            await Check("souvenirs", async () => (await api.MemoriesAsync()).Length + " souvenirs");
            await Check("statistiques", async () => (await api.StatisticsAsync()).Total + " au total");

            async Task Search(string name, SearchQuery q) => await Check("recherche " + name, async () => (await api.SearchAsync(q)).Length + " résultats");
            await Search("contexte « plage »", new("plage"));
            await Search("nom du fichier « IMG »", new("IMG", Mode: "originalFileName"));
            await Search("nom du fichier « PXL »", new("PXL", Mode: "originalFileName"));
            await Search("description « a »", new("a", Mode: "description"));
            await Search("texte dans l'image « la »", new("la", Mode: "ocr"));
            await Search("chemin « 2024 »", new("2024", Mode: "originalPath"));
            await Search("vidéos seules", new("", Type: "VIDEO"));
            await Search("année dernière", new("", From: new DateTimeOffset(DateTime.Now.Year - 1, 1, 1, 0, 0, 0, TimeSpan.Zero), To: new DateTimeOffset(DateTime.Now.Year - 1, 12, 31, 0, 0, 0, TimeSpan.Zero)));
            var city = cities.Select(c => c.ExifInfo?.City).FirstOrDefault(c => c is { Length: > 0 });
            if (city is not null)
            {
                await Search($"ville {city}", new("", City: city));
                await Search($"ville {city} + photos", new("", City: city, Type: "IMAGE"));
                await Search($"contexte « mer » à {city}", new("mer", City: city));
            }
            if (makes.Length > 0) await Search($"appareil {makes[0]}", new("", Make: makes[0]));
            if (people.FirstOrDefault(p => p.Name.Length > 0) is { } who) await Search($"personne {who.Name}", new("", PersonId: who.Id));
            await Search("sans rien (filtres effacés)", new(""));

            // 1.6 / 1.7 : lectures seulement
            await Check("importations (par date d'arrivée)", async () =>
            {
                var b = await api.BucketsAsync("visibility=timeline&orderBy=createdAt");
                return $"{b.Length} mois, le plus récent : {b.FirstOrDefault()?.TimeBucket}";
            });
            await Check("partages", async () => (await api.SharedLinksAsync()).Length + " liens");
            await Check("étiquettes : nombre et image", async () =>
            {
                var tags = await api.TagsAsync();
                if (tags.Length == 0) return "aucune étiquette";
                var f = new Dictionary<string, object>(Immich.Library()) { ["tagIds"] = new { all = new[] { tags[0].Id } } };
                return $"{tags.Length} étiquettes ; « {tags[0].Value} » : {await api.CountAsync(f)} photos, image {(await api.FilterAsync(f, max: 1)).FirstOrDefault()?.Id is not null}";
            });
            await Check("vidéos (filtre)", async () => (await api.FilterAsync(new(Immich.Library()) { ["type"] = new { eq = "VIDEO" } }, max: 50)).Length + " (50 au plus)");
            await Check("photos animées", async () => (await api.FilterAsync(new(Immich.Library()) { ["isMotion"] = new { eq = true } }, max: 50)).Length + " (50 au plus)");
            await Check("gros fichiers", async () =>
            {
                var big = await api.FilterAsync(Immich.Library(), order: "fileSizeInBytes", max: 3, exif: true);
                return string.Join(", ", big.Select(a => $"{a.OriginalFileName} {(a.ExifInfo?.FileSizeInByte ?? 0) / 1048576} Mo"));
            });
            await Check("place du disque", async () => { var d = await api.StorageAsync(); return $"{d.DiskAvailable} libres sur {d.DiskSize}"; });
            await Check("carte", async () => (await api.MapMarkersAsync()).Length + " photos géolocalisées");
            await Check("lieux « Lyon »", async () => (await api.PlacesAsync("Lyon")).Length + " lieux");
            await Check("dossier verrouillé : état", async () => { var st = await api.AuthStatusAsync(); return $"code créé : {st.PinCode}, ouvert : {st.IsElevated}"; });
            await Check("dossier verrouillé sans code (refus attendu)", async () =>
            {
                try { var b = await api.BucketsAsync("visibility=locked"); return $"ACCESSIBLE sans code ({b.Length} mois)"; }
                catch (Exception ex) { return "refusé : " + ex.GetType().Name + " " + (ex as HttpRequestException)?.StatusCode; }
            });
            var anyPhoto = (await api.FilterAsync(new(Immich.Library()) { ["type"] = new { eq = "IMAGE" } }, max: 1)).FirstOrDefault();
            if (anyPhoto is not null)
            {
                await Check("retouches (lecture)", async () => (await api.EditsAsync(anyPhoto.Id)).Count + " retouche(s)");
                await Check("aperçu sans retouche", async () => (await api.ImageAsync(anyPhoto.Id, "preview", default, original: true)).Length / 1024 + " Ko");
                await Check("orientation EXIF lue", async () => { var a = await api.AssetAsync(anyPhoto.Id); return $"{a.ExifInfo?.ExifImageWidth}×{a.ExifInfo?.ExifImageHeight}, orientation « {a.ExifInfo?.Orientation} »"; });
                await Check("photos qui ressemblent", async () => { var s = await api.SimilarAsync(anyPhoto.Id); return $"{s.Length} photos, la 1re est la même : {s.FirstOrDefault()?.Id == anyPhoto.Id}"; });
            }

            // 1.9 : lire le texte (lectures seulement ; on ne note que des nombres, jamais le texte lu)
            await Check("serveur : OCR et recherche intelligente", async () =>
            {
                var f = await api.JsonAsync("server/features");
                return $"OCR {f.GetProperty("ocr")}, recherche intelligente {f.GetProperty("smartSearch")}";
            });
            await Check("modèles d'Immich (compte administrateur)", async () =>
            {
                try
                {
                    var ml = (await api.JsonAsync("system-config")).GetProperty("machineLearning");
                    return $"recherche : {ml.GetProperty("clip").GetProperty("modelName")}, OCR : {ml.GetProperty("ocr").GetProperty("modelName")}";
                }
                catch (HttpRequestException e) { return "illisible (" + e.StatusCode + ")"; }
            });
            Asset? withText = null;
            try { withText = (await api.SearchAsync(new("la", Mode: "ocr"))).FirstOrDefault(a => a.Type == "IMAGE"); }
            catch (Exception ex) { lines.Add("(pas de photo avec du texte : " + ex.Message + ")"); }
            if (withText is not null)
            {
                await Check("texte lu par Immich", async () => (await api.OcrAsync(withText.Id)).Length + " lignes");
                await Check("texte lu par Windows (sur ce PC)", async () =>
                {
                    var chrono = Stopwatch.StartNew();
                    var z = await Lecture.LocalAsync(await api.ImageAsync(withText.Id, "preview", default));
                    return $"{z.Count} lignes en {chrono.ElapsedMilliseconds} ms";
                });
            }
        }
        lines.Add($"Bilan : {ok} OK, {ko} échec(s)");
        Directory.CreateDirectory(Immich.DataDir);
        File.WriteAllLines(Path.Combine(Immich.DataDir, "autotest.log"), lines);
    }
}
