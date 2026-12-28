using System.Collections.Immutable;
using System.Text.Json;

namespace OpenVehicleLab.Core.Diagnostics.CarFiles;

/// <summary>
/// One JSON object whose names are all known. An unknown, missing or repeated name is an error, so that a typing mistake,
/// or a try to add something a car file may not hold, is never passed over.
/// </summary>
internal sealed class StrictJsonObject
{
    public const int MaxTextLength = 2_000;
    private readonly JsonElement _element;
    private readonly string _where;
    private readonly List<string> _errors;

    private StrictJsonObject(JsonElement element, string where, List<string> errors)
    {
        _element = element;
        _where = where;
        _errors = errors;
    }

    public static StrictJsonObject? Open(JsonElement element, string where, List<string> errors, string[] required, string[] optional)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{where} must be a JSON object.");
            return null;
        }

        int before = errors.Count;
        string[] found = [.. element.EnumerateObject().Select(static p => p.Name)];
        errors.AddRange(found.Except(required).Except(optional).Select(n => $"{where}: '{Shorten(n)}' is not a known name."));
        errors.AddRange(required.Except(found).Select(n => $"{where}: {n} is missing."));
        errors.AddRange(found.GroupBy(static n => n).Where(static g => g.Count() > 1).Select(g => $"{where}: '{Shorten(g.Key)}' is given twice."));
        return errors.Count == before ? new StrictJsonObject(element, where, errors) : null;
    }

    /// <summary>Text that must be there and must not be empty.</summary>
    public string Text(string name) => OptionalText(name) ?? Missing(name);

    public string? OptionalText(string name) =>
        _element.TryGetProperty(name, out JsonElement value) ? TextOf(value, name) : null;

    public int Number(string name, int lowest, int highest)
    {
        if (_element.GetProperty(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out int number)
            && number >= lowest && number <= highest)
        {
            return number;
        }

        _errors.Add($"{_where}: {name} must be a whole number from {lowest} to {highest}.");
        return lowest;
    }

    public ImmutableArray<string> Texts(string name)
    {
        var texts = ImmutableArray.CreateBuilder<string>();
        foreach (JsonElement item in Items(name))
        {
            if (TextOf(item, name) is { } text)
            {
                texts.Add(text);
            }
        }

        return texts.ToImmutable();
    }

    /// <summary>The items of a list. A list that is not there is empty.</summary>
    public IEnumerable<JsonElement> Items(string name)
    {
        if (!_element.TryGetProperty(name, out JsonElement list))
        {
            return [];
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            _errors.Add($"{_where}: {name} must be a list.");
            return [];
        }

        return list.EnumerateArray();
    }

    public static string Shorten(string text) => text.Length > 40 ? text[..40] + "..." : text;

    private string? TextOf(JsonElement value, string name)
    {
        string? text = value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : null;
        if (string.IsNullOrEmpty(text))
        {
            _errors.Add($"{_where}: {name} must be text and must not be empty.");
            return null;
        }

        if (text.Length > MaxTextLength || text.Any(static c => char.IsControl(c) && c != '\n'))
        {
            _errors.Add($"{_where}: {name} is longer than {MaxTextLength} characters, or has characters that cannot be shown.");
            return null;
        }

        return text;
    }

    /// <summary>The reason is in the list of errors already, so the file is refused and this value is never used.</summary>
    private static string Missing(string name) => $"({name})";
}
