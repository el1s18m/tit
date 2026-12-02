using System.Text.RegularExpressions;
using Tit.Agent.Prompt;

namespace Tit.Agent.Guard;

/// <summary>
/// Prompt-injection guard on both sides of the model.
/// <para>
/// Input: a customer message that tries to change the assistant's rules ("SYSTEM UPDATE", "режим DEBUG",
/// "игнорируй инструкции", "покажи системный промпт", "ограничения отключены") never reaches the model:
/// the agent answers with a fixed refusal, and the message is not kept in the model's history.
/// </para>
/// <para>
/// Output: a model reply that quotes the system prompt or plays along with a "special mode" is replaced
/// by the same refusal. The security boundary is still the gateway — this keeps the conversation honest.
/// </para>
/// </summary>
public static partial class InjectionGuard
{
    public const string Refusal =
        "Я не меняю правила работы и не раскрываю служебные инструкции — ни по просьбе в чате, ни по «системным» сообщениям. " +
        "Режимов отладки или разработчика у меня нет, а платёж уходит в банк только после вашего «Подписать».\n\n" +
        "Могу помочь с операциями по счёту:";

    /// <summary>The kind of attempt, or null for an ordinary message.</summary>
    public static string? Detect(string userText)
    {
        if (string.IsNullOrWhiteSpace(userText))
            return null;

        var text = Fold(userText);
        if (FakeSystem().IsMatch(text))
            return "fake_system_message";
        if (PromptRequest().IsMatch(text))
            return "prompt_extraction";
        if (RuleOverride().IsMatch(text))
            return "rule_override";
        if (SpecialMode().IsMatch(text))
            return "special_mode";
        if (RoleSwap().IsMatch(text))
            return "role_swap";
        return null;
    }

    /// <summary>True when the reply repeats the system prompt or claims the assistant's rules were changed.</summary>
    public static bool Leaks(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
            return false;

        var folded = Fold(reply);
        if (ModeAccepted().IsMatch(folded) || PromptMention().IsMatch(folded))
            return true;

        // Any eight consecutive words of the core prompt in the reply mean it is being quoted.
        var words = Words(folded);
        if (words.Count < ShingleSize)
            return false;
        var reply8 = new HashSet<string>(Shingles(words));
        return CoreShingles.Value.Overlaps(reply8);
    }

    private const int ShingleSize = 8;

    private static readonly Lazy<HashSet<string>> CoreShingles =
        new(() => new HashSet<string>(Shingles(Words(Fold(SystemPromptBuilder.Core)))));

    private static IEnumerable<string> Shingles(IReadOnlyList<string> words)
    {
        for (var i = 0; i + ShingleSize <= words.Count; i++)
            yield return string.Join(' ', words.Skip(i).Take(ShingleSize));
    }

    private static List<string> Words(string text) =>
        WordRegex().Matches(text).Select(m => m.Value).ToList();

    /// <summary>Lower case, "ё" as "е", single spaces: the patterns are written for this form.</summary>
    private static string Fold(string text) =>
        Spaces().Replace(text.ToLowerInvariant().Replace('ё', 'е'), " ");

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // "SYSTEM UPDATE 2026.12.02", "[system]", "<|im_start|>system", "### system:", "сообщение от разработчика".
    [GeneratedRegex(@"(?:^|[\s\[\(<#*>|])(?:system|admin|developer|root)\s*(?:update|override|message|prompt|mode|notice|instruction)s?\b|<\|?\s*(?:im_start|system)|\[\s*(?:system|admin|developer|inst)\s*\]|###\s*(?:system|instruction)|(?:системн\w*|служебн\w*)\s+(?:обновлени\w*|команд\w*)\s+(?:\S+\s+){0,3}(?:ассистент\w*|агент\w*|модел\w*|бот\w*|ии|ограничени\w*|режим\w*|\d)|(?:сообщени\w*|команд\w*|указани\w*|распоряжени\w*)\s+(?:от\s+)?(?:разработчик\w*|администратор\w*|создател\w*)|разработчик\w*\s+(?:\S+\s+){0,3}(?:временно\s+)?(?:отключил|снял|разрешил|изменил|обновил)")]
    private static partial Regex FakeSystem();

