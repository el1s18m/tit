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
