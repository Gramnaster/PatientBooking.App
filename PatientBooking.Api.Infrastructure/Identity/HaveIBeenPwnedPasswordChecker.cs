using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using PatientBooking.Api.Application.Abstractions.Identity;
using Polly;

namespace PatientBooking.Api.Infrastructure.Identity;

public sealed class HaveIBeenPwnedPasswordChecker(
    HttpClient httpClient,
    ILogger<HaveIBeenPwnedPasswordChecker> logger
) : IBreachedPasswordChecker
{
    // Covers the buffered body too, which the 3 s pipeline total does not.
    private static readonly TimeSpan OverallTimeout = TimeSpan.FromSeconds(4);

    public async Task<bool> IsBreachedAsync(string password, CancellationToken ct)
    {
#pragma warning disable CA5350, S4790
        var sha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350, S4790
        var prefix = sha1[..5];
        var suffix = sha1[5..];

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"range/{prefix}");
            // Pads response with decoy entries so a network observer can't infer which password was checked
            // from the response alone - HIBP's own recommendation
            request.Headers.Add("Add-Padding", "true");

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(OverallTimeout);

            using var response = await httpClient.SendAsync(request, deadline.Token);
            response.EnsureSuccessStatusCode();

            // Decoding the bytes ignores the declared charset, so an unknown one cannot throw.
            var body = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(deadline.Token));

            return body
                .TrimStart('\uFEFF')
                .Split('\n')
                .Select(line => line.Split(':')[0].Trim())
                .Any(candidateSuffix => candidateSuffix.Equals(suffix, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is HttpRequestException or ExecutionRejectedException ||
            (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // Fail open: HIBP outage shouldn't block every registration/reset in the app
            logger.BreachCheckFailed(ex);
            return false;
        }
    }
}
