// JavaAdditions of tests/declared/MixpanelAdditionsApp: compiled by NativeBinding against Mixpanel's closure and bound into
// MixpanelX.Binding.dll (C# namespace Dev.Nbexp.Mixpanelextras).
package dev.nbexp.mixpanelextras;

import com.mixpanel.android.mpmetrics.MixpanelFlagVariant;

/**
 * MixpanelFlagVariant.source and MixpanelFlagVariant.Source.Fallback.reason are public fields named like nested types of
 * their class (Source, Reason). C# cannot have a member and a nested type of one name, so the binding leaves the fields
 * out (report.json: "dropped"). Read from Java, they come back as the binding's own C# types.
 */
public final class FlagVariantFields {
    private FlagVariantFields() {}

    public static MixpanelFlagVariant.Source sourceOf(MixpanelFlagVariant variant) { return variant.source; }

    public static MixpanelFlagVariant.Source.Fallback.Reason reasonOf(MixpanelFlagVariant.Source.Fallback fallback) { return fallback.reason; }
}
