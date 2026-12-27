using System.Diagnostics;
using Cylearun.Core.Ini;

namespace Cylearun.Core.Services;

public sealed record InstalledVersions(string Launcher, string Game)
{
    public static InstalledVersions Read(string installRoot)
    {
        string launcher = "";
        try
        {
            var dll = Path.Combine(installRoot, "Cylearun.Launcher.dll");
            if (File.Exists(dll))
                launcher = FileVersionInfo.GetVersionInfo(dll).ProductVersion?.Split('+')[0].TrimStart('v', 'V') ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        return new InstalledVersions(launcher, ReadGame(Path.Combine(installRoot, "Game")));
    }

    internal static string ReadGame(string gameDirectory)
    {
        try
        {
            var version = new FileInfo(Path.Combine(gameDirectory, "version"));
            if (version.Exists && version.Length <= 1024 * 1024 && !version.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return IniDocument.LoadFile(version.FullName, new[] { "DTA" }).GetValue("DTA", "Version");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return "";
    }
}
