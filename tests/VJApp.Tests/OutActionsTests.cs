using System.Text;
using VJApp.Control;
using VJApp.Model;

namespace VJApp.Tests;

/// <summary>Comandos para a grandMA2, OSC e MIDI que slides e clips mandam ao entrar no ar.</summary>
public class OutActionsTests
{
    [Theory]
    [InlineData("ma2: Go Executor 1.1", "ma2", "Go Executor 1.1")]
    [InlineData("grandMA2:Goto Executor 1.1 Cue 3", "ma2", "Goto Executor 1.1 Cue 3")]
    [InlineData("OSC: /cue/go 1", "osc", "/cue/go 1")]
    [InlineData(" midi : nota 60 ", "midi", "nota 60")]
    public void SeparaTipoEComando(string action, string kind, string command) =>
        Assert.Equal((kind, command), OutActions.Split(action));

    [Theory]
    [InlineData("")]
    [InlineData("Go Executor 1.1")]
    [InlineData("dmx: 1 at 50")]
    [InlineData("ma2:   ")]
    public void AcaoInvalida(string action) => Assert.Null(OutActions.Split(action));

    [Fact]
    public void SlideComComandos()
    {
        var slides = Lyrics.Slides("[Refrão]\n{ma2: Goto Executor 1.1 Cue 3}\n{osc: /luz 1}\nSanto, santo\n\n{MA2: Go Executor 1.1}\nDigno és\n\nSem comando");
        Assert.Equal(3, slides.Count);
        Assert.Equal(["ma2: Goto Executor 1.1 Cue 3", "osc: /luz 1"], slides[0].Actions);
        Assert.Equal("Refrão", slides[0].Label);
        Assert.Equal("Santo, santo", slides[0].Text);
        Assert.Equal(["ma2: Go Executor 1.1"], slides[1].Actions);
        Assert.Equal("Digno és", slides[1].Text);
        Assert.Empty(slides[2].Actions);
    }

    [Fact]
    public void LoginDaMa2()
    {
        Assert.Equal("Login \"administrator\" \"admin\"", OutActions.Ma2Login("administrator", "admin"));
        Assert.Equal("Login \"op\" \"\"", OutActions.Ma2Login("op", ""));
    }

    [Fact]
    public void TelnetTiraNegociacaoECores()
    {
        // IAC DO ECHO, IAC WILL SGA, texto com cor ANSI
        byte[] data = [255, 253, 1, 255, 251, 3, .. Encoding.ASCII.GetBytes("\x1b[32mLogged in as User 'administrator'\x1b[0m\r\n")];
        var reply = new List<byte>();
        string text = OutActions.TelnetText(data, reply);
        Assert.Equal("Logged in as User 'administrator'\r\n", text);
        Assert.Equal([255, 252, 1, 255, 254, 3], reply);
    }

    [Theory]
    [InlineData("Error #72: COMMAND NOT EXECUTED", true)]
    [InlineData("Logged in as User 'administrator'", false)]
    public void ErroDaMa2(string line, bool error) => Assert.Equal(error, OutActions.Ma2IsError(line));

    static List<(string, float)> ParseOsc(byte[] data)
    {
        var got = new List<(string, float)>();
        OscServer.Parse(data, (a, v) => got.Add((a, v)));
        return got;
    }

    [Fact]
    public void OscComInteiro() => Assert.Equal([("/cue/go", 1f)], ParseOsc(OutActions.Osc("/cue/go 1")));

    [Fact]
    public void OscComFloatEVirgula() => Assert.Equal([("/fader", 0.5f)], ParseOsc(OutActions.Osc("/fader 0,5")));

    [Fact]
    public void OscSemArgumento() => Assert.Equal([("/composition/columns/2/connect", 1f)], ParseOsc(OutActions.Osc("/composition/columns/2/connect")));

    [Fact]
    public void OscComTextoEntreAspas()
    {
        var b = OutActions.Osc("/cmd \"Go Executor 1.1\"");
        // endereço "/cmd" (8 bytes), tags ",s" (4 bytes), texto "Go Executor 1.1" + zero (16 bytes)
        Assert.Equal(28, b.Length);
        Assert.Equal(",s", Encoding.ASCII.GetString(b, 8, 2));
        Assert.Equal("Go Executor 1.1", Encoding.ASCII.GetString(b, 12, 15));
        Assert.Equal(0, b.Length % 4);
    }

    [Fact]
    public void OscPrecisaDeBarra() => Assert.Throws<FormatException>(() => OutActions.Osc("cue go"));

    [Theory]
    [InlineData("nota 60", "note", 0, 60, 127)]
    [InlineData("nota 60 100 canal 2", "note", 1, 60, 100)]
    [InlineData("note 1 ch16", "note", 15, 1, 127)]
    [InlineData("cc 7 64", "cc", 0, 7, 64)]
    [InlineData("Programa 5 canal 10", "pc", 9, 5, 127)]
    [InlineData("noteoff 60", "noteoff", 0, 60, 127)]
    public void Midi(string command, string type, int channel, int number, int value) =>
        Assert.Equal(new OutActions.MidiMessage(type, channel, number, value), OutActions.Midi(command));

    [Fact]
    public void MidiBytes()
    {
        Assert.Equal([0x91, 60, 100], OutActions.Midi("nota 60 100 canal 2").ToBytes());
        Assert.Equal([0xB0, 7, 64], OutActions.Midi("cc 7 64").ToBytes());
        Assert.Equal([0xC9, 5], OutActions.Midi("pc 5 canal 10").ToBytes());
    }

    [Theory]
    [InlineData("nota")]
    [InlineData("nota 200")]
    [InlineData("nota 60 canal 17")]
    [InlineData("pitch 3")]
    [InlineData("nota sessenta")]
    public void MidiErrado(string command) => Assert.Throws<FormatException>(() => OutActions.Midi(command));

    [Fact]
    public void ProblemaExplicado()
    {
        Assert.Null(OutActions.Problem("ma2: Go Executor 1.1"));
        Assert.Null(OutActions.Problem("midi: nota 60"));
        Assert.NotNull(OutActions.Problem("osc: semBarra"));
        Assert.NotNull(OutActions.Problem("Go Executor 1.1"));
    }

    [Fact]
    public void AcoesDoClipSobrevivemACopia()
    {
        var clip = new Clip { Kind = ClipKind.Video, Path = "a.mp4", Name = "a", Props = new ClipProps { Actions = ["ma2: Go Executor 2.1"] } };
        var copy = ClipCopy.Copy(clip);
        Assert.Equal(["ma2: Go Executor 2.1"], copy.Props!.Actions);
        copy.Props.Actions!.Add("osc: /x");
        Assert.Single(clip.Props.Actions!);
    }
}
