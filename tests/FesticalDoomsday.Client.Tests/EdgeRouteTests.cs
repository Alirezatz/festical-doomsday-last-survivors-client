using FesticalDoomsday.Client.Backend;
using System.Buffers.Binary;
using System.Net;

namespace FesticalDoomsday.Client.Tests;

public class EdgeRouteTests
{
    [Fact]
    public void ParseDnsAnswers_ReadsRdLengthAtCorrectOffset()
    {
        // Header: id 0x1234, flags 0x8180 (QR+RD, RA, no error), qd=1, an=1.
        // Question: example.com A IN. Answer: pointer, A IN, TTL 60, len 4, 1.2.3.4.
        var packet = new List<byte>();
        void U16(ushort v)
        {
            var b = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(b, v);
            packet.AddRange(b);
        }
        void U32(uint v)
        {
            var b = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(b, v);
            packet.AddRange(b);
        }

        U16(0x1234); U16(0x8180); U16(1); U16(1); U16(0); U16(0);
        foreach (var label in new[] { "example", "com" })
        {
            packet.Add((byte)label.Length);
            packet.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        packet.Add(0);
        U16(1); U16(1); // QTYPE A, QCLASS IN
        packet.Add(0xC0); packet.Add(0x0C); // compression pointer to offset 12
        U16(1); U16(1); // TYPE A, CLASS IN
        U32(60);        // TTL
        U16(4);         // RDLENGTH
        packet.AddRange(new byte[] { 1, 2, 3, 4 });

        Assert.Equal(["1.2.3.4"], EdgeRoute.ParseDnsAnswers(packet.ToArray(), 0x1234));
        Assert.Empty(EdgeRoute.ParseDnsAnswers(packet.ToArray(), 0x9999));
    }

    [Theory]
    [InlineData("not-an-ip", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("192.0.2.10", false)]
    [InlineData("198.51.100.10", false)]
    [InlineData("203.0.113.10", false)]
    [InlineData("::ffff:10.0.0.5", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("204.141.172.33", true)]
    public void IsGlobalIp_ClassifiesRanges(string ip, bool expected)
    {
        Assert.Equal(expected, EdgeRoute.IsGlobalIp(ip));
    }

    [Fact]
    public void RouteFor_FormulaRejectsKingdomThatOverflowsPortRange()
    {
        var table = new EdgeTable("test", EdgeRoute.DefaultEdgeHost,
            new Dictionary<string, EdgeRow>(), new Dictionary<long, EdgeRow>());
        Assert.Throws<ArgumentException>(() =>
            EdgeRoute.RouteFor("203.0.113.9", 11000, 999_999_999L, table));
    }
}
