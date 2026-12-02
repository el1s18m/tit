using System.Text.Json;
using Tit.Bank.Contracts;
using Tit.ToolGateway.Cabinet;
using Tit.ToolGateway.Policy;
using Tit.ToolGateway.Tools;

namespace Tit.ToolGateway.Tests;

/// <summary>"Какие есть контрагенты" and "документы на подпись" asked in the chat by a real model.</summary>
public sealed class ChatFeedbackToolTests
{
    private readonly FakeBankApiClient _fake = new();

    [Theory]
    [InlineData("""{"name":""}""")]
    [InlineData("""{"name":null,"unp":" "}""")]
    [InlineData("""{"limit":100}""")]
    public async Task Listing_all_counterparties_survives_empty_filters_and_a_large_limit(string args)
    {
        var tool = new CounterpartyFindTool(_fake);
        var normalized = ArgumentNormalizer.Normalize(tool.Descriptor, FakeBankApiClient.Json(args));

        var result = await tool.InvokeAsync(FakeBankApiClient.Context(), normalized, default);

        Assert.True(result.Ok, result.Error?.Message);
    }

    [Fact]
    public void Write_tool_arguments_are_left_exactly_as_proposed()
    {
        var descriptor = new DraftCreateTool(_fake, new Tit.ToolGateway.Drafts.DraftStore()).Descriptor;
        var args = FakeBankApiClient.Json("""{"purpose":"","amount":null}""");

        var normalized = ArgumentNormalizer.Normalize(descriptor, args);

        Assert.Equal(args.GetRawText(), normalized.GetRawText());
    }

    [Fact]
    public async Task Search_reports_documents_to_sign_even_when_they_do_not_fit_into_the_page()
    {
        for (var id = 1; id <= 4; id++)
            _fake.Documents.Add(FakeBankApiClient.Document(id, "100.00"));                 // executed, older
        for (var id = 5; id <= 7; id++)
            _fake.Documents.Add(FakeBankApiClient.Document(id, "200.00")
                with { Status = new StatusDto(17010, "Готов к подписанию", null, null, null) });

        var result = await new DocumentSearchTool(new CabinetService(_fake)).InvokeAsync(
            FakeBankApiClient.Context(), FakeBankApiClient.Json("""{"limit":3}"""), default);

        Assert.True(result.Ok, result.Error?.Message);
        var data = result.Data!;
        Assert.Equal(3, data["count"]!.GetValue<int>());
        Assert.Equal(7, data["total"]!.GetValue<int>());
        Assert.True(data["truncated"]!.GetValue<bool>());
        var toSign = data["statuses"]!.AsArray().Single(s => s!["statusId"]!.GetValue<int>() == 17010)!;
        Assert.Equal(3, toSign["count"]!.GetValue<int>());
        Assert.Contains("17010 — готов к подписанию", new DocumentSearchTool(new CabinetService(_fake)).Descriptor.Description);
    }
}
