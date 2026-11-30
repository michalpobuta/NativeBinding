using Android.Graphics;
using Android.Runtime;
using Coil3;

namespace NbExpCorpus;

// io.coil-kt.coil3:coil + coil-network-okhttp (generated binding, Kotlin first). ImageLoader.execute is a suspend function:
// it is called through the generated ExecuteAsync facade (Task, CancellationToken). The image is a PNG made in memory, so
// nothing is fetched from the network.
public static partial class Checks
{
    static async Task Run(Android.App.Application app)
    {
        using var bmp = Bitmap.CreateBitmap(37, 23, Bitmap.Config.Argb8888!)!;
        bmp.EraseColor(Color.Argb(255, 10, 200, 30));
        using var ms = new MemoryStream();
        bmp.Compress(Bitmap.CompressFormat.Png!, 100, ms);
        var png = ms.ToArray();

        var loader = new Coil3.IImageLoader.Builder(app).Build();
        Check("image loader built", loader != null, loader?.GetType().FullName ?? "null");

        var request = new Coil3.Request.ImageRequest.Builder(app).Data(Java.Nio.ByteBuffer.Wrap(png)).Build();
        Check("request data read back", request.Data is Java.Nio.ByteBuffer, request.Data?.GetType().FullName ?? "null");

        // execute is a suspend function returning coil3.request.ImageResult: a typed Task (review F3)
        Coil3.Request.IImageResult result = await loader!.ExecuteAsync(request);
        var cls = (result as Java.Lang.Object)?.Class.Name;
        var ok = cls == "coil3.request.SuccessResult" ? result.JavaCast<Coil3.Request.SuccessResult>() : null;
        if (ok != null)
        {
            var img = ok.Image;
            Check("suspend execute: decoded image size (Kotlin decoded it)", img.Width == 37 && img.Height == 23, $"{img.Width}x{img.Height}");
        }
        else
            Check("suspend execute: decoded image size (Kotlin decoded it)", false, cls == "coil3.request.ErrorResult" ? "ErrorResult: " + result.JavaCast<Coil3.Request.ErrorResult>().Throwable : cls ?? "null");

        // cancellation through the facade: an already cancelled token
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try
        {
            await loader.ExecuteAsync(request, cts.Token);
            Check("suspend execute: cancelled token", false, "completed");
        }
        catch (OperationCanceledException) { Check("suspend execute: cancelled token", true, "OperationCanceledException"); }
    }
}
