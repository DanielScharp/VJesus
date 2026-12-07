using System.Text.Json;
using System.Text.Json.Nodes;
using VJApp.Model;

namespace VJApp;

/// <summary>
/// Carrossel: cada aba de clips pode passar sozinha de coluna em coluna, num tempo próprio, em todas
/// as layers da aba ou só nas escolhidas. Volta para a primeira coluna depois da última.
/// Ou roda uma sequência salva da aba: clips fixos (ex.: a arte no painel central) e clips escolhidos à mão
/// que se revezam (ex.: os candidatos nos laterais). Trocar de sequência com o carrossel rodando vale na hora.
/// </summary>
sealed partial class MainForm
{
    sealed class CarouselRun
    {
        /// <summary>Coluna (clássico) ou posição na fila da sequência.</summary>
        public int Column = -1;
        public DateTime Next;
        /// <summary>Sequência no ar (null = clássico, de coluna em coluna).</summary>
        public string? Sequence;
        /// <summary>Layers que este carrossel está usando (para limpar as que sobram ao trocar de sequência).</summary>
        public List<int> Layers = [];
    }

    readonly Dictionary<string, CarouselRun> _carousels = [];
    readonly System.Windows.Forms.Timer _carouselTimer = new() { Interval = 100 };

    void OnCarouselMessage(string type, JsonNode msg)
    {
        var deck = _comp.Decks.FirstOrDefault(d => d.Id == (string?)msg["deckId"]);
        if (deck == null) return;
        switch (type)
        {
            case "carouselSet":
                if (msg["settings"].Deserialize<CarouselSettings>(JsonRead) is { } s)
                {
                    s.Seconds = Math.Clamp(s.Seconds, 0.5f, 3600);
                    s.Sequences ??= [];
                    s.Sequences.RemoveAll(q => q == null);
                    foreach (var q in s.Sequences) { q.Items ??= []; q.Fixed ??= []; }
                    foreach (var q in s.Sequences) q.Name = string.IsNullOrWhiteSpace(q.Name) ? "Sequência" : q.Name.Trim();
                    deck.Carousel = s;
                    if (_carousels.TryGetValue(deck.Id, out var run))
                    {
                        run.Next = DateTime.Now.AddSeconds(s.Seconds); // o tempo novo vale a partir de agora
                        if (s.ActiveSequence()?.Id != run.Sequence) StepCarousel(deck, run); // trocou de sequência: entra na hora
                    }
                    ScheduleSave();
                    SendComposition(withThumbs: false);
                    SendCarousels();
                }
                break;
            case "carouselRun":
                if ((bool?)msg["on"] == true)
                {
                    var cs = deck.Carousel ??= new CarouselSettings();
                    // "sequence": põe esta sequência no ar ("" = clássico, de coluna em coluna)
                    if (msg["sequence"] is JsonValue sv && sv.TryGetValue<string>(out var seqId))
                    {
                        cs.Sequence = cs.Sequences.Any(q => q.Id == seqId) ? seqId : null;
                        ScheduleSave();
                        SendComposition(withThumbs: false);
                    }
                    if (_carousels.TryGetValue(deck.Id, out var running))
                    {
                        if (cs.ActiveSequence()?.Id != running.Sequence) StepCarousel(deck, running); // já rodando: troca na hora
                    }
                    else
                    {
                        _carousels[deck.Id] = new CarouselRun();
                        StepCarousel(deck, _carousels[deck.Id]); // a primeira coluna entra na hora
                    }
                    if (!_carouselTimer.Enabled) _carouselTimer.Start();
                }
                else _carousels.Remove(deck.Id);
                SendCarousels();
                break;
            case "carouselPick":
            {
                // marca/desmarca no grid o clip da célula na sequência (fixo ou na fila)
                var cs = deck.Carousel ??= new CarouselSettings();
                var seq = cs.Sequences.FirstOrDefault(q => q.Id == (string?)msg["sequence"]);
                if (seq == null) return;
                _comp.StoreDeck();
                if (!CarouselPlan.Toggle(deck, seq, (int?)msg["layer"] ?? -1, (int?)msg["column"] ?? -1, (string?)msg["role"] == "fixed")) return;
                ScheduleSave();
                SendComposition(withThumbs: false);
                break;
            }
            case "carouselStep":
                if (_carousels.TryGetValue(deck.Id, out var r)) { StepCarousel(deck, r, (int?)msg["direction"] ?? 1); SendCarousels(); }
                break;
        }
    }

    void StartCarousels() => _carouselTimer.Tick += (_, _) =>
    {
        if (_carousels.Count == 0) { _carouselTimer.Stop(); return; }
        bool changed = false;
        foreach (var (id, run) in _carousels.ToList())
        {
            var deck = _comp.Decks.FirstOrDefault(d => d.Id == id);
            if (deck == null) { _carousels.Remove(id); changed = true; continue; }
            if (DateTime.Now < run.Next) continue;
            StepCarousel(deck, run);
            changed = true;
        }
        if (changed) SendCarousels();
    };

