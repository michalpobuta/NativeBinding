using NativeBinding.Tool.Android;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// Consumer rule files read by position (ConsumerRules): '@name' is an include only where an option is expected;
/// after a class-specification option, after extends/implements and inside a member block it is an annotation and stays.
/// Until 2026-11-29 every line with a token starting with '@' was removed, keep rules with annotations included
/// (Auth0, Adyen/paykit, OneSignal, Stripe, Intercom in the corpus).
/// </summary>
public class ConsumerRulesTests
{
    static string[] Removed(string rules) => AndroidHost.ConsumerRuleRemovals(rules).ToArray();

    [Fact]
    public void An_annotation_after_keep_stays()
    {
        Assert.Empty(Removed("-keep @kotlinx.serialization.Serializable enum com.stripe.android.model.** {\n    *;\n}\n"));
        Assert.Empty(Removed("-keep,allowobfuscation @interface com.google.gson.annotations.SerializedName\n"));
        Assert.Empty(Removed("-keep public @dev.A final class *\n"));
    }

    [Fact]
    public void An_annotation_inside_a_member_block_stays()
    {
        Assert.Empty(Removed("-keepclassmembers,allowobfuscation class * {\n  @com.google.gson.annotations.SerializedName <fields>;\n}\n"));
        Assert.Empty(Removed("-keepclassmembers class * { @android.webkit.JavascriptInterface <methods>; }"));
    }

    [Fact]
    public void If_with_an_annotation_followed_by_keep_stays()
    {
        Assert.Empty(Removed("-if @kotlinx.serialization.Serializable class **\n-keepclassmembers class <1> {\n    static <1>$Companion Companion;\n}\n"));
    }

    [Fact]
    public void An_annotation_after_extends_or_implements_stays()
    {
        Assert.Empty(Removed("-keep class * extends @dev.Base ** { *; }\n-keepnames class * implements @dev.I java.io.Serializable\n"));
    }

    [Fact]
    public void An_include_at_option_position_is_removed_and_nothing_else()
    {
        Assert.Equal(new[] { "proguard.txt:1: @rules.pro" }, Removed("@rules.pro\n-keep class a.B\n"));
        // after a complete rule on the same line
        Assert.Equal(new[] { "proguard.txt:1: @rules.pro" }, Removed("-keep class a.B { *; } @rules.pro\n"));
        // after -keep class X with no block
        Assert.Equal(new[] { "proguard.txt:2: @more.pro" }, Removed("-dontwarn x.**\n-keep class a.B @more.pro\n-keep class c.D\n"));
        // "@" and the file name as two tokens
        Assert.Equal(new[] { "proguard.txt:1: @ rules.pro" }, Removed("@ rules.pro\n"));
        var rules = "-keep class a.B @rules.pro\n-keep @dev.A class c.D\n";
        var kept = ConsumerRules.Rewrite(rules, ConsumerRules.Analyze(rules));
        Assert.Equal("-keep class a.B # removed by NativeBinding (reads or writes a file): @rules.pro\n-keep @dev.A class c.D\n", kept);
    }

    [Fact]
    public void Include_and_file_options_are_removed_with_their_arguments_only()
    {
        Assert.Equal(new[] { "proguard.txt:1: -include /etc/passwd", "proguard.txt:2: -printmapping" },
            Removed("-include /etc/passwd -keep class a.B\n-printmapping\n-keep class c.D\n"));
        var rules = "-include /etc/passwd -keep class a.B\n";
        Assert.Equal("                     -keep class a.B # removed by NativeBinding (reads or writes a file): -include /etc/passwd\n",
            ConsumerRules.Rewrite(rules, ConsumerRules.Analyze(rules)));
    }

    [Fact]
    public void Comments_with_at_signs_are_comments()
    {
        Assert.Empty(Removed("# see @rules.pro\n-keep class a.B # @c.d\n#@x\n-dontwarn a.**#@y\n"));
    }

    [Fact]
    public void A_multi_line_rule_keeps_every_line_and_its_annotations()
    {
        const string rules = "-keepclasseswithmembers\n  ,allowshrinking\n  @dev.A\n  class\n  dev.**\n  extends\n  @dev.B dev.Base\n{\n  @dev.C\n  <methods>;\n}\n@inc.pro";
        Assert.Equal(new[] { "proguard.txt:12: @inc.pro" }, Removed(rules));
        var kept = ConsumerRules.Rewrite(rules, ConsumerRules.Analyze(rules)).Split('\n');
        Assert.Equal(rules.Split('\n')[..11], kept[..11]);
    }

    [Fact]
    public void A_file_that_cannot_be_followed_is_an_exception_naming_the_line()
    {
        // an unclosed block names the line of its '{'
        var open = Assert.Throws<ConsumerRulesException>(() => ConsumerRules.Analyze("-dontwarn a\n-keep class a.B {\n  *;\n"));
        Assert.Equal(2, open.Line);
        Assert.Contains("not closed", open.Reason);
        Assert.Contains("'}' without", Assert.Throws<ConsumerRulesException>(() => ConsumerRules.Analyze("-dontwarn a\n}\n")).Reason);
        Assert.Contains("where an option is expected", Assert.Throws<ConsumerRulesException>(() => ConsumerRules.Analyze("keep class a.B\n")).Reason);
        Assert.Contains("has no class specification", Assert.Throws<ConsumerRulesException>(() => ConsumerRules.Analyze("-keep\n")).Reason);
        // an '@' after an option nbtool does not know: annotation or include cannot be told apart
        var e = Assert.Throws<ConsumerRulesException>(() => ConsumerRules.Analyze("-someneweroption x\n@dev.A\n"));
        Assert.Equal(2, e.Line);
        Assert.Contains("does not know", e.Reason);
    }

    [Fact]
    public void The_corpus_lines_that_were_removed_until_now_stay()
    {
        // the shapes the corpus run of 2026-11-29 listed in consumerRuleOptionsRemoved
        Assert.Empty(Removed("-keepclassmembers,allowobfuscation class * {\n  @com.google.gson.annotations.SerializedName <fields>;\n}\n-keep,allowobfuscation @interface com.google.gson.annotations.SerializedName\n"));
        Assert.Empty(Removed("-if @kotlinx.serialization.Serializable class **\n-keepclassmembers class <1> { static <1>$Companion Companion; }\n" +
                             "-if @kotlinx.serialization.Serializable class ** {\n    static **$* *;\n}\n-keepclassmembers class <2>$<3> { kotlinx.serialization.KSerializer serializer(...); }\n"));
        Assert.Empty(Removed("-keepclassmembers @com.onesignal.core.internal.minification.KeepStub class * { <init>(...); }\n"));
        Assert.Empty(Removed("-keepclassmembers class * {\n    @android.webkit.JavascriptInterface <methods>;\n}\n"));
    }
}
