using IridiumFrontier.AI;
using IridiumFrontier.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IridiumFrontier.Application;

/// <summary>Adds model-backed seats to the deterministic controllers when inference is enabled.</summary>
public sealed class ModelControllerFactory(LmStudioClient client) : IControllerFactory
{
    private readonly DeterministicControllerFactory basic = new();

    public string? Unsupported(PlayerSetup setup)
    {
        if (setup.Kind is not (ControllerKind.Llm or ControllerKind.Hybrid))
        {
            return basic.Unsupported(setup);
        }

        if (!client.Options.Enabled)
        {
            return $"{setup.Kind} players are not available: local inference is disabled.";
        }

        if (string.IsNullOrWhiteSpace(setup.Model ?? client.Options.Model))
        {
            return $"{setup.Kind} players need LocalInference:Model to be set.";
        }

        try
        {
            client.Options.Endpoint();
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    public IPlayerController Create(PlayerSetup setup, SeatBriefing? briefing = null)
    {
        if (setup.Kind is not (ControllerKind.Llm or ControllerKind.Hybrid))
        {
            return basic.Create(setup);
        }

        if (Unsupported(setup) is { } problem)
        {
            throw new GameRuleException(problem);
        }

        var model = string.IsNullOrWhiteSpace(setup.Model) ? client.Options.Model : setup.Model;
        return setup.Kind == ControllerKind.Llm
            ? new LlmController(client, model, briefing)
            : new HybridController(client, model, briefing);
    }

    /// <summary>Records which model and settings a game was created with. No secrets.</summary>
    public GameConfiguration Annotate(GameConfiguration configuration)
    {
        var options = client.Options;
        if (!configuration.Players.Any(p => p.Kind is ControllerKind.Llm or ControllerKind.Hybrid))
        {
            return configuration;
        }

        return configuration with
        {
            Players = [.. configuration.Players.Select(p => p.Kind is ControllerKind.Llm or ControllerKind.Hybrid
                ? p with { Model = string.IsNullOrWhiteSpace(p.Model) ? options.Model : p.Model }
                : p)],
            ModelSettings = new ModelSettings(
                options.Endpoint().GetLeftPart(UriPartial.Path), Prompts.Version,
                options.Temperature.ToString(System.Globalization.CultureInfo.InvariantCulture),
                options.MaxTokens, options.TimeoutSeconds),
        };
    }
}

public static class ControllerRegistration
{
    /// <summary>Registers controllers and the optional local inference client. Nothing connects until used.</summary>
    public static IServiceCollection AddFrontierControllers(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(LocalInferenceOptions.Section).Get<LocalInferenceOptions>()
            ?? new LocalInferenceOptions();
        services.AddSingleton(options);
        services.AddHttpClient(LmStudioClient.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
        services.AddSingleton<LmStudioClient>();
        services.AddSingleton<ILessonWriter, LessonWriter>();
        services.AddSingleton<IControllerFactory, ModelControllerFactory>();
        return services;
    }
}
