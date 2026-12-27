namespace Inventory.Domain.Catalog;

public static class ProductGtin
{
    public static string? Normalize(string? value)
    {
        value = value?.Trim();
        if (value is null || value.Length is not (8 or 12 or 13 or 14)
            || value.Any(character => !char.IsAsciiDigit(character)) || value.All(character => character == '0'))
        {
            return null;
        }

        var sum = 0;
        for (var index = value.Length - 2; index >= 0; index--)
        {
            var weight = (value.Length - index) % 2 == 0 ? 3 : 1;
            sum += (value[index] - '0') * weight;
        }

        return (sum + value[^1] - '0') % 10 == 0 ? value.PadLeft(14, '0') : null;
    }

    public static string[] SearchValues(string value)
    {
        if (Normalize(value) is not { } normalized)
        {
            return [value];
        }

        // Older catalog entries may contain a valid GTIN with fewer leading zeros.
        return new[] { 8, 12, 13, 14 }.Where(length => normalized[..(14 - length)].All(character => character == '0'))
            .Select(length => normalized[^length..]).ToArray();
    }
}
