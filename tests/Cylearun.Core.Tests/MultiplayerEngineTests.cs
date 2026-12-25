using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class MultiplayerEngineTests
{
    private static IniDocument NetworkSpawn(string host, string guest, bool localHost, int fps = 60)
    {
        var slots = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = host, IsLocalPlayer = localHost, IsHost = true, ColorIndex = 5, RemotePort = 1 },
            new PlayerSlot { State = SlotState.Human, Username = guest, IsLocalPlayer = !localHost, ColorIndex = 1, RemotePort = 2 }
        };
        var session = new NetworkMatchSessionConfig { LocalPlayerName = localHost ? host : guest, IsHost = localHost,
            TunnelIp = "127.0.0.1", TunnelPort = 28433, GameId = 127123, LocalPort = localHost ? 1 : 2 };
        return SpawnIniBuilder.BuildMatchIni(slots, new() { Fps = fps }, new()
        {
            DisplayName = "围困之都", ModeDefinitions = new[] { new Services.GameModeDefinition
            {
                Id = "标准对决-传统", ForcedSpawnIniOptions = new Dictionary<string, string> { ["GameMode"] = "1" }
            } }
        }, randomSeed: 12345678, networkSession: session);
    }

    [DataTestMethod]
    [DataRow("光锥", "lcplayer1", "LCPlayer2", "lcplayer1")]
    [DataRow("Abcdefghijklmno", "LCGuest", "LCPlayer1", "LCGuest")]
    [DataRow("光锥", "指挥官", "LCPlayer2", "LCPlayer1")]
    public void EngineNamesAreUniqueAndIdenticalOnBothSides(string host, string guest, string first, string second)
    {
        var a = NetworkSpawn(host, guest, true);
        var b = NetworkSpawn(host, guest, false);
        Assert.AreEqual(first, a.GetValue("Settings", "Name"));
        Assert.AreEqual(first, b.GetValue("Other1", "Name"));
        Assert.AreEqual(second, a.GetValue("Other1", "Name"));
        Assert.AreEqual(second, b.GetValue("Settings", "Name"));
    }

    [DataTestMethod]
    [DataRow(30, "2")]
    [DataRow(60, "1")]
    [DataRow(120, "0")]
    public void TraditionalNetworkMatchUsesTheBundledSpawnerSettings(int fps, string speed)
    {
        // INI/CylearunMaps.ini [标准对决-传统ForcedSpawnIniOptions] and GameOptions.ini speed indices.
        foreach (bool host in new[] { true, false })
        {
            var ini = NetworkSpawn("LCHost", "LCGuest", host, fps);
            Assert.AreEqual("1", ini.GetValue("Settings", "GameMode"));
            Assert.AreEqual("标准对决-传统", ini.GetValue("Settings", "UIGameMode"));
            Assert.AreEqual("围困之都", ini.GetValue("Settings", "UIMapName"));
            Assert.AreEqual("True", ini.GetValue("Settings", "AlliesAllowed"));
            Assert.AreEqual(speed, ini.GetValue("Settings", "GameSpeed"));
            Assert.AreEqual("2", ini.GetValue("Settings", "PlayerCount"));
            Assert.AreEqual("12345678", ini.GetValue("Settings", "Seed"));
            Assert.AreEqual(host ? "1" : "2", ini.GetValue("Settings", "Port"));
            Assert.AreEqual(host ? "2" : "1", ini.GetValue("Other1", "Port"));
        }
    }
}
