using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Os arquivos de configuração abrem mesmo quando faltam, estão vazios ou vieram de versão antiga.</summary>
public class ModelFilesTests : TempDirTest
{
    string P(string name) => Path.Combine(Dir, name);

    [Fact]
    public void GradeSemArquivoComecaComAsLayersPadrao()
    {
        var c = Composition.LoadOrDefault(P("composicao.json"));
        Assert.NotEmpty(c.Layers);
        Assert.All(c.Layers, l => Assert.Equal(c.Columns, l.Clips.Length));
    }

    [Fact]
    public void GradeSalvaEAbreIgual()
    {
        var c = Composition.CreateDefault();
        c.Layers[0].Name = "Fundo";
        c.Layers[0].Clips[1] = new Clip { Name = "Ondas", Path = @"C:\videos\ondas.mp4" };
        c.Save(P("composicao.json"));
        var back = Composition.LoadOrDefault(P("composicao.json"));
        Assert.Equal("Fundo", back.Layers[0].Name);
        Assert.Equal("Ondas", back.Layers[0].Clips[1]?.Name);
    }

    [Fact]
    public void GradeDeVersaoAntigaComLinhasDeTamanhoDiferenteEhAjustada()
    {
        File.WriteAllText(P("composicao.json"), """{"Columns":4,"Layers":[{"Name":"L1","Clips":[null]},{"Name":"L2","Clips":[null,null,null,null,null,null]}]}""");
        var c = Composition.LoadOrDefault(P("composicao.json"));
        Assert.All(c.Layers, l => Assert.Equal(4, l.Clips.Length));
        Assert.Contains(c.Decks, d => d.Name == "Principal"); // grade antiga vira a aba principal
    }

    [Fact]
    public void ArquivoDanificadoNaoDerrubaOPrograma()
    {
        File.WriteAllText(P("composicao.json"), "{ isto não é json");
        File.WriteAllText(P("mapeamento.json"), "\0\0\0");
        File.WriteAllText(P("retorno.json"), "[1,2");
        File.WriteAllText(P("ataques.json"), "null");
        File.WriteAllText(P("culto.json"), "");
        Assert.NotEmpty(Composition.LoadOrDefault(P("composicao.json")).Layers);
        Assert.NotNull(MappingSetup.LoadOrDefault(P("mapeamento.json")));
        Assert.NotNull(StageConfig.LoadOrDefault(P("retorno.json")));
        Assert.NotEmpty(AttackLibrary.LoadOrDefault(P("ataques.json")).Attacks);
        Assert.NotNull(ServiceLibrary.LoadOrDefault(P("culto.json")));
    }
}
