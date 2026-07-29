using System.Globalization;

namespace LlmDwg.Core.Script
{
    /// <summary>A 2D point in script coordinates. Unitless; drawings are normally millimetres.</summary>
    public readonly struct Point
    {
        public Point(double x, double y)
        {
            X = x;
            Y = y;
        }

        public double X { get; }
        public double Y { get; }

        public override string ToString() =>
            "Point(" + X.ToString("R", CultureInfo.InvariantCulture) + ", " +
                       Y.ToString("R", CultureInfo.InvariantCulture) + ")";
    }

    /// <summary>
    /// The result of evaluating an expression: either a number or a <see cref="Point"/>.
    /// </summary>
    /// <remarks>
    /// JavaScript let expression.js hold both in one dynamically typed slot. This
    /// struct is the static equivalent — a tagged union rather than <c>object</c>,
    /// so a number/point mix-up is a compile error here and a
    /// <see cref="ScriptError"/> with the original wording at runtime.
    /// </remarks>
    public readonly struct Value
    {
        private readonly double _number;
        private readonly Point _point;

        private Value(double number, Point point, bool isPoint)
        {
            _number = number;
            _point = point;
            IsPoint = isPoint;
        }

        public static Value FromNumber(double n) => new Value(n, default, false);

        public static Value FromPoint(Point p) => new Value(0d, p, true);

        public static Value FromPoint(double x, double y) => FromPoint(new Point(x, y));

        public bool IsPoint { get; }

        public bool IsNumber => !IsPoint;

        /// <summary>
        /// Coerce to a number, refusing points and non-finite results.
        /// Port of <c>num()</c> in expression.js — messages are unchanged.
        /// </summary>
        public double AsNumber()
        {
            if (IsPoint)
            {
                throw new ScriptError("A point is not a number — use .x or .y");
            }

            if (double.IsNaN(_number) || double.IsInfinity(_number))
            {
                throw new ScriptError("Result is not a finite number");
            }

            return _number;
        }

        /// <summary>
        /// The raw number without the finiteness check, for callers that only
        /// need to inspect the payload (diagnostics, equality in tests).
        /// </summary>
        public double RawNumber => _number;

        public Point AsPoint()
        {
            if (!IsPoint)
            {
                throw new ScriptError(
                    "Not a point: " + _number.ToString("R", CultureInfo.InvariantCulture));
            }

            return _point;
        }

        public override string ToString() =>
            IsPoint ? _point.ToString() : _number.ToString("R", CultureInfo.InvariantCulture);
    }
}
