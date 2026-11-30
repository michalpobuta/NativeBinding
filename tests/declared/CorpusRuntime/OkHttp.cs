using Square.OkHttp3;

namespace NbExpCorpus;

// com.squareup.okhttp3:okhttp: Microsoft's Square.OkHttp3 package (nothing generated). No request is executed: these
// checks build objects and read them back (no network calls of our own).
public static partial class Checks
{
    static async Task Run(Android.App.Application app)
    {
        await Task.Yield();
        var client = new OkHttpClient.Builder()
            .ConnectTimeout(3, Java.Util.Concurrent.TimeUnit.Seconds!)
            .ReadTimeout(7, Java.Util.Concurrent.TimeUnit.Seconds!)
            .Build();
        Check("client builder timeouts read back", client.ConnectTimeoutMillis() == 3000 && client.ReadTimeoutMillis() == 7000,
            $"connect={client.ConnectTimeoutMillis()} read={client.ReadTimeoutMillis()}");

        var request = new Request.Builder().Url("https://example.invalid/items?id=7").Header("X-NbExp", "1").Build();
        Check("request url parsed in Java", request.Url().Host() == "example.invalid" && request.Url().QueryParameter("id") == "7",
            $"host={request.Url().Host()} id={request.Url().QueryParameter("id")}");
        Check("request header read back", request.Header("X-NbExp") == "1", $"X-NbExp={request.Header("X-NbExp")}");

        var mt = MediaType.Get("application/json; charset=utf-8");
        Check("media type parsed in Java", mt.Type() == "application" && mt.Subtype() == "json", $"{mt.Type()}/{mt.Subtype()}");

        var body = RequestBody.Create("{\"a\":1}", mt);
        Check("request body length computed in Java", body.ContentLength() == 7, $"contentLength={body.ContentLength()}");

        Check("OkHttp version", OkHttp.Version == "5.5.1", $"VERSION={OkHttp.Version}");
    }
}
