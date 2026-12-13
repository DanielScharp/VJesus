using System.Drawing.Text;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VJApp.Engine;
using VJApp.Model;

namespace VJApp;

/// <summary>Aba Letras: biblioteca de músicas, projeção de slides e estilo do texto.</summary>
sealed partial class MainForm
{
    readonly LyricsFeed _lyricsFeed = new();
    LyricsLibrary _lyrics = LyricsLibrary.LoadOrDefault(LyricsLibrary.DefaultPath);

    // o que está no telão agora
    string? _liveSongId;
    int _liveSlide = -1;
    string? _liveText;     // texto do slide (ou texto rápido)
    bool _blank;

    void OnLyricsMessage(string type, JsonNode msg)
    {
        switch (type)
        {
            case "lyricsSave":
            {
                var song = msg["song"].Deserialize<Song>(JsonRead);
                if (song == null) return;
                song.Title = string.IsNullOrWhiteSpace(song.Title) ? "Sem título" : song.Title.Trim();
                song.UpdatedAt = DateTime.Now;
                int i = _lyrics.Songs.FindIndex(s => s.Id == song.Id);
                if (i >= 0) _lyrics.Songs[i] = song; else _lyrics.Songs.Add(song);
                LyricsChanged(sendLibrary: false);
                Send(new { type = "lyricsSong", song }); // só a música que mudou, não a biblioteca inteira
                // se é a música no telão, reprojeta o slide atual com o texto novo
                if (_liveSongId == song.Id && _liveSlide >= 0) ShowSlide(song.Id, _liveSlide, fire: false);
                break;
            }
            case "lyricsDelete":
                foreach (var gone in _lyrics.Songs.Where(s => s.Id == (string?)msg["id"]))
                    ToTrash("song", "Música: " + gone.Title, gone);
                _lyrics.Songs.RemoveAll(s => s.Id == (string?)msg["id"]);
                LyricsChanged(sendLibrary: false);
                Send(new { type = "lyricsSongRemoved", id = (string?)msg["id"] });
                break;
            case "lyricsImport":
                ImportSongs();
                break;
            case "lyricsWebSearch":
                _ = SearchLyricsOnlineAsync((string?)msg["query"] ?? "");
                break;
            case "lyricsShow":
                ShowSlide((string)msg["songId"]!, (int)msg["slide"]!);
                break;
            case "lyricsText":
                _liveSongId = null;
                _liveBible = null;
                _liveSlide = -1;
                _liveText = (string?)msg["text"];
                _blank = false;
                UpdateLyricsOutput();
                break;
            case "lyricsClear":
                ClearLyrics();
                break;
            case "lyricsBlank":
                _blank = (bool?)msg["blank"] ?? !_blank;
                UpdateLyricsOutput();
                break;
            case "lyricsStep":
                StepSlide((int)msg["direction"]!);
                break;
            case "lyricsStyle":
                // muda o estilo padrão ou o de uma cena
                if (msg["style"].Deserialize<LyricStyle>(JsonRead) is { } style)
                {
                    if ((string?)msg["sceneId"] is { } sceneId && _lyrics.Scenes.FirstOrDefault(s => s.Id == sceneId) is { } scene)
                        scene.Style = style;
                    else
                        _lyrics.Style = style;
                    LyricsChanged(sendLibrary: false);
                    UpdateLyricsOutput(quiet: true);
                }
                break;
            case "lyricsSceneSave":
                if (msg["scene"].Deserialize<LyricScene>(JsonRead) is { } sc)
                {
                    int i = _lyrics.Scenes.FindIndex(s => s.Id == sc.Id);
                    if (i >= 0) _lyrics.Scenes[i] = sc; else _lyrics.Scenes.Add(sc);
                    LyricsChanged(sendLibrary: false);
                    SendLyricsScenes();
                    UpdateLyricsOutput(quiet: true);
                }
                break;
            case "lyricsSceneDelete":
            {
                string? id = (string?)msg["id"];
                _lyrics.Scenes.RemoveAll(s => s.Id == id);
                foreach (var s in _lyrics.Songs.Where(s => s.SceneId == id)) s.SceneId = null;
                LyricsChanged();
                UpdateLyricsOutput(quiet: true);
                break;
            }
            case "lyricsPickBackground":
            {
                // fundo direto na letra: imagem ou vídeo do computador (a música ou um slide)
                using var dlg = new OpenFileDialog
                {
                    Title = "Fundo da letra: imagem ou vídeo",
                    Filter = "Imagens e vídeos|" + string.Join(";", LyricsMedia.Extensions.Select(e => "*" + e)) + "|Todos os arquivos|*.*",
                };
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (!LyricsMedia.IsFile(dlg.FileName))
                {
                    Send(new { type = "error", message = "Escolha uma imagem (png, jpg…) ou um vídeo (mp4, mov…)." });
                    return;
                }
                Send(new { type = "lyricsBackgroundPicked", requestId = (string?)msg["requestId"], path = dlg.FileName });
                break;
            }
            case "lyricsToGrid":
            {
                // coloca o clip "Letras" na célula pedida e já toca
                int l = (int)msg["layer"]!, c = (int)msg["column"]!;
                _comp.Layers[l].Clips[c] = new Clip { Kind = ClipKind.Lyrics, Name = "Letras" };
                Trigger(l, c);
                CompositionChanged();
                break;
            }
        }
    }

