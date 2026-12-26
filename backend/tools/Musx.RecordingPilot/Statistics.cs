namespace Musx.RecordingPilot;

internal sealed record Statistics(int Pairs, int UnlabeledPairs, int Eligible, int Found, int Correct, int Errors,
    int UnverifiedProposals,
    int NotSelected, int MissedInSelection, int SelectedWithoutCopy)
{
    public double? Precision => Correct + Errors == 0 ? null : (double)Correct / (Correct + Errors);
    public double? Recall => Eligible == 0 ? null : (double)Found / Eligible;

    public static Statistics Count(Result[] rows, Func<Result, bool> selected, Func<Result, bool> proposed)
    {
        var guesses = rows.Where(proposed).ToArray();
        var skipped = rows.Where(r => !selected(r)).ToArray();

        return new Statistics(rows.Length, rows.Count(r => r.Pair.Expected == Answer.Unknown),
            rows.Count(r => r.Pair.Eligible),
            guesses.Count(r => r.Pair.Eligible), guesses.Count(r => r.Pair.Expected == Answer.Copy),
            guesses.Count(r => r.Pair.Expected is not (Answer.Copy or Answer.Unknown)),
            guesses.Count(r => r.Pair.Expected == Answer.Unknown), skipped.Length,
            skipped.Count(r => r.Pair.Eligible), rows.Length - skipped.Length - guesses.Length);
    }
}
