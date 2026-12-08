using System.Text.Json;
using System.Text.Json.Nodes;
using VJApp.Model;

namespace VJApp.Tests;

/// <summary>QR codes criados no VJesus: o PNG que vem da interface vira um arquivo e o clip lembra os dados.</summary>
public class QrImageTests
{
    // PNG de 1x1 pixel (cabeçalho com largura 1 e altura 1)
    const string Png1x1 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    [Fact]
    public void AceitaPngComOuSemPrefixo()
    {
        Assert.NotNull(QrImage.Decode(Png1x1));
        Assert.NotNull(QrImage.Decode("data:image/png;base64," + Png1x1));
        Assert.Equal((1, 1), QrImage.Size(QrImage.Decode(Png1x1)!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("isto não é base64")]
    [InlineData("R0lGODlhAQABAAAAACw=")] // GIF, não PNG
    public void RecusaOQueNaoEPng(string? data) => Assert.Null(QrImage.Decode(data));

    [Theory]
    [InlineData("QR Pix", "qr-pix-")]
    [InlineData("Oferta – São João!", "qr-oferta-sao-joao-")]
    [InlineData("", "qr-")]
    [InlineData("../../etc", "qr-etc-")]
    public void NomeDoArquivoSeguro(string name, string prefix)
    {
        var file = QrImage.FileName(name);
        Assert.StartsWith(prefix, file);
        Assert.EndsWith(".png", file);
        Assert.Equal(file, Path.GetFileName(file));
    }

    [Fact]
    public void GravaUmArquivoNovoACadaVez()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vjesus-qr-" + Guid.NewGuid().ToString("N"));
        try
        {
            var png = QrImage.Decode(Png1x1)!;
            var a = QrImage.Save(png, "QR Pix", dir);
            var b = QrImage.Save(png, "QR Pix", dir);
            Assert.NotEqual(a, b);
            Assert.Equal(png, File.ReadAllBytes(a));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void DadosDoQrVaoNoProjetoENaCopia()
    {
        var clip = new Clip
        {
            Kind = ClipKind.Video, Path = @"C:\qr.png", Name = "QR Pix",
            Qr = new JsonObject { ["type"] = "pix", ["pixKey"] = "igreja@exemplo.com", ["margin"] = 4 },
        };
        var back = JsonSerializer.Deserialize<Clip>(JsonSerializer.Serialize(clip))!;
        Assert.Equal("pix", (string?)back.Qr!["type"]);
        Assert.Equal(4, (int?)back.Qr["margin"]);

        var copy = ClipCopy.Copy(clip);
        copy.Qr!["pixKey"] = "outra@exemplo.com";
        Assert.Equal("igreja@exemplo.com", (string?)clip.Qr["pixKey"]);

        // clip comum: o campo nem aparece no arquivo
        Assert.DoesNotContain("Qr", JsonSerializer.Serialize(new Clip { Kind = ClipKind.Video, Name = "x" }));
    }
}