    /// <param name="fire">false = só reprojeta (texto editado, recuperação): não manda os comandos do slide de novo.</param>
    void ShowSlide(string songId, int slide, bool fire = true)
    {
        var song = _lyrics.Songs.FirstOrDefault(s => s.Id == songId);
        if (song == null) return;
        var slides = LyricsLibrary.Slides(song.Text);
        if (slides.Count == 0) return;
        ErrorReports.Note($"letra no ar: \"{song.Title}\" slide {Math.Clamp(slide, 0, slides.Count - 1) + 1}");
        _liveSongId = songId;
        _liveBible = null;
        _liveSlide = Math.Clamp(slide, 0, slides.Count - 1);
        _liveText = slides[_liveSlide].Text;
        _blank = false;
        if (fire) FireActions(slides[_liveSlide].Actions, $"{song.Title}, slide {_liveSlide + 1}");
        UpdateLyricsOutput(); // antes do fundo: garante o clip Letras no ar (o fundo-arquivo entra na layer de baixo dele)
        ApplyLyricsBackground(slides[_liveSlide].BackgroundFor(song), warn: fire);
    }

    /// <summary>"Aba" de mentira dos fundos-arquivo da letra: não acendem nenhuma célula do grid.</summary>
    const string LyricsBgDeck = "letra-fundo";

    /// <summary>
    /// Fundo-arquivo (imagem ou vídeo escolhido na letra): toca na layer logo abaixo do clip Letras, como se fosse
    /// um clip, com a transição da layer. Achar o arquivo: o caminho; senão a cópia na pasta de mídia do projeto.
    /// </summary>
    void ApplyLyricsFileBackground(string background, bool warn)
    {
        string? projectDir = _projectPath != null ? Path.GetDirectoryName(Path.GetFullPath(_projectPath)) : null;
        string? mediaDir = _projectPath != null ? MediaDirFor(_projectPath) : null;
        if (LyricsMedia.Locate(background, projectDir, mediaDir) is not { } file)
        {
            if (warn) Send(new { type = "error", message = $"Fundo da letra: não achei o arquivo {Path.GetFileName(background.Replace('\\', '/'))}. Escolha de novo no ✎ do slide." });
            return;
        }
        int lyricsLayer = _comp.Layers.FindIndex(l => l.PlayingClip?.Kind == ClipKind.Lyrics);
        if (lyricsLayer < 0) return;
        if (lyricsLayer == 0)
        {
            if (warn) Send(new { type = "error", message = "Para o fundo da letra aparecer, o clip Letras precisa estar numa layer de cima (o fundo entra na layer logo abaixo dele)." });
            return;
        }
        int layer = lyricsLayer - 1;
        var now = _comp.Layers[layer];
        if (now.ActiveDeck == LyricsBgDeck && now.PlayingClip?.Path is { } playing
            && string.Equals(SafeFullPath(playing), SafeFullPath(file), StringComparison.OrdinalIgnoreCase)) return; // já está no ar
        Trigger(layer, 0, Clip.FromFile(file), LyricsBgDeck);
        SendComposition(withThumbs: false);
    }

