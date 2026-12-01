using System.Buffers.Binary;
using System.Text;
using VJApp.Control;

namespace VJApp.Tests;

/// <summary>Mensagens OSC como o Resolume, o TouchOSC e o Companion mandam.</summary>
public class OscTests
{
    static byte[] Str(string s)
    {
        var b = Encoding.ASCII.GetBytes(s);
        var padded = new byte[(b.Length + 4) & ~3]; // termina em 0 e completa múltiplo de 4
        b.CopyTo(padded, 0);
        return padded;
    }

    static byte[] Msg(string address, string tags = "", params byte[][] args) =>
        [.. Str(address), .. (tags.Length > 0 ? Str("," + tags) : []), .. args.SelectMany(a => a)];

    static byte[] F(float v) { var b = new byte[4]; BinaryPrimitives.WriteSingleBigEndian(b, v); return b; }
    static byte[] I(int v) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); return b; }

    static List<(string, float)> Parse(byte[] data)
    {
        var got = new List<(string, float)>();
        OscServer.Parse(data, (a, v) => got.Add((a, v)));
        return got;
    }

    [Fact]
    public void Float() => Assert.Equal([("/composition/master", 0.5f)], Parse(Msg("/composition/master", "f", F(0.5f))));

    [Fact]
    public void Inteiro() => Assert.Equal([("/layer/1", 3f)], Parse(Msg("/layer/1", "i", I(3))));

    [Fact]
    public void SemArgumentoValeUm() => Assert.Equal([("/composition/columns/2/connect", 1f)], Parse(Msg("/composition/columns/2/connect")));

    [Fact]
    public void VerdadeiroEFalso()
    {
        Assert.Equal(1f, Parse(Msg("/x", "T"))[0].Item2);
        Assert.Equal(0f, Parse(Msg("/x", "F"))[0].Item2);
    }

    [Fact]
    public void SoOPrimeiroArgumentoConta() => Assert.Equal(0.25f, Parse(Msg("/x", "ff", F(0.25f), F(0.9f)))[0].Item2);

    [Fact]
    public void BundleComDuasMensagens()
    {
        var m1 = Msg("/a", "f", F(1));
        var m2 = Msg("/b", "i", I(7));
        byte[] bundle = [.. Str("#bundle"), .. new byte[8], .. I(m1.Length), .. m1, .. I(m2.Length), .. m2];
        Assert.Equal([("/a", 1f), ("/b", 7f)], Parse(bundle));
    }

    [Fact]
    public void EnderecoSemBarraEhIgnorado() => Assert.Empty(Parse(Msg("lixo", "f", F(1))));

    [Fact]
    public void BundleComTamanhoErradoNaoTravaNemLeForaDoPacote()
    {
        byte[] bundle = [.. Str("#bundle"), .. new byte[8], .. I(9999), .. Msg("/a")];
        Assert.Empty(Parse(bundle));
    }
}
