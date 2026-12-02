namespace Tit.Agent.Explain;

/// <summary>Build the customer response from known operations and outcomes only.
/// Trace prose can include upstream errors, request IDs and model output.</summary>
public static class CustomerExplanation
{
    public static Explanation From(Explanation detail)
    {
        if (detail == Explanation.Nothing)
            return Explanation.Nothing;

        var lastIndex = detail.Steps.Count - 1;
        var steps = detail.Steps.Select((step, index) => (
            Label: step.Operation switch
            {
                "accounts.get_balance" => "Остаток на счёте",
                "client.get" => "Профиль и счета организации",
                "documents.get" or "documents.search" => "Платёжные документы",
                "counterparties.find" => "Поиск контрагента",
                "finance.calculate" => "Расчёт суммы",
                "reports.forecast" => "Прогноз остатка",
                "drafts.create" or "drafts.update" or "documents.save" => "Подготовка черновика",
                "drafts.cancel" => "Отмена черновика",
                "documents.set_favorite" => "Изменение избранного",
                "confirmations.request_payment" or "confirmations.get_status" => "Подтверждение платежа",
                _ when step.Status == "clarification" => "Уточнение у вас",
                _ => "Обработка запроса"
            },
            Result: step.CustomerResult ?? (step.Status switch
            {
                "ok" => "выполнено",
                "empty" => "по заданным условиям ничего не найдено",
                "error" => "не удалось получить результат",
                "refused" => "операция недоступна",
                // A question already answered is not "still needed": the scenario went on after it.
                "clarification" => index < lastIndex ? "вы уточнили запрос" : "ждём вашего ответа",
                "confirmation" when step.Operation == "confirmations.request_payment" => "запрошена ваша подпись",
                "confirmation" when detail.Confirmation is { } c => $"платёж {ResultInterpreter.ConfirmationName(c.Status)}",
                "confirmation" => "статус проверен",
                _ => "результат не установлен"
            })
        )).Distinct().Select((s, i) => new ExplanationStep(i + 1, s.Label, s.Result, "", null)).ToArray();

        var summary = detail.Confirmation?.Status switch
        {
            "PENDING" => "Платёж ожидает вашей подписи. До подтверждения деньги останутся на счёте.",
            "SIGNED" => "Вы подтвердили платёж. Документ подписан и передан в банк.",
            "DECLINED" => "Вы отклонили платёж. Документ не отправлен.",
            "EXPIRED" => "Время подписания истекло. Для отправки нужно новое подтверждение.",
            "CANCELLED" => "Запрос на подписание отозван.",
            "FAILED" => "Банк отказал в подписании платежа.",
            "UNKNOWN" => "Результат подписания уточняется. Дождитесь статуса документа.",
            _ when detail.Steps.LastOrDefault()?.Status == "clarification" => "Для продолжения нужны уточнения из последнего вопроса.",
            _ when detail.Gaps.Any(g => g.Kind == "api_error") => "Часть сведений получить не удалось. Ответ учитывает только доступные данные.",
            _ when detail.Gaps.Any(g => g.Kind == "no_data") => "По части запроса сведений нет. Проверьте период и условия поиска.",
            _ when detail.Assumptions.Count > 0 => "Ответ включает оценку. Она зависит от исходных данных и допущений.",
            _ when detail.Facts.Count > 0 => "Основанием для ответа послужили сведения банка по вашему запросу.",
            _ => "Ответ основан на доступной информации по вашему обращению."
        };
        return new Explanation("", summary, steps, [], [], [], [], null, "", null);
    }
}