    /// <summary>
    /// Fundo escolhido na letra (na música ou só no slide): toca o clip com esse nome, se ainda não estiver no ar.
    /// A troca usa a transição da layer, como clicar no grid.
    /// </summary>
    void ApplyLyricsBackground(string? name, bool warn)
    {
        if (name == null) return;
        if (LyricsMedia.IsFile(name)) { ApplyLyricsFileBackground(name, warn); return; }
        if (ClipFind.ByName(_comp, name) is not { } hit)
        {
            if (warn) Send(new { type = "error", message = $"Fundo \"{name}\": não achei um clip com esse nome no grid." });
            return;
        }
        var layer = _comp.Layers[hit.Layer];
        if (layer.PlayingClip == hit.Clip) return; // já está no ar
        if (layer.PlayingClip?.Kind == ClipKind.Lyrics)
        {
            if (warn) Send(new { type = "error", message = $"O fundo \"{name}\" está na mesma layer do clip Letras ({layer.Name}). Coloque o fundo numa layer de baixo." });
            return;
        }
        Trigger(hit.Layer, hit.Column, hit.Clip, hit.DeckId);
        SendComposition(withThumbs: false);
    }

    /// <summary>Fim da música: tira a letra do telão e da tela de retorno (atual e próximo).</summary>
    void ClearLyrics()
    {
        bool wasBible = _liveBible != null;
        _liveBible = null;
        _liveSongId = null;
        _liveSlide = -1;
        _liveText = null;
        _blank = false;
        UpdateLyricsOutput(quiet: true);
        if (wasBible) SendBibleState();
    }

    /// <summary>Próximo/anterior slide da música no telão (teclado, OSC, celular).</summary>
    void StepSlide(int direction)
    {
        if (_liveBible != null) { StepBible(direction); return; }
        if (_liveSongId == null) return;
        // no último (ou no primeiro) slide, "próximo" só reprojeta: não repete o comando de luz dele
        int count = _lyrics.Songs.FirstOrDefault(s => s.Id == _liveSongId) is { } song ? LyricsLibrary.Slides(song.Text).Count : 0;
        int target = _liveSlide + direction;
        ShowSlide(_liveSongId, target, fire: target >= 0 && target < count);
    }

    /// <summary>Estilo do que está no telão: cena da música, cena e ajustes do slide.</summary>
    LyricStyle LiveStyle()
    {
        if (_liveBible != null || LiveIsHolyricsVerse) return BibleStyle();
        if (_liveSongId == null) return _lyrics.Style;
        var song = _lyrics.Songs.FirstOrDefault(s => s.Id == _liveSongId);
        var slides = song != null ? LyricsLibrary.Slides(song.Text) : [];
        var slide = _liveSlide >= 0 && _liveSlide < slides.Count ? slides[_liveSlide] : null;
        return _lyrics.ResolveStyle(song, slide);
    }

    void UpdateLyricsOutput(bool quiet = false)
    {
        _lyricsFeed.Show(_blank ? null : _liveText, LiveStyle());
        UpdateKinetic();
        SendLyricsState();
        VoiceSyncLive();
        if (!_blank && !string.IsNullOrEmpty(_liveText)) EnsureLyricsClip(quiet); // slide vazio do fim: não liga o clip
    }

