using System.Globalization;
using System.Text.Json;
using Tit.Bank.Contracts;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tools;

/// <summary>Exact decimal arithmetic. The model is never allowed to do maths itself.</summary>
public sealed class FinanceCalculateTool : ToolBase
{
    public override ToolDescriptor Descriptor { get; } = new(
        "finance.calculate",
        "Считает арифметическое выражение точно, в decimal. Поддерживает числа, +, -, *, / и скобки.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "expression": { "type": "string", "minLength": 1, "maxLength": 200 }
          },
          "required": ["expression"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Pure, [], null));

    protected override Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var expression = args.GetProperty("expression").GetString()!;

        try
        {
            var parser = new ExpressionParser(expression);
            var value = parser.Parse();
            var rounded = decimal.Round(value, 2, MidpointRounding.AwayFromZero);

            return Task.FromResult(Ok(new
            {
                value = rounded.ToString("0.00", CultureInfo.InvariantCulture),
                expression
            }, meta));
        }
        catch (DivideByZeroException)
        {
            return Task.FromResult(Fail("DIVISION_BY_ZERO", "Деление на ноль недопустимо.", false, meta));
        }
        catch (FormatException)
        {
            return Task.FromResult(Fail("INVALID_EXPRESSION",
                "Выражение не распознано. Допустимы только числа, +, -, *, / и скобки.", false, meta));
        }
    }

    private sealed class ExpressionParser(string text)
    {
        private int _position;

        public decimal Parse()
        {
            SkipWhitespace();
            if (_position >= text.Length)
                throw new FormatException();

            var value = ParseExpression();
            SkipWhitespace();
            if (_position != text.Length)
                throw new FormatException();
            return value;
        }

        private decimal ParseExpression()
        {
            var value = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (Match('+')) value += ParseTerm();
                else if (Match('-')) value -= ParseTerm();
                else return value;
            }
        }

        private decimal ParseTerm()
        {
            var value = ParseFactor();
            while (true)
            {
                SkipWhitespace();
                if (Match('*'))
                {
                    value *= ParseFactor();
                }
                else if (Match('/'))
                {
                    var divisor = ParseFactor();
                    if (divisor == 0)
                        throw new DivideByZeroException();
                    value /= divisor;
                }
                else
                {
                    return value;
                }
            }
        }

        private decimal ParseFactor()
        {
            SkipWhitespace();

            if (Match('-'))
                return -ParseFactor();

            if (Match('('))
            {
                var value = ParseExpression();
                SkipWhitespace();
                if (!Match(')'))
                    throw new FormatException();
                return value;
            }

            var start = _position;
            while (_position < text.Length && (char.IsAsciiDigit(text[_position]) || text[_position] == '.'))
                _position++;

            if (start == _position)
                throw new FormatException();

            var literal = text[start.._position];
            if (!decimal.TryParse(literal, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                throw new FormatException();

            return number;
        }

        private void SkipWhitespace()
        {
            while (_position < text.Length && char.IsWhiteSpace(text[_position]))
                _position++;
        }

        private bool Match(char expected)
        {
            if (_position < text.Length && text[_position] == expected)
            {
                _position++;
                return true;
            }
            return false;
        }
    }
}

/// <summary>Server-side forecast. The model receives inputs and assumptions, never raw arithmetic.</summary>
public sealed class ReportsForecastTool(IBankApiClient bank) : ToolBase
{
    private const int HistoryMonths = 3;

    public override ToolDescriptor Descriptor { get; } = new(
        "reports.forecast",
        "Строит прогноз остатка по среднему оттоку за последние месяцы. Возвращает исходные данные и допущения.",
        Schemas.Parse("""
        {
          "type": "object",
          "properties": {
            "account": { "type": "string", "minLength": 28, "maxLength": 34 },
            "months": { "type": "integer", "minimum": 1, "maximum": 12 }
          },
          "required": ["account", "months"],
          "additionalProperties": false
        }
        """),
        new ToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true, OpenWorld: false),
        new ToolPolicy(SideEffect.Read, ["accounts:read", "documents:read"], 50));

    protected override async Task<ToolResult> ExecuteAsync(ToolContext ctx, JsonElement args, CancellationToken ct)
    {
        var meta = ToolMeta.Create(Guid.NewGuid().ToString("N"));
        var account = args.GetProperty("account").GetString()!;
        var months = args.GetProperty("months").GetInt32();

        var balance = await bank.GetBalanceAsync(account, ctx.AccessToken, ct);
        var documents = await bank.SearchDocumentsAsync(
            ctx.ClientId, new DocumentQuery("PAYDOCBY", null, null, null, 50), ctx.AccessToken, ct);

        var total = documents
            .Select(d => d.Attributes.FirstOrDefault(a => a.EnumName == "COMMON_COLUMNS_AMOUNT")?.Value)
            .Select(value => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
                ? amount
                : 0m)
            .Sum();

        var historyAvg = decimal.Round(total / HistoryMonths, 2, MidpointRounding.AwayFromZero);
        var current = decimal.TryParse(balance.Balance, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0m;
        var projected = decimal.Round(current - historyAvg * months, 2, MidpointRounding.AwayFromZero);

        return Ok(new
        {
            account,
            currency = balance.Currency.AlphaCode,
            balance = current.ToString("0.00", CultureInfo.InvariantCulture),
            historyAvg = historyAvg.ToString("0.00", CultureInfo.InvariantCulture),
            projected = projected.ToString("0.00", CultureInfo.InvariantCulture),
            months,
            historyMonths = HistoryMonths,
            documentsCount = documents.Count,
            outflowTotal = total.ToString("0.00", CultureInfo.InvariantCulture),
            formula = $"{current.ToString("0.00", CultureInfo.InvariantCulture)} − {historyAvg.ToString("0.00", CultureInfo.InvariantCulture)} × {months} = {projected.ToString("0.00", CultureInfo.InvariantCulture)}",
            gaps = new[]
            {
                "Поступления на счёт не учтены: в API банка нет выписки по зачислениям.",
                "Будущие (запланированные) списания неизвестны: в API нет календаря платежей.",
                documents.Count == 0
                    ? "Платёжных документов в истории нет — средний отток принят равным нулю."
                    : null
            }.Where(g => g is not null).ToArray(),
            basis = $"Средний отток посчитан по {documents.Count} платёжным документам клиента на сумму {total.ToString("0.00", CultureInfo.InvariantCulture)}.",
            assumptions = new[]
            {
                $"Средний отток = сумма платежей за последние {HistoryMonths} месяца / {HistoryMonths}.",
                "Прогноз линейный: текущий остаток минус средний отток за каждый месяц.",
                "Допущение хрупкое: разовые крупные платежи и поступления не исключены."
            }
        }, meta);
    }
}
