using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace Iris;

/// Les morceaux d'une vidéo, présentés au lecteur de Windows comme un fichier où l'on peut avancer et reculer.
/// Le fermer ne ferme pas la vidéo : c'est la visionneuse qui le fait.
sealed partial class VideoStream(Morceaux video) : IRandomAccessStream
{
    ulong position;

    public bool CanRead => true;
    public bool CanWrite => false;
    public ulong Position => position;
    public ulong Size { get => (ulong)video.Size; set => throw new NotSupportedException(); }
    public void Seek(ulong to) => position = to;
    public IRandomAccessStream CloneStream() => new VideoStream(video);
    public IInputStream GetInputStreamAt(ulong at) => new VideoStream(video) { position = at };
    public IOutputStream GetOutputStreamAt(ulong at) => throw new NotSupportedException();

    public IAsyncOperationWithProgress<IBuffer, uint> ReadAsync(IBuffer buffer, uint count, InputStreamOptions options)
    {
        var from = position;
        var wanted = (int)Math.Min(Math.Min(count, buffer.Capacity), from < Size ? Size - from : 0);
        position = from + (ulong)wanted; // tout de suite : la demande suivante part de là
        return AsyncInfo.Run<IBuffer, uint>(async (ct, _) =>
        {
            var data = new byte[wanted];
            var n = await Task.Run(() => video.ReadAsync((long)from, data, ct), ct);
            data.CopyTo(0, buffer, 0, n);
            buffer.Length = (uint)n;
            return buffer;
        });
    }

    public IAsyncOperationWithProgress<uint, uint> WriteAsync(IBuffer buffer) => throw new NotSupportedException();
    public IAsyncOperation<bool> FlushAsync() => throw new NotSupportedException();
    public void Dispose() { }
}
