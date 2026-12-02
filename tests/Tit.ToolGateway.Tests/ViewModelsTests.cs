using System.Text.Json;
using Tit.ToolContracts;

namespace Tit.ToolGateway.Tests;

public sealed class ViewModelsTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Dashboard_round_trips_through_json()
    {
        var dashboard = new DashboardView(
            new ClientView(2000000020, "ИП Демо", "791006979", "BPSBBY2X", "БПС-Банк",
                "Минск", ["BY02BPSB30121962750139330010"]),
            [new AccountView("BY02BPSB30121962750139330010", "BYN", "24950.00", true)],
            [new CounterpartyView("ООО Бета", "100000111", "BY00", "БПС-Банк", "BPSBBY2X")],
            [
                new DocumentView(
                    101, "PAYDOCBY",
                    new StatusView(17041, "Исполнен", "Success", "#21A19A"),
                    false, "15", "15.10.2026", "3400.00", "BYN",
                    new CounterpartyView("ООО Бета", "100000111", "BY00", "БПС-Банк", "BPSBBY2X"),
                    "BY02BPSB30121962750139330010", "Оплата",
                    [new AttributeView("COMMON_COLUMNS_AMOUNT", "3400.00")])
            ]);

        var json = JsonSerializer.Serialize(dashboard, Json);
        var back = JsonSerializer.Deserialize<DashboardView>(json, Json);

        Assert.NotNull(back);
        Assert.Equal(dashboard.Client.Name, back!.Client.Name);
        Assert.Equal("3400.00", back.Documents[0].Amount);
        Assert.Equal("PAYDOCBY", back.Documents[0].DocType);
        Assert.Equal("COMMON_COLUMNS_AMOUNT", back.Documents[0].Attributes[0].EnumName);
    }

    [Fact]
    public void Draft_view_carries_document_requisites()
    {
        var document = new DocumentView(
            555, "PAYDOCBY", new StatusView(17010, "Готов к подписанию", "Warning", "#F5A623"),
            true, "7", "01.12.2026", "500.00", "BYN",
            new CounterpartyView("ООО Ромашка", "100000333", "BY00", "БПС-Банк", "BPSBBY2X"),
            "BY02BPSB30121962750139330010", "Оплата по счёту",
            []);
        var draft = new DraftView(555, "READY", document);

        var json = JsonSerializer.Serialize(draft, Json);
        var back = JsonSerializer.Deserialize<DraftView>(json, Json)!;

        Assert.Equal(555, back.DraftId);
        Assert.Equal("READY", back.State);
        Assert.Equal("ООО Ромашка", back.Document.Counterparty.Name);
    }
}
