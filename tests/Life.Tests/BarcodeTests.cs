using System.Net;
using System.Security.Cryptography;

namespace Life.Tests;

/// <summary>The camera barcode: allowed only on the food page, the decoder pinned to one file.</summary>
[Collection("app")]
public sealed class BarcodeTests(AppFixture app)
{
    private const string DecoderSha256 = "066bc34edfcdd4a33f0964aeec967752a0dea1ccaf36e58e319ac9fcb5070f6a";

    [Fact]
    public async Task Only_the_food_page_may_use_the_camera()
    {
        var (_, client) = await app.SignedInAsync();
        var food = await client.GetAsync(new Uri("/food", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, food.StatusCode);
        Assert.Contains("camera=(self)", string.Join(",", food.Headers.GetValues("Permissions-Policy")), StringComparison.Ordinal);
        var page = await food.Content.ReadAsStringAsync();
        Assert.Contains("id=\"scan\" class=\"scan\" hidden", page, StringComparison.Ordinal);
        Assert.Matches("<script src=\"/js/barcode.js\\?v=[^\"]+\" nonce=\"[^\"]+\">", page);
        Assert.Contains("data-decoder=\"/js/vendor/zxing-browser-0.2.1.min.js\"", page, StringComparison.Ordinal);

        foreach (var path in new[] { "/body", "/", "/training", "/login" })
        {
            var other = await client.GetAsync(new Uri(path, UriKind.Relative));
            Assert.Contains("camera=()", string.Join(",", other.Headers.GetValues("Permissions-Policy")), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_decoder_is_the_checked_file()
    {
        using var client = app.CreateClient();
        var response = await client.GetAsync(new Uri("/js/vendor/zxing-browser-0.2.1.min.js", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(DecoderSha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Assert.Contains("camera=()", string.Join(",", response.Headers.GetValues("Permissions-Policy")), StringComparison.Ordinal);
    }
}
