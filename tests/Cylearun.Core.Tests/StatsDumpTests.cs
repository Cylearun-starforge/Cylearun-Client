using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class StatsDumpTests
{
    // Westwood PacketClass, network byte order. Completion flags from CnCNet GameResult.
    private const string Match = "00440001" +
        "434D50370005000400000100" +         // CMP7 won
        "4E414D3000070004466F7800" +         // NAM0 Fox
        "5343454E0014000241000000" +         // SCEN binary, two bytes of padding
        "434D50300005000400000200" +         // CMP0 defeated
        "4E414D3700070006416C696365000000";  // NAM7 Alice

    [TestMethod]
    public void OutOfOrderFields_MatchEngineAliasBySlotIgnoringCase()
    {
        Assert.AreEqual("胜利", StatsDump.ResolveResult(Convert.FromHexString(Match), "aLiCe", false));
    }

    [DataTestMethod]
    [DataRow("0005000400000200", "失败")] // defeated
    [DataRow("0006000400000010", "失败")] // quit
    [DataRow("0003000200020000", "失败")] // disconnected
    [DataRow("0004000201000000", "胜利")] // won
    [DataRow("0005000400000040", "完赛")] // draw
    [DataRow("0005000400000008", "完赛")] // no completion
    [DataRow("0005000400000300", "完赛")] // won and defeated
    public void LocalCompletion_UsesNetworkOrderFlags(string field, string expected)
    {
        var packet = Convert.FromHexString("001C00014E414D3000070004466F7800434D5030" + field);
        Assert.AreEqual(expected, StatsDump.ResolveResult(packet, "Fox", false));
    }

    private const string Human = "4E414D310007000F3C68756D616E20706C617965723E0000"; // NAM1 <human player>
    private const string Fox = "4E414D3000070004466F7800";
    private const string Won = "434D50300005000400000100";

    [DataTestMethod]
    [DataRow("00280001" + Human + "434D50310005000400000200", "Fox", true, "失败")]
    [DataRow("00280001" + Human + "434D50310005000400000200", "Fox", false, "完赛")]
    [DataRow("00280001" + Human + "434D50310005000400000200", "<human player>", false, "完赛")]
    [DataRow("00340001" + Fox + Won + Human, "Fox", true, "完赛")]
    [DataRow("00280001" + Fox + Won + "4E414D3100070004464F5800", "Fox", false, "完赛")] // NAM1 FOX
    [DataRow("002000014E414D30000700085370656369616C00" + Won, "Special", true, "完赛")]
    [DataRow("002000014E414D30000700084E65757472616C00" + Won, "Neutral", false, "完赛")]
    [DataRow("002400014E414D3000070009436F6D707574657200000000" + Won, "computer", false, "完赛")]
    [DataRow(Match, "Guest", false, "完赛")]
    [DataRow("00100001" + Fox, "Fox", false, "完赛")]
    public void OnlyOneMatchingHouseCanSupplyAResult(string hex, string alias, bool singlePlayer, string expected)
    {
        Assert.AreEqual(expected, StatsDump.ResolveResult(Convert.FromHexString(hex), alias, singlePlayer));
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("001C")]
    [DataRow("1C000001" + Fox + Won)] // wrong header byte order
    [DataRow("00200001" + Fox + Won + "5343454E")] // truncated field header
    [DataRow("00240001" + Fox + Won + "5343454E0014FFFF")] // missing payload
    [DataRow("00260001" + Fox + Won + "5343454E001400024100")] // missing padding
    [DataRow("00280001" + Fox + Won + "5343454E0014000241000001")] // corrupt padding
    [DataRow("00280001" + Fox + Won + Fox)] // duplicate name field
    [DataRow("00280001" + Fox + Won + "434D50300005000400000200")] // duplicate result field
    [DataRow("001C00014E414D3000070004466F7878" + Won)] // unterminated Foxx
    [DataRow("001C0001" + Fox + "434D50300014000400000100")] // binary instead of integer
    public void MalformedPacket_CannotEstablishAWinOrLoss(string hex)
    {
        Assert.AreEqual("完赛", StatsDump.ResolveResult(Convert.FromHexString(hex), "Fox", false));
    }
}
