using Microsoft.Data.Sqlite;
using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Importar Bíblias nos formatos que as igrejas costumam ter (MySword, MyBible, Zefania, OSIS, JSON).</summary>
public class BibleImportTests : TempDirTest
{
    // o importador recusa arquivo com menos de 100 versículos: gera Gênesis 1–5 com 30 versículos cada
    static IEnumerable<(int Chapter, int Verse, string Text)> Sample() =>
        from c in Enumerable.Range(1, 5) from v in Enumerable.Range(1, 30) select (c, v, $"Texto {c}:{v}");

    static void AssertGenesis(BibleText bible)
    {
        Assert.Equal(150, bible.Info.Verses);
        var gen = bible.Books[0];
        Assert.Equal("GEN", gen.Id);
        Assert.Equal("Gênesis", gen.Name);
        Assert.Equal(5, gen.Chapters.Count);
        Assert.Equal("Texto 3:7", gen.Chapters[2][6]);
    }

    [Fact]
    public void ZefaniaXml()
    {
        var path = Path.Combine(Dir, "biblia.xml");
        var verses = string.Concat(Sample().GroupBy(x => x.Chapter).Select(ch =>
            $"<CHAPTER cnumber=\"{ch.Key}\">" + string.Concat(ch.Select(v => $"<VERS vnumber=\"{v.Verse}\">{v.Text}</VERS>")) + "</CHAPTER>"));
        File.WriteAllText(path, $"<XMLBIBLE><BIBLEBOOK bnumber=\"1\">{verses}</BIBLEBOOK></XMLBIBLE>");
        AssertGenesis(BibleImport.Load(path, "Teste", "TST"));
    }

    [Fact]
    public void OsisXml()
    {
        var path = Path.Combine(Dir, "biblia.osis");
        var verses = string.Concat(Sample().Select(v => $"<verse osisID=\"Gen.{v.Chapter}.{v.Verse}\">{v.Text}</verse>"));
        File.WriteAllText(path, $"<osis><osisText><div>{verses}</div></osisText></osis>");
        AssertGenesis(BibleImport.Load(path, "Teste", "TST"));
    }

    [Fact]
    public void JsonPorCapitulos()
    {
        var path = Path.Combine(Dir, "biblia.json");
        var chapters = Sample().GroupBy(x => x.Chapter).Select(ch => ch.Select(v => v.Text).ToArray()).ToArray();
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new[] { new { name = "Gênesis", chapters } }));
        AssertGenesis(BibleImport.Load(path, "Teste", "TST"));
    }

    [Fact]
    public void MySwordSqlite()
    {
        var path = Path.Combine(Dir, "biblia.bbl.mybible");
        Sqlite(path, "CREATE TABLE Bible (Book INT, Chapter INT, Verse INT, Scripture TEXT)", "INSERT INTO Bible VALUES (1, $c, $v, $t)");
        AssertGenesis(BibleImport.Load(path, "Teste", "TST"));
    }

    [Fact]
    public void MyBibleSqlite()
    {
        var path = Path.Combine(Dir, "biblia.SQLite3");
        Sqlite(path, "CREATE TABLE verses (book_number INT, chapter INT, verse INT, text TEXT)", "INSERT INTO verses VALUES (10, $c, $v, $t)");
        AssertGenesis(BibleImport.Load(path, "Teste", "TST"));
    }

    [Fact]
    public void NotasEMarcacoesSaemDoTexto()
    {
        var path = Path.Combine(Dir, "biblia.bbl.mybible");
        Sqlite(path, "CREATE TABLE Bible (Book INT, Chapter INT, Verse INT, Scripture TEXT)", "INSERT INTO Bible VALUES (1, $c, $v, $t)",
            t => t == "Texto 1:1" ? "No princípio<RF>nota de rodapé<Rf> criou <WH1254>Deus" : t);
        Assert.Equal("No princípio criou Deus", BibleImport.Load(path, "Teste", "TST").Books[0].Chapters[0][0]);
    }

    [Fact]
    public void ArquivoComPoucosVersiculosEhRecusado()
    {
        var path = Path.Combine(Dir, "pouco.json");
        File.WriteAllText(path, "[{\"chapters\":[[\"um\",\"dois\"]]}]");
        Assert.Throws<InvalidDataException>(() => BibleImport.Load(path, "Teste", "TST"));
    }

    [Fact]
    public void FormatoDesconhecidoEhRecusado()
    {
        var path = Path.Combine(Dir, "biblia.txt");
        File.WriteAllText(path, "Gênesis 1:1 No princípio");
        Assert.Throws<InvalidDataException>(() => BibleImport.Load(path, "Teste", "TST"));
    }

    static void Sqlite(string path, string create, string insert, Func<string, string>? text = null)
    {
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = create;
            cmd.ExecuteNonQuery();
            using var tx = db.BeginTransaction();
            foreach (var (c, v, t) in Sample())
            {
                using var ins = db.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = insert;
                ins.Parameters.AddWithValue("$c", c);
                ins.Parameters.AddWithValue("$v", v);
                ins.Parameters.AddWithValue("$t", text?.Invoke(t) ?? t);
                ins.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
