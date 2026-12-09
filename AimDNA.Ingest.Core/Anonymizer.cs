using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AimDNA.Ingest;

/// <summary>
/// Replaces the names and SteamIDs of every player except the local one with stable aliases
/// ("Gracz 1", 76561199000000001…) in the JSON documents that go into the database.
/// </summary>
public sealed class Anonymizer
{
    public const ulong AliasBase = 76561199000000000UL;

    private readonly Dictionary<ulong, ulong> _steamAlias = new();
    private readonly Dictionary<string, string> _nameAlias = new(StringComparer.Ordinal);

    public Anonymizer(ulong localSteamId, IEnumerable<(ulong SteamId, string? Name)> players)
    {
        var index = 0;
        foreach (var (steamId, name) in players.Where(p => p.SteamId != localSteamId).OrderBy(p => p.SteamId))
        {
            index++;
            _steamAlias[steamId] = AliasBase + (ulong)index;
            if (!string.IsNullOrWhiteSpace(name) && name.Length >= 2 && !_nameAlias.ContainsKey(name))
            {
                _nameAlias[name] = $"Gracz {index}";
            }
        }
    }

    public int AliasCount => _steamAlias.Count;

    public string Apply(string json)
    {
        var root = JsonNode.Parse(json);
        if (root is null)
        {
            return json;
        }

        Walk(root);
        return root.ToJsonString();
    }

    private void Walk(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    var child = obj[key];
                    if (child is null)
                    {
                        continue;
                    }

                    var replaced = Replace(child);
                    if (replaced is not null)
                    {
                        obj[key] = replaced;
                    }
                    else
                    {
                        Walk(child);
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var child = array[i];
                    if (child is null)
                    {
                        continue;
                    }

                    var replaced = Replace(child);
                    if (replaced is not null)
                    {
                        array[i] = replaced;
                    }
                    else
                    {
                        Walk(child);
                    }
                }

                break;
        }
    }

    private JsonNode? Replace(JsonNode node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<string>(out var text))
        {
            return _nameAlias.TryGetValue(text, out var alias) ? JsonValue.Create(alias) : null;
        }

        if (value.GetValueKind() == JsonValueKind.Number &&
            value.TryGetValue<ulong>(out var number) &&
            _steamAlias.TryGetValue(number, out var steamAlias))
        {
            return JsonValue.Create(steamAlias);
        }

        return null;
    }

    public string? AliasSteamId(string steamId) =>
        ulong.TryParse(steamId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && _steamAlias.TryGetValue(id, out var alias)
            ? alias.ToString(CultureInfo.InvariantCulture)
            : null;
}
