using System.Text.Json;
using System.Text.Json.Nodes;

namespace VJApp;

/// <summary>
/// Aparência da tela de controle: tamanho (100%, 125%, 150%) e tema de alto contraste. Pensado para cabine
/// escura, voluntários de todas as idades e notebook 1366×768. Fica salvo neste PC (interface.json).
/// </summary>
sealed partial class MainForm
{
    sealed class AppearanceSettings
    {
        /// <summary>Tamanho da tela de controle em %, de 80 a 200.</summary>
        public int Scale { get; set; } = 100;
        public bool HighContrast { get; set; }
    }

    static string AppearancePath => Path.Combine(AppDataDir, "interface.json");
    AppearanceSettings _appearance = LoadAppearance();

    static AppearanceSettings LoadAppearance()
    {
        try
        {
            var a = File.Exists(AppearancePath) ? JsonSerializer.Deserialize<AppearanceSettings>(File.ReadAllText(AppearancePath)) ?? new() : new();
            a.Scale = Math.Clamp(a.Scale, 80, 200);
            return a;
        }
        catch { return new(); }
    }

    /// <summary>O zoom do WebView aumenta tudo junto (texto, botões, grade), como o Ctrl+ do navegador.</summary>
    void ApplyAppearance()
    {
        try { _web.ZoomFactor = _appearance.Scale / 100.0; } catch { }
        Send(new { type = "appearance", scale = _appearance.Scale, highContrast = _appearance.HighContrast });
    }

    void OnAppearanceMessage(JsonNode msg)
    {
        if ((int?)msg["scale"] is int scale) _appearance.Scale = Math.Clamp(scale, 80, 200);
        if ((bool?)msg["highContrast"] is bool hc) _appearance.HighContrast = hc;
        try { SafeFile.WriteAllText(AppearancePath, JsonSerializer.Serialize(_appearance)); } catch { }
        ApplyAppearance();
    }
}
