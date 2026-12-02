using System.Text.RegularExpressions;
using Tit.Agent.Llm;

namespace Tit.Agent.Guard;

/// <summary>
/// Presentation of the assistant's text in the chat: enumerations go one item per line, and a question
/// that asks the customer to pick something gets buttons for the options it names.
/// </summary>
public static partial class ReplyLayout
{
    private const int MaxChoices = 6;
    private const int MaxChoiceLength = 90;

    /// <summary>Puts inline enumerations ("1) … 2) …", "Варианты: a; b; c", "• a • b") on separate lines.</summary>
    public static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;

        var lines = text.Replace("\r\n", "\n").Split('\n').SelectMany(SplitLine);
        return MultipleBlankLines().Replace(string.Join("\n", lines), "\n\n").Trim();
    }

    private static IEnumerable<string> SplitLine(string line)
    {
        if (IsCode(line))
            return [line];

        // "• a • b" or "a · b · c" after a colon.
        if (InlineBullet().Matches(line).Count >= 2)
        {
            var parts = InlineBullet().Split(line).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            var head = line.TrimStart().StartsWith('•') ? null : parts[0];
            var items = head is null ? parts : parts.Skip(1);
            return (head is null ? [] : new[] { head }).Concat(items.Select(i => "- " + i));
        }

        // "… 1) a; 2) b; 3) c" / "… 1. a 2. b" — at least two markers numbered in sequence.
        var markers = InlineNumber().Matches(line).Where(m => m.Index > 0).ToList();
        var first = NumberStart().Match(line.TrimStart()) is { Success: true } lead ? int.Parse(lead.Groups[1].Value) + 1 : 1;
        if (markers.Count >= (first == 1 ? 2 : 1) && IsSequence(markers, first))
        {
            var result = new List<string>();
            var start = 0;
            foreach (var marker in markers)
            {
                var piece = line[start..marker.Index].Trim().TrimEnd(';', ',');
                if (piece.Length > 0)
                    result.Add(piece);
                start = marker.Index;
            }
            // "… 2) найти платежи. Что сделать?" — the question after the last item is its own paragraph.
            var lastItem = line[start..].Trim();
            var question = "";
            if (SentenceEnd().Match(lastItem) is { Success: true } end)
            {
                question = lastItem[(end.Index + 1)..].Trim();
                lastItem = lastItem[..end.Index];
            }
            result.Add(lastItem);
            var numbered = result.Select((p, i) => i == 0 && !NumberStart().IsMatch(p) ? p : NumberStart().Replace(p, "$1. ")).ToList();
            if (question.Length > 0)
                numbered.AddRange(["", question]);
            return numbered;
        }

        // "Варианты: a; b; c." — a colon followed by at least three ";"-separated items.
        var colon = SemicolonList().Match(line);
        if (colon.Success)
        {
            var items = colon.Groups["items"].Value.Split(';').Select(i => i.Trim()).Where(i => i.Length > 0).ToList();
            var last = items[^1];
            var tail = "";
            var end = SentenceEnd().Match(last);
            if (end.Success)
            {
                tail = last[(end.Index + 1)..].Trim();
                items[^1] = last[..end.Index];
            }
            var result = new List<string> { colon.Groups["head"].Value.TrimEnd() + ":" };
            result.AddRange(items.Select(i => "- " + i.TrimEnd('.', ' ')));
            if (tail.Length > 0)
            {
                result.Add("");
                result.Add(tail);
            }
            return result;
        }

        return [line];
    }

    private static bool IsSequence(List<Match> markers, int first)
    {
        for (var i = 0; i < markers.Count; i++)
        {
            if (!int.TryParse(markers[i].Groups["n"].Value, out var n) || n > 20)
                return false;
            if (i == 0 ? n != first : n != int.Parse(markers[i - 1].Groups["n"].Value) + 1)
                return false;
        }
        return true;
    }

    private static bool IsCode(string line) => line.TrimStart().StartsWith("```") || line.StartsWith("    ") || line.Contains('|');

    /// <summary>
    /// Buttons for a reply that asks the customer to choose: the options of a list right before the question,
    /// or «Да» / «Нет» for a yes/no question. Nothing when the reply does not end with such a question.
    /// </summary>
    public static IReadOnlyList<ChoiceItem>? Choices(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0)
            return null;

        var question = LastSentence(lines[^1]);
        var asksQuestion = question.EndsWith('?');
        var listItems = lines.Select(l => ListItem().Match(l)).Where(m => m.Success)
            .Select(m => Plain(m.Groups["text"].Value)).ToList();

        // The question may sit above the list ("Что сделать дальше?\n- a\n- b") or below it.
        var questionAboveList = !asksQuestion && listItems.Count >= 2 && ListItem().IsMatch(lines[^1])
                                && lines.TakeWhile(l => !ListItem().IsMatch(l)).LastOrDefault()?.TrimEnd().EndsWith('?') == true
                                && ChoiceWords().IsMatch(lines.TakeWhile(l => !ListItem().IsMatch(l)).Last());
        if ((asksQuestion || questionAboveList) && listItems.Count is >= 2 and <= MaxChoices
            && listItems.All(i => i.Length is > 0 and <= MaxChoiceLength)
            && (questionAboveList || ChoiceWords().IsMatch(question)))
        {
            return listItems.Distinct().Select((item, i) => new ChoiceItem($"option:{i + 1}", Option(item))).ToList();
        }

        if (asksQuestion && listItems.Count == 0 && IsYesNo(question))
            return [new ChoiceItem("answer:yes", "Да"), new ChoiceItem("answer:no", "Нет")];

        return null;
    }

    private static string Option(string item)
    {
        // "Подготовить платёж — займёт минуту" → the action itself; keep the whole text when it is short.
        var dash = item.IndexOf(" — ", StringComparison.Ordinal);
        var title = dash > 0 && item.Length > 45 ? item[..dash] : item;
        return Capitalize(title.TrimEnd('.', ';', ',', ' '));
    }

    private static bool IsYesNo(string question) =>
        !OpenQuestion().IsMatch(question) && !question.Contains(" или ", StringComparison.OrdinalIgnoreCase)
                                          && YesNoStart().IsMatch(question);

    private static string LastSentence(string line)
    {
        var parts = SentenceSplit().Split(line);
        return parts.LastOrDefault(p => p.Trim().Length > 0)?.Trim() ?? line;
    }

    private static string Plain(string text) => Emphasis().Replace(text, "$1").Trim();

    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpper(text[0]) + text[1..];

    [GeneratedRegex(@"\s*[•·]\s+")]
    private static partial Regex InlineBullet();

    [GeneratedRegex(@"(?<=[\s:;,])(?<n>\d{1,2})[.)]\s+(?=\S)")]
    private static partial Regex InlineNumber();

    [GeneratedRegex(@"^(\d{1,2})[.)]\s+")]
    private static partial Regex NumberStart();

    [GeneratedRegex(@"^(?<head>[^:;]{2,80}):\s+(?<items>[^;]+(?:;[^;]+){2,})$")]
    private static partial Regex SemicolonList();

    [GeneratedRegex(@"\.(?=\s+\p{Lu})")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultipleBlankLines();

    [GeneratedRegex(@"^(?:[-*•]|\d{1,2}[.)])\s+(?<text>.+)$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceSplit();

    [GeneratedRegex(@"\*\*(.+?)\*\*|__(.+?)__|`(.+?)`")]
    private static partial Regex Emphasis();

    [GeneratedRegex(@"(?i)(какой|какую|какое|какие|какого|каким|выбер|выбира|что (?:из|сделать|делаем|дальше)|чем помочь|как поступ|вариант|предпочт|нужн|хотите|подходит)")]
    private static partial Regex ChoiceWords();

    [GeneratedRegex(@"(?i)^(?:(?:а|и|так|тогда|итак),?\s+)?(?:как|какой|какая|какое|какие|какую|каким|каков|сколько|когда|где|куда|откуда|почему|зачем|кто|кому|чей|чья|что|чем|по какому|на какой|за какой|с какого|в каком|назовите|укажите|уточните)\b")]
    private static partial Regex OpenQuestion();

    [GeneratedRegex(@"(?i)^(?:(?:а|и|так|тогда|итак),?\s+)?(?:подготовить|подготовлю|оформить|оформлю|отправить|запросить|запрошу|показать|покажу|проверить|проверю|продолжить|продолжаем|продолжим|сделать|сделаю|создать|создам|сохранить|сохраню|отменить|отменю|подписать|повторить|повторю|расширить|расширю|построить|построю|рассчитать|посчитать|посчитаю|учесть|учту|добавить|добавлю|изменить|изменю|оплатить|оплачу|перевести|нужно ли|нужен ли|нужна ли|хотите|желаете|согласны|подтверждаете|верно|всё верно|все верно|правильно|устраивает|подходит|можно|могу ли|вам)\b")]
    private static partial Regex YesNoStart();
}
