using Microsoft.AspNetCore.SignalR;

namespace IridiumFrontier.Web.Hubs;

/// <summary>Sends change notices only. Clients fetch their own authorised view afterwards.</summary>
public sealed class GameHub : Hub
{
    public Task Watch(string gameId) =>
        gameId is { Length: 32 } ? Groups.AddToGroupAsync(Context.ConnectionId, gameId) : Task.CompletedTask;
}
