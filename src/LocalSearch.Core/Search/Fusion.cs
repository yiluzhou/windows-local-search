namespace LocalSearch.Core.Search;

public enum Channel
{
    Name,
    Text,
    Visual,
    Meaning,
}

/// <summary>One ranked candidate list from a retrieval channel.</summary>
public sealed record ChannelResult(Channel Channel, double Weight, IReadOnlyList<ChannelHit> Hits);

/// <param name="Score">Channel-native score (bm25, cosine, probability...), kept for explanations.</param>
/// <param name="Evidence">Chunk id (text/meaning channels) used to build snippets.</param>
public sealed record ChannelHit(long ItemId, double Score, long? Evidence = null);

public sealed record FusedHit(long ItemId, double Score, IReadOnlyDictionary<Channel, ChannelHit> ByChannel);

/// <summary>Weighted reciprocal-rank fusion. Each channel must already apply its own relevance floor.</summary>
public static class Fusion
{
    public const double K = 60;

    public static List<FusedHit> Combine(IEnumerable<ChannelResult> channels, IReadOnlyDictionary<long, double>? boosts = null)
    {
        var scores = new Dictionary<long, double>();
        var evidence = new Dictionary<long, Dictionary<Channel, ChannelHit>>();
        foreach (var ch in channels)
        {
            for (var rank = 0; rank < ch.Hits.Count; rank++)
            {
                var hit = ch.Hits[rank];
                scores[hit.ItemId] = scores.GetValueOrDefault(hit.ItemId) + ch.Weight / (K + rank + 1);
                if (!evidence.TryGetValue(hit.ItemId, out var map))
                {
                    evidence[hit.ItemId] = map = [];
                }

                map.TryAdd(ch.Channel, hit);
            }
        }

        if (boosts is not null)
        {
            foreach (var (id, b) in boosts)
            {
                if (scores.ContainsKey(id))
                {
                    scores[id] += b;
                }
            }
        }

        return scores
            .Select(p => new FusedHit(p.Key, p.Value, evidence[p.Key]))
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.ItemId)
            .ToList();
    }

    /// <summary>
    /// Keeps vector hits that are both above an absolute floor and close to the best hit, which stops
    /// "nearest but irrelevant" neighbours from flooding results.
    /// </summary>
    public static List<ChannelHit> Floor(IEnumerable<ChannelHit> ranked, double absoluteMin, double maxGapFromTop)
    {
        var list = ranked.Where(h => h.Score >= absoluteMin).OrderByDescending(h => h.Score).ToList();
        if (list.Count == 0)
        {
            return list;
        }

        var top = list[0].Score;
        return list.Where(h => top - h.Score <= maxGapFromTop).ToList();
    }
}
