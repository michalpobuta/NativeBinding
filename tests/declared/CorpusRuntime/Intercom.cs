using IO.Intercom.Android.Sdk;

namespace NbExpCorpus;

// io.intercom.android:intercom-sdk (generated binding; Microsoft publishes none). Made-up API key and app id that belong
// to nobody. No user data: an anonymous login, whose callback (into C#) carries the SDK's answer to the made-up key.
public static partial class Checks
{
    const string FakeIntercomApiKey = "android_sdk-0123456789abcdef0123456789abcdef01234567";
    const string FakeIntercomAppId = "nbexp000";

    sealed class StatusCallback : Java.Lang.Object, IIntercomStatusCallback
    {
        public readonly TaskCompletionSource<string> Done = new();
        public void OnSuccess() => Done.TrySetResult("success");
        public void OnFailure(IntercomError intercomError) => Done.TrySetResult("failure: " + intercomError.ErrorCode + " " + intercomError.ErrorMessage);
    }

    static async Task Run(Android.App.Application app)
    {
        await OnMain(() => { Intercom.Initialize(app, FakeIntercomApiKey, FakeIntercomAppId); return true; });
        var client = Intercom.Client();
        Check("initialize with a made-up key, client()", client != null, client?.GetType().FullName ?? "null");
        if (client == null) return;
        var cb = new StatusCallback();
        await OnMain(() => { client.LoginUnidentifiedUser(cb); return true; });
        var done = await Task.WhenAny(cb.Done.Task, Task.Delay(30000));
        if (done != cb.Done.Task) Check("anonymous login: callback into C#", false, "no callback within 30 s");
        else if (cb.Done.Task.Result == "success") Check("anonymous login: callback into C#", true, cb.Done.Task.Result);
        else Refused("anonymous login: callback into C#", cb.Done.Task.Result);
        var reg = IO.Intercom.Android.Sdk.Identity.Registration.Create().WithUserId("nbexp-test-user");
        Check("registration built and read back", reg.UserId == "nbexp-test-user", $"userId={reg.UserId}");
    }
}
