using System.Diagnostics;
using System.Text;
using Cylearun.Core.Ini;

namespace Cylearun.Core.Services;

public sealed record MapEditorInspection(
    bool IsConfigured,
    bool ExecutableExists,
    string RelativeEditorPath,
    string FullEditorPath,
    string RelativeFsIniPath,
    string FullFsIniPath,
    string StatusMessage);

public sealed record MapEditorLaunchResult(MapEditorInspection Inspection, Process Process);

public sealed class MapEditorLauncherService
{
    private const string DefaultFsIniRelativePath = "Map Editor/FinalAlert.ini";

    public MapEditorInspection Inspect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new MapEditorInspection(
                false, false, string.Empty, string.Empty, DefaultFsIniRelativePath, string.Empty,
                "尚未检测到有效游戏本体目录。");
        }

        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        var (relEditor, relFsIni) = ReadEditorDefinitions(cleanRoot);
        string fullFsIni = GamePathGuard.ResolveSafeChildPath(cleanRoot, relFsIni);

        if (string.IsNullOrWhiteSpace(relEditor))
        {
            return new MapEditorInspection(
                false, false, string.Empty, string.Empty, relFsIni, fullFsIni,
                "当前游戏本体未在 ClientDefinitions.ini 中配置 MapEditorExePath。");
        }

        string fullEditor = GamePathGuard.ResolveSafeChildPath(cleanRoot, relEditor);
        bool exists = File.Exists(fullEditor);
        string status = exists
            ? $"就绪：{relEditor}"
            : $"未找到地图编辑器可执行文件：{relEditor}";

        return new MapEditorInspection(true, exists, relEditor, fullEditor, relFsIni, fullFsIni, status);
    }

    public string WriteInstallPathToFsIni(string gameDirectory)
    {
        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        var (_, relFsIni) = ReadEditorDefinitions(cleanRoot);
        string fullFsIni = GamePathGuard.ResolveSafeChildPath(cleanRoot, relFsIni);
        WriteFsIniCore(cleanRoot, fullFsIni);
        return fullFsIni;
    }

    public MapEditorLaunchResult Launch(string gameDirectory)
    {
        var info = Inspect(gameDirectory);
        if (!info.IsConfigured)
            throw new InvalidOperationException(info.StatusMessage);
        if (!info.ExecutableExists)
            throw new FileNotFoundException(info.StatusMessage, info.FullEditorPath);

        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        // Write install path into FSIniPath (FinalAlert.ini) FIRST before starting MapEditorExePath.
        WriteFsIniCore(cleanRoot, info.FullFsIniPath);

        string workingDir = Path.GetDirectoryName(info.FullEditorPath) ?? cleanRoot;
        var psi = new ProcessStartInfo
        {
            FileName = info.FullEditorPath,
            WorkingDirectory = workingDir,
            UseShellExecute = false
        };

        var proc = Process.Start(psi)
                   ?? throw new InvalidOperationException("未能启动地图编辑器进程。");
        return new MapEditorLaunchResult(info, proc);
    }

    private static (string EditorRelPath, string FsIniRelPath) ReadEditorDefinitions(string cleanRoot)
    {
        string defsCandidate = Path.Combine(cleanRoot, "Resources", "ClientDefinitions.ini");
        if (!File.Exists(defsCandidate))
            return (string.Empty, DefaultFsIniRelativePath);

        string defsFull = GamePathGuard.ResolveSafeChildPath(cleanRoot, "Resources/ClientDefinitions.ini");
        var doc = IniDocument.LoadFile(defsFull);
        string editorRel = doc.GetValue("Settings", "MapEditorExePath").Trim();
        string fsIniRel = doc.GetValue("Settings", "FSIniPath", DefaultFsIniRelativePath).Trim();
        if (string.IsNullOrEmpty(fsIniRel))
            fsIniRel = DefaultFsIniRelativePath;

        return (editorRel, fsIniRel);
    }

    private static void WriteFsIniCore(string cleanRoot, string fullFsIniPath)
    {
        Encoding ansiEncoding = GetAnsiEncoding();
        string installPathWithSlash = Path.TrimEndingDirectorySeparator(cleanRoot) + Path.DirectorySeparatorChar;
        bool isFinalAlert = Path.GetFileName(fullFsIniPath).StartsWith("FinalAlert", StringComparison.OrdinalIgnoreCase);

        bool existed = File.Exists(fullFsIniPath);
        // Read AND write with the same system ANSI encoding (matching upstream FinalSunSettings) so non-GBK locales never corrupt existing entries.
        var doc = existed
            ? IniDocument.Parse(File.ReadAllText(fullFsIniPath, ansiEncoding))
            : new IniDocument();

        if (!doc.GetOrAddSection("FinalSun").ContainsKey("Language"))
            doc.SetValue("FinalSun", "Language", "English");
        doc.SetValue("FinalSun", "FileSearchLikeTS", "yes");

        doc.SetValue("TS", "Exe", installPathWithSlash);
        if (isFinalAlert || doc.ContainsSection("YR"))
            doc.SetValue("YR", "Exe", installPathWithSlash);

        if (!existed)
        {
            doc.SetValue("UserInterface", "EasyView", "0");
            doc.SetValue("UserInterface", "NoSounds", "0");
            doc.SetValue("UserInterface", "DisableAutoLat", "0");
            doc.SetValue("UserInterface", "ShowBuildingCells", "0");
        }

        doc.SaveFile(fullFsIniPath, ansiEncoding);
    }

    private static Encoding GetAnsiEncoding()
    {
        EncodingInitializer.EnsureRegistered();
        try
        {
            return Encoding.GetEncoding(0);
        }
        catch
        {
            return EncodingInitializer.GbkEncoding;
        }
    }
}
