using System.IO.Compression;
using System.Text.Json;

namespace VJApp.Tests;

/// <summary>Registro de erros: o que é anotado, como junta os repetidos e o envio para o painel (Sentry).</summary>
public class ErrorReportsTests : TempDirTest
{
    const string Dsn = "https://abc123@o42.ingest.sentry.io/789";

    public ErrorReportsTests()
    {
        ErrorReports.ResetForTests();
        ErrorReports.AutoSend = false;
        ErrorReports.LiveState = () => "layer 1: video \"abertura.mp4\"";
        ErrorReports.SystemInfo = () => "Windows de teste";
        Environment.SetEnvironmentVariable("VJ_SENTRY_DSN", null);
    }

    static Exception Thrown(string message)
    {
        try { Throws(message); }
        catch (Exception ex) { return ex; }
        return null!;
    }

    static void Throws(string message) => throw new InvalidOperationException(message);

    [Fact]
    public void Anota_motivo_acoes_e_o_que_estava_no_ar()
    {
        ErrorReports.Note("tela: clipTrigger layer=1 column=2");
        ErrorReports.Note("tela: effectParam value=0.1", "fader");
        ErrorReports.Note("tela: effectParam value=0.5", "fader");
        ErrorReports.Note("tela: effectParam value=0.9", "fader");
        ErrorReports.Record("motor", Thrown("deu ruim"));

        var e = Assert.Single(ErrorReports.ReadAll());
        Assert.Equal("motor", e.Where);
        Assert.Contains("deu ruim", e.Title);
        Assert.Equal(2, e.Actions.Count); // o fader arrastado virou uma linha só
        Assert.Equal(3, e.Actions[1].Count);
        Assert.Contains("0.9", e.Actions[1].Text);
        Assert.Contains("abertura.mp4", e.Live);
        Assert.Equal("Windows de teste", e.Computer);
        Assert.Contains(e.Exceptions[0].Frames, f => f.InApp && f.Function.EndsWith("ErrorReportsTests.Throws"));
        // o texto de sempre continua no erros.log
        Assert.Contains("deu ruim", File.ReadAllText(ErrorReports.LogPath));
        Assert.Contains("Últimas ações", File.ReadAllText(ErrorReports.LogPath));
    }

    [Fact]
    public void Mesmo_erro_com_mensagem_diferente_fica_no_mesmo_grupo()
    {
        ErrorReports.Record("vídeo a.mp4", Thrown("falhou no quadro 10"));
        ErrorReports.Record("vídeo b.mp4", Thrown("falhou no quadro 99"));
        ErrorReports.RecordMessage("travou", "ficou 25 s sem responder");
        ErrorReports.RecordMessage("travou", "ficou 31 s sem responder");

        var groups = ErrorReports.Groups(ErrorReports.ReadAll());
        Assert.Equal(2, groups.Count);
        Assert.All(groups, g => Assert.Equal(2, g.Count));
    }

    [Fact]
    public void Erro_em_laco_para_de_encher_o_disco()
    {
        for (int i = 0; i < 50; i++) ErrorReports.Record("motor", Thrown("de novo"));
        Assert.Equal(10, ErrorReports.ReadAll().Count);
    }

