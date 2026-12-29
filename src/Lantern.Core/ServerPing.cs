using System.Diagnostics;

namespace Lantern.Core;

/// <summary>
/// How far away a region is. The game's own servers cannot be asked while they are blocked, so another public address of
/// Amazon in the same place is: it answers a web request that holds nothing.
/// </summary>
public static class ServerPing
{
    public const string RangesHost = "ip-ranges.amazonaws.com";
    public static string Host(string code) => $"dynamodb.{code}.amazonaws.com";

    /// <returns>Milliseconds there and back, or null without an answer.</returns>
    public static async Task<int?> Measure(HttpClient http, string code, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            await Ask();                                        // opens the connection, which takes several trips
            return (int)Math.Max(1, Math.Min(await Ask(), await Ask()));

            async Task<double> Ask()
            {
                var clock = Stopwatch.StartNew();
                using var answer = await http.GetAsync($"https://{Host(code)}/ping", limit.Token).ConfigureAwait(false);
                answer.EnsureSuccessStatusCode();
                return clock.Elapsed.TotalMilliseconds;
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Amazon's public list of its addresses, about 3 MB.</summary>
    public static async Task<string> Addresses(HttpClient http, CancellationToken ct)
    {
        using var answer = await http.GetAsync($"https://{RangesHost}/ip-ranges.json", ct).ConfigureAwait(false);
        answer.EnsureSuccessStatusCode();
        return await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }
}
