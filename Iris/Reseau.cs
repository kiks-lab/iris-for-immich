using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Windows.Networking.Connectivity;

namespace Iris;

/// Network : null = pas de chemin vers l'hôte (hors ligne) ; "" = réseau que Windows ne sait pas nommer.
readonly record struct Verdict(bool Ok, string? Network);

/// En http (sans chiffrement), rien ne part vers un réseau Windows que l'utilisateur n'a pas reconnu comme le sien.
static class Reseau
{
    static readonly ConcurrentDictionary<string, (int Turn, Verdict Verdict)> known = new(); // pour ne pas ralentir les vignettes
    static readonly HashSet<string> trusted = new(Immich.SavedNetworks());
    static int turn;

    /// Change à chaque changement de réseau (ou de confiance) : l'adresse est alors rechoisie et les connexions refaites.
    public static int Turn => Volatile.Read(ref turn);

    static Reseau()
    {
        NetworkChange.NetworkAddressChanged += (_, _) => Changed();
        try { NetworkInformation.NetworkStatusChanged += _ => Changed(); }
        catch (Exception ex) { Log.Write(ex); }
    }

    static void Changed()
    {
        Interlocked.Increment(ref turn);
        known.Clear();
    }

    public static string[] Networks { get { lock (trusted) return [.. trusted]; } }

    public static void Trust(string network)
    {
        if (network.Length == 0) return;
        lock (trusted) trusted.Add(network);
        Immich.SaveNetworks();
        Changed();
    }

    public static void Forget()
    {
        lock (trusted) trusted.Clear();
        Immich.SaveNetworks();
        Changed();
    }

    /// Peut-on envoyer à cette adresse, là, maintenant ? N'envoie rien.
    public static async Task<Verdict> CheckAsync(Uri url)
    {
        if (url.Scheme == Uri.UriSchemeHttps) return new(true, null);
        var host = url.IdnHost;
        while (true)
        {
            var at = Turn;
            if (known.TryGetValue(host, out var k) && k.Turn == at) return k.Verdict;
            var verdict = await Task.Run(async () => // DNS et Windows : jamais sur le fil de l'écran
            {
                var worst = new Verdict(false, null);
                try
                {
                    foreach (var ip in await Dns.GetHostAddressesAsync(host))
                    {
                        try
                        {
                            // UDP « Connect » : n'envoie rien, dit seulement par quelle adresse de ce PC on passerait.
                            using var probe = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                            probe.Connect(ip, 9);
                            var v = Judge(ip, ((IPEndPoint)probe.LocalEndPoint!).Address);
                            if (v.Ok) return v;
                            if (worst.Network is null or "") worst = v;
                        }
                        catch (SocketException) { } // pas de chemin vers cette adresse-là
                    }
                }
                catch (Exception e) when (e is SocketException or ArgumentException) { } // nom introuvable
                return worst;
            });
            if (at != Turn) continue; // le réseau a changé pendant la question : on la repose
            if (verdict.Network is not null || verdict.Ok) known[host] = (at, verdict);
            return verdict;
        }
    }

    // La destination, et l'adresse de ce PC par laquelle on passe : boucle locale, ou le réseau Windows de cette carte.
    static Verdict Judge(IPAddress to, IPAddress from)
    {
        static byte[] B(IPAddress a) => (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).GetAddressBytes(); // sans le numéro de carte IPv6
        var here = IPAddress.IsLoopback(to) || B(to).SequenceEqual(B(from));
        string? network = null;
        try
        {
            foreach (var name in NetworkInformation.GetHostNames())
            {
                if (name.IPInformation?.NetworkAdapter is not { } adapter || !IPAddress.TryParse(name.CanonicalName, out var ip)) continue;
                if (B(ip).SequenceEqual(B(to))) here = true; // c'est ce PC
                if (B(ip).SequenceEqual(B(from))) network = adapter.NetworkItem?.NetworkId.ToString();
            }
        }
        catch (Exception ex) { Log.Write(ex); } // Windows ne dit rien : pas de confiance
        if (network is null && !here && !NetworkInterface.GetIsNetworkAvailable()) return new(false, null); // câble débranché, Wi-Fi coupé
        lock (trusted) return new(Adresse.Allowed("http", here, network, trusted), network ?? "");
    }

    /// Le seul moyen de parler au serveur : aucune redirection suivie, et en http la garde vérifie avant chaque envoi.
    public static HttpClient Client(string url, TimeSpan timeout)
    {
        var secure = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var net = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = secure }; // en http, pas de relais
        if (!secure) net.ConnectCallback = ConnectAsync;
        return new HttpClient(new Guard(net)) { Timeout = timeout };
    }

    // Chaque nouvelle connexion en http est revérifiée sur le chemin vraiment pris, avant le premier octet.
    static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        Exception? failed = null;
        foreach (var ip in await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct))
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(ip, context.DnsEndPoint.Port, ct);
                var from = ((IPEndPoint)socket.LocalEndPoint!).Address;
                var v = await Task.Run(() => Judge(ip, from), ct);
                if (v.Ok) return new NetworkStream(socket, ownsSocket: true);
                failed = v.Network is null ? new OfflineException() : new OfflineException(Why(v.Network));
            }
            catch (SocketException e) { failed = e; }
            catch { socket.Dispose(); throw; }
            socket.Dispose();
        }
        throw failed ?? new SocketException((int)SocketError.HostNotFound);
    }

    /// Pourquoi rien n'est parti sur ce réseau ("" : Windows ne sait pas le nommer, on ne peut donc pas le retenir).
    public static string Why(string network) => network.Length == 0 ? Tr("Windows ne reconnaît pas ce réseau : Iris n'envoie rien sans chiffrement.", "Windows doesn't recognise this network: Iris sends nothing without encryption.")
        : Tr("Réseau inconnu : Iris n'envoie rien sans chiffrement. Si tu es chez toi, fais confiance à ce réseau.", "Unknown network: Iris sends nothing without encryption. If you are at home, trust this network.");

    sealed class Guard(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var v = await CheckAsync(request.RequestUri!).WaitAsync(ct);
            if (!v.Ok) throw v.Network is null ? new OfflineException() : new OfflineException(Why(v.Network)); // traité comme une coupure
            return await base.SendAsync(request, ct);
        }
    }
}
