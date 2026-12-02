using Tit.ToolContracts;

namespace Tit.Agent.Explain;

/// <summary>
/// Turns an error code into plain language: what the person tried to do, why it failed,
/// what it means for the answer, and what they can do now. Raw bank messages, JSON paths
/// and error codes never reach the person; only <c>REJECTED</c> keeps the bank's own
/// Russian validation text because it names the exact value to fix.
/// </summary>
public static class ErrorPresenter
{
    /// <summary>What the step was meant to achieve, as "не удалось …".</summary>
    public static string Purpose(string? tool) => tool switch
    {
        "documents.search" => "получить список платёжных документов",
        "documents.get" => "получить документ из банка",
        "counterparties.find" => "найти контрагента в справочнике",
        "accounts.get_balance" => "узнать остаток на счёте",
        "client.get" => "получить профиль клиента и список счетов",
        "finance.calculate" => "выполнить расчёт",
        "reports.forecast" => "построить прогноз остатка",
        "drafts.create" => "создать черновик платежа",
        "drafts.update" or "documents.save" => "сохранить реквизиты черновика",
        "drafts.cancel" => "отменить черновик",
        "documents.set_favorite" => "изменить признак «Избранное»",
        "confirmations.request_payment" => "запросить подтверждение платежа",
        "confirmations.get_status" => "проверить статус подтверждения",
        "model" => "разобрать запрос",
        "gateway" => "обратиться к банковским сервисам",
        _ => "выполнить действие"
    };

    /// <summary>How the failure changes the result the person gets.</summary>
    public static string Consequence(string? tool) => tool switch
    {
        "documents.search" or "documents.get" =>
            "Поэтому я не могу назвать платежи по этому запросу — подставлять данные, которых нет, я не буду.",
        "counterparties.find" => "Поэтому реквизиты получателя не получены и черновик по ним не готовится.",
        "accounts.get_balance" => "Поэтому остаток неизвестен и вывод о достаточности средств не сделан.",
        "client.get" => "Поэтому список ваших счетов не получен.",
        "finance.calculate" => "Поэтому расчёт не выполнен — считать «в уме» я не буду.",
        "reports.forecast" => "Поэтому прогноз не построен.",
        "drafts.create" => "Поэтому черновик не создан, платёж не готовится.",
        "drafts.update" or "documents.save" => "Поэтому реквизиты черновика не изменились.",
        "confirmations.request_payment" => "Поэтому подтверждение не запрошено и платёж не отправлен.",
        "confirmations.get_status" => "Поэтому итог подтверждения пока неизвестен; повторной подписи не будет.",
        "model" => "Поэтому запрос не разобран: банковские данные не запрашивались, платежи не создавались.",
        "gateway" => "Поэтому данные банка не получены, никаких операций не выполнялось.",
        _ => "Поэтому этот шаг пропущен."
    };

    private static string ValidationDetail(ToolError error, string fallback)
    {
        var detail = error.Message.Trim().TrimEnd('.');
        return detail.Length > 0 && detail.All(c => char.IsWhiteSpace(c) || char.IsDigit(c)
            || c is >= 'А' and <= 'я' or 'ё' or 'Ё' or ',' or '.' or '-' or '«' or '»' or ':' or '(' or ')')
            ? detail : fallback;
    }

    public static (string Cause, string? Suggestion) Describe(string? tool, ToolError error) => error.Code switch
    {
        "BANK_ERROR" or "INTERNAL_ERROR" =>
            ("банк вернул внутреннюю ошибку (сбой на стороне банка, а не в вашем запросе)",
                "Повторите через минуту; данные в кабинете не изменились."),
        "TIMEOUT" => ("банк не ответил за отведённое время",
            "Повторите запрос через минуту."),
        "BANK_UNAUTHORIZED" or "UNAUTHORIZED" => ("доступ к банку не подтверждён (сессия истекла или недействительна)",
            "Перезайдите в кабинет и повторите."),
        "FORBIDDEN" => ("банк отказал в доступе: объект принадлежит другому клиенту или не хватает прав",
            "Проверьте номер счёта или документа — я работаю только с вашими данными."),
        "NOT_FOUND" => ("в банке нет такого объекта (счёта, документа или клиента)",
            "Проверьте номер счёта или документа."),
        "CONFLICT" => ("документ в статусе, который не позволяет это действие (например, уже подписан или исполнен)",
            "Создайте новый черновик."),
        "REJECTED" => ($"банк отклонил данные как некорректные: {ValidationDetail(error, "проверьте реквизиты платежа")}",
            "Исправьте указанное значение и повторите."),
        "INVALID_ARGUMENTS" when tool == "documents.save" =>
            ("не удалось передать реквизиты в нужном формате",
                "Повторите просьбу подготовить черновик."),
        "INVALID_ARGUMENTS" => ("в запросе не хватило или не подошли параметры",
            "Уточните период, счёт, контрагента или сумму."),
        "INVALID_AMOUNT" => ("сумма указана не числом или некорректна", "Укажите сумму цифрами, например 3400.00."),
        "AMOUNT_CONFLICT" => (ValidationDetail(error, "указаны разные суммы платежа"), "Скажите, какую сумму использовать."),
        "DRAFT_INCOMPLETE" => (ValidationDetail(error, "в черновике не хватает реквизитов"), "Назовите недостающие реквизиты — после этого я запрошу подтверждение."),
        "DRAFT_NOT_FOUND" => ("черновик не найден в этой сессии", "Создайте черновик заново."),
        "INVALID_STATE" => (ValidationDetail(error, "текущее состояние черновика не позволяет выполнить действие"), "Создайте новый черновик или дождитесь завершения текущего подтверждения."),
        "TOOL_NOT_ALLOWED" or "STEP_NOT_ALLOWED" or "TOOL_NOT_EXPOSED" or "POLICY_DENIED" =>
            ("это действие недоступно на текущем шаге", "Сначала завершите текущий шаг."),
        "GATEWAY_UNAVAILABLE" => ("сервис доступа к банку недоступен", "Повторите позже."),
        "MODEL_UNAVAILABLE" => ("языковая модель сейчас недоступна", "Повторите позже или воспользуйтесь разделами кабинета."),
        "EMPTY_RESULT" or "INVALID_RESULT" => ("сервис вернул ответ непонятного формата", "Повторите запрос."),
        _ => ("не удалось выполнить действие", "Повторите запрос или уточните данные.")
    };

    /// <summary>The message shown in the chat right away.</summary>
    public static string Message(string? tool, ToolError error)
    {
        var (cause, suggestion) = Describe(tool, error);
        var text = $"Не удалось {Purpose(tool)}: {cause}. {Consequence(tool)}";
        return suggestion is null ? text : $"{text} {suggestion}";
    }

    public static ExplanationGap Gap(string? tool, ToolError error)
    {
        var (cause, suggestion) = Describe(tool, error);
        var kind = error.Code is "TOOL_NOT_ALLOWED" or "STEP_NOT_ALLOWED" or "TOOL_NOT_EXPOSED" or "POLICY_DENIED"
            ? "refused"
            : error.Code is "DRAFT_INCOMPLETE" ? "incomplete" : "api_error";
        return new ExplanationGap(
            kind,
            $"Не удалось {Purpose(tool)}: {cause}.",
            Consequence(tool),
            suggestion);
    }
}
