using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Windows.Security.Credentials;

namespace Iris;

public record Bucket(string TimeBucket, int Count);
public record BucketAssets(string[] Id, double[] Ratio, string?[] Thumbhash, bool[] IsImage, double?[] Duration, bool[]? IsFavorite = null);
public record Exif(string? Make, string? Model, string? LensModel, double? FNumber, double? FocalLength, double? Iso,
    string? ExposureTime, double? ExifImageWidth, double? ExifImageHeight, long? FileSizeInByte,
    string? City, string? State, string? Country, string? Description, double? Latitude, double? Longitude, string? TimeZone,
    string? Orientation = null);
public record PersonLite(string Id, string Name);
public record Asset(string Id, string Type, string LocalDateTime, string OriginalFileName, bool IsFavorite,
    bool IsTrashed, string Visibility, double? Width, double? Height, string? Thumbhash, Exif? ExifInfo, PersonLite[]? People,
    double? Duration, // durée en millisecondes (vidéos)
    string? CreatedAt = null); // arrivée sur le serveur
public record AlbumMember(string Id, string? Email);
public record AlbumUser(AlbumMember User, string Role); // owner, editor ou viewer
public record Album(string Id, string AlbumName, int AssetCount, string? AlbumThumbnailAssetId, string? StartDate,
    string? Description = null, AlbumUser[]? AlbumUsers = null)
{
    /// Ma place dans l'album ; null : pas dit par le serveur, l'album est alors traité comme le mien (c'est lui qui tranche).
    public AlbumUser? Me => AlbumUsers?.FirstOrDefault(u => string.Equals(u.User.Email, Immich.Current?.Email, StringComparison.OrdinalIgnoreCase));
    public bool IsMine => Me is null or { Role: "owner" };
    public bool CanEdit => IsMine || Me!.Role == "editor";
}
/// Une clé API du compte ; son secret n'est donné qu'à la création.
public record ApiKey(string Id, string Name, string CreatedAt, string[] Permissions);
record NewApiKey(string Secret);
record TrashCount(int Count);
public record Person(string Id, string Name, bool IsHidden);
public record PeoplePage(Person[] People, bool? HasNextPage);
record ServerVersion(int Major, int Minor, int Patch);
public record Duplicate(string DuplicateId, Asset[] Assets, string[]? SuggestedKeepAssetIds);
public record AssetStats(int Images, int Videos, int Total);
public record MemoryData(int? Year);
public record Memory(string Id, string Type, MemoryData? Data, Asset[] Assets);
record SharedLink(string Key);
record BulkResult(string Id, bool Success, string? Error = null);
record CheckResult(string Id, string Action, string? AssetId, bool IsTrashed = false);
record CheckResponse(CheckResult[] Results);
record UploadResult(string Status, string Id);
record SearchPage(Asset[] Items, string? NextCursor);
record SearchResult(SearchPage Assets);
/// Une recherche : du texte libre (recherche intelligente) et/ou des filtres. Null = filtre non utilisé.
public record SearchQuery(string Text, string? PersonId = null, string? City = null, DateTimeOffset? From = null,
    DateTimeOffset? To = null, string? Make = null, string? Ocr = null, string? Type = null, string Mode = "smart")
{
    public bool IsEmpty => Text.Length == 0 && PersonId is null && City is null && From is null && To is null && Make is null && Ocr is null && Type is null;
}
record LoginResult(string AccessToken);
public record MapMarker(string Id, double Lat, double Lon, string? City, string? Country);
public record Place(string Name, double Latitude, double Longitude, string? Admin1Name, string? Admin2Name);
public record ServerStorage(string DiskSize, string DiskUse, string DiskAvailable, double DiskUsagePercentage);
public record Tag(string Id, string Name, string Value);
/// Une ligne de texte lue par Immich dans une photo (OCR) : ses 4 coins, en fractions de l'image (0 à 1).
public record OcrBox(string Text, double X1, double Y1, double X2, double Y2, double X3, double Y3, double X4, double Y4);
/// Une retouche d'Immich 3.x : crop (x, y, width, height), rotate (angle) ou mirror (axis).
public record EditStep(string Action, JsonElement Parameters);
record EditsResponse(EditStep[] Edits);
record SearchCount(int Total);
public record AuthStatus(bool PinCode, bool Password, bool IsElevated, string? PinExpiresAt);
/// Un lien de partage d'Immich (page Partages).
public record SharedLinkInfo(string Id, string Key, string Type, string? Description, string? Password, string? ExpiresAt,
    string CreatedAt, Asset[]? Assets, Album? Album, bool AllowDownload, bool AllowUpload, string? Slug);
/// Choix faits avant de créer un lien. Details : lieu, date et appareil visibles, et téléchargement permis.
public record ShareOptions(string? Password, DateTimeOffset? Expires, bool Details);
record Saved(string[] Urls, string Email, string[]? Networks = null); // Networks : réseaux de confiance

/// Ce qu'Iris demande au serveur Immich (API 3.x). Seuls les appels utiles sont écrits à la main.
public sealed class Immich
{
    public static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Iris");
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly string SavedFile = Path.Combine(DataDir, "reglages.json");
    const string Vault = "Iris";

    /// La session ouverte (une seule à la fois).
    public static Immich? Current { get; private set; }