    /// <summary>Layers que o carrossel desta aba move (todas, ou só as escolhidas que ainda existem).</summary>
    List<int> CarouselLayers(CarouselSettings s) =>
        s.AllLayers ? [.. Enumerable.Range(0, _comp.Layers.Count)] : [.. s.Layers.Where(l => l >= 0 && l < _comp.Layers.Count).Distinct().Order()];

    /// <summary>Vai para a próxima coluna que tem algum clip nas layers do carrossel e toca essa coluna nelas.</summary>
    void StepCarousel(Deck deck, CarouselRun run, int direction = 1)
    {
        var s = deck.Carousel ??= new CarouselSettings();
        run.Next = DateTime.Now.AddSeconds(Math.Max(0.5f, s.Seconds));
        _comp.StoreDeck();
        if (s.ActiveSequence() is { } seq) { StepSequence(deck, run, seq, direction); return; }
        var layers = CarouselLayers(s);
        if (run.Sequence != null)
        {
            // saiu de uma sequência para o clássico: o que a sequência deixou nas outras layers sai
            foreach (int l in run.Layers.Except(layers)) if (l < _comp.Layers.Count) ClearLayer(l);
            run.Sequence = null;
            run.Column = -1;
        }
        run.Layers = layers;
        Clip? At(int l, int c) => l < deck.Clips.Count && c < deck.Clips[l].Length ? deck.Clips[l][c] : null;
        int columns = deck.Columns;
        if (layers.Count == 0 || columns == 0) return;

        int col = run.Column;
        for (int k = 0; k < columns; k++)
        {
            col = ((col + direction) % columns + columns) % columns;
            if (!s.SkipEmpty || layers.Any(l => At(l, col) != null)) break;
            if (k == columns - 1) return; // nenhuma coluna com clip nessas layers
        }
        run.Column = col;
        BeginTriggerGroup();
        foreach (int l in layers)
        {
            if (At(l, col) is { } clip) Trigger(l, col, clip, deck.Id);
            else ClearLayer(l);
        }
        EndTriggerGroup();
        SendComposition(withThumbs: false);
    }

    /// <summary>
    /// Passo de uma sequência: ao entrar (ou trocar de sequência) toca os fixos e limpa as layers da anterior que
    /// esta não usa; a cada passo toca o próximo da fila na layer dele e limpa as outras layers da fila.
    /// </summary>
    void StepSequence(Deck deck, CarouselRun run, CarouselSequence seq, int direction)
    {
        bool fresh = run.Sequence != seq.Id;
        int next = CarouselPlan.Next(deck, seq, fresh ? -1 : run.Column, fresh ? 1 : direction);
        Clip? At((int Layer, int Column) p) => p.Layer < _comp.Layers.Count && p.Column < deck.Clips[p.Layer].Length ? deck.Clips[p.Layer][p.Column] : null;
        var items = seq.Items.Select(id => CarouselPlan.Find(deck, id)).OfType<(int Layer, int Column)>().Where(p => p.Layer < _comp.Layers.Count).ToList();
        var fixedCells = seq.Fixed.Select(id => CarouselPlan.Find(deck, id)).OfType<(int Layer, int Column)>().Where(p => p.Layer < _comp.Layers.Count).ToList();
        var itemLayers = items.Select(p => p.Layer).ToHashSet();
        var fixedLayers = fixedCells.Select(p => p.Layer).ToHashSet();

        // o mesmo clip já está no ar nesta layer: não toca de novo (sem piscar a transição)
        void Play((int Layer, int Column) p)
        {
            if (At(p) is not { } clip) return;
            if (ReferenceEquals(_comp.Layers[p.Layer].PlayingClip, clip) && _comp.Layers[p.Layer].ActiveDeck == deck.Id) return;
            Trigger(p.Layer, p.Column, clip, deck.Id);
        }

        BeginTriggerGroup();
        if (fresh)
        {
            var used = CarouselPlan.Layers(deck, seq);
            foreach (int l in run.Layers.Except(used)) if (l < _comp.Layers.Count) ClearLayer(l);
            // fixo e fila na mesma layer: a fila ganha (o fixo só aparece se a fila estiver vazia)
            foreach (var p in fixedCells) if (!itemLayers.Contains(p.Layer)) Play(p);
            if (items.Count == 0) foreach (var p in fixedCells) Play(p);
            run.Sequence = seq.Id;
            run.Layers = used;
        }
        if (next >= 0 && CarouselPlan.Find(deck, seq.Items[next]) is { } cell && cell.Layer < _comp.Layers.Count)
        {
            Play(cell);
            // a fila tem clips em mais de uma layer: as outras layers da fila ficam vazias
            foreach (int l in itemLayers) if (l != cell.Layer && !fixedLayers.Contains(l)) ClearLayer(l);
        }
        run.Column = next;
        EndTriggerGroup();
        SendComposition(withThumbs: false);
    }

    void SendCarousels() => Send(new
    {
        type = "carousels",
        running = _carousels.Select(kv => new
        {
            deckId = kv.Key,
            column = kv.Value.Column,
            sequence = kv.Value.Sequence,
            nextAt = new DateTimeOffset(kv.Value.Next).ToUnixTimeMilliseconds(),
        }),
    });
}
