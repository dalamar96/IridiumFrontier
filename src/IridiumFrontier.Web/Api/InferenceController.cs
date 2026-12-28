using IridiumFrontier.AI;
using Microsoft.AspNetCore.Mvc;

namespace IridiumFrontier.Web.Api;

/// <summary>Connectivity diagnostics for the configured endpoint. The address cannot be chosen by the caller.</summary>
[ApiController]
[Route("api/inference")]
public sealed class InferenceController(LmStudioClient client) : ControllerBase
{
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        var options = client.Options;
        if (!options.Enabled)
        {
            return Ok(new { ok = false, message = "Local inference is disabled." });
        }

        try
        {
            var models = await client.ModelsAsync(cancellationToken);
            var found = models.Contains(options.Model, StringComparer.Ordinal);
            var message = string.IsNullOrWhiteSpace(options.Model)
                ? "Connected, but LocalInference:Model is not set."
                : found
                    ? $"Connected. Model '{options.Model}' is listed."
                    : $"Connected, but model '{options.Model}' is not listed by the server.";
            return Ok(new { ok = found, message });
        }
        catch (Exception ex) when (ex is InferenceException or InvalidOperationException)
        {
            return Ok(new { ok = false, message = $"Not reachable: {ex.Message}" });
        }
    }
}
