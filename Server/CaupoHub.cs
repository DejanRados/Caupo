using Microsoft.AspNetCore.SignalR;

namespace Caupo.Server
{
    public sealed class CaupoHub : Hub
    {
        private readonly MobileUpdatesService _updates;

        public CaupoHub(MobileUpdatesService updates)
        {
            _updates = updates;
        }

        public override async Task OnConnectedAsync()
        {
            var context = Context.GetHttpContext();

            if (context == null)
            {
                Context.Abort();
                return;
            }

            string? token = LoginHandler.GetToken(context);

            if (string.IsNullOrWhiteSpace(token))
                token = context.Request.Query["access_token"].ToString();

            if (!_updates.RegisterConnection(Context.ConnectionId, token))
            {
                Context.Abort();
                return;
            }

            await base.OnConnectedAsync();
        }

        public Task Ready() => Task.CompletedTask;

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            _updates.RemoveConnection(Context.ConnectionId);

            await base.OnDisconnectedAsync(exception);
        }
    }
}