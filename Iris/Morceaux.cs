using System.Net;

namespace Iris;

/// Un fichier du serveur lu par morceaux, pour le lecteur vidéo : une demande « à partir de tel octet » qu'on lit
/// à la suite, refaite quand on saute ailleurs, et quelques Mo gardés en mémoire. Vérifié par le projet Iris.Verif.
sealed class Morceaux : IDisposable
{
    public const int Block = 1 << 19;  // 512 Ko
    const int Kept = 16;               // 8 Mo au plus

    readonly Func<long, CancellationToken, Task<HttpResponseMessage>> get;
    readonly CancellationTokenSource closed = new();
    readonly SemaphoreSlim gate = new(1);
    readonly LinkedList<(long Index, byte[] Data)> cache = new(); // le dernier utilisé en tête
    HttpResponseMessage? response;
    Stream? body;
    long at; // position dans le fichier de ce qui va être lu dans « body »

    public long Size { get; private set; }
    public string Type { get; private set; } = "video/mp4";

    Morceaux(Func<long, CancellationToken, Task<HttpResponseMessage>> get) => this.get = get;

    public static async Task<Morceaux> OpenAsync(Func<long, CancellationToken, Task<HttpResponseMessage>> get, CancellationToken ct)
    {
        var m = new Morceaux(get);
        try
        {
            using var slow = CancellationTokenSource.CreateLinkedTokenSource(ct);
            slow.CancelAfter(TimeSpan.FromSeconds(30));
            await m.RequestAsync(0, slow.Token);
            var content = m.response!.Content.Headers;
            m.Size = content.ContentRange?.Length ?? content.ContentLength ?? throw new HttpIOException(HttpRequestError.InvalidResponse, Tr("taille inconnue", "unknown size"));
            if (content.ContentType?.MediaType is { } type && type.StartsWith("video/")) m.Type = type;
            return m;
        }
        catch { m.Dispose(); throw; }
    }

    async Task RequestAsync(long from, CancellationToken ct)
    {
        Drop();
        response = await get(from, ct);
        // 200 au lieu de 206 : le serveur renvoie tout depuis le début.
        at = response.StatusCode == HttpStatusCode.PartialContent ? response.Content.Headers.ContentRange?.From ?? from : 0;
        body = await response.Content.ReadAsStreamAsync(ct);
    }

    void Drop()
    {
        response?.Dispose();
        response = null;
        body = null;
    }

    /// Remplit « into » à partir de « position » ; rend le nombre d'octets (moins seulement à la fin du fichier).
    public async Task<int> ReadAsync(long position, Memory<byte> into, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, closed.Token);
        await gate.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            var done = 0;
            while (done < into.Length && position + done < Size)
            {
                var p = position + done;
                var data = await BlockAsync(p / Block, stop.Token).ConfigureAwait(false);
                var offset = (int)(p % Block);
                var n = Math.Min(into.Length - done, data.Length - offset);
                if (n <= 0) break;
                data.AsMemory(offset, n).CopyTo(into[done..]);
                done += n;
            }
            return done;
        }
        finally
        {
            gate.Release();
            Tidy();
        }
    }

    async Task<byte[]> BlockAsync(long index, CancellationToken ct)
    {
        for (var node = cache.First; node is not null; node = node.Next)
            if (node.Value.Index == index)
            {
                cache.Remove(node);
                cache.AddFirst(node);
                return node.Value.Data;
            }
        var start = index * Block;
        var data = new byte[Math.Min(Block, Size - start)];
        for (var again = false; ; again = true)
        {
            // Plus de 30 s sans réponse (longue pause, coupure) : on redemande une fois.
            using var slow = CancellationTokenSource.CreateLinkedTokenSource(ct);
            slow.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                // Un petit saut en avant se lit et se jette ; sinon nouvelle demande au bon endroit.
                if (body is null || start < at || start - at > 2 * Block) await RequestAsync(start, slow.Token).ConfigureAwait(false);
                var skip = new byte[1 << 16];
                while (at < start)
                {
                    var n = await body!.ReadAsync(skip.AsMemory(0, (int)Math.Min(skip.Length, start - at)), slow.Token).ConfigureAwait(false);
                    if (n == 0) throw new IOException(Tr("vidéo coupée", "video cut off"));
                    at += n;
                }
                await body!.ReadExactlyAsync(data, slow.Token).ConfigureAwait(false);
                at += data.Length;
                break;
            }
            catch (Exception e) when (!ct.IsCancellationRequested && !again && e is IOException or HttpRequestException or OperationCanceledException) { Drop(); }
            catch { Drop(); throw; } // la demande est restée au milieu d'un morceau : on ne s'y fie plus
        }
        cache.AddFirst((index, data));
        if (cache.Count > Kept) cache.RemoveLast();
        return data;
    }

    /// Arrête tout, sans attendre : la lecture en cours est annulée et ferme elle-même sa demande.
    public void Dispose()
    {
        closed.Cancel();
        Tidy();
    }

    // Fermée et plus personne ne lit : la demande au serveur est lâchée.
    void Tidy()
    {
        if (!gate.Wait(0)) return;
        if (closed.IsCancellationRequested) Drop();
        gate.Release();
    }
}
