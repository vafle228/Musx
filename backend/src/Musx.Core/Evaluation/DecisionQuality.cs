namespace Musx.Core.Evaluation;

public sealed record DecisionQuality(string Kind, int Checked, int Errors, int Unknown, int Minimum, double? Lower,
    bool Eligible)
{
    public static DecisionQuality Evaluate(string kind, int planned, int count, int errors, int unknown, bool finished)
    {
        var minimum = kind == "same" ? 598 : 299;
        var target = kind == "same" ? 0.995 : 0.99;
        var bound = count == 0 ? (double?)null : LowerBound(count, errors);
        // Неподтверждённая пара не может помочь пройти порог. Контроль закрывается в назначенный срок.
        var eligible = finished && planned >= minimum && count + unknown == planned &&
            LowerBound(planned, errors + unknown) >= target;

        return new DecisionQuality(kind, count, errors, unknown, minimum, bound, eligible);
    }

    // Односторонняя точная граница Клоппера — Пирсона. Ищем p, для которого P(ошибок <= k) = 0,05.
    public static double LowerBound(int count, int errors)
    {
        if (count < 1 || errors < 0 || errors > count)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (errors == 0)
            return Math.Pow(0.05, 1d / count);
        if (errors == count)
            return 0;

        var low = 0d;
        var high = 1d;
        for (var step = 0; step < 54; step++)
        {
            var p = (low + high) / 2;
            var term = count * Math.Log(p);
            var logRatio = Math.Log((1 - p) / p);
            var cumulative = Math.Exp(term);
            for (var i = 1; i <= errors && cumulative < 0.05; i++)
            {
                term += Math.Log((double)(count - i + 1) / i) + logRatio;
                cumulative += Math.Exp(term);
            }

            if (cumulative >= 0.05)
                high = p;
            else
                low = p;
        }

        return low;
    }
}
