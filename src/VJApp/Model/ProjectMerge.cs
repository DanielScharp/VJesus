namespace VJApp.Model;

/// <summary>
/// Abrir um projeto (.vjproj) não apaga nada do computador: as músicas, cenas, cultos e ataques do projeto são
/// juntados aos que já existem. Regras:
/// <list type="bullet">
/// <item>Música com o mesmo id: fica a versão editada por último (UpdatedAt). A outra não se perde: a do computador
/// continua nas cópias diárias.</item>
/// <item>Música com outro id mas mesmo título e artista (sem acento/maiúscula): é a mesma música; fica a do computador.</item>
/// <item>Cena, culto e ataque: entram só os que não existem (pelo id ou pelo nome). Ataque novo com a tecla de um
/// existente entra sem tecla.</item>
/// </list>
/// Os ids que mudaram (música e cena iguais com outro id) são corrigidos nas músicas e cultos que entraram.
/// </summary>
static class ProjectMerge
{
    public sealed record Summary(int SongsAdded, int SongsUpdated, int ScenesAdded, int PlansAdded, int AttacksAdded)
    {
        public bool Any => SongsAdded + SongsUpdated + ScenesAdded + PlansAdded + AttacksAdded > 0;

        public override string ToString()
        {
            var parts = new List<string>();
            if (SongsAdded > 0) parts.Add($"{SongsAdded} música(s) nova(s)");
            if (SongsUpdated > 0) parts.Add($"{SongsUpdated} música(s) atualizada(s)");
            if (ScenesAdded > 0) parts.Add($"{ScenesAdded} cena(s)");
            if (PlansAdded > 0) parts.Add($"{PlansAdded} culto(s)");
            if (AttacksAdded > 0) parts.Add($"{AttacksAdded} ataque(s)");
            return string.Join(", ", parts);
        }
    }

    static string SongKey(Song s) => Lyrics.Fold(s.Title) + "\u0001" + Lyrics.Fold(s.Artist);

    /// <summary>Junta as letras do projeto à biblioteca do computador. Devolve o mapa id do projeto → id local das músicas.</summary>
    public static Dictionary<string, string> MergeLyrics(LyricsLibrary local, LyricsLibrary incoming, out int added, out int updated, out int scenesAdded)
    {
        added = updated = scenesAdded = 0;

        // cenas: mesmo id ou mesmo nome = a mesma cena (fica a do computador)
        var sceneMap = new Dictionary<string, string>();
        foreach (var scene in incoming.Scenes)
        {
            if (local.Scenes.Any(s => s.Id == scene.Id)) continue;
            if (local.Scenes.FirstOrDefault(s => Lyrics.Fold(s.Name) == Lyrics.Fold(scene.Name)) is { } same) { sceneMap[scene.Id] = same.Id; continue; }
            local.Scenes.Add(scene);
            scenesAdded++;
        }

        var songMap = new Dictionary<string, string>();
        var byId = local.Songs.ToDictionary(s => s.Id);
        var byKey = new Dictionary<string, Song>();
        foreach (var s in local.Songs) byKey.TryAdd(SongKey(s), s);

        foreach (var song in incoming.Songs)
        {
            if (song.SceneId != null && sceneMap.TryGetValue(song.SceneId, out var sceneId)) song.SceneId = sceneId;
            if (byId.TryGetValue(song.Id, out var mine))
            {
                if (song.UpdatedAt > mine.UpdatedAt && (song.Text != mine.Text || song.Title != mine.Title || song.Artist != mine.Artist
                    || song.SceneId != mine.SceneId || song.Background != mine.Background || song.Favorite != mine.Favorite || song.Kinetic?.ToJsonString() != mine.Kinetic?.ToJsonString()))
                {
                    local.Songs[local.Songs.IndexOf(mine)] = song;
                    byId[song.Id] = song;
                    updated++;
                }
                continue;
            }
            if (byKey.TryGetValue(SongKey(song), out var sameTitle))
            {
                songMap[song.Id] = sameTitle.Id;
                continue;
            }
            local.Songs.Add(song);
            byId[song.Id] = song;
            byKey.TryAdd(SongKey(song), song);
            added++;
        }
        return songMap;
    }

    /// <summary>Junta os cultos do projeto aos do computador. Devolve quantos entraram.</summary>
    public static int MergeServices(ServiceLibrary local, ServiceLibrary incoming, IReadOnlyDictionary<string, string> songMap)
    {
        _ = local.Active;    // converte o formato antigo (um roteiro só) antes de juntar
        _ = incoming.Active;
        int added = 0;
        foreach (var plan in incoming.Plans)
        {
            if (local.Plans.Any(p => p.Id == plan.Id)) continue;
            foreach (var item in plan.Items)
                if (item.SongId != null && songMap.TryGetValue(item.SongId, out var id)) item.SongId = id;
            local.Plans.Add(plan);
            added++;
        }
        // o culto que estava aberto no projeto passa a ser o aberto (ele existe agora, novo ou já do computador)
        if (incoming.ActivePlan != null && local.Plans.Any(p => p.Id == incoming.ActivePlan)) local.ActivePlan = incoming.ActivePlan;
        // avisos que ainda não existem
        foreach (var n in incoming.Overlay.Notices)
            if (!local.Overlay.Notices.Any(x => x.Id == n.Id || x.Text == n.Text)) local.Overlay.Notices.Add(n);
        return added;
    }

    /// <summary>Junta os ataques do projeto aos do computador. Devolve quantos entraram.</summary>
    public static int MergeAttacks(AttackLibrary local, AttackLibrary incoming)
    {
        int added = 0;
        foreach (var a in incoming.Attacks)
        {
            if (local.Attacks.Any(x => x.Id == a.Id || Lyrics.Fold(x.Name) == Lyrics.Fold(a.Name))) continue;
            if (a.Key != null && local.Attacks.Any(x => string.Equals(x.Key, a.Key, StringComparison.OrdinalIgnoreCase))) a.Key = null;
            local.Attacks.Add(a);
            added++;
        }
        return added;
    }
}
