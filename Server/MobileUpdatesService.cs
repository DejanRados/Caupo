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

        private static MobileUpdatesService? _current;

        private readonly LoginHandler _loginHandler;
        private readonly IHubContext<CaupoHub> _hub;
        private readonly ConcurrentDictionary<string, MobileConnection> _connections = new();
        private readonly SemaphoreSlim _articlesNotificationGate = new(1, 1);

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
        // PRAĆENJE PROMJENA NARUDŽBI I RASPOREDA
        // =====================================================

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            Volatile.Write(ref _current, this);

            string? previousOrders = null;
            string? previousLayout = null;

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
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
                            .OrderBy(x => x.IdStavke)
                            .ToListAsync(stoppingToken);

                        string currentOrders = JsonSerializer.Serialize(orders);

                        if (!string.Equals(previousOrders, currentOrders, StringComparison.Ordinal))
                        {
                            await _hub.Clients.Clients(connections).SendAsync("OrdersChanged", stoppingToken);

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

        public static async Task NotifyKitchenAsync(string? waiterName, int orderNumber,
            string? tableName, string message, bool complete, bool correction)
        {
            var service = Volatile.Read(ref _current);

            if (service == null || string.IsNullOrWhiteSpace(waiterName))
                return;

            try
            {
                await service.SendKitchenNotificationAsync(
                    waiterName, orderNumber, tableName, message, complete, correction);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SIGNALR] Kuhinjska notifikacija nije poslana: " + ex);
            }
        }

        private async Task SendKitchenNotificationAsync(string waiterName, int orderNumber,
            string? tableName, string message, bool complete, bool correction)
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

            await _hub.Clients.Clients(connections).SendAsync("KitchenNotification", new
            {
                type = "KUHINJA",
                orderNumber,
                tableName,
                message,
                complete,
                correction
            });

            Debug.WriteLine($"[SIGNALR] Kuhinjska poruka poslana konobaru {waiterName}.");
        }
    }
}