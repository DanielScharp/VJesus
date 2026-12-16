using System.Text.Json;
using VJApp.Model;

namespace VJApp.Tests;

public class StreamSendsTests : TempDirTest
{
    string P => Path.Combine(Dir, "streaming.json");

    [Fact]
    public void FormatoAntigoViraUmEnvioTudoPorProtocolo()
    {
        File.WriteAllText(P, """{"Spout":"VJesus","Ndi":"Igreja"}""");
        var sends = StreamSettings.Load(P).Sends!;
        Assert.Equal(2, sends.Count);
        Assert.Equal(("spout", "VJesus", "all"), (sends[0].Protocol, sends[0].Name, sends[0].Source));
        Assert.Equal(("ndi", "Igreja", "all"), (sends[1].Protocol, sends[1].Name, sends[1].Source));
        Assert.All(sends, s => Assert.True(s.Enabled));
    }

    [Fact]
    public void ArquivoInexistenteOuEstragadoNaoTemEnvios()
    {
        Assert.Empty(StreamSettings.Load(P).Sends!);
        File.WriteAllText(P, "{ isso não é json");
        Assert.Empty(StreamSettings.Load(P).Sends!);
    }

    [Fact]
    public void GravaELeDeVolta()
    {
        var sends = new List<StreamSend>
        {
            new() { Protocol = "spout", Name = "Letra", Source = "lyrics", Transparent = true },
            new() { Protocol = "ndi", Name = "Tela", Source = "layers", Layers = [0, 2] },
        };
        File.WriteAllText(P, JsonSerializer.Serialize(new StreamSettings { Sends = sends }));
        var back = StreamSettings.Load(P).Sends!;
        Assert.Equal(2, back.Count);
        Assert.True(back[0].Transparent);
        Assert.Equal(new[] { 0, 2 }, back[1].Layers);
    }

    [Fact]
    public void NomesRepetidosNoMesmoProtocoloGanhamNumero()
    {
        var sends = StreamSettings.Normalize([
            new StreamSend { Protocol = "spout", Name = "VJesus" },
            new StreamSend { Protocol = "spout", Name = " vjesus " },
            new StreamSend { Protocol = "ndi", Name = "VJesus" },
        ]);
        Assert.Equal(new[] { "VJesus", "vjesus 2", "VJesus" }, sends.Select(s => s.Name));
    }

    [Fact]
    public void ArrumaFonteProtocoloLayersETransparencia()
    {
        var s = StreamSettings.Normalize([
            new StreamSend { Protocol = "NDI", Source = "layers", Layers = [3, 1, 1, -1, 9] },
            new StreamSend { Protocol = "xyz", Source = "outra", Transparent = true, Name = "" },
        ], layerCount: 4);
        Assert.Equal("ndi", s[0].Protocol);
        Assert.Equal(new[] { 1, 3 }, s[0].Layers);
        Assert.Equal(("spout", "all", "VJesus"), (s[1].Protocol, s[1].Source, s[1].Name));
        Assert.False(s[1].Transparent); // "tudo" é a imagem final do telão, sem alfa
    }

    [Fact]
    public void EnvioPorLinkMantemProtocoloENomeProprio()
    {
        var s = StreamSettings.Normalize([
            new StreamSend { Protocol = "Link", Source = "lyrics", Transparent = true, Name = "VJesus" },
            new StreamSend { Protocol = "spout", Name = "VJesus" },
            new StreamSend { Protocol = "link", Name = "VJesus" },
        ]);
        Assert.Equal(new[] { "link", "spout", "link" }, s.Select(x => x.Protocol));
        Assert.Equal(new[] { "VJesus", "VJesus", "VJesus 2" }, s.Select(x => x.Name));
        Assert.True(s[0].Transparent);
    }

    [Fact]
    public void LimitaQuantidadeEIdsRepetidos()
    {
        var many = Enumerable.Range(0, 10).Select(i => new StreamSend { Id = "x", Name = $"E{i}" });
        var s = StreamSettings.Normalize(many);
        Assert.Equal(StreamSettings.MaxSends, s.Count);
        Assert.Equal(s.Count, s.Select(x => x.Id).Distinct().Count());
    }
}