    /// <summary>
    /// Letra, versículo ou texto indo ao ar sem o clip "Letras" tocando: antes nada aparecia no telão e a
    /// pessoa precisava descobrir que faltava o clip. Agora o VJesus liga o clip sozinho (ou coloca na grade).
    /// </summary>
    void EnsureLyricsClip(bool quiet)
    {
        if (_comp.Layers.Any(l => l.PlayingClip?.Kind == ClipKind.Lyrics)) return;
        for (int l = _comp.Layers.Count - 1; l >= 0; l--)
        {
            int c = Array.FindIndex(_comp.Layers[l].Clips, x => x?.Kind == ClipKind.Lyrics);
            if (c < 0) continue;
            Trigger(l, c);
            SendComposition(withThumbs: false);
            if (!quiet) Send(new { type = "notice", message = $"Liguei o clip Letras (layer {_comp.Layers[l].Name}) para o texto aparecer no telão." });
            return;
        }
        // não tem clip Letras na aba: coloca na layer de cima, na primeira coluna livre
        int top = _comp.Layers.Count - 1;
        int col = Array.FindIndex(_comp.Layers[top].Clips, x => x == null);
        if (col < 0) col = _comp.Columns - 1;
        _comp.Layers[top].Clips[col] = new Clip { Kind = ClipKind.Lyrics, Name = "Letras" };
        Trigger(top, col);
        CompositionChanged();
        if (!quiet) Send(new { type = "notice", message = $"Coloquei o clip Letras na layer {_comp.Layers[top].Name} (coluna {col + 1}) para o texto aparecer no telão." });
    }

    void ImportSongs()
    {
        using var dlg = new OpenFileDialog
        {
            Filter = "Letras em texto|*.txt|Todos os arquivos|*.*",
            Title = "Importar letras (.txt: um arquivo por música)",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        int count = 0;
        foreach (var file in dlg.FileNames)
        {
            try
            {
                string text = File.ReadAllText(file, Encoding.UTF8);
                _lyrics.Songs.Add(new Song { Title = Path.GetFileNameWithoutExtension(file), Text = text.Trim() });
                count++;
            }
            catch (Exception ex)
            {
                Send(new { type = "error", message = $"Não consegui importar {Path.GetFileName(file)}: {ex.Message}" });
            }
        }
        LyricsChanged();
        Send(new { type = "notice", message = $"{count} música(s) importada(s)" });
    }

    void LyricsChanged(bool sendLibrary = true)
    {
        ScheduleLyricsSave();
        if (sendLibrary) SendLyricsLibrary();
        WarmUpKinetic();
    }

    // ---- gravação da biblioteca: 1 s depois da última mudança, fora da thread da tela ----
    System.Windows.Forms.Timer? _lyricsSaveTimer;
    Task _lyricsWrite = Task.CompletedTask;
    readonly object _lyricsWriteLock = new();
    bool _lyricsDirty;

    /// <summary>
    /// Digitando no editor, cada alteração gravava o letras.json inteiro (milhares de músicas) na hora,
    /// travando a tela em PC com HD. Agora junta as mudanças e grava uma vez, 1 s depois da última.
    /// </summary>
    void ScheduleLyricsSave()
    {
        _lyricsDirty = true;
        if (_lyricsSaveTimer == null)
        {
            _lyricsSaveTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _lyricsSaveTimer.Tick += (_, _) => { _lyricsSaveTimer!.Stop(); SaveLyricsNow(wait: false); };
        }
        _lyricsSaveTimer.Stop();
        _lyricsSaveTimer.Start();
    }

    /// <summary>Grava o que estiver pendente. O texto é montado aqui (a biblioteca só muda nesta thread) e o disco fica com outra thread, uma gravação por vez e na ordem.</summary>
    void SaveLyricsNow(bool wait)
    {
        _lyricsSaveTimer?.Stop();
        if (_lyricsDirty)
        {
            _lyricsDirty = false;
            string json = _lyrics.ToJson();
            lock (_lyricsWriteLock)
                _lyricsWrite = _lyricsWrite.ContinueWith(_ =>
                {
                    try { SafeFile.WriteAllText(LyricsLibrary.DefaultPath, json); }
                    catch (Exception ex) { Send(new { type = "error", message = "Não consegui salvar a biblioteca de músicas: " + ex.Message }); }
                }, TaskScheduler.Default);
        }
        if (wait) try { _lyricsWrite.Wait(10000); } catch { }
    }

    /// <summary>Erro fatal: grava na hora o que estava pendente (de qualquer thread; o programa vai fechar).</summary>
    internal void SaveLyricsOnCrash()
    {
        if (!_lyricsDirty) return;
        try { SafeFile.WriteAllText(LyricsLibrary.DefaultPath, _lyrics.ToJson()); _lyricsDirty = false; } catch { }
    }

    /// <summary>Só as cenas e o estilo (mudam raramente e não precisam levar as músicas junto).</summary>
    void SendLyricsScenes() => Send(new { type = "lyricsScenes", style = _lyrics.Style, scenes = _lyrics.Scenes });

    void SendLyricsLibrary() => Send(new
    {
        type = "lyricsLibrary",
        songs = _lyrics.Songs.OrderByDescending(s => s.Favorite).ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase),
        style = _lyrics.Style,
        scenes = _lyrics.Scenes,
    });

