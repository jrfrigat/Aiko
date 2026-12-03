using System.Net;
using Aiko.Pwa.Contracts;
using Aiko.Pwa.Resources;

namespace Aiko.Pwa.Services;

/// <summary>
/// Reads the daemon's reason out of a refused response.
/// </summary>
/// <remarks>
/// A refusal carries an <see cref="ErrorResponse"/> with the daemon's own words - which rule refused the move,
/// which stage is unfinished, which revision the card is actually on. Reading it is the difference between the
/// person seeing that reason and seeing the runtime's "net_http_message_not_success_statuscode_reason, 409".
/// When the body is not that shape, the status code still says what happened, so the answer is localised here
/// rather than left to the runtime.
/// </remarks>
internal static class ApiFailure
{
    /// <summary>The message to show for a response that was not a success.</summary>
    /// <param name="response">The refused response.</param>
    public static async Task<string> ReadAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        try
        {
            var refusal = await response.Content.ReadFromJsonAsync<ErrorResponse>(PwaJson.Options);
            if (!string.IsNullOrWhiteSpace(refusal?.Message))
            {
                return refusal.Message;
            }
        }
        catch (Exception)
        {
            // The refusal did not carry the daemon's JSON shape; the code below is still true.
        }

        return response.StatusCode switch
        {
            HttpStatusCode.NotFound => Loc.Get("DaemonNotFound"),
            HttpStatusCode.Conflict => Loc.Get("DaemonConflict"),
            HttpStatusCode.Unauthorized => Loc.Get("NotPairedHint"),
            HttpStatusCode.Forbidden => Loc.Get("DaemonForbidden"),
            >= HttpStatusCode.InternalServerError => Loc.Get("DaemonUnavailable"),
            _ => Loc.Format("ServerRejectedChanges", (int)response.StatusCode)
        };
    }
}
