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

        public async Task Ready()
        {
            await Clients.Caller.SendAsync("LayoutChanged", Context.ConnectionAborted);

            await Clients.Caller.SendAsync("OrdersChanged",
                new MobileUpdatesService.OrderChanges(true, []), Context.ConnectionAborted);

            await _updates.SendInitialTurnoverAsync(Context.ConnectionId, Context.ConnectionAborted);
        }

        public Task<MobileUpdatesService.OrderApprovalReply> RequestOrderMerge(string sourceSala, int sourceIdStola,
            string targetSala, int targetIdStola, int targetWaiterId) =>
            _updates.RequestOrderMergeAsync(Context.ConnectionId, sourceSala, sourceIdStola,
                targetSala, targetIdStola, targetWaiterId, Context.ConnectionAborted);

        public Task<MobileUpdatesService.OrderApprovalResult> DecideOrderMerge(Guid requestId, bool accept) =>
            _updates.DecideOrderApprovalAsync(Context.ConnectionId, requestId, accept, false);

        public Task<MobileUpdatesService.OrderApprovalReply> RequestWaiterTransfer(string sala, int idStola, int targetWaiterId) =>
            _updates.RequestWaiterTransferAsync(Context.ConnectionId, sala, idStola, targetWaiterId, Context.ConnectionAborted);

        public Task<MobileUpdatesService.OrderApprovalResult> DecideWaiterTransfer(Guid requestId, bool accept) =>
            _updates.DecideOrderApprovalAsync(Context.ConnectionId, requestId, accept, true);

        public Task<bool> AcknowledgeKitchenNotification(Guid notificationId) =>
            _updates.AcknowledgeKitchenNotificationAsync(Context.ConnectionId, notificationId, Context.ConnectionAborted);

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            _updates.RemoveConnection(Context.ConnectionId);

            await base.OnDisconnectedAsync(exception);
        }
    }
}