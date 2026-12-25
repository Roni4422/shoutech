#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShouTech.App.Reporting;

/// <summary>
/// Evaluates user-authored financial metric expressions without dynamic
/// compilation, reflection, SQL, or access to application objects.
/// Supported operators are +, -, *, /, unary signs, and parentheses.
/// </summary>
public static class FinMetricEngine
{
    private const int MaxExpressionLength = 512;
    private const int MaxNestingDepth = 64;

    public static decimal Evaluate(
        string expression,
        IReadOnlyDictionary<string, decimal> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (string.IsNullOrWhiteSpace(expression))
            throw new FormatException("Expression is empty.");
        if (expression.Length > MaxExpressionLength)
            throw new FormatException($"Expression exceeds the {MaxExpressionLength}-character limit.");

        var parser = new Parser(expression, values, validateOnly: false);
        return parser.Parse();
    }

    public static void Validate(
        string expression,
        IReadOnlyCollection<string> allowedVariables)
    {
        ArgumentNullException.ThrowIfNull(allowedVariables);
        if (string.IsNullOrWhiteSpace(expression))
            throw new FormatException("Expression is empty.");
        if (expression.Length > MaxExpressionLength)
            throw new FormatException($"Expression exceeds the {MaxExpressionLength}-character limit.");

        var values = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var variable in allowedVariables)
            values[variable] = 1m;

        var parser = new Parser(expression, values, validateOnly: true);
        _ = parser.Parse();
    }

    public static bool TryEvaluate(
        string expression,
        IReadOnlyDictionary<string, decimal> values,
        out decimal result,
        out string error)
    {
        try
        {
            result = Evaluate(expression, values);
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (
            ex is FormatException or DivideByZeroException or OverflowException or KeyNotFoundException)
        {
            result = 0m;
            error = ex.Message;
            return false;
        }
    }

    private sealed class Parser
    {
        private readonly string _text;
        private readonly IReadOnlyDictionary<string, decimal> _values;
        private readonly bool _validateOnly;
        private int _position;
        private int _nestingDepth;

        public Parser(
            string text,
            IReadOnlyDictionary<string, decimal> values,
            bool validateOnly)
        {
            _text = text;
            _values = values;
            _validateOnly = validateOnly;
        }

        public decimal Parse()
        {
            var value = Expression();
            SkipWhitespace();
            if (_position != _text.Length)
                throw new FormatException("Unexpected token in expression.");
            return value;
        }

        private decimal Expression()
        {
            var value = Term();
            while (true)
            {
                SkipWhitespace();
                if (Take('+'))
                {
                    var right = Term();
                    if (!_validateOnly)
                        value = checked(value + right);
                }
                else if (Take('-'))
                {
                    var right = Term();
                    if (!_validateOnly)
                        value = checked(value - right);
                }
                else
                    return value;
            }
        }

        private decimal Term()
        {
            var value = Unary();
            while (true)
            {
                SkipWhitespace();
                if (Take('*'))
                {
                    var right = Unary();
                    if (!_validateOnly)
                        value = checked(value * right);
                }
                else if (Take('/'))
                {
                    var divisor = Unary();
                    if (!_validateOnly)
                    {
                        if (divisor == 0m)
                            throw new DivideByZeroException("Division by zero.");
                        value /= divisor;
                    }
                }
                else
                    return value;
            }
        }

        private decimal Unary()
        {
            SkipWhitespace();
            if (Take('+'))
                return ParseNested(Unary);
            if (Take('-'))
            {
                var value = ParseNested(Unary);
                return _validateOnly ? 0m : checked(-value);
            }
            return Primary();
        }

        private decimal Primary()
        {
            SkipWhitespace();
            if (Take('('))
            {
                var value = ParseNested(Expression);
                SkipWhitespace();
                if (!Take(')'))
                    throw new FormatException("Missing closing parenthesis.");
                return value;
            }

            if (_position < _text.Length &&
                (char.IsLetter(_text[_position]) || _text[_position] == '_'))
                return Variable();

            return Number();
        }

        private decimal Variable()
        {
            var start = _position++;
            while (_position < _text.Length &&
                   (char.IsLetterOrDigit(_text[_position]) || _text[_position] == '_'))
                _position++;

            var name = _text[start.._position];
            if (!_values.TryGetValue(name, out var value))
                throw new KeyNotFoundException("Unknown metric input: " + name);
            return value;
        }

        private decimal Number()
        {
            var start = _position;
            var hasDigit = false;
            var hasPoint = false;
            while (_position < _text.Length)
            {
                var ch = _text[_position];
                if (char.IsDigit(ch))
                {
                    hasDigit = true;
                    _position++;
                }
                else if (ch == '.' && !hasPoint)
                {
                    hasPoint = true;
                    _position++;
                }
                else
                    break;
            }

            if (!hasDigit)
                throw new FormatException("A number, input name, or opening parenthesis was expected.");

            var token = _text[start.._position];
            if (!decimal.TryParse(token, NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var value))
                throw new FormatException("Invalid numeric literal.");
            return value;
        }

        private decimal ParseNested(Func<decimal> parse)
        {
            if (++_nestingDepth > MaxNestingDepth)
            {
                _nestingDepth--;
                throw new FormatException($"Expression nesting exceeds the {MaxNestingDepth}-level limit.");
            }

            try
            {
                return parse();
            }
            finally
            {
                _nestingDepth--;
            }
        }

        private bool Take(char expected)
        {
            if (_position >= _text.Length || _text[_position] != expected)
                return false;
            _position++;
            return true;
        }

        private void SkipWhitespace()
        {
            while (_position < _text.Length && char.IsWhiteSpace(_text[_position]))
                _position++;
        }
    }
}
