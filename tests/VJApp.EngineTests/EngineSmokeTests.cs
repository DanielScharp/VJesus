using Vortice.Direct3D;
using VJApp.Engine;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace VJApp.EngineTests;

/// <summary>
/// Liga o motor de vídeo de verdade, pelo WARP (o Direct3D desenhado pelo processador, que existe em todo
/// Windows), e espera ele entregar quadros sem erro. Pega shader que não compila, efeito quebrado e
/// erro na inicialização antes de o programa chegar às igrejas.
/// </summary>
public class EngineSmokeTests
{
    [Theory]
    [InlineData(FeatureLevel.Level_11_0)] // placas atuais: shaders 5_0
    [InlineData(FeatureLevel.Level_10_0)] // placas antigas (Intel HD 2000/3000): shaders 4_0
    public void MotorDesenhaQuadrosSemErro(FeatureLevel level)
    {
        var errors = new List<string>();
        var effectsDir = Path.Combine(AppContext.BaseDirectory, "Shaders", "Effects");
        var defs = EffectLibrary.Load(effectsDir, errors);
        Assert.NotEmpty(defs);

        Renderer.ForceWarp = level;
        try
        {
            var frames = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var r = new Renderer(2, defs);
            r.Error += ex => { lock (errors) errors.Add("motor: " + ex); };
            r.EffectError += m => { lock (errors) errors.Add(m); };
            r.Stats += fps => frames.TrySetResult(fps);

            // a primeira estatística sai depois de 1 s de quadros desenhados
            bool drew = frames.Task.Wait(TimeSpan.FromSeconds(60));
            lock (errors) Assert.True(errors.Count == 0, string.Join("\n", errors));
            Assert.True(drew, "o motor não entregou nenhum quadro em 60 s");
            Assert.True(frames.Task.Result > 0);
            Assert.StartsWith(level == FeatureLevel.Level_10_0 ? "DirectX 10" : "DirectX 11", r.DeviceLevel);
        }
        finally { Renderer.ForceWarp = null; }
    }
}
