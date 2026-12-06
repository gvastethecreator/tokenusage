using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace TokenUsage.App.Controls;

internal static partial class DataReveal
{
    [GeneratedRegex(@"\d(?:[\d.,'  ]*\d)?")]
    private static partial Regex NumberPattern();

    /// <summary>
    /// One number counting up inside its text. The text keeps its prefix, unit and separators,
    /// and shows the same number of decimals at every frame, so "$12.34" passes through "$6.17"
    /// and "1.2M" through "0.6M". A binding that writes a new text mid-count wins.
    /// </summary>
    private sealed class CountUp
    {
        private readonly string _final;
        private readonly string _prefix = string.Empty;
        private readonly string _suffix = string.Empty;
        private readonly double _value;
        private readonly int _decimals;
        private readonly char? _group;
        private readonly char _decimal = '.';
        private readonly long _start;
        private readonly TimeSpan _delay;
        private string? _written;

        public CountUp(DependencyObject target, XamlRoot? root, TimeSpan delay, long start)
        {
            Target = target;
            Root = root;
            _delay = delay;
            _start = start;
            _final = Read() ?? string.Empty;
            Match match = NumberPattern().Match(_final);
            if (!match.Success)
            {
                return;
            }

            string token = match.Value;
            char[] separators = token.Where(character => !char.IsDigit(character)).Distinct().ToArray();
            char? decimalSeparator = null;
            if (separators.Length >= 2)
            {
                decimalSeparator = token[token.LastIndexOfAny(['.', ','])];
                _group = separators.First(separator => separator != decimalSeparator);
            }
            else if (separators.Length == 1)
            {
                char separator = separators[0];
                int occurrences = token.Count(character => character == separator);
                int after = token.Length - token.LastIndexOf(separator) - 1;
                bool isDecimal = separator is '.' or ','
                    && occurrences == 1
                    && (after != 3 || CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == separator.ToString());
                if (isDecimal) decimalSeparator = separator;
                else _group = separator;
            }

            if (decimalSeparator is { } point)
            {
                _decimal = point;
                _decimals = token.Length - token.LastIndexOf(point) - 1;
            }

            string digits = new(token.Where(character => char.IsDigit(character) || character == decimalSeparator).ToArray());
            if (decimalSeparator is { } separatorToReplace)
            {
                digits = digits.Replace(separatorToReplace, '.');
            }

            if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out _value) || _value <= 0)
            {
                return;
            }

            _prefix = _final[..match.Index];
            _suffix = _final[(match.Index + match.Length)..];
            IsCountable = true;
        }

        public DependencyObject Target { get; }

        public XamlRoot? Root { get; }

        public bool IsCountable { get; }

        /// <summary>Moves to this frame's value; true once the count has landed or lost its text.</summary>
        public bool Advance(long now)
        {
            if (Read() != _written)
            {
                // A binding wrote a newer text; it stays.
                return true;
            }

            double elapsed = (System.Diagnostics.Stopwatch.GetElapsedTime(_start, now) - _delay).TotalMilliseconds;
            double progress = Math.Clamp(elapsed / MotionSettings.CountUpDuration.TotalMilliseconds, 0, 1);
            if (progress >= 1)
            {
                Finish();
                return true;
            }

            // Fluent decelerate: most of the climb early, a long soft landing on the value.
            double eased = 1 - Math.Pow(1 - progress, 4);
            Write(_value * eased);
            return false;
        }

        public void Write(double value)
        {
            _written = _prefix + Format(value) + _suffix;
            Set(_written);
        }

        public void Finish()
        {
            if (Read() == _written)
            {
                Set(_final);
            }

            _written = _final;
        }

        private string Format(double value)
        {
            double rounded = Math.Round(value, _decimals, MidpointRounding.AwayFromZero);
            string fixedText = rounded.ToString("F" + _decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            string whole = fixedText;
            string fraction = string.Empty;
            int point = fixedText.IndexOf('.');
            if (point >= 0)
            {
                whole = fixedText[..point];
                fraction = fixedText[(point + 1)..];
            }

            var builder = new StringBuilder();
            for (int index = 0; index < whole.Length; index++)
            {
                if (_group is { } group && index > 0 && (whole.Length - index) % 3 == 0)
                {
                    builder.Append(group);
                }

                builder.Append(whole[index]);
            }

            if (_decimals > 0)
            {
                builder.Append(_decimal).Append(fraction);
            }

            return builder.ToString();
        }

        private string? Read() => Target switch
        {
            TextBlock text => text.Text,
            Run run => run.Text,
            _ => null,
        };

        private void Set(string value)
        {
            switch (Target)
            {
                case TextBlock text:
                    text.Text = value;
                    break;
                case Run run:
                    run.Text = value;
                    break;
            }
        }
    }
}