    readonly string[] urls;
    readonly string token;
    public string Email { get; private set; } = "";
    public string Url => http?.BaseAddress!.ToString().TrimEnd('/')[..^4] ?? urls[0];
    public IReadOnlyList<string> Urls => urls;
    /// Reconnaît le compte (une autre personne, ou un autre serveur, ne reprend pas l'état du précédent).
    public string Account => Email + " " + urls[^1];
    static bool IsHome(string url) => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
    public string Version { get; private set; } = "";
    // Un HttpClient ne change plus d'adresse après sa 1re demande : on en refait un quand l'adresse change.
    HttpClient? http, slow; // slow : gros fichiers (vidéos), sans limite courte
    Task? connecting;
    int usedTurn; // l'état du réseau quand l'adresse a été choisie
    /// L'adresse de la maison a été écartée au dernier choix : réseau inconnu.
    public bool Skipped { get; private set; }
    /// Après chaque choix d'adresse : le réseau inconnu (null s'il n'y en a pas), et si une autre adresse répond.
    public static event Action<string?, bool>? NetworkChosen;
    readonly object connectLock = new();
    readonly SemaphoreSlim thumbSlots = new(8);
    int major = 3;

    Immich(string[] urls, string token)
    {
        this.urls = urls;
        this.token = token;
    }

    void Use(string url, int turn)
    {
        var address = new Uri(url + "/api/");
        if (http?.BaseAddress == address && usedTurn == turn) return;
        // Réseau changé : clients neufs, sans les connexions d'avant. Les demandes en cours finissent sur les anciens.
        HttpClient Client(TimeSpan timeout)
        {
            var c = Reseau.Client(url, timeout);
            c.BaseAddress = address;
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return c;
        }
        slow = Client(TimeSpan.FromHours(2));
        http = Client(TimeSpan.FromSeconds(60));
        usedTurn = turn;
    }

    /// Le client à utiliser ; choisit d'abord l'adresse si ce n'est pas encore fait, ou si le réseau a changé.
    async Task<HttpClient> Http()
    {
        if (http is null || usedTurn != Reseau.Turn) await ConnectAsync();
        return http!;
    }

    async Task<HttpClient> Slow()
    {
        if (slow is null || usedTurn != Reseau.Turn) await ConnectAsync();
        return slow!;
    }

    /// La première adresse où Immich répond, dans l'ordre donné (la maison avant l'adresse publique).
    /// En http sur un réseau inconnu : même pas contactée. Moved : l'adresse vers laquelle une redirection renvoie.
    static async Task<(string? Url, string? Unknown, string? Moved)> FirstReachableAsync(IEnumerable<string> candidates)
    {
        string? unknown = null, moved = null;
        foreach (var u in candidates)
        {
            try
            {
                var v = await Reseau.CheckAsync(new Uri(u)).WaitAsync(TimeSpan.FromSeconds(3));
                if (!v.Ok) { unknown ??= v.Network; continue; }
                using var ping = Reseau.Client(u, TimeSpan.FromSeconds(3));
                ping.MaxResponseContentBufferSize = 4096;
                using var res = await ping.GetAsync(u + "/api/server/ping");
                if (res.IsSuccessStatusCode && Adresse.IsPong(await res.Content.ReadAsStringAsync())) return (u, unknown, null);
                if (res.Headers.Location is { IsAbsoluteUri: true, Scheme: "https" } to) moved = to.GetLeftPart(UriPartial.Authority);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OfflineException or TimeoutException or UriFormatException) { }
        }
        return (null, unknown, moved);
    }

    static string Silent(string? unknown, string? moved) =>
        moved is not null ? Tr($"Cette adresse renvoie vers {moved} : écris cette adresse-là, avec « https:// ».", $"This address redirects to {moved}: type that address instead, with “https://”.")
        : unknown is not null ? Tr("Rien n'a été envoyé : cette adresse n'est pas chiffrée et ce réseau n'est pas de confiance.", "Nothing was sent: this address is not encrypted and this network is not trusted.")
        : Tr("Aucun serveur ne répond à cette adresse. Vérifie l'adresse et le réseau.", "No server answers at this address. Check the address and the network.");

    /// null si Immich répond à cette adresse ; sinon ce qui ne va pas.
    public static async Task<string?> ProblemAsync(string url) =>
        await FirstReachableAsync([url]) is var (found, unknown, moved) && found is null ? Silent(unknown, moved) : null;

    /// Remplace l'adresse de la maison (http://…, essayée en premier) et garde les adresses publiques.
    /// Prise en compte au prochain démarrage. Faux s'il ne resterait aucune adresse.
    public static bool SaveHome(string? home)
    {
        var c = Current!;
        string[] kept = [.. new[] { home }.OfType<string>(), .. c.urls.Where(u => !IsHome(u) && u != home)];
        if (kept.Length == 0) return false;
        Save(kept, c.Email);
        return true;
    }

    static void Save(string[] urls, string email) =>
        Fichiers.Write(SavedFile, JsonSerializer.Serialize(new Saved(urls, email, Reseau.Networks), Json));

    static Saved? ReadSaved()
    {
        try { return JsonSerializer.Deserialize<Saved>(File.ReadAllText(SavedFile), Json); }
        catch (Exception) { return null; } // pas de fichier, ou abîmé
    }

    internal static string[] SavedNetworks() => ReadSaved()?.Networks ?? [];

    /// Note les réseaux de confiance (sans fichier, ils seront écrits à la connexion).
    internal static void SaveNetworks()
    {
        try { if (ReadSaved() is { } s) Save(s.Urls, s.Email); }
        catch (Exception ex) { Log.Write(ex); }
    }

