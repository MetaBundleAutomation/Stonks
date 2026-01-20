using System.Collections.Concurrent;
using StonksBot.Services.Prices;

namespace StonksBot.Discord;

public sealed class PendingPickStore
{
    private readonly ConcurrentDictionary<ulong, PendingPick> _byUser = new();
    private readonly TimeSpan _ttl = TimeSpan.FromMinutes(10);

    public void Set(ulong userId, string originalQuery, string startAtIso, List<SymbolSearchResult> results)
    {
        _byUser[userId] = new PendingPick(DateTimeOffset.UtcNow, originalQuery, startAtIso, results);
    }

    public bool TryGet(ulong userId, out PendingPick pick)
    {
        if (_byUser.TryGetValue(userId, out pick!))
        {
            if (DateTimeOffset.UtcNow - pick.CreatedAtUtc > _ttl)
            {
                _byUser.TryRemove(userId, out _);
                pick = default!;
                return false;
            }

            return true;
        }

        pick = default!;
        return false;
    }

    public void Clear(ulong userId)
    {
        _byUser.TryRemove(userId, out _);
    }
}

public sealed record PendingPick(DateTimeOffset CreatedAtUtc, string Query, string StartAtIso, List<SymbolSearchResult> Results);
