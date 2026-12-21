using System.Text;

namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>
/// Files that hold secrets or tokens are readable by the current user only. This sets Unix modes;
/// on Windows the user profile and temp folders are already private.
/// </summary>
public static class PrivateFile
{
    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerDirectory = OwnerFile | UnixFileMode.UserExecute;

    public static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }
        Directory.CreateDirectory(path, OwnerDirectory);
        Restrict(path, OwnerDirectory);
    }

    public static void WriteAllText(string path, string text)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerFile;
        using (var writer = new StreamWriter(path, new UTF8Encoding(false), options))
            writer.Write(text);
        Restrict(path);
    }

    /// <summary>Tightens a file written by an older version. Best effort: a folder the user does not own is left alone.</summary>
    public static void Restrict(string path) => Restrict(path, OwnerFile);

    private static void Restrict(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, mode); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
