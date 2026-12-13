using System.Globalization;
using SnapFind.PluginSdk;

namespace SnapFind.Plugins.Calc;

public sealed class CalcPlugin : ISnapFindPlugin
{
    public PluginMetadata Metadata { get; } = new("snapfind.calc", "Calculator", new Version(1, 0, 0), ["="], Priority: 95);

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string raw = query.RawText.Trim();
        if (!raw.StartsWith('='))
        {
            return Task.FromResult<IReadOnlyList<SearchResultItem>>([]);
        }

        string expr = raw[1..].Trim();
        if (string.IsNullOrEmpty(expr))
        {
            return Task.FromResult<IReadOnlyList<SearchResultItem>>([]);
        }

        if (!TryEvaluate(expr, out double value) || double.IsNaN(value) || double.IsInfinity(value))
        {
            return Task.FromResult<IReadOnlyList<SearchResultItem>>([]);
        }

        string formatted = FormatNumber(value);
        var item = new SearchResultItem(
            ItemKey: $"calc:{formatted}",
            Title: formatted,
            Subtitle: $"= {expr} · 回车复制结果",
            BaseScore: 2000,
            IconKey: "calc");

        return Task.FromResult<IReadOnlyList<SearchResultItem>>([item]);
    }

    public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ContextAction>>([new("copy", "复制计算结果", "Enter")]);

    public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static bool TryEvaluate(string expression, out double result)
    {
        result = 0;
        var parser = new ExpressionParser(expression);
        if (!parser.TryParseExpression(out double val) || !parser.IsAtEnd)
        {
            return false;
        }

        result = val;
        return true;
    }

    private static string FormatNumber(double value)
    {
        if (Math.Abs(value - Math.Round(value)) < 1e-12 && Math.Abs(value) < 1e15)
        {
            return Math.Round(value).ToString("0", CultureInfo.InvariantCulture);
        }

        return value.ToString("G12", CultureInfo.InvariantCulture);
    }

    private ref struct ExpressionParser
    {
        private readonly ReadOnlySpan<char> _src;
        private int _pos;

        public ExpressionParser(string expr)
        {
            _src = expr.AsSpan();
            _pos = 0;
        }

        public bool IsAtEnd
        {
            get
            {
                SkipWhitespace();
                return _pos >= _src.Length;
            }
        }

        public bool TryParseExpression(out double value)
        {
            if (!TryParseTerm(out value)) return false;

            while (true)
            {
                SkipWhitespace();
                if (_pos >= _src.Length) break;

                char op = _src[_pos];
                if (op is not ('+' or '-')) break;

                _pos++;
                if (!TryParseTerm(out double rhs)) return false;
                value = op == '+' ? value + rhs : value - rhs;
            }

            return true;
        }

        private bool TryParseTerm(out double value)
        {
            if (!TryParsePower(out value)) return false;

            while (true)
            {
                SkipWhitespace();
                if (_pos >= _src.Length) break;

                char op = _src[_pos];
                if (op is not ('*' or '/' or '%')) break;

                _pos++;
                if (!TryParsePower(out double rhs)) return false;
                if (op == '*') value *= rhs;
                else if (op == '/')
                {
                    if (Math.Abs(rhs) < double.Epsilon) return false;
                    value /= rhs;
                }
                else
                {
                    if (Math.Abs(rhs) < double.Epsilon) return false;
                    value %= rhs;
                }
            }

            return true;
        }

        private bool TryParsePower(out double value)
        {
            if (!TryParseUnary(out value)) return false;
            SkipWhitespace();
            if (_pos < _src.Length && _src[_pos] == '^')
            {
                _pos++;
                if (!TryParsePower(out double exp)) return false;
                value = Math.Pow(value, exp);
            }

            return true;
        }

        private bool TryParseUnary(out double value)
        {
            SkipWhitespace();
            if (_pos < _src.Length)
            {
                if (_src[_pos] == '+')
                {
                    _pos++;
                    return TryParseUnary(out value);
                }

                if (_src[_pos] == '-')
                {
                    _pos++;
                    if (!TryParseUnary(out double inner))
                    {
                        value = 0;
                        return false;
                    }

                    value = -inner;
                    return true;
                }
            }

            return TryParsePrimary(out value);
        }

        private bool TryParsePrimary(out double value)
        {
            SkipWhitespace();
            value = 0;
            if (_pos >= _src.Length) return false;

            if (_src[_pos] == '(')
            {
                _pos++;
                if (!TryParseExpression(out value)) return false;
                SkipWhitespace();
                if (_pos >= _src.Length || _src[_pos] != ')') return false;
                _pos++;
                return true;
            }

            int start = _pos;
            while (_pos < _src.Length && (char.IsAsciiDigit(_src[_pos]) || _src[_pos] == '.'))
            {
                _pos++;
            }

            if (_pos > start)
            {
                return double.TryParse(_src[start.._pos], NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            }

            if (char.IsLetter(_src[_pos]))
            {
                int idStart = _pos;
                while (_pos < _src.Length && char.IsLetter(_src[_pos])) _pos++;
                ReadOnlySpan<char> ident = _src[idStart.._pos];
                if (ident.Equals("pi", StringComparison.OrdinalIgnoreCase))
                {
                    value = Math.PI;
                    return true;
                }

                if (ident.Equals("e", StringComparison.OrdinalIgnoreCase))
                {
                    value = Math.E;
                    return true;
                }
            }

            return false;
        }

        private void SkipWhitespace()
        {
            while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos])) _pos++;
        }
    }
}
