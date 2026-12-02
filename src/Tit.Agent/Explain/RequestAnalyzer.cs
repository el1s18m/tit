using System.Text.RegularExpressions;

namespace Tit.Agent.Explain;

/// <summary>
/// Cheap, deterministic reading of the user's words. It never decides what to pay — it only
/// notices when a money request is missing what any payment needs, so the agent asks instead
/// of guessing, and so the explanation can say exactly what was missing.
/// </summary>
public static partial class RequestAnalyzer
{
    public static bool IsPaymentIntent(string text) => PaymentWords().IsMatch(text);

    public static bool HasAmount(string text) => Amount().IsMatch(text);

    public static bool HasNonPositiveAmount(string text) =>
        NegativeAmount().IsMatch(text) || ZeroAmount().IsMatch(text);

    public static bool HasRecipient(string text) =>
        OrgForm().IsMatch(text) || Quoted().IsMatch(text) || Unp().IsMatch(text)
        || RecipientMarker().IsMatch(text) || CapitalizedName().IsMatch(text);

    public static bool ReferencesExistingDocument(string text) => DocumentReference().IsMatch(text);

    /// <summary>
    /// A question to ask before calling any tool, or <c>null</c> when the request can go on.
    /// Only fires for money requests that cannot possibly be prepared as stated.
    /// </summary>
    public static Clarification? Gate(string text)
    {
        if (!IsPaymentIntent(text))
            return null;

        if (HasNonPositiveAmount(text))
        {
            return new Clarification(
                "Сумма платежа должна быть больше нуля — отрицательную или нулевую сумму перевести нельзя. Укажите корректную сумму.",
                ["корректная (положительная) сумма"],
                "В запросе указана отрицательная или нулевая сумма. Такой платёж банк не примет, а исправлять сумму за вас я не имею права — поэтому попросил указать её заново.");
        }

        if (!HasAmount(text) && !HasRecipient(text) && !ReferencesExistingDocument(text))
        {
            return new Clarification(
                "Укажите сумму и получателя — без этого я не смогу подготовить платёж. Например: «оплати ООО Бета 3400 BYN по счёту №15».",
                ["сумма", "получатель"],
                "Запрос распознан как платёж, но в нём нет ни суммы, ни получателя. Когда речь о деньгах, я не действую на основе предположений, поэтому задал уточняющий вопрос вместо того, чтобы угадывать реквизиты.");
        }

        return null;
    }

    /// <summary>Why a question the model asked was needed, for the explanation.</summary>
    public static Clarification Explain(string userText, string question, IReadOnlyList<ExplanationGap> gaps)
    {
        var ambiguous = gaps.FirstOrDefault(g => g.Kind == "ambiguous");
        if (ambiguous is not null)
            return new Clarification(question, ["выбор из нескольких вариантов"],
                $"{ambiguous.What} Выбрать за вас я не могу — ошибка в получателе или документе стоила бы денег, поэтому спросил.");

        var empty = gaps.FirstOrDefault(g => g.Kind == "no_data");
        if (empty is not null)
            return new Clarification(question, ["другие параметры поиска"],
                $"{empty.What} Поэтому я предложил изменить параметры, а не стал придумывать ответ.");

        var missing = new List<string>();
        if (IsPaymentIntent(userText))
        {
            if (!HasAmount(userText) && !ReferencesExistingDocument(userText)) missing.Add("сумма");
            if (!HasRecipient(userText)) missing.Add("получатель");
        }

        return missing.Count > 0
            ? new Clarification(question, missing,
                $"В запросе не хватало: {string.Join(", ", missing)}. Без этого платёж подготовить нельзя, а угадывать реквизиты я не имею права.")
            : new Clarification(question, ["уточнение запроса"],
                "Запрос допускал несколько толкований или в нём не хватало параметров для обращения к банку. Ответ без уточнения был бы догадкой, поэтому я спросил.");
    }

    // Imperatives only: "что с платежом?" is a status question, not a request to pay.
    [GeneratedRegex(@"(?i)(\bпереведи|\bперевести|\bоплати\b|\bоплатить|\bзаплати|\bзаплатить|отправь\s+(деньги|денег|оплату)|скинь\s+денег|(сделай|подготовь|создай|оформи|сформируй)\s+(новый\s+)?(платёж|платеж|перевод|оплату|черновик))")]
    private static partial Regex PaymentWords();

    [GeneratedRegex(@"\d+([.,]\d+)?")]
    private static partial Regex Amount();

    [GeneratedRegex(@"(?i)((^|[\s(:])-\s*\d)|минус\s*\d")]
    private static partial Regex NegativeAmount();

    [GeneratedRegex(@"(?i)(^|\s)0+([.,]0+)?\s*(byn|руб|р\.|бел|$)")]
    private static partial Regex ZeroAmount();

    [GeneratedRegex(@"\b(ООО|ОАО|ЗАО|ИП|УП|ЧУП|РУП|ЧТУП|ОДО|СООО|ИООО)\b")]
    private static partial Regex OrgForm();

    [GeneratedRegex(@"[«""][^«»""]{2,}[»""]")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\b\d{9}\b")]
    private static partial Regex Unp();

    [GeneratedRegex(@"(?i)(получател|контрагент|поставщик|в адрес)\w*\s+\S+")]
    private static partial Regex RecipientMarker();

    [GeneratedRegex(@"(?<=\S\s+)[А-ЯЁ][а-яё]{2,}")]
    private static partial Regex CapitalizedName();

    [GeneratedRegex(@"(?i)(сч[её]т\w*|документ\w*|как в прошлый|повтори|последн\w+|тот же|такой же|предыдущ\w+)")]
    private static partial Regex DocumentReference();
}

/// <summary>Detects "почему ты так решил?"-style questions about the agent's own previous answer.</summary>
public static partial class ExplainIntent
{
    public static bool IsExplainRequest(string text)
    {
        var t = text.Trim();
        if (Direct().IsMatch(t))
            return true;

        return Why().IsMatch(t) && (t.Length <= 60 || AboutAgent().IsMatch(t));
    }

    [GeneratedRegex(@"(?i)(объясни|обоснуй|на каком основании|как ты (это )?(посчитал|решил|понял|определил|нашёл|нашел)|откуда (эти |такие )?(данные|цифры|сумм)|^что (ты )?(сделал|сделано)\s*\??$)")]
    private static partial Regex Direct();

    [GeneratedRegex(@"(?i)\bпочему\b")]
    private static partial Regex Why();

    [GeneratedRegex(@"(?i)(\bты\b|так\b|такой|такая|такие|это\b|решил|вывод|прогноз|спросил|вопрос|не смог|не получилось|ошибк|отказ)")]
    private static partial Regex AboutAgent();
}
