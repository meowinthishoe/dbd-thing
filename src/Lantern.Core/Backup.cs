namespace Lantern.Core;

/// <summary>
/// Asks a second model when the first one is busy. Every message starts with the first model again. When the second one
/// cannot help either, the first one's problem is the one that counts: that is the model to wait for.
/// </summary>
public sealed class BackupModel(RequestBudget budget)
{
    // The service does not say whether its limit per minute or per day is reached, and asking in vain costs a request
    private static readonly TimeSpan AfterLimit = TimeSpan.FromMinutes(10), AfterUnknown = TimeSpan.FromHours(12);

    private DateTime _rest = DateTime.MinValue;
    private string _why = "";

    /// <summary>Another key or service: what the last one said does not count any more.</summary>
    public void Reset() => (_rest, _why) = (DateTime.MinValue, "");

    public Task<(IReadOnlyList<ChatMessage> Seen, bool ByBackup)> ReadAsync(
        IChatTranslator first, IChatTranslator? backup, byte[] png, string language, Func<bool> wanted, Func<DateTime> now, CancellationToken ct) =>
        AskAsync(first, backup, t => t.ReadAsync(png, language, ct), wanted, now);

    /// <param name="backup">null when there is none, or none that may be used unasked.</param>
    /// <param name="wanted">Looked at right before it goes out a second time.</param>
    /// <returns>The answer, and whether it is the backup's.</returns>
    public async Task<(T Answer, bool ByBackup)> AskAsync<T>(IChatTranslator first, IChatTranslator? backup, Func<IChatTranslator, Task<T>> ask, Func<bool> wanted, Func<DateTime> now)
    {
        try { return (await ask(first), false); }
        catch (TranslateException busy) when (busy.Problem == TranslateProblem.Busy && backup is not null && wanted() && !budget.DayIsUsedUp(now()))
        {
            if (now() < _rest) throw With(busy, _why);
            budget.Sent(now());
            try { return (await ask(backup), true); }
            catch (TranslateException e)
            {
                (var why, TimeSpan rest) = e.Problem switch
                {
                    TranslateProblem.Limit => ("The backup model's limit is reached.", e.RetryAfter > AfterLimit ? e.RetryAfter.Value : AfterLimit),
                    TranslateProblem.BadModel => ("The backup model is not available.", AfterUnknown),
                    TranslateProblem.Busy => ("The backup model is busy, too.", TimeSpan.Zero),
                    _ => ("The backup model gave no answer.", TimeSpan.Zero),
                };
                if (rest > TimeSpan.Zero) (_rest, _why) = (now() + rest, why);
                throw With(busy, why);
            }
        }
    }

    private static TranslateException With(TranslateException busy, string why) => new(busy.Problem, $"{busy.Message} {why}", busy.RetryAfter);
}