    void SendLyricsState()
    {
        SendStage();
        SendLyricsStateOnly();
    }

    void SendLyricsStateOnly() => Send(new
    {
        type = "lyricsState",
        songId = _liveSongId,
        slide = _liveSlide,
        text = _liveText,
        blank = _blank,
    });

    void SendFonts()
    {
        using var fonts = new InstalledFontCollection();
        var imported = FontStore.Families.Distinct().OrderBy(f => f).ToArray();
        var payload = new
        {
            type = "fonts",
            list = imported.Concat(fonts.Families.Select(f => f.Name)).Distinct().ToArray(),
            imported,
            // arquivos para a interface carregar (@font-face) e mostrar as prévias com a fonte certa
            faces = FontStore.Files.Select(f => new
            {
                family = f.Family,
                url = "https://fonts.vj/" + string.Join("/", Path.GetRelativePath(FontStore.Dir, f.File).Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString)),
                bold = f.Bold,
                italic = f.Italic,
            }),
        };
        Send(payload);
        _stageWindow?.Post(JsonSerializer.Serialize(payload, Json));
    }

    /// <summary>Fontes próprias do VJesus: importar arquivos, baixar do Google Fonts, apagar.</summary>
    void OnFontMessage(string type, JsonNode msg)
    {
        switch (type)
        {
            case "fontsImport":
            {
                using var dlg = new OpenFileDialog
                {
                    Title = "Importar fontes (.ttf, .otf ou o .zip baixado do Google Fonts)",
                    Filter = "Fontes|*.ttf;*.otf;*.zip|Todos os arquivos|*.*",
                    Multiselect = true,
                };
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    int n = FontStore.Import(dlg.FileNames);
                    Send(new { type = "notice", message = n > 0 ? $"{n} arquivo(s) de fonte importado(s)" : "Nenhum arquivo .ttf ou .otf encontrado" });
                }
                catch (Exception ex) { Send(new { type = "error", message = $"Não consegui importar as fontes: {ex.Message}" }); }
                FontsChanged();
                break;
            }
            case "fontsList":
                SendFonts();
                break;
            case "fontsGoogle":
                _ = DownloadGoogleFontAsync((string?)msg["family"] ?? "");
                break;
            case "fontsDelete":
                if ((string?)msg["family"] is { } fam) { FontStore.Delete(fam); FontsChanged(); }
                break;
        }
    }

    async Task DownloadGoogleFontAsync(string family)
    {
        Send(new { type = "fontsBusy", family });
        try
        {
            int n = await FontStore.DownloadGoogleAsync(family);
            Send(new { type = "notice", message = $"Fonte {family.Trim()} instalada no VJesus ({n} estilos)" });
        }
        catch (Exception ex) { Send(new { type = "error", message = $"Google Fonts: {ex.Message}" }); }
        Send(new { type = "fontsBusy", family = (string?)null });
        FontsChanged();
    }

    void FontsChanged()
    {
        SendFonts();
        UpdateLyricsOutput(quiet: true); // redesenha o que está no telão com a fonte nova
    }
}
