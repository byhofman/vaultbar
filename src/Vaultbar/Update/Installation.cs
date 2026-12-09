namespace Vaultbar.Update;

/// <summary>Where the running Vaultbar lives: its executable, and on macOS the app bundle around it.</summary>
internal sealed record Installation(string Exe, string? Bundle)
{
    public string Folder => Path.GetDirectoryName(Bundle ?? Exe)!;

    public static Installation? OfThisProcess() => Environment.ProcessPath is { } exe ? For(exe, OperatingSystem.IsMacOS()) : null;

    /// <returns>Null for a copy that is not Vaultbar's own executable, such as one run through <c>dotnet</c>.</returns>
    internal static Installation? For(string exe, bool macOS)
    {
        var name = Path.GetFileNameWithoutExtension(exe);
        if (!name.Equals("vaultbar", StringComparison.OrdinalIgnoreCase)) return null;
        if (!macOS) return new Installation(exe, null);
        var macOSDir = Path.GetDirectoryName(exe);
        var contents = Path.GetDirectoryName(macOSDir);
        var bundle = Path.GetDirectoryName(contents);
        return Path.GetFileName(macOSDir) == "MacOS" && Path.GetFileName(contents) == "Contents"
               && bundle != null && bundle.EndsWith(".app", StringComparison.Ordinal)
            ? new Installation(exe, bundle)
            : null;
    }
}
