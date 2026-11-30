// Port of reference/toy/dotnet/App/Main.cs to the GENERATED binding. Every check of the original is kept
// and turned into an explicit assertion; member names follow the generator's naming.
using Foundation;
using ToyLibBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate, ISceneApp
{
    public override UIWindow? Window { get; set; }

    public override bool FinishedLaunching(UIApplication app, NSDictionary? options) => true;

    // the window belongs to the scene (tests/apps/Scene.cs): what FinishedLaunching did before the iOS 27 SDK runs here
    public void SceneConnected(UIWindowScene scene)
    {
        Window = new UIWindow(scene) { RootViewController = new UIViewController() };
        Window.MakeKeyAndVisible();
        _ = RunAsync();
    }

    class Del : PipelineDelegate
    {
        public readonly TaskCompletionSource<string> Called = new();
        public override void PipelineDidFinish(ImagePipeline pipeline, ImageRequest request, nint bytes) =>
            Called.TrySetResult($"file={request.Url.LastPathComponent} bytes={bytes} samePipeline={ReferenceEquals(pipeline, ImagePipeline.Shared)}");
    }

    async Task RunAsync()
    {
        try
        {
            Check.Log("runtime=" + Check.Runtime());
            Check.Equal("global func", "1.2.3", ToyLibGlobals.LibraryVersion());
            Check.Equal("SPM resource", "hello from an SPM resource bundle", ToyLibGlobals.ResourceText());

            var pipeline = ImagePipeline.Shared;
            var del = new Del();
            pipeline.Delegate = del;
            var req = new ImageRequest(new NSUrl("https://example.com/cat.png"), ImageRequestPriority.High);
            Check.Equal("struct box + sync method", "https://example.com/cat.png [high]", pipeline.Describe(req));
            req.Priority = ImageRequestPriority.Low;
            Check.Equal("struct mutation", ImageRequestPriority.Low, req.Priority);

            var img = await pipeline.ImageAsync(req);
            Check.That("async", img.Size.Width == 8 && img.Size.Height == 8 && pipeline.Completed == 1,
                $"image={img.Size.Width}x{img.Size.Height} completed={pipeline.Completed}");
            var called = await Task.WhenAny(del.Called.Task, Task.Delay(5000)) == del.Called.Task;
            Check.Equal("delegate callback", "file=cat.png bytes=1234 samePipeline=True", called ? del.Called.Task.Result : "<not called>");

            try
            {
                await pipeline.ImageAsync(new ImageRequest(new NSUrl("https://example.com/missing.png")));
                Check.That("async throws", false, "expected an exception");
            }
            catch (NSErrorException e)
            {
                Check.That("async throws", e.Error.Domain == "ToyLib.PipelineError" && e.Error.Code == 0,
                    $"NSErrorException domain={e.Error.Domain} code={e.Error.Code}");
            }

            var res = await pipeline.LoadAsync(req);
            Check.That("closure + payload enum", res.Kind == LoadResultKind.Success && res.SuccessFromCache?.BoolValue == false && res.SuccessImage != null,
                $"kind={res.Kind} fromCache={res.SuccessFromCache} hasImage={res.SuccessImage != null}");

            var counter = new HitCounter();
            await counter.HitAsync();
            Check.Equal("actor", (nint)2, await counter.HitAsync());

            var badge = BadgeView.Create(3);
            badge.Bump(4);
            Window!.RootViewController!.View!.AddSubview(badge);
            // bound under the runtime name _TtC6ToyLib9BadgeView; the runtime reports the demangled Swift name
            Check.That("Swift UIView subclass", badge.Count == 7 && badge.Superview != null && badge.Class.Name == "ToyLib.BadgeView",
                $"count={badge.Count} inHierarchy={badge.Superview != null} class={badge.Class.Name}");
            badge.Bump();
            Check.Equal("default argument overload", (nint)8, badge.Count);

            Check.Equal("generic via existential", false, pipeline.IsCached(new NSString("k")));
            Check.That("identity", ReferenceEquals(ImagePipeline.Shared, pipeline));
            GC.KeepAlive(del);
            Check.Done();
        }
        catch (Exception e) { Check.Crash(e); }
    }
}
