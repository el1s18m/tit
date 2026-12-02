using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Tit.BankMock.Tests;

public sealed class PatchFavoriteTests(BankMockFactory factory) : IClassFixture<BankMockFactory>
{
    [Fact]
    public async Task Favorite_can_be_toggled_without_attribute_changes()
    {
        var http = factory.CreateClient();
        var tokenResponse = await http.PostAsync("/_dev/token?clientId=2000000020", null);
        using var tokenJson = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", tokenJson.RootElement.GetProperty("accessToken").GetString());

        using var create = new HttpRequestMessage(
            HttpMethod.Post, "/api/v1/clients/2000000020/documents")
        {
            Content = JsonContent.Create(new { docType = "PAYDOCBY", serviceType = "MOBILE_CLIENT", customerCreatorId = 2000000020 })
        };
        create.Headers.TryAddWithoutValidation("X-Idempotency-Key", Guid.NewGuid().ToString("N"));
        var created = await http.SendAsync(create);
        created.EnsureSuccessStatusCode();
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdJson.RootElement.GetProperty("id").GetInt64();

        var response = await http.PatchAsJsonAsync(
            $"/api/v1/clients/2000000020/documents/{id}", new { isFavorite = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("isFavorite").GetBoolean());
    }
}