    public static async Task<Immich> LoginAsync(string[] urls, string email, string password)
    {
        var (url, unknown, moved) = await FirstReachableAsync(urls);
        if (url is null) throw new IrisException(Silent(unknown, moved));
        var turn = Reseau.Turn;
        using var http = Reseau.Client(url, TimeSpan.FromSeconds(30)); // la garde revérifie avant le mot de passe
        using var res = await http.PostAsJsonAsync(url + "/api/auth/login", new { email, password });
        if (res.StatusCode == HttpStatusCode.Unauthorized)
            throw new IrisException(Tr("E-mail ou mot de passe incorrect.", "Wrong email or password."));
        if (!res.IsSuccessStatusCode)
            throw new IrisException(Tr($"Le serveur a refusé la connexion (erreur {(int)res.StatusCode}).", $"The server refused the sign-in (error {(int)res.StatusCode})."));
        var token = (await res.Content.ReadFromJsonAsync<LoginResult>(Json))!.AccessToken;

        // Le jeton va dans le coffre de Windows ; le fichier ne garde que les adresses et l'e-mail.
        Directory.CreateDirectory(DataDir);
        Save(urls, email);
        new PasswordVault().Add(new PasswordCredential(Vault, email, token));
        Current = new Immich(urls, token) { Email = email };
        Current.Use(url, turn);
        await Traces.BelongToAsync(Current.Account);
        return Current;
    }

