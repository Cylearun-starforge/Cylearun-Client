using System.Diagnostics;
using Cylearun.Core.Ini;

namespace Cylearun.Core.Services;

public sealed record InstalledVersions(string Launcher, string Game)
{
    public static InstalledVersions Read(string installRoot)
    {
        string launcher = "", game = "";
        try
        {
            var dll = Path.Combine(installRoot, "Cylearun.Launcher.dll");
            if (File.Exists(dll))
                launcher = FileVersionInfo.GetVersionInfo(dll).ProductVersion?.Split('+')[0].TrimStart('v', 'V') ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        try
        {
            var version = new FileInfo(Path.Combine(installRoot, "Game", "version"));
            if (version.Exists && version.Length <= 1024 * 1024 && !version.Attributes.HasFlag(FileAttributes.ReparsePoint))
                game = IniDocument.LoadFile(version.FullName, new[] { "DTA" }).GetValue("DTA", "Version");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new InstalledVersions(launcher, game);
    }
}
