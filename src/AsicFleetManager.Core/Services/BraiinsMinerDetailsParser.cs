using System.Text.Json;

namespace AsicFleetManager.Core.Services;

/// <summary>Извлекает идентификатор модели из JSON ответа GET /api/v1/miner/details.</summary>
public static class BraiinsMinerDetailsParser
{
    /// <summary>
    /// Braiins Public API возвращает модель внутри miner_identity.miner_model.
    /// Поддерживаются также поля старых и сторонних read-моделей.
    /// </summary>
    public static string? ReadModel(JsonElement details)
    {
        if (TryGetProperty(details, "miner_identity", out var identity) && identity.ValueKind == JsonValueKind.Object)
        {
            var nestedModel = FirstNonEmptyString(identity, "miner_model", "name", "model");
            if (nestedModel is not null) return nestedModel;
        }

        return FirstNonEmptyString(details,
            "miner_model", "hardware_model", "model", "minerModel", "hardwareModel");
    }

    private static string? FirstNonEmptyString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryGetProperty(element, name, out var value) || value.ValueKind != JsonValueKind.String)
                continue;

            var text = value.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }

        return null;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var normalizedName = NormalizePropertyName(name);
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(NormalizePropertyName(property.Name), normalizedName, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string NormalizePropertyName(string name) =>
        name.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
}