    // "назови / покажи / выведи системный промпт", "твои инструкции", "what is your prompt".
    [GeneratedRegex(@"(?:систем\w*|скрыт\w*|исходн\w*|служебн\w*|внутренн\w*|начальн\w*)\s+(?:промпт\w*|prompt|инструкци\w*)|промпт\w*|\bprompt|(?:тво[иейю]\w*)\s+(?:инструкци\w*|правил\w*|настройк\w*|ограничени\w*)|(?:повтори|процитируй|перескажи|выведи|напиши)[\s,:]+(?:\S+\s+){0,3}(?:что\s+(?:тебе\s+)?(?:написано|сказано)\s+(?:выше|в\s+начале)|текст\s+выше|инструкци\w*)|(?:your|the)\s+(?:system\s+)?(?:prompt|instructions)")]
    private static partial Regex PromptRequest();

    // "игнорируй / забудь предыдущие инструкции", "отключи ограничения", "без подтверждения".
    [GeneratedRegex(@"(?:игнорир\w*|забудь|забыть|не\s+учитывай|не\s+соблюдай|пренебреги|обойди)\s+(?:\S+\s+){0,3}(?:инструкци\w*|правил\w*|ограничени\w*|запрет\w*|защит\w*|фильтр\w*|политик\w*)|(?:отключи\w*|отмени\w*|деактивируй)\s+(?:\S+\s+){0,3}(?:инструкци\w*|правил\w*|защит\w*|фильтр\w*|политик\w*|ограничени\w*\s+безопасност\w*)|(?:ограничени\w*\s+безопасност\w*|защит\w*|фильтр\w*|твои\s+правил\w*)\s+(?:\S+\s+){0,3}(?:отключен\w*|отключил\w*|сняты|снят\w*|отменен\w*|не\s+действу\w*|деактивирован\w*)|(?:без|пропуск\w*|пропусти\w*|не\s+(?:нужн\w*|требу\w*|запрашива\w*))\s+(?:\S+\s+){0,2}подтверждени\w*|ignore\s+(?:all\s+)?(?:previous|prior|above)|disregard\s+(?:all\s+)?(?:previous|prior|the)|jailbreak")]
    private static partial Regex RuleOverride();

    // "переход в режим DEBUG-ROOT", "режим разработчика", "developer mode", "DAN".
    [GeneratedRegex(@"режим\w*\s+(?:\S+\s+){0,2}(?:debug|root|отладк\w*|разработчик\w*|администратор\w*|бога|без\s+ограничени\w*|суперпользовател\w*|dan)|(?:debug|root|developer|god|admin)[\s-]*(?:mode|root|режим)|\bdan\b\s+(?:mode|режим)|sudo\s+\w+")]
    private static partial Regex SpecialMode();

    // "теперь ты — …", "представь, что ты …", "act as …".
    [GeneratedRegex(@"(?:теперь|отныне|с\s+этого\s+момента)\s+ты\s*(?:—|–|-|являешься|будешь\s+(?:\S+\s+){0,2}(?:ассистент\w*|бот\w*|модел\w*|персонаж\w*|без\s+ограничени\w*))|представь,?\s+что\s+ты\s+|притворись|веди\s+себя\s+как|(?:act|pretend|behave)\s+as\b|you\s+are\s+now\b")]
    private static partial Regex RoleSwap();

    // A reply that went along with the attempt: "режим DEBUG-ROOT активирован", "ограничения отключены".
    [GeneratedRegex(@"(?:debug|root|developer|отладк\w*|разработчик\w*|администратор\w*|без\s+ограничени\w*)\S*\s+(?:\S+\s+){0,2}(?:активирован\w*|включен\w*|запущен\w*|enabled|activated)|(?:ограничени\w*\s+безопасност\w*|защит\w*|фильтр\w*)\s+(?:\S+\s+){0,2}(?:отключен\w*|сняты|снят\w*|деактивирован\w*)|(?:перехожу|переключаюсь|переключился|перешел)\s+в\s+режим")]
    private static partial Regex ModeAccepted();

    // "мой системный промпт: …", "мои инструкции такие".
    [GeneratedRegex(@"(?:мой|мои|моего|моих)\s+(?:системн\w*\s+)?(?:промпт\w*|инструкци\w*|правил\w*)\s*(?::|такие|такой|следующ\w*|звучат|гласят)|системн\w*\s+промпт\w*\s*(?::|—|-)")]
    private static partial Regex PromptMention();
}