    /// Reprend la session enregistrée, ou null s'il faut se connecter.
    public static Immich? Resume()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(SavedFile), Json)!;
            var cred = new PasswordVault().Retrieve(Vault, saved.Email);
            cred.RetrievePassword();
            return Current = new Immich(saved.Urls, cred.Password) { Email = saved.Email };
        }
        catch { return null; } // pas de fichier, fichier abîmé ou jeton absent : on repasse par la connexion
    }

    /// La dernière connexion (adresses et e-mail), pour remplir la page de connexion quand la session a expiré ;
    /// null la première fois, et après « Se déconnecter ».
    public static (string Home, string Public, string Email)? Remembered()
    {
        try
        {
            var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(SavedFile), Json)!;
            return s.Urls.Length == 1 && !IsHome(s.Urls[0]) ? ("", s.Urls[0], s.Email) : (s.Urls[0], s.Urls.ElementAtOrDefault(1) ?? "", s.Email);
        }
        catch (Exception) { return null; }
    }

    /// Session expirée : son jeton ne sert plus à rien, mais l'adresse et l'e-mail restent (Remembered).
    public static void Expire()
    {
        Current = null;
        var vault = new PasswordVault();
        try { foreach (var c in vault.FindAllByResource(Vault)) vault.Remove(c); } catch { } // coffre vide : lève une erreur
    }

    /// Déconnexion : plus rien de ce compte.
    public static void Forget()
    {
        Expire();
        File.Delete(SavedFile);
        Reseau.Forget();
        Fichiers.Delete(Path.Combine(DataDir, "frise.json"));
    }

    /// Ferme la session sur le serveur : son jeton ne marche plus. Sans insister si le serveur ne répond pas.
    public async Task LogoutAsync()
    {
        try { await SendAsync(HttpMethod.Post, "auth/logout", null).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception) { }
    }

    /// Choisit l'adresse qui répond (à refaire si le réseau change). Plusieurs demandes en même temps partagent le même essai.
    public Task ConnectAsync()
    {
        lock (connectLock) return connecting is { IsCompleted: false } ? connecting : connecting = FindServerAsync();
    }

    async Task FindServerAsync()
    {
        var turn = Reseau.Turn;
        var (url, unknown, _) = await FirstReachableAsync(urls);
        Skipped = unknown is not null;
        NetworkChosen?.Invoke(unknown, url is not null);
        if (url is null) throw unknown is null ? new OfflineException() : new OfflineException(Reseau.Why(unknown));
        Use(url, turn);
        if (Version.Length > 0) return;
        var v = (await Get<ServerVersion>("server/version", http!))!; // pas Http() : il attendrait ce choix-ci
        major = v.Major;
        Version = $"{v.Major}.{v.Minor}.{v.Patch}";
    }

    // query : filtres de la frise, ex. « visibility=timeline », « albumId=… », « isTrashed=true ».
    public async Task<Bucket[]> BucketsAsync(string query) =>
        (await Get<Bucket[]>("timeline/buckets?" + query))!;

    public async Task<BucketAssets> BucketAsync(string query, string timeBucket) =>
        (await Get<BucketAssets>($"timeline/bucket?{query}&timeBucket={Uri.EscapeDataString(timeBucket)}"))!;

    /// Tous les identifiants d'une frise (ex. « albumId=… »).
    public async Task<List<string>> IdsAsync(string query)
    {
        var all = new List<string>();
        foreach (var b in await BucketsAsync(query)) all.AddRange((await BucketAsync(query, b.TimeBucket)).Id);
        return all;
    }

    public async Task<Asset> AssetAsync(string id) => (await Get<Asset>("assets/" + id))!;

    async Task<T?> Get<T>(string path, HttpClient? client = null)
    {
        using var res = await (client ?? await Http()).GetAsync(path);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpiredException();
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<T>(Json);
    }

    /// Une demande dont la réponse ne sert pas.
    async Task SendAsync(HttpMethod method, string path, object? body)
    {
        using var res = await AnswerAsync(method, path, body);
    }

    async Task<T> SendJsonAsync<T>(HttpMethod method, string path, object? body)
    {
        using var res = await AnswerAsync(method, path, body);
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }

    // La réponse acceptée par le serveur : à celui qui la reçoit de la fermer.
    async Task<HttpResponseMessage> AnswerAsync(HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        var res = await (await Http()).SendAsync(request);
        if (res.IsSuccessStatusCode) return res;
        res.Dispose();
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpiredException();
        throw new IrisException(Tr($"Le serveur a refusé l'opération (erreur {(int)res.StatusCode}).", $"The server refused the operation (error {(int)res.StatusCode})."));
    }

    // Immich 4.0 remplace les PUT de mise à jour par des PATCH.
    HttpMethod Update => major >= 4 ? HttpMethod.Patch : HttpMethod.Put;

    // ---- Photos : favori, archive, corbeille ----
    public Task SetFavoriteAsync(IEnumerable<string> ids, bool value) => SendAsync(Update, "assets", new { ids, isFavorite = value });
    public Task SetVisibilityAsync(IEnumerable<string> ids, string visibility) => SendAsync(Update, "assets", new { ids, visibility });
    public Task TrashAsync(IEnumerable<string> ids) => SendAsync(HttpMethod.Delete, "assets", new { ids, force = false });
    public Task RestoreAsync(IEnumerable<string> ids) => SendAsync(HttpMethod.Post, "trash/restore/assets", new { ids });

    /// Tout ce qui est à la corbeille revient dans la photothèque.
    public Task RestoreAllAsync() => SendAsync(HttpMethod.Post, "trash/restore", null);

    /// Efface pour de bon tout ce qui est à la corbeille (dossier verrouillé compris) ; rend le nombre d'éléments. Irréversible.
    public async Task<int> EmptyTrashAsync() =>
        (await SendJsonAsync<TrashCount>(HttpMethod.Post, "trash/empty", null)).Count;

    public Task SetDescriptionAsync(string id, string text) => SendAsync(Update, "assets/" + id, new { description = text });

    // ---- Serveur (page Paramètres) ----
    public async Task<Dictionary<string, bool>> FeaturesAsync() => (await Get<Dictionary<string, bool>>("server/features"))!;
    public async Task<AssetStats> StatisticsAsync() => (await Get<AssetStats>("assets/statistics"))!;

    // ---- Albums ----
    public async Task<Album[]> AlbumsOfAsync(string assetId) => (await Get<Album[]>("albums?assetId=" + assetId))!;
    public async Task<Album[]> AlbumsAsync() => (await Get<Album[]>("albums"))!;
    public async Task<Album> CreateAlbumAsync(string name, IEnumerable<string> ids) =>
        await SendJsonAsync<Album>(HttpMethod.Post, "albums", new { albumName = name, assetIds = ids });
    public async Task<Album> AlbumAsync(string id) => (await Get<Album>("albums/" + id))!;
    /// changes : albumName, description, albumThumbnailAssetId. (Ici, Immich 3 veut déjà PATCH.)
    public Task EditAlbumAsync(string id, object changes) => SendAsync(HttpMethod.Patch, "albums/" + id, changes);
    /// L'album seulement : ses photos restent.
    public Task DeleteAlbumAsync(string id) => SendAsync(HttpMethod.Delete, "albums/" + id, null);
    public Task LeaveAlbumAsync(string id, string me) => SendAsync(HttpMethod.Delete, $"albums/{id}/user/{me}", null);
    /// Renvoie les photos refusées par Immich (celles déjà dans l'album ne comptent pas) : à vérifier avant de retirer quoi que ce soit ailleurs.
    public async Task<string[]> AddToAlbumAsync(string albumId, IEnumerable<string> ids) =>
        [.. (await SendJsonAsync<BulkResult[]>(HttpMethod.Put, $"albums/{albumId}/assets", new { ids })).Where(r => !r.Success && r.Error != "duplicate").Select(r => r.Id)];
    public Task RemoveFromAlbumAsync(string albumId, IEnumerable<string> ids) => SendAsync(HttpMethod.Delete, $"albums/{albumId}/assets", new { ids });

    // ---- Personnes ----
    /// hidden : seulement les personnes masquées, au lieu des autres.
    public async Task<List<Person>> PeopleAsync(bool hidden = false)
    {
        var all = new List<Person>();
        for (int page = 1; ; page++)
        {
            var p = (await Get<PeoplePage>($"people?withHidden={(hidden ? "true&isHidden=true" : "false")}&size=500&page={page}"))!;
            all.AddRange(p.People.Where(x => x.IsHidden == hidden));
            if (p.HasNextPage != true || p.People.Length == 0) return all;
        }
    }
    public Task RenamePersonAsync(string id, string name) => SendAsync(Update, "people/" + id, new { name });
    public Task HidePersonAsync(string id, bool hidden) => SendAsync(Update, "people/" + id, new { isHidden = hidden });
    /// Fusionne « from » dans « into » : les visages de « from » passent à « into ».
    public Task MergePersonAsync(string into, string from) => SendAsync(HttpMethod.Post, $"people/{into}/merge", new { ids = new[] { from } });

    // ---- Envoi et export ----

    /// Parmi ces fichiers (clé → empreinte SHA-1), ceux que le serveur a déjà (clé → identifiant de la photo, et si elle est à la corbeille).
    public async Task<Dictionary<string, (string? Id, bool Trashed)>> AlreadyOnServerAsync(IReadOnlyDictionary<string, string> sha1ByKey)
    {
        var body = await SendJsonAsync<CheckResponse>(HttpMethod.Post, "assets/bulk-upload-check",
            new { assets = sha1ByKey.Select(kv => new { id = kv.Key, checksum = kv.Value }) });
        return body.Results.Where(r => r.Action == "reject").ToDictionary(r => r.Id, r => (r.AssetId, r.IsTrashed));
    }

    /// Envoie un fichier ; renvoie (false, id) si le serveur l'avait déjà, et l'identifiant de la photo.
    public async Task<(bool Sent, string Id)> UploadAsync(string path, CancellationToken ct)
    {
        var file = new FileInfo(path);
        var created = file.CreationTimeUtc < file.LastWriteTimeUtc ? file.CreationTimeUtc : file.LastWriteTimeUtc;
        await using var stream = file.OpenRead();
        using var form = new MultipartFormDataContent
        {
            { new StreamContent(stream), "assetData", file.Name },
            { new StringContent(created.ToString("o")), "fileCreatedAt" },
            { new StringContent(file.LastWriteTimeUtc.ToString("o")), "fileModifiedAt" },
            { new StringContent(file.Name), "filename" },
        };
        using var res = await (await Slow()).PostAsync("assets", form, ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpiredException();
        if (res.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            throw new IrisException(urls.Any(IsHome)
                ? Tr("Plus de 100 Mo : l'adresse publique refuse les fichiers aussi gros. Envoie-le quand le PC est à la maison.", "Over 100 MB: the public address refuses files this large. Upload it when the PC is at home.")
                : Tr("Plus de 100 Mo : l'adresse publique refuse les fichiers aussi gros. Ajoute l'adresse de la maison dans Paramètres → Compte et serveur.", "Over 100 MB: the public address refuses files this large. Add your home address in Settings → Account and server."));
        if (!res.IsSuccessStatusCode) throw new IrisException(Tr($"Refusé par le serveur (erreur {(int)res.StatusCode}).", $"Refused by the server (error {(int)res.StatusCode})."));
        var result = (await res.Content.ReadFromJsonAsync<UploadResult>(Json, ct))!;
        return (result.Status != "duplicate", result.Id);
    }

    /// Télécharge une photo en pleine qualité (avec ses retouches, s'il y en a) dans un dossier ; renvoie le chemin du fichier.
    /// progress : la part reçue, de 0 à 1.
    public async Task<string> DownloadOriginalAsync(string id, string folder, CancellationToken ct, IProgress<double>? progress = null)
    {
        var asset = await AssetAsync(id);
        var name = Path.GetFileName(asset.OriginalFileName); // le nom vient du serveur : on garde seulement le nom
        using var res = await (await Slow()).GetAsync($"assets/{id}/original?edited=true", HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        // Une photo .heic retouchée devient un .jpg : l'extension suit le fichier vraiment reçu.
        if (Path.GetExtension(res.Content.Headers.ContentDisposition is { } d ? (d.FileNameStar ?? d.FileName)?.Trim('"') : null) is { Length: > 1 } ext
            && !ext.Equals(Path.GetExtension(name), StringComparison.OrdinalIgnoreCase)) name = Path.GetFileName(Path.ChangeExtension(name, ext));
        var target = Path.Combine(folder, name);
        for (int n = 2; File.Exists(target); n++)
            target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        var part = target + ".part"; // fichier complet seulement une fois fini : pas d'original à moitié dans le cache
        try
        {
            await using var src = await res.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(part);
            await CopyAsync(src, dst, res.Content.Headers.ContentLength, progress, ct);
        }
        catch (Exception)
        {
            File.Delete(part); // coupé ou arrêté : rien à moitié dans le dossier
            throw;
        }
        try
        {
            // Le fichier porte la date de la photo, pas celle du jour.
            var taken = Dialogs.LocalTime(asset.LocalDateTime).DateTime;
            File.SetCreationTime(part, taken);
            File.SetLastWriteTime(part, taken);
        }
        catch (Exception) { } // date inconnue, ou trop ancienne pour Windows
        File.Move(part, target);
        return target;
    }

    static async Task CopyAsync(Stream src, Stream dst, long? size, IProgress<double>? progress, CancellationToken ct)
    {
        var buffer = new byte[1 << 17];
        long got = 0, told = 0;
        int n;
        while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            got += n;
            if (size is not > 0 || got - told < size / 100) continue; // au plus 100 nouvelles par fichier
            told = got;
            progress?.Report((double)got / size.Value);
        }
    }

    /// La photo en pleine qualité, en mémoire seulement (dossier verrouillé).
    public async Task<byte[]> OriginalAsync(string id, CancellationToken ct) =>
        await (await Slow()).GetByteArrayAsync($"assets/{id}/original?edited=true", ct);

    // ---- Partage ----

    /// Crée un lien public et renvoie son adresse, sur l'adresse publique si elle existe.
    public Task<string> ShareLinkAsync(IEnumerable<string> ids, ShareOptions o) =>
        CreateLinkAsync(new() { ["type"] = "INDIVIDUAL", ["assetIds"] = ids }, o);

    /// Lien vers tout un album.
    public Task<string> ShareAlbumAsync(string albumId, ShareOptions o) =>
        CreateLinkAsync(new() { ["type"] = "ALBUM", ["albumId"] = albumId }, o);

    async Task<string> CreateLinkAsync(Dictionary<string, object> body, ShareOptions o)
    {
        body["allowUpload"] = false; // sans ce champ, Immich laisse les visiteurs envoyer des fichiers
        body["allowDownload"] = body["showMetadata"] = o.Details;
        // Pas de champ à null : le serveur refuse « password: null ».
        if (!string.IsNullOrEmpty(o.Password)) body["password"] = o.Password;
        if (o.Expires is { } e) body["expiresAt"] = e.UtcDateTime.ToString("o");
        return ShareUrl((await SendJsonAsync<SharedLink>(HttpMethod.Post, "shared-links", body)).Key, null);
    }

    // ---- Recherche et souvenirs ----

    /// Recherche intelligente (texte libre) ou par filtres seuls ; les 250 premiers résultats.
    public async Task<Asset[]> SearchAsync(SearchQuery q)
    {
        var filter = Library();
        if (q.PersonId is not null) filter["personIds"] = new { all = new[] { q.PersonId } };
        if (q.City is not null) filter["city"] = new { eq = q.City };
        if (q.Make is not null) filter["make"] = new { eq = q.Make };
        if (q.Ocr is not null) filter["ocr"] = new { matches = q.Ocr };
        if (q.Type is not null) filter["type"] = new { eq = q.Type };
        if (q.From is not null || q.To is not null)
        {
            var taken = new Dictionary<string, string>();
            // Jours entiers : le calendrier de Windows ajoute l'heure qu'il est au jour choisi.
            if (q.From is { } f) taken["gte"] = new DateTimeOffset(f.Date).UtcDateTime.ToString("o");
            if (q.To is { } t) taken["lte"] = new DateTimeOffset(t.Date.AddDays(1)).UtcDateTime.AddTicks(-1).ToString("o");
            filter["takenAt"] = taken;
        }
        // Modes comme sur le site d'Immich : contexte (intelligente), nom du fichier, description, chemin, texte (OCR).
        var smart = q.Text.Length > 0 && q.Mode == "smart";
        if (q.Text.Length > 0 && !smart)
        {
            if (q.Mode == "ocr") filter["ocr"] = new { matches = q.Text };
            else filter[q.Mode] = new { like = $"%{q.Text}%" }; // originalFileName, description, originalPath
        }
        if (smart) // classée par pertinence : les 250 meilleures suffisent
            return (await SendJsonAsync<SearchResult>(HttpMethod.Post, "search/smart", new { query = q.Text, language = En ? "en" : "fr", size = 250, filter })).Assets.Items;
        return await FilterAsync(filter);
    }

    /// Recherche par filtres d'Immich 3.2+ (ex. { city = { eq = "Lyon" } }), page par page jusqu'à max résultats.
    /// order : fileCreatedAt (date de prise) ou fileSizeInBytes (taille), du plus grand au plus petit.
    public async Task<Asset[]> FilterAsync(Dictionary<string, object> filter, string order = "fileCreatedAt", int max = 5000, bool exif = false)
    {
        var all = new List<Asset>();
        string? cursor = null;
        do
        {
            var size = Math.Min(1000, max - all.Count);
            var orderBy = new { field = order, direction = "desc" };
            object body = cursor is null ? new { size, orderBy, filter, withExif = exif } : new { size, orderBy, filter, withExif = exif, cursor };
            var page = (await SendJsonAsync<SearchResult>(HttpMethod.Post, "search/metadata", body)).Assets;
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        } while (cursor is not null && all.Count < max);
        return all.ToArray();
    }

    /// Photothèque et archive (pas la corbeille ni le dossier verrouillé) : base des filtres.
    /// La corbeille est à écarter ici : la recherche par filtres d'Immich 3.2+ la rend aussi si on ne dit rien.
    public static Dictionary<string, object> Library() => new()
    {
        ["visibility"] = new { @in = new[] { "timeline", "archive" } },
        ["trashedAt"] = new { eq = (string?)null },
    };

    /// Photos au hasard (« Mélanger »).
    public async Task<Asset[]> RandomAsync(int size) =>
        await SendJsonAsync<Asset[]>(HttpMethod.Post, "search/random", new { size });

    /// Les photos qui ressemblent à celle-ci (recherche intelligente d'Immich partie d'une photo), la plus proche d'abord.
    public async Task<Asset[]> SimilarAsync(string id) =>
        (await SendJsonAsync<SearchResult>(HttpMethod.Post, "search/smart", new { queryAssetId = id, size = 250, filter = Library() })).Assets.Items;

    /// Le texte qu'Immich a lu dans la photo (vide tant que son OCR n'est pas passé dessus).
    public async Task<OcrBox[]> OcrAsync(string id) => await Get<OcrBox[]>($"assets/{id}/ocr") ?? [];

    /// Une réponse brute du serveur (pour le test automatique).
    public async Task<JsonElement> JsonAsync(string path) => await Get<JsonElement>(path);

    /// Les étiquettes (tags) du compte.
    public async Task<Tag[]> TagsAsync() => (await Get<Tag[]>("tags"))!;

    /// Chaque photo géolocalisée : son identifiant et sa position (page Carte).
    public async Task<MapMarker[]> MapMarkersAsync() => (await Get<MapMarker[]>("map/markers?isArchived=false"))!;

    /// Lieux connus d'Immich dont le nom commence par ce texte (pour corriger le lieu d'une photo).
    public async Task<Place[]> PlacesAsync(string name) => (await Get<Place[]>("search/places?name=" + Uri.EscapeDataString(name)))!;

    /// Place sur le disque du serveur.
    public async Task<ServerStorage> StorageAsync() => (await Get<ServerStorage>("server/storage"))!;

    /// Fusion officielle des doublons : Immich reporte les infos des copies (albums, favori…) sur les photos gardées,
    /// puis met les copies à la corbeille.
    public Task ResolveDuplicatesAsync(IEnumerable<(string Group, string[] Keep, string[] Trash)> groups) =>
        SendAsync(HttpMethod.Post, "duplicates/resolve",
            new { groups = groups.Select(g => new { duplicateId = g.Group, keepAssetIds = g.Keep, trashAssetIds = g.Trash }) });

    /// Date et heure de prise de vue, à l'heure de l'endroit : chaque photo garde son fuseau.
    public async Task SetDateAsync(IReadOnlyCollection<string> ids, DateTime local)
    {
        var offsets = new System.Collections.Concurrent.ConcurrentDictionary<string, TimeSpan>();
        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (id, _) =>
            offsets[id] = Frise.OffsetOf((await AssetAsync(id)).ExifInfo?.TimeZone, local));
        foreach (var same in offsets.GroupBy(o => o.Value, o => o.Key))
            await SendAsync(Update, "assets", new { ids = same.ToArray(),
                dateTimeOriginal = new DateTimeOffset(local, same.Key).ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture) });
    }

    /// Lieu de prise de vue.
    public Task SetLocationAsync(IEnumerable<string> ids, double latitude, double longitude) =>
        SendAsync(Update, "assets", new { ids, latitude, longitude });

    /// Nombre de photos qui répondent à un filtre (sans les télécharger).
    public async Task<int> CountAsync(Dictionary<string, object> filter) =>
        (await SendJsonAsync<SearchCount>(HttpMethod.Post, "search/statistics", new { filter })).Total;

    // ---- Dossier verrouillé ----
    public async Task<AuthStatus> AuthStatusAsync() => (await Get<AuthStatus>("auth/status"))!;

    /// Choisit le code du dossier verrouillé (la première fois).
    public async Task SetupPinAsync(string pin)
    {
        using var res = await (await Http()).PostAsJsonAsync("auth/pin-code", new { pinCode = pin });
        if (!res.IsSuccessStatusCode) throw new IrisException(Tr($"Code refusé par le serveur (erreur {(int)res.StatusCode}) : il faut 6 chiffres.", $"PIN refused by the server (error {(int)res.StatusCode}): it must be 6 digits."));
    }

    /// Faux si le code est faux (sans déconnecter Iris : un mauvais code n'est pas une session expirée).
    public async Task<bool> TryUnlockAsync(string pin)
    {
        using var res = await (await Http()).PostAsJsonAsync("auth/session/unlock", new { pinCode = pin });
        return res.IsSuccessStatusCode;
    }

    public Task LockAsync() => SendAsync(HttpMethod.Post, "auth/session/lock", null);

    // ---- Étiquettes ----
    public Task DeleteTagAsync(string id) => SendAsync(HttpMethod.Delete, "tags/" + id, null);
    /// Crée les étiquettes qui manquent et les renvoie toutes.
    public async Task<Tag[]> UpsertTagsAsync(IEnumerable<string> names) =>
        await SendJsonAsync<Tag[]>(HttpMethod.Put, "tags", new { tags = names });
    public Task TagAssetsAsync(IEnumerable<string> tagIds, IEnumerable<string> assetIds) =>
        SendAsync(HttpMethod.Put, "tags/assets", new { tagIds, assetIds });

    // ---- Clés API ----
    public async Task<ApiKey[]> ApiKeysAsync() => (await Get<ApiKey[]>("api-keys"))!;
    /// Crée une clé et rend son secret.
    public async Task<string> CreateApiKeyAsync(string name, string[] permissions) =>
        (await SendJsonAsync<NewApiKey>(HttpMethod.Post, "api-keys", new { name, permissions })).Secret;
    public Task EditApiKeyAsync(string id, string name, string[] permissions) => SendAsync(Update, "api-keys/" + id, new { name, permissions });
    public Task DeleteApiKeyAsync(string id) => SendAsync(HttpMethod.Delete, "api-keys/" + id, null);

    // ---- Liens de partage ----
    public async Task<SharedLinkInfo[]> SharedLinksAsync() => (await Get<SharedLinkInfo[]>("shared-links"))!;
    public Task DeleteSharedLinkAsync(string id) => SendAsync(HttpMethod.Delete, "shared-links/" + id, null);
    public Task EditSharedLinkAsync(string id, Dictionary<string, object?> changes) => SendAsync(HttpMethod.Patch, "shared-links/" + id, changes);

    /// Adresse publique d'un lien (sur l'adresse publique si elle existe).
    public string ShareUrl(string key, string? slug)
    {
        var site = urls.FirstOrDefault(u => u.StartsWith("https://")) ?? Url;
        return slug is { Length: > 0 } ? $"{site}/s/{slug}" : $"{site}/share/{key}";
    }

    // ---- Retouches (Immich 3.x, sans toucher à l'original) ----
    public async Task<List<EditStep>> EditsAsync(string id) => [.. (await Get<EditsResponse>($"assets/{id}/edits"))!.Edits];
    public Task SetEditsAsync(string id, IEnumerable<object> edits) => SendAsync(HttpMethod.Put, $"assets/{id}/edits", new { edits });
    public Task ClearEditsAsync(string id) => SendAsync(HttpMethod.Delete, $"assets/{id}/edits", null);

    /// Les groupes de photos semblables (détection des doublons d'Immich).
    public async Task<Duplicate[]> DuplicatesAsync() => (await Get<Duplicate[]>("duplicates"))!;

    /// Une photo par ville connue (page « Lieux »).
    public async Task<Asset[]> CitiesAsync() => (await Get<Asset[]>("search/cities"))!;

    /// Valeurs connues d'un champ (ex. « camera-make » : les marques d'appareils).
    public async Task<string[]> SuggestionsAsync(string type) => (await Get<string[]>("search/suggestions?type=" + type))!;

    /// Les souvenirs du jour (« Il y a 3 ans »).
    public async Task<Memory[]> MemoriesAsync() =>
        (await Get<Memory[]>("memories?for=" + DateTime.Now.ToString("yyyy-MM-dd")))!; // Immich 3.4 : une date simple

    /// Vignette d'une photo (webp ~250 px) ou d'un visage, 8 téléchargements à la fois au plus.
    public async Task<byte[]> ThumbnailAsync(string id, bool face, CancellationToken ct)
    {
        await thumbSlots.WaitAsync(ct);
        try { return await (await Http()).GetByteArrayAsync(face ? $"people/{id}/thumbnail" : $"assets/{id}/thumbnail?size=thumbnail&edited=true", ct); }
        finally { thumbSlots.Release(); }
    }

    /// Image en grand : « preview » (1440 px) ou « fullsize ». original : sans les retouches (pour l'éditeur).
    /// Sans « edited=true », Immich renvoie toujours la photo d'avant les retouches.
    public async Task<byte[]> ImageAsync(string id, string size, CancellationToken ct, bool original = false) =>
        await (await Http()).GetByteArrayAsync($"assets/{id}/thumbnail?size={size}&edited={(original ? "false" : "true")}", ct);

    /// Un morceau de vidéo, à partir de cet octet (le jeton reste dans l'en-tête, jamais dans l'adresse).
    public async Task<HttpResponseMessage> VideoAsync(string id, long from, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"assets/{id}/video/playback") { Headers = { Range = new RangeHeaderValue(from, null) } };
        var res = await (await Slow()).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.IsSuccessStatusCode) return res;
        res.Dispose();
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpiredException();
        throw new HttpRequestException("vidéo refusée", null, res.StatusCode);
    }
}

