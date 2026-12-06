using System.Text.Json.Nodes;
using Life.Web.Items;

namespace Life.Web.Body;

/// <summary>Finds a product by its barcode number. Tests use a stand-in without network.</summary>
public interface IFoodLookup
{
    Task<Food?> FindAsync(string ean, CancellationToken cancellationToken = default);
}

/// <summary>Asks Open Food Facts at its fixed address. Only the checked number is put into the address; no text of the person leaves the server.</summary>
public sealed class OpenFoodFactsLookup(WebLinkReader reader) : IFoodLookup
{
    public async Task<Food?> FindAsync(string ean, CancellationToken cancellationToken = default)
    {
        if (!FoodRules.IsEan(ean))
        {
            return null;
        }

        var json = await reader.ReadJsonAsync(new Uri($"https://world.openfoodfacts.org/api/v2/product/{ean}.json?fields=product_name,product_name_de,brands,nutriments,serving_quantity"), cancellationToken).ConfigureAwait(false);
        try
        {
            return json is null ? null : FoodRules.CheckProduct(ean, JsonNode.Parse(json) as JsonObject);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
