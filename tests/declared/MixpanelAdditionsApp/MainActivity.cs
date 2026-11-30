using Android.App;
using Android.OS;
using Android.Util;
using Com.Mixpanel.Android.Mpmetrics;
using Dev.Nbexp.Mixpanelextras;

namespace MixpanelAdditionsApp;

// The flag variants are built locally from Mixpanel's own classes: no MixpanelAPI instance, no token, nothing is sent.
[Activity(Label = "MixpanelAdditions", MainLauncher = true)]
public class MainActivity : Activity
{
    static int passed, total;

    static void Check(string name, bool ok, string detail)
    {
        total++;
        if (ok) passed++;
        Log.Info("NBEXP", $"NBEXP CHECK {name} {(ok ? "PASS" : "FAIL")} {detail}");
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        try
        {
            var plain = new MixpanelFlagVariant("flag-a", "on");
            var fromNetwork = plain.WithSource(MixpanelFlagVariant.Source.InvokeNetwork());
            var src = FlagVariantFields.SourceOf(fromNetwork);
            Check("additions: MixpanelFlagVariant.source (dropped by the binding) read through the additions, as the binding's type",
                src is MixpanelFlagVariant.Source.Network, $"class={src?.Class.Name}");
            var notReady = MixpanelFlagVariant.Source.Fallback.Reason.NotReady!;
            var fallback = MixpanelFlagVariant.Source.InvokeFallback(notReady)!;
            var reason = FlagVariantFields.ReasonOf(fallback);
            Check("additions: Source.Fallback.reason (dropped by the binding) as the binding's enum value", reason == notReady && reason!.Name() == "NOT_READY", $"reason={reason}");
            var viaVariant = FlagVariantFields.SourceOf(plain.WithSource(fallback));
            Check("additions: the source of a variant is the library's Fallback object", viaVariant is MixpanelFlagVariant.Source.Fallback fb && FlagVariantFields.ReasonOf(fb) == notReady, $"class={viaVariant?.Class.Name}");
            // the library's constructors set source = Source.fallback(Reason.FLAG_NOT_FOUND) (javap -c of MixpanelFlagVariant 8.13.0)
            var initial = FlagVariantFields.SourceOf(plain);
            Check("additions: a variant built without a source has the library's default, Fallback(FLAG_NOT_FOUND)",
                initial is MixpanelFlagVariant.Source.Fallback f0 && FlagVariantFields.ReasonOf(f0) == MixpanelFlagVariant.Source.Fallback.Reason.FlagNotFound,
                $"class={initial?.Class.Name}");
        }
        catch (Exception e) { Check("no exception", false, e.ToString().Replace('\n', ' ')); }
        Log.Info("NBEXP", $"NBEXP DONE {passed}/{total} (mixpanel-additions)");
    }
}
