namespace MultiTarget;

public static class SecretStore
{
#if IOS
    public static string? Read(string key) => KeychainAccessBinding.Keychain.CreateWithService("dev.nbexp.multitarget").GetString(key, out _);
#else
    public static string? Read(string key) => Environment.GetEnvironmentVariable(key);
#endif
}
