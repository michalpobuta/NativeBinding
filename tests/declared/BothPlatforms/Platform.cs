namespace BothPlatforms;

/// <summary>Uses the generated binding of the platform being built.</summary>
public static class Platform
{
#if IOS
    public static string Describe() => "ios: " + typeof(KeychainAccessBinding.Keychain).FullName;
#elif ANDROID
    public static string Describe() => "android: " + Dev.Nbexp.Greeter.GreeterCompanion.Join("maven", "binding");
#else
    public static string Describe() => "net11.0: no native binding";
#endif
}
