using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Inventory.Domain.Catalog;

namespace Inventory.API.Integrations;

public sealed class PublicProductCatalog(HttpClient client)
{
    private const int ResultLimit = 10;
    private const string UpcItemDb = "UPCitemdb";
    private const string OpenFoodFacts = "Open Food Facts";
    private const string FoodFields = "code,product_name,product_name_pt,brands,categories,quantity,product_quantity,product_quantity_unit";

    public async Task<PublicCatalogProduct[]> SearchAsync(string term, string? gtin, CancellationToken token)
    {
        const string upcUrl = "https://api.upcitemdb.com/prod/trial/";
        var escapedTerm = Uri.EscapeDataString(term);
        if (gtin is not null)
        {
            var upc = await ReadAsync(upcUrl + "lookup?upc=" + escapedTerm, ReadUpcItems, token);
            var exact = upc.Items.FirstOrDefault(item => ProductGtin.Normalize(item.Barcode) == gtin);
            if (exact is not null)
            {
                return [exact];
            }

            var food = await ReadAsync(
                $"https://world.openfoodfacts.org/api/v2/product/{escapedTerm}?fields={FoodFields}", ReadFoodItem, token);
            return Combine(upc with { Items = [] }, food with
            {
                Items = food.Items.Where(item => ProductGtin.Normalize(item.Barcode) == gtin).Take(1).ToArray()
            }, term);
        }

        var upcSearch = ReadAsync(upcUrl + "search?s=" + escapedTerm, ReadUpcItems, token);
        var foodSearch = ReadAsync(
            $"https://search.openfoodfacts.org/search?q={escapedTerm}&fields={FoodFields}&langs=pt,en&page_size={ResultLimit}", ReadFoodHits, token);
        await Task.WhenAll(upcSearch, foodSearch);
        return Combine(await upcSearch, await foodSearch, term);
    }

    private static PublicCatalogProduct[] Combine(Lookup upc, Lookup food, string term)
    {
        var words = NormalizeText(term).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var products = upc.Items.Concat(food.Items)
            .DistinctBy(item => ProductGtin.Normalize(item.Barcode))
            .OrderByDescending(item =>
            {
                var text = NormalizeText(item.Name + " " + item.Brand);
                return words.Count(word => text.Contains(word, StringComparison.Ordinal));
            })
            .ThenByDescending(item => item.PackageSize is not null)
            .Take(ResultLimit).ToArray();
        if (products.Length == 0 && (upc.Error is not null || food.Error is not null))
        {
            throw new PublicCatalogException(upc.Error == 429 || food.Error == 429 ? 429 : 502);
        }
        return products;
    }

    private async Task<Lookup> ReadAsync(string url, Func<JsonElement, PublicCatalogProduct[]> read, CancellationToken token)
    {
        try
        {
            using var response = await client.GetAsync(url, token);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new([]);
            }
            if (!response.IsSuccessStatusCode)
            {
                return new([], response.StatusCode == HttpStatusCode.TooManyRequests ? 429 : 502);
            }

            await using var body = await response.Content.ReadAsStreamAsync(token);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: token);
            return new(read(json.RootElement));
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException
            || exception is OperationCanceledException && !token.IsCancellationRequested)
        {
            return new([], 502);
        }
    }

    private static PublicCatalogProduct[] ReadUpcItems(JsonElement root) =>
        ReadItems(root, "items", item => MakeProduct(GetText(item, "title"),
            GetText(item, "ean") ?? GetText(item, "upc") ?? GetText(item, "gtin"),
            GetText(item, "brand"), GetText(item, "category"), UpcItemDb));

    private static PublicCatalogProduct[] ReadFoodHits(JsonElement root) => ReadItems(root, "hits", ReadFoodProduct);

    private static PublicCatalogProduct[] ReadFoodItem(JsonElement root) =>
        root.TryGetProperty("product", out var item) && ReadFoodProduct(item) is { } product ? [product] : [];

    private static PublicCatalogProduct? ReadFoodProduct(JsonElement item) =>
        MakeProduct(GetText(item, "product_name_pt") ?? GetText(item, "product_name"), GetText(item, "code"),
            GetText(item, "brands"), GetText(item, "categories"), OpenFoodFacts, ReadFoodPackageSize(item));

    private static string? ReadFoodPackageSize(JsonElement item)
    {
        if (GetText(item, "quantity") is { Length: <= 80 } quantity)
        {
            return quantity;
        }

        var unit = GetText(item, "product_quantity_unit");
        if (unit is not ("g" or "ml") || !item.TryGetProperty("product_quantity", out var amount)
            || amount.ValueKind != JsonValueKind.Number || !amount.TryGetDecimal(out var value) || value <= 0)
        {
            return null;
        }

        return value.ToString("0.###", CultureInfo.InvariantCulture) + " " + unit;
    }

    private static PublicCatalogProduct[] ReadItems(JsonElement root, string property, Func<JsonElement, PublicCatalogProduct?> read) =>
        root.TryGetProperty(property, out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Select(read).OfType<PublicCatalogProduct>().Take(ResultLimit).ToArray()
            : throw new JsonException("The product list is missing.");

    private static PublicCatalogProduct? MakeProduct(string? name, string? barcode, string? brand, string? category, string source, string? packageSize = null)
    {
        if (name is null || barcode is null || ProductGtin.Normalize(barcode) is null)
        {
            return null;
        }

        var text = NormalizeText(name + " " + category);
        var hardware = Regex.IsMatch(text, @"\b(SSD|NVME|HARDWARE|PLACA[ -]MAE|MOTHERBOARD|MEMORIA RAM|DDR[345]|PROCESSADOR|PLACA DE VIDEO|DISCO RIGIDO|SOLID STATE DRIVE)\b");
        var supplements = Regex.IsMatch(text, @"\b(CREATINA|CREATINE|GLUTAMINA|GLUTAMINE|WHEY|SUPLEMENTOS?|SUPPLEMENTS?|MULTIVITAMINICOS?|MULTIVITAMINS?|HIPERCALORICO|BCAA)\b");
        var suggestedCategory = hardware == supplements ? null : hardware ? "HARDWARE" : "SUPPLEMENTS";
        return new(name, barcode, brand, category, source, suggestedCategory, packageSize);
    }

    private static string NormalizeText(string value) =>
        string.Concat(value.ToUpperInvariant().Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));

    private static string? GetText(JsonElement item, string property)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(property, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Where(part => part.ValueKind == JsonValueKind.String)
                .Take(3).Select(part => part.GetString()?.Replace("xx:", "", StringComparison.Ordinal))),
            _ => null
        };
        text = text?.Trim();
        return string.IsNullOrEmpty(text) || text.Any(char.IsControl) ? null : text[..Math.Min(text.Length, 240)];
    }

    private sealed record Lookup(PublicCatalogProduct[] Items, int? Error = null);
}

public sealed record PublicCatalogProduct(string Name, string Barcode, string? Brand, string? ProviderCategory,
    string Source, string? SuggestedCategory, string? PackageSize);

public sealed class PublicCatalogException(int statusCode) : Exception("Product catalog lookup failed.")
{
    public int StatusCode { get; } = statusCode;
}
