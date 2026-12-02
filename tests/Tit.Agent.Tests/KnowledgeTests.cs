using Tit.Agent.Knowledge;
using Tit.Agent.Llm;

namespace Tit.Agent.Tests;

public class KnowledgeTests
{
    private readonly KnowledgeBase kb = new(Path.Combine(AppContext.BaseDirectory, "Knowledge", "Corpus"));

    [Theory]
    [InlineData("Как скачать выписку?", "Выписка", "CSV")]
    [InlineData("Как подписать платёж?", "Подписать платёж", "17010")]
    [InlineData("Какие документы нужны для эквайринга?", "Эквайринг", "не подтверждён")]
    [InlineData("Как создать новый платёж?", "Создать", "УНП")]
    [InlineData("Сколько символов в белорусском IBAN?", "Получатель", "28 символов")]
    public async Task Retrieves_route_and_supporting_evidence(string question, string route, string fact)
    {
        var result = await kb.Answer(question, true, null, default);
        Assert.Equal("extractive", result.Mode);
        Assert.Contains(route, result.Text);
        Assert.Contains(fact, result.Text);
        Assert.All(result.Sources, source => Assert.StartsWith("https://", source.Url));
    }

    [Fact]
    public async Task Unrelated_question_has_no_sources()
    {
        var answer = await kb.Answer("Температура Венеры", false, null, default);
        Assert.Equal("unknown", answer.Mode);
        Assert.Empty(answer.Sources);
    }

    [Fact]
    public async Task Generator_receives_only_matched_context_and_no_tools()
    {
        var model = new RecordingModel();
        var answer = await kb.Answer("Скачать выписку", false, model, default);
        Assert.Equal("generated", answer.Mode);
        Assert.NotEmpty(answer.Sources);
        Assert.Empty(model.Request!.Tools);
        Assert.Contains("CSV", model.Request.Messages.Last().Content);
        Assert.DoesNotContain("Эквайринг", model.Request.Messages.Last().Content);
    }

    private sealed class RecordingModel : IChatModel
    {
        public ChatRequest? Request;
        public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken ct)
        {
            Request = request;
            return Task.FromResult(new ChatResponse("Откройте выписку выбранного счёта.", null));
        }
    }
}