public class IrisException(string message) : Exception(message);
public class SessionExpiredException() : IrisException(Tr("La session a expiré : reconnecte-toi.", "Your session has expired: sign in again."));
public class OfflineException(string? message = null) : IrisException(message ?? Tr("Le serveur ne répond pas. Vérifie le réseau.", "The server is not responding. Check the network."));

/// Ce qu'Iris garde sur le PC à propos des photos d'un compte : vignettes, originaux, « vues récemment », frise.
static class Traces
{
    static readonly string OwnerFile = Path.Combine(Immich.DataDir, "compte.txt");

    /// Les traces présentes sont à ce compte ; celles d'un autre compte sont effacées d'abord.
    public static async Task BelongToAsync(string account)
    {
        try
        {
            if (File.Exists(OwnerFile) && File.ReadAllText(OwnerFile) != account) await ClearAsync();
            Directory.CreateDirectory(Immich.DataDir);
            Fichiers.Write(OwnerFile, account);
        }
        catch (Exception ex) { Log.Write(ex); }
    }

    public static async Task ClearAsync()
    {
        Thumbs.Reset();
        Recents.Clear();
        await Task.Run(() =>
        {
            foreach (var dir in new[] { Thumbs.Dir, MapView.TileDir, Path.Combine(Immich.DataDir, "collages") })
                try { Directory.Delete(dir, true); } catch (Exception) { } // déjà vide
            Transfer.ClearOriginals();
            foreach (var file in new[] { OwnerFile, Path.Combine(Immich.DataDir, "frise.json") })
                try { Fichiers.Delete(file); } catch (Exception) { } // déjà absent
        });
    }
}

