using System.Text.Json;
using System.Text.Json.Nodes;
using AsicFleetManager.Core.Domain;

namespace AsicFleetManager.Core.Services;

/// <summary>Состояние pool group для безопасного обновления и отображения.</summary>
public sealed record BraiinsPoolGroup(
    string? Uid,
    string Name,
    JsonNode? LoadBalanceStrategy,
    IReadOnlyList<PoolStatus> Pools);

/// <summary>
/// Читает pool groups из Braiins REST API. GET /api/v1/pools/ возвращает массив групп,
/// тогда как другие read models могут содержать объект-обёртку с полем pool_groups.
/// </summary>
public static class BraiinsPoolGroupsParser
{
    public static IReadOnlyList<BraiinsPoolGroup> Parse(JsonElement? root)
    {
        if (root is not { } json) return [];

        JsonElement groups;
        if (json.ValueKind == JsonValueKind.Array)
        {
            groups = json;
        }
        else if (json.ValueKind == JsonValueKind.Object &&
                 (json.TryGetProperty("pool_groups", out var wrappedGroups) || json.TryGetProperty("poolGroups", out wrappedGroups)) &&
                 wrappedGroups.ValueKind == JsonValueKind.Array)
        {
            groups = wrappedGroups;
        }
        else
        {
            return [];
        }

        var result = new List<BraiinsPoolGroup>();
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object) continue;

            var uid = ReadString(group, "uid");
            var name = ReadString(group, "name") ?? "Pool group";
            JsonElement strategy = default;
            if (group.TryGetProperty("load_balance_strategy", out var configuredStrategy))
                strategy = configuredStrategy;
            else if (group.TryGetProperty("strategy", out var reportedStrategy))
                strategy = reportedStrategy;
            var strategyNode = strategy.ValueKind == JsonValueKind.Object
                ? JsonNode.Parse(strategy.GetRawText())
                : null;

            var pools = new List<PoolStatus>();
            if (group.TryGetProperty("pools", out var poolArray) && poolArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var pool in poolArray.EnumerateArray())
                {
                    if (pool.ValueKind != JsonValueKind.Object) continue;
                    pools.Add(new PoolStatus(ReadString(pool, "url") ?? "", ReadString(pool, "user") ?? ""));
                }
            }

            result.Add(new BraiinsPoolGroup(uid, name, strategyNode, pools));
        }

        return result;
    }

    private static string? ReadString(JsonElement source, string propertyName)
    {
        if (source.ValueKind != JsonValueKind.Object || !source.TryGetProperty(propertyName, out var value))
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }
}
