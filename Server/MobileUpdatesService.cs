using Caupo.Data;
using Caupo.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Caupo.Server
{
    public sealed class MobileUpdatesService : BackgroundService
    {
        private sealed record MobileConnection(string Token, int WorkerId);

        public sealed record OrderApprovalReply(bool Success, string Message, Guid? RequestId = null);
        public sealed record OrderApprovalResult(Guid RequestId, string Status, string Message, bool IsWaiterTransfer);
        public sealed record OrderApprovalNotice(Guid RequestId, string SourceWaiter, string SourceSala, string SourceTable,
            string TargetSala, string TargetTable, decimal Amount, int TimeoutSeconds, bool IsWaiterTransfer);

        public sealed record OrderTableKey(string Sala, int IdStola);
        public sealed record OrderChanges(bool All, OrderTableKey[] Tables);

        private sealed record PendingApproval(Guid Id, MobileConnection Source, int TargetWaiterId, string TargetWaiterName,
            string SourceSala, int SourceIdStola, string TargetSala, int TargetIdStola,
            string SourceSnapshot, string? TargetSnapshot, bool IsWaiterTransfer, DateTimeOffset ExpiresAt);

        private const int ApprovalTimeoutSeconds = 60;
        private readonly object _approvalGate = new();
        private readonly Dictionary<Guid, PendingApproval> _pendingApprovals = new();

        private static string ExpiredMessage(bool isWaiterTransfer) => isWaiterTransfer
            ? "Nema odgovora na zahtjev za preuzimanje narudžbe. Vrijeme za potvrdu je isteklo."
            : "Nema odgovora na zahtjev za spajanje narudžbi. Vrijeme za potvrdu je isteklo.";

        private static MobileUpdatesService? _current;

        private readonly LoginHandler _loginHandler;
        private readonly IHubContext<CaupoHub> _hub;
        private readonly ConcurrentDictionary<string, MobileConnection> _connections = new();
        private readonly SemaphoreSlim _articlesNotificationGate = new(1, 1);
        private readonly SemaphoreSlim _kitchenNotificationGate = new(1, 1);

        public MobileUpdatesService(LoginHandler loginHandler, IHubContext<CaupoHub> hub)
        {
            _loginHandler = loginHandler;
            _hub = hub;
        }

        // =====================================================
        // SIGNALR KONEKCIJE
        // =====================================================

        internal bool RegisterConnection(string connectionId, string? token)
        {
            if (!_loginHandler.TryGetWorkerId(token, out int workerId))
                return false;

            _connections[connectionId] = new MobileConnection(token!, workerId);

            Debug.WriteLine($"[SIGNALR] Konobar {workerId} povezan.");

            return true;
        }

        internal void RemoveConnection(string connectionId)
        {
            if (_connections.TryRemove(connectionId, out var connection))
                Debug.WriteLine($"[SIGNALR] Konobar {connection.WorkerId} odjavljen.");
        }

        private List<string> GetActiveConnections(int? workerId = null)
        {
            var result = new List<string>();

            foreach (var entry in _connections)
            {
                var connection = entry.Value;

                if (!_loginHandler.TryGetWorkerId(connection.Token, out int currentWorkerId) ||
                    currentWorkerId != connection.WorkerId)
                {
                    _connections.TryRemove(entry.Key, out _);
                    continue;
                }

                if (!workerId.HasValue || connection.WorkerId == workerId.Value)
                    result.Add(entry.Key);
            }

            return result;
        }

        // =====================================================
        // POTVRDA SPAJANJA I PROMJENE KONOBARA
        // =====================================================

        private bool TryGetConnection(string connectionId, out MobileConnection connection)
        {
            if (_connections.TryGetValue(connectionId, out var current) &&
                _loginHandler.TryGetWorkerId(current.Token, out int workerId) && workerId == current.WorkerId)
            {
                connection = current;
                return true;
            }

            connection = null!;
            return false;
        }

        internal Task<OrderApprovalReply> RequestOrderMergeAsync(string connectionId,
            string sourceSala, int sourceIdStola, string targetSala, int targetIdStola,
            int targetWaiterId, CancellationToken cancellationToken) =>
            RequestOrderApprovalAsync(connectionId, sourceSala, sourceIdStola, targetSala, targetIdStola,
                targetWaiterId, false, cancellationToken);

        internal Task<OrderApprovalReply> RequestWaiterTransferAsync(string connectionId, string sala, int idStola,
            int targetWaiterId, CancellationToken cancellationToken) =>
            RequestOrderApprovalAsync(connectionId, sala, idStola, sala, idStola, targetWaiterId, true, cancellationToken);

        private async Task<OrderApprovalReply> RequestOrderApprovalAsync(string connectionId,
            string sourceSala, int sourceIdStola, string targetSala, int targetIdStola,
            int targetWaiterId, bool isWaiterTransfer, CancellationToken cancellationToken)
        {
            if (!TryGetConnection(connectionId, out var source))
                return new(false, "Sesija više nije važeća.");

            if (targetWaiterId <= 0 || targetWaiterId == source.WorkerId ||
                (!isWaiterTransfer && sourceSala == targetSala && sourceIdStola == targetIdStola))
                return new(false, isWaiterTransfer ? "Odaberite drugog konobara." : "Odaberite drugi sto drugog konobara.");

            try
            {
                var layout = OrdersService.LoadLayout();
                var sourceRoom = layout?.FirstOrDefault(x => x.Name == sourceSala);
                var targetRoom = layout?.FirstOrDefault(x => x.Name == targetSala);
                var sourceTable = sourceRoom?.Buttons.FirstOrDefault(x => x.ID == sourceIdStola);
                var targetTable = targetRoom?.Buttons.FirstOrDefault(x => x.ID == targetIdStola);

                if (sourceTable == null || targetTable == null)
                    return new(false, "Odabrani sto ne postoji.");

                var sourceLines = await OrdersService.LoadOrderAsync(sourceSala, sourceIdStola, cancellationToken);
                var targetLines = isWaiterTransfer ? null : await OrdersService.LoadOrderAsync(targetSala, targetIdStola, cancellationToken);

                if (sourceLines.Count == 0 || targetLines is { Count: 0 })
                    return new(false, isWaiterTransfer ? "Narudžba više ne postoji." : "Jedan od stolova više nema otvorenu narudžbu.");

                if (sourceLines.Any(x => x.Konobar != source.WorkerId.ToString()))
                    return new(false, "Narudžba ne pripada Vama.");

                if (targetLines != null && targetLines.Any(x => x.Konobar != targetWaiterId.ToString()))
                    return new(false, "Konobar ciljnog stola je u međuvremenu promijenjen.");

                await using var db = new AppDbContext();

                var waiterNames = await db.Radnici.AsNoTracking()
                    .Where(x => x.IdRadnika == source.WorkerId || x.IdRadnika == targetWaiterId)
                    .Select(x => new { x.IdRadnika, x.Radnik }).ToListAsync(cancellationToken);

                var sourceName = waiterNames.FirstOrDefault(x => x.IdRadnika == source.WorkerId)?.Radnik;
                var targetName = waiterNames.FirstOrDefault(x => x.IdRadnika == targetWaiterId)?.Radnik;

                if (string.IsNullOrWhiteSpace(sourceName))
                    return new(false, "Konobar više nije dostupan.");

                if (string.IsNullOrWhiteSpace(targetName))
                    return new(false, isWaiterTransfer ? "Odabrani konobar više nije dostupan." : "Konobar ciljnog stola više nije dostupan.");

                var connections = GetActiveConnections(targetWaiterId);

                if (connections.Count == 0)
                    return new(false, isWaiterTransfer ? $"{targetName} trenutno nema aktivnu vezu sa glavnom kasom." : "Konobar ciljnog stola nije povezan.");

                if (!TryGetConnection(connectionId, out _))
                    return new(false, "Sesija više nije važeća.");

                cancellationToken.ThrowIfCancellationRequested();

                var pending = new PendingApproval(Guid.NewGuid(), source, targetWaiterId, targetName, sourceSala, sourceIdStola,
                    targetSala, targetIdStola, OrdersService.OrderSnapshot(sourceLines),
                    targetLines == null ? null : OrdersService.OrderSnapshot(targetLines), isWaiterTransfer,
                    DateTimeOffset.UtcNow.AddSeconds(ApprovalTimeoutSeconds));

                lock (_approvalGate)
                {
                    if (_pendingApprovals.Values.Any(x => x.Source.WorkerId == source.WorkerId || x.TargetWaiterId == source.WorkerId ||
                        x.Source.WorkerId == targetWaiterId || x.TargetWaiterId == targetWaiterId))
                        return new(false, "Jedan od konobara već ima zahtjev koji čeka potvrdu.");

                    _pendingApprovals.Add(pending.Id, pending);
                }

                var notice = new OrderApprovalNotice(pending.Id, sourceName,
                    string.IsNullOrWhiteSpace(sourceRoom!.TabHeader) ? sourceSala : sourceRoom.TabHeader,
                    string.IsNullOrWhiteSpace(sourceTable.Text) ? sourceIdStola.ToString() : sourceTable.Text,
                    string.IsNullOrWhiteSpace(targetRoom!.TabHeader) ? targetSala : targetRoom.TabHeader,
                    string.IsNullOrWhiteSpace(targetTable.Text) ? targetIdStola.ToString() : targetTable.Text,
                    sourceLines.Sum(x => (x.UnitPrice ?? 0m) * (x.Quantity ?? 0m)), ApprovalTimeoutSeconds, isWaiterTransfer);

                try
                {
                    await _hub.Clients.Clients(connections).SendAsync(
                        isWaiterTransfer ? "OrderTransferRequested" : "OrderMergeRequested", notice);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[SIGNALR ORDER APPROVAL] Slanje zahtjeva: " + ex.Message);

                    bool removed;

                    lock (_approvalGate)
                        removed = _pendingApprovals.Remove(pending.Id);

                    if (removed)
                    {
                        await SendApprovalResultAsync(pending, new(pending.Id, "Failed", "Zahtjev nije dostavljen.", isWaiterTransfer));
                        return new(false, "Zahtjev nije dostavljen.");
                    }
                }

                return new(true, "Zahtjev je poslan.", pending.Id);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SIGNALR ORDER APPROVAL] Zahtjev: " + ex);
                return new(false, isWaiterTransfer ? "Nije moguće poslati zahtjev za preuzimanje narudžbe." : "Nije moguće poslati zahtjev za spajanje.");
            }
        }

        internal async Task<OrderApprovalResult> DecideOrderApprovalAsync(string connectionId, Guid requestId,
            bool accept, bool isWaiterTransfer)
        {
            if (!TryGetConnection(connectionId, out var receiver))
                return new(requestId, "Failed", "Sesija više nije važeća.", isWaiterTransfer);

            PendingApproval pending;

            lock (_approvalGate)
            {
                if (!_pendingApprovals.TryGetValue(requestId, out var current) ||
                    current.TargetWaiterId != receiver.WorkerId || current.IsWaiterTransfer != isWaiterTransfer)
                    return new(requestId, "Failed", "Zahtjev više nije dostupan.", isWaiterTransfer);

                pending = current;
                _pendingApprovals.Remove(requestId);
            }

            OrderApprovalResult result;

            if (pending.ExpiresAt <= DateTimeOffset.UtcNow)
                result = new(requestId, "Expired", ExpiredMessage(isWaiterTransfer), isWaiterTransfer);
            else if (!accept)
                result = new(requestId, "Rejected", isWaiterTransfer
                    ? $"{pending.TargetWaiterName} ne prihvata zahtjev za preuzimanje narudžbe."
                    : $"{pending.TargetWaiterName} ne prihvata zahtjev za spajanje narudžbi.", isWaiterTransfer);
            else if (!_loginHandler.TryGetWorkerId(pending.Source.Token, out int sourceWorkerId) ||
                sourceWorkerId != pending.Source.WorkerId)
                result = new(requestId, "Failed", "Sesija konobara koji je poslao zahtjev više nije važeća.", isWaiterTransfer);
            else
            {
                try
                {
                    var changed = isWaiterTransfer
                        ? await OrdersService.ChangeWaiterApprovedAsync(pending.SourceSala, pending.SourceIdStola,
                            pending.Source.WorkerId, receiver.WorkerId, pending.SourceSnapshot)
                        : await OrdersService.MergeApprovedAsync(pending.SourceSala, pending.SourceIdStola,
                            pending.TargetSala, pending.TargetIdStola, pending.Source.WorkerId, receiver.WorkerId,
                            pending.SourceSnapshot, pending.TargetSnapshot!);

                    result = new(requestId, changed.Success ? "Accepted" : "Failed",
                        changed.Success && !isWaiterTransfer ? "Narudžbe su uspješno spojene." : changed.Message, isWaiterTransfer);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[SIGNALR ORDER APPROVAL] Potvrda: " + ex);

                    result = new(requestId, "Failed", isWaiterTransfer
                        ? "Promjena konobara nije potvrđena. Provjerite stanje stolova."
                        : "Spajanje nije potvrđeno. Provjerite stanje stolova.", isWaiterTransfer);
                }
            }

            await SendApprovalResultAsync(pending, result);

            return result;
        }

        private async Task ExpireApprovalRequestsAsync(CancellationToken cancellationToken)
        {
            List<PendingApproval> expired;

            lock (_approvalGate)
            {
                var now = DateTimeOffset.UtcNow;
                expired = _pendingApprovals.Values.Where(x => x.ExpiresAt <= now).ToList();

                foreach (var item in expired)
                    _pendingApprovals.Remove(item.Id);
            }

            foreach (var item in expired)
            {
                cancellationToken.ThrowIfCancellationRequested();

                await SendApprovalResultAsync(item, new(item.Id, "Expired",
                    ExpiredMessage(item.IsWaiterTransfer), item.IsWaiterTransfer));
            }
        }

        private async Task SendApprovalResultAsync(PendingApproval request, OrderApprovalResult result)
        {
            try
            {
                var connections = GetActiveConnections(request.Source.WorkerId)
                    .Concat(GetActiveConnections(request.TargetWaiterId)).Distinct().ToList();

                if (connections.Count > 0)
                    await _hub.Clients.Clients(connections).SendAsync(
                        request.IsWaiterTransfer ? "OrderTransferResolved" : "OrderMergeResolved", result);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SIGNALR ORDER APPROVAL] Slanje rezultata: " + ex.Message);
            }
        }

        // =====================================================
        // PRAĆENJE PROMJENA NARUDŽBI I RASPOREDA
        // =====================================================

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            Volatile.Write(ref _current, this);

            Dictionary<OrderTableKey, string>? previousOrders = null;
            string? previousLayout = null;

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    await ExpireApprovalRequestsAsync(stoppingToken);

                    var connections = GetActiveConnections();

                    if (connections.Count == 0)
                    {
                        previousOrders = null;
                        previousLayout = null;
                        continue;
                    }

                    try
                    {
                        await using var db = new AppDbContext();

                        var orders = await db.NarudzbeStavke.AsNoTracking()
                            .Where(x => x.IdNarudzbe != null && !string.IsNullOrEmpty(x.Sala))
                            .ToListAsync(stoppingToken);

                        var currentOrders = orders
                            .GroupBy(x => new OrderTableKey(x.Sala!, x.IdNarudzbe!.Value))
                            .ToDictionary(g => g.Key, g => OrdersService.OrderSnapshot(g));

                        bool all = previousOrders == null;

                        OrderTableKey[] changed = all ? [] : previousOrders!.Keys.Union(currentOrders.Keys)
                            .Where(key => !previousOrders!.TryGetValue(key, out string? before) ||
                                !currentOrders.TryGetValue(key, out string? after) ||
                                !string.Equals(before, after, StringComparison.Ordinal)).ToArray();

                        if (all || changed.Length > 0)
                        {
                            await _hub.Clients.Clients(connections).SendAsync("OrdersChanged",
                                new OrderChanges(all, changed), stoppingToken);

                            previousOrders = currentOrders;
                        }

                        string currentLayout = JsonSerializer.Serialize(OrdersService.LoadLayout());

                        if (!string.Equals(previousLayout, currentLayout, StringComparison.Ordinal))
                        {
                            await _hub.Clients.Clients(connections).SendAsync("LayoutChanged", stoppingToken);

                            previousLayout = currentLayout;
                        }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[SIGNALR] Provjera promjena nije uspjela: " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
            finally
            {
                Interlocked.CompareExchange(ref _current, null, this);
                _connections.Clear();

                lock (_approvalGate)
                    _pendingApprovals.Clear();

                Debug.WriteLine("[SIGNALR] Servis zaustavljen.");
            }
        }

        // =====================================================
        // PROMJENE ARTIKALA
        // =====================================================

        public static async Task NotifyArticlesChangedAsync(params int[] articleIds)
        {
            var service = Volatile.Read(ref _current);

            if (service == null || articleIds.Length == 0)
                return;

            int[] ids = articleIds.Distinct().ToArray();

            try
            {
                await service.SendArticlesChangedAsync(ids);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SIGNALR] Promjene artikala nisu poslane: " + ex);
            }
        }

        private async Task SendArticlesChangedAsync(int[] articleIds)
        {
            await _articlesNotificationGate.WaitAsync();

            try
            {
                var connections = GetActiveConnections();

                if (connections.Count == 0)
                    return;

                var changes = await ArtikliHandler.ReadChangesAsync(articleIds);

                await _hub.Clients.Clients(connections).SendAsync("ArticlesChanged", changes);

                Debug.WriteLine($"[SIGNALR] Artikli: izmijenjeno={changes.Updated.Count}, uklonjeno={changes.Deleted.Length}, konekcije={connections.Count}.");
            }
            finally
            {
                _articlesNotificationGate.Release();
            }
        }

        // =====================================================
        // KUHINJSKE NOTIFIKACIJE
        // =====================================================

        public static Task NotifyKitchenAsync(Guid notificationId, string? waiterName, int orderNumber,
            string? tableName, string message, bool complete, bool correction) =>
            NotifyKitchenEventAsync(waiterName, "KitchenNotification", new
            {
                notificationId,
                type = "KUHINJA",
                orderNumber,
                tableName,
                message,
                complete,
                correction
            });

        public static Task NotifyKitchenRemovedAsync(string? waiterName, Guid notificationId) =>
            NotifyKitchenEventAsync(waiterName, "KitchenNotificationRemoved", notificationId);

        private static async Task NotifyKitchenEventAsync(string? waiterName, string eventName, object payload)
        {
            var service = Volatile.Read(ref _current);

            if (service == null || string.IsNullOrWhiteSpace(waiterName))
                return;

            try
            {
                await service.SendKitchenEventAsync(waiterName, eventName, payload);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SIGNALR] Kuhinjska notifikacija nije poslana: " + ex);
            }
        }

        private async Task SendKitchenEventAsync(string waiterName, string eventName, object payload)
        {
            await _kitchenNotificationGate.WaitAsync();

            try
            {
                if (GetActiveConnections().Count == 0)
                    return;

                await using var db = new AppDbContext();

                var workerIds = await db.Radnici.AsNoTracking()
                    .Where(x => x.Radnik == waiterName)
                    .Select(x => x.IdRadnika)
                    .Take(2)
                    .ToListAsync();

                if (workerIds.Count != 1)
                {
                    Debug.WriteLine($"[SIGNALR] Nije moguće jednoznačno odrediti konobara '{waiterName}'.");
                    return;
                }

                var connections = GetActiveConnections(workerIds[0]);

                if (connections.Count == 0)
                    return;

                await _hub.Clients.Clients(connections).SendAsync(eventName, payload);

                Debug.WriteLine($"[SIGNALR] {eventName} poslan konobaru {waiterName}.");
            }
            finally
            {
                _kitchenNotificationGate.Release();
            }
        }

        internal async Task<bool> AcknowledgeKitchenNotificationAsync(string connectionId, Guid notificationId,
            CancellationToken cancellationToken)
        {
            if (notificationId == Guid.Empty || !TryGetConnection(connectionId, out var receiver))
                return false;

            await using var db = new AppDbContext();

            var waiterName = await db.Radnici.AsNoTracking()
                .Where(x => x.IdRadnika == receiver.WorkerId)
                .Select(x => x.Radnik).FirstOrDefaultAsync(cancellationToken);

            if (string.IsNullOrWhiteSpace(waiterName) || !TryGetConnection(connectionId, out _))
                return false;

            var window = Caupo.MainWindow.Instance;

            return window == null || window.DismissKitchenNotification(notificationId, waiterName);
        }
    }
}