    [Fact]
    public void Tira_o_nome_do_usuario_dos_caminhos()
    {
        var s = ErrorReports.Scrub(@"não achei C:\Users\Joao.Silva\Videos\culto.mp4");
        Assert.DoesNotContain("Joao.Silva", s);
        Assert.Contains("culto.mp4", s);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) Assert.DoesNotContain(profile, ErrorReports.Scrub("arquivo em " + profile + "/x"));
    }

    [Theory]
    [InlineData("senha=abc123 do usuário", "abc123")]
    [InlineData("{\"ma2Password\":\"segredo\"}", "segredo")]
    [InlineData("token: eyJhbGciOiJIUzI1NiJ9", "eyJhbGciOiJIUzI1NiJ9")]
    [InlineData("Authorization: Bearer abcdefghijklmnop", "abcdefghijklmnop")]
    [InlineData("GET https://api.exemplo.com/v1/biblia?key=XYZ987&q=1 falhou", "XYZ987")]
    [InlineData("https://usuario:senha@servidor.com/x", "usuario:senha")]
    [InlineData("mande para joao.silva@gmail.com", "joao.silva@gmail.com")]
    [InlineData("não conectou em 192.168.0.50:30000", "192.168.0.50")]
    public void Tira_senhas_chaves_emails_e_ips(string text, string secret)
    {
        Assert.DoesNotContain(secret, ErrorReports.Scrub(text));
    }

    [Fact]
    public void Nao_estraga_o_que_nao_e_segredo()
    {
        const string stack = "at VJApp.MainForm.Trigger(Int32 layer) in D:\\a\\MainForm.cs:line 574, System.Private.CoreLib, Version=10.0.0.0";
        Assert.Equal(stack, ErrorReports.Scrub(stack));
        Assert.Equal("The given key 'abc' was not present", ErrorReports.Scrub("The given key 'abc' was not present"));
    }

    [Fact]
    public void Sem_endereco_do_painel_o_envio_fica_desligado()
    {
        // o endereço só entra no .exe publicado (segredo do GitHub); nos testes e no PC de quem desenvolve, nada vai
        Assert.False(ErrorReports.RemoteConfigured);
    }

    [Fact]
    public void Erro_da_interface_vem_do_javascript()
    {
        ErrorReports.RecordUiError("""{"type":"uiError","where":"interface (tela)","message":"x is undefined","stack":"TypeError: x is undefined\n    at Grid (https://ui.vj/assets/index-abc.js:1:200)"}""");
        ErrorReports.RecordUiError("""{"type":"uiError","where":"interface (tela)","message":"x is undefined","stack":"TypeError: x is undefined\n    at Grid (https://ui.vj/assets/index-def.js:1:999)"}""");
        Assert.Null(ErrorReports.RecordUiError("""{"type":"outra"}"""));
        Assert.Null(ErrorReports.RecordUiError("não é json"));
        var g = Assert.Single(ErrorReports.Groups(ErrorReports.ReadAll()));
        Assert.Equal(2, g.Count); // outra versão da interface, mesmo erro
    }

    [Fact]
    public async Task Percebe_quando_fechou_sem_aviso()
    {
        await ErrorReports.StartSession();
        ErrorReports.Note("tela: projectOpen");
        // o programa "caiu" sem anotar: a marca da sessão ficou. Grava as últimas ações como o vigia faria.
        ErrorReports.EndSession();
        File.WriteAllText(Path.Combine(Dir, "sessao-diagnostico.json"), JsonSerializer.Serialize(
            new ErrorReports.SessionMark(DateTime.UtcNow.AddMinutes(-5), "1.0.0", 1, [new ErrorAction(DateTime.UtcNow, "tela: projectOpen")], "nada no ar", false)));

        await ErrorReports.StartSession(_ => "Falha do programa: módulo nvwgf2umx.dll");
        var e = Assert.Single(ErrorReports.ReadAll());
        Assert.Equal("fechou sem aviso", e.Where);
        Assert.Equal("fatal", e.Level);
        Assert.Equal("1.0.0", e.Version);
        Assert.Contains("nvwgf2umx.dll", e.Details);
        Assert.Equal("tela: projectOpen", Assert.Single(e.Actions).Text);

        // fechou direito: da próxima vez não anota nada
        ErrorReports.EndSession();
        await ErrorReports.StartSession();
        Assert.Single(ErrorReports.ReadAll());
        ErrorReports.EndSession();
    }

    [Fact]
    public void Dsn_vira_endereco_de_envio()
    {
        var t = ErrorReports.ParseDsn(Dsn);
        Assert.NotNull(t);
        Assert.Equal("https://o42.ingest.sentry.io/api/789/envelope/", t.Value.Url);
        Assert.Contains("sentry_key=abc123", t.Value.Auth);
        Assert.Null(ErrorReports.ParseDsn(""));
        Assert.Null(ErrorReports.ParseDsn("http://abc@host/1"));
        Assert.Null(ErrorReports.ParseDsn("https://host/1"));
    }

    [Fact]
    public void Envelope_tem_excecao_pilha_e_acoes()
    {
        ErrorReports.Note("tela: setBpm");
        var e = ErrorReports.Record("tela", new Exception("fora", Thrown("dentro")))!;
        var lines = ErrorReports.BuildEnvelope(e, Dsn, "pc1").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        using var ev = JsonDocument.Parse(lines[2]);
        var root = ev.RootElement;
        Assert.Equal(e.Id, root.GetProperty("event_id").GetString());
        Assert.Equal("pc1", root.GetProperty("user").GetProperty("id").GetString());
        var values = root.GetProperty("exception").GetProperty("values");
        Assert.Equal(2, values.GetArrayLength());
        Assert.Equal("InvalidOperationException", values[0].GetProperty("type").GetString()); // a causa primeiro
        Assert.Equal("Exception", values[1].GetProperty("type").GetString());
        Assert.Equal("tela: setBpm", root.GetProperty("breadcrumbs").GetProperty("values")[0].GetProperty("message").GetString());
        Assert.Equal(e.Fingerprint, root.GetProperty("fingerprint")[0].GetString());
    }

    [Fact]
    public async Task Envia_so_com_permissao_e_guarda_sem_internet()
    {
        Environment.SetEnvironmentVariable("VJ_SENTRY_DSN", Dsn);
        var posts = new List<string>();
        bool online = false;
        ErrorReports.Post = (url, auth, body) => online ? Task.FromResult(Add(posts, body)) : throw new HttpRequestException("sem rede");
        try
        {
            ErrorReports.Record("motor", Thrown("a"));
            Assert.Equal(1, ErrorReports.PendingCount()); // ainda não perguntou: guarda
            Assert.Equal(0, await ErrorReports.FlushAsync());

            ErrorReports.SetRemote(true);
            Assert.Equal(0, await ErrorReports.FlushAsync()); // sem internet: fica guardado
            Assert.Equal(1, ErrorReports.PendingCount());

            online = true;
            Assert.Equal(1, await ErrorReports.FlushAsync());
            Assert.Equal(0, ErrorReports.PendingCount());
            Assert.Single(posts);

            // o mesmo erro muitas vezes no dia: o painel recebe só alguns (economiza o plano grátis)
            for (int i = 0; i < 8; i++) ErrorReports.Record("vídeo", Thrown("b"));
            await ErrorReports.FlushAsync();
            // ("a" e "b" saem do mesmo lugar do código: são o mesmo erro, e "a" já tinha ido)
            Assert.Equal(ErrorReports.MaxSentPerFingerprintPerDay, posts.Count);

            // não quer mais: para de guardar e apaga o que esperava
            ErrorReports.SetRemote(false);
            ErrorReports.Record("motor", Thrown("c"));
            Assert.Equal(0, ErrorReports.PendingCount());
        }
        finally
        {
            Environment.SetEnvironmentVariable("VJ_SENTRY_DSN", null);
        }

        static int Add(List<string> list, string body) { lock (list) list.Add(body); return 200; }
    }

    [Fact]
    public void Relatorio_zip_tem_texto_e_arquivos()
    {
        ErrorReports.Record("motor", Thrown("para o relatório"));
        var zip = Path.Combine(Dir, "r.zip");
        ErrorReports.ExportZip(zip);
        using var z = ZipFile.OpenRead(zip);
        Assert.Contains(z.Entries, x => x.Name == "relatorio.txt");
        Assert.Contains(z.Entries, x => x.Name == "erros.jsonl");
        using var r = new StreamReader(z.GetEntry("relatorio.txt")!.Open());
        Assert.Contains("para o relatório", r.ReadToEnd());
    }

    [Fact]
    public void Linha_cortada_no_arquivo_nao_atrapalha()
    {
        ErrorReports.Record("motor", Thrown("ok"));
        File.AppendAllText(ErrorReports.JsonPath, "{\"Id\":\"cortad");
        Assert.Single(ErrorReports.ReadAll());
    }
}