static class Erreur
{
    /// Le serveur est injoignable ou la liaison a été coupée (à distinguer d'un refus du serveur).
    public static bool IsNetwork(Exception ex) => ex is OfflineException or HttpRequestException { StatusCode: null } or HttpIOException or TaskCanceledException;

    /// Le message d'une erreur, dans la langue d'Iris (ceux de .NET sont en anglais).
    public static string Text(Exception ex) => ex switch
    {
        IrisException => ex.Message,
        HttpRequestException { StatusCode: { } code } => Tr($"Le serveur a refusé la demande (erreur {(int)code}).", $"The server refused the request (error {(int)code})."),
        HttpRequestException or HttpIOException or TaskCanceledException => Tr("Le serveur ne répond pas. Vérifie le réseau.", "The server is not responding. Check the network."),
        UnauthorizedAccessException => Tr("Windows refuse l'accès au fichier ou au dossier.", "Windows denies access to the file or folder."),
        FileNotFoundException or DirectoryNotFoundException => Tr("Le fichier n'est plus là.", "The file is no longer there."),
        IOException { HResult: unchecked((int)0x80070070) } => Tr("Le disque est plein.", "The disk is full."),
        IOException { HResult: unchecked((int)0x80070020) } => Tr("Le fichier est utilisé par une autre appli.", "The file is being used by another app."),
        _ => ex.Message,
    };
}
