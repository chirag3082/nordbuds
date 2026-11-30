using NordBuds.Core;
using Xunit;

/// <summary>Byte strings below were captured from a real pair of Nord Buds 3 Pro.</summary>
public class ProtocolTests
{
    private static byte[] Hex(string s) => Convert.FromHexString(s.Replace(" ", ""));
    private static Frame One(string s) => Assert.Single(new FrameParser().Feed(Hex(s)));

    [Fact]
    public void EncodesTheAncWrite() =>
        Assert.Equal(Hex("aa 0a 00 00 04 04 11 03 00 01 01 02"), new Frame(0x0404, 0x11, [1, 1, 2]).Encode());

    [Theory, InlineData(0), InlineData(120), InlineData(121), InlineData(600)]
    public void RoundTripsAnyLength(int n)
    {
        var f = new Frame(0x0401, 7, Enumerable.Range(0, n).Select(i => (byte)i).ToArray());
        var back = Assert.Single(new FrameParser().Feed(f.Encode()));
        Assert.Equal(f.Payload, back.Payload);
        Assert.Equal(f.Command, back.Command);
    }

    [Fact]
    public void ReassemblesByteByByteAndSkipsNoise()
    {
        var p = new FrameParser();
        var got = new List<Frame>();
        foreach (var b in Hex("00 ff aa 08 00 00 04 84 11 01 00 00 aa 0b 00 00 04 02 5e 04 00 03 01 01 20")) got.AddRange(p.Feed([b]));
        Assert.Equal([0x8404, 0x0204], got.Select(f => (int)f.Command));
    }

    [Fact]
    public void JoinsSlices()
    {
        var p = new FrameParser();
        Assert.Empty(p.Feed(Hex("aa 06 01 00 00 06 81 11")));
        var f = Assert.Single(p.Feed(Hex("aa 07 03 00 01 02 00 aa bb")));
        Assert.Equal((0x8106, "AABB"), ((int)f.Command, Convert.ToHexString(f.Payload)));
    }

    [Fact]
    public void ReadsBatteryAndIgnoresTheSilentCase()
    {
        var s = new BudsState();
        BudsClient.ApplyReply(s, 0x8106, One("aa 0f 00 00 06 81 11 08 00 00 03 01 64 02 e4 03 00").Payload);
        Assert.Equal(new Battery(100, false), s.Battery[Side.Left]);
        Assert.Equal(new Battery(100, true), s.Battery[Side.Right]);
        Assert.False(s.Battery.ContainsKey(Side.Case));
    }

    [Fact]
    public void SmartSurvivesAReplyThatOnlyNamesItsLevel()
    {
        var s = new BudsState();
        BudsClient.ApplyPush(s, Hex("03 01 01 80"));
        BudsClient.ApplyPush(s, Hex("03 04 01 20"));
        BudsClient.ApplyReply(s, 0x810C, Hex("00 01 01 20"));
        Assert.Equal((AncMode.Smart, AncMode.Moderate), (s.Anc, s.SmartLevel));
        BudsClient.ApplyPush(s, Hex("03 01 01 20"));
        Assert.Equal(AncMode.Moderate, s.Anc);
        BudsClient.ApplyReply(s, 0x810C, Hex("00 01 01 01"));
        Assert.Equal(AncMode.Off, s.Anc);
    }

    [Fact]
    public void ReadsFirmwareGesturesBassAndFeatures()
    {
        var s = new BudsState();
        BudsClient.ApplyReply(s, 0x8105, [0, 9, .. "1,1,111,1,2,155,1,3,155,2,1,111,2,2,155,2,3,155,3,1,111,3,2,101,3,3,101"u8]);
        BudsClient.ApplyReply(s, 0x8108, Hex("00 0a 02010101 02010206 02010305 02010408 02010600 01010101 01010206 01010305 01010408 01010600"));
        BudsClient.ApplyReply(s, 0x8124, Hex("00 f6 0a 00"));
        BudsClient.ApplyReply(s, 0x810D, Hex("00 04 0400 0600 1101 1d00"));
        Assert.Equal("155.155.101", s.Firmware);
        Assert.Equal(TapAction.Next, s.GestureOf(Side.Right, TapGesture.Double));
        Assert.Equal((-10, 10, 0), (s.BassMin, s.BassMax, s.BassLevel));
        Assert.True(s.Features[Feature.DualConnection]);
    }

    [Fact]
    public void AFeaturePushUpdatesTheSwitch()
    {
        var s = new BudsState();
        BudsClient.ApplyFeatures(s, Hex("01 1d 01"));
        Assert.True(s.Features[Feature.BassWave]);
        BudsClient.ApplyFeatures(s, Hex("01 1d 00"));
        Assert.False(s.Features[Feature.BassWave]);
        BudsClient.ApplyFeatures(s, []);
        BudsClient.ApplyFeatures(s, Hex("05 1d"));
    }

    [Fact]
    public void AnswersTheTimeRequest()
    {
        // The "auth token" B5 50 A0 69 in the Mac projects is simply this timestamp.
        var when = DateTimeOffset.FromUnixTimeSeconds(0x69A050B5);
        Assert.Equal(Hex("00 b5 50 a0 69"), BudsClient.AnswerTo(One("aa 0b 00 00 00 05 4f 04 00 00 00 00 00"), when));
        Assert.Null(BudsClient.AnswerTo(One("aa 0b 00 00 04 02 5e 04 00 03 01 01 20"), when));
    }

    [Theory, InlineData("01"), InlineData("00 05"), InlineData("00 01 01")]
    public void ShortRepliesDoNotThrow(string hex)
    {
        foreach (var r in new[] { 0x8105, 0x8106, 0x8108, 0x8109, 0x810C, 0x810D, 0x810F, 0x8124 })
            BudsClient.ApplyReply(new BudsState(), (ushort)r, Hex(hex));
    }
}
