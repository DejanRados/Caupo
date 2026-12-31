using Caupo.Data;
using Caupo.Server;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Media;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Caupo.ViewModels
{
    public class KitchenDisplayViewModel : INotifyPropertyChanged
    {
        public class OrderItem : INotifyPropertyChanged
        {
            public int IdStavke { get; set; }
            public string Name { get; set; } = string.Empty;
            public string Note { get; set; } = string.Empty;
            public bool Visible => !string.IsNullOrWhiteSpace(Note);
            public decimal? Quantity { get; set; }

            private bool _isFinished;
            public bool IsFinished
            {
                get => _isFinished;
                set
                {
                    if (_isFinished == value) return;
                    _isFinished = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanFinish));
                }
            }

            private bool _isBusy;
            public bool IsBusy
            {
                get => _isBusy;
                set
                {
                    if (_isBusy == value) return;
                    _isBusy = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanFinish));
                }
            }

            private bool _isKeyboardSelected;
            public bool IsKeyboardSelected
            {
                get => _isKeyboardSelected;
                set
                {
                    if (_isKeyboardSelected == value) return;
                    _isKeyboardSelected = value;
                    OnPropertyChanged();
                }
            }

            private bool _isMarked;
            public bool IsMarked
            {
                get => _isMarked;
                set
                {
                    if (_isMarked == value) return;
                    _isMarked = value;
                    OnPropertyChanged();
                }
            }

            public bool CanFinish => !IsFinished && !IsBusy && IdStavke > 0;

            public event PropertyChangedEventHandler? PropertyChanged;

            private void OnPropertyChanged([CallerMemberName] string? name = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public class DisplayOrder : INotifyPropertyChanged
        {
            public int Number { get; set; }
            public string Waiter { get; set; } = string.Empty;
            public string TableName { get; set; } = string.Empty;
            public DateTime OrderTime { get; set; }
            public ObservableCollection<OrderItem> Items { get; set; } = new();

            public string ColorGreenBackgroundHex { get; set; } = "#1E3A2B";
            public string ColorGreenBorderHex { get; set; } = "#2F9E44";
            public string ColorYellowBackgroundHex { get; set; } = "#EDB705";
            public string ColorYellowBorderHex { get; set; } = "#BA8F02";
            public string ColorRedBackgroundHex { get; set; } = "#3A1E1E";
            public string ColorRedBorderHex { get; set; } = "#E03131";

            private TimeSpan _elapsed;
            public TimeSpan Elapsed
            {
                get => _elapsed;
                set
                {
                    var oldState = ColorState;
                    _elapsed = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(ElapsedText));

                    if (oldState != ColorState)
                    {
                        OnPropertyChanged(nameof(Background));
                        OnPropertyChanged(nameof(Border));
                        OnPropertyChanged(nameof(HeaderBackground));
                        OnPropertyChanged(nameof(HeaderBorder));
                        OnPropertyChanged(nameof(ItemBackground));
                        OnPropertyChanged(nameof(ItemBorder));
                    }
                }
            }

            private int ColorState => Elapsed.TotalMinutes >= 20 ? 2 : Elapsed.TotalMinutes >= 10 ? 1 : 0;

            public string ElapsedText => $"{(int)Math.Max(0, Elapsed.TotalHours):00}:{Elapsed.Minutes:00}:{Elapsed.Seconds:00}";

            private static Brush MakeBrush(string hex) =>
                new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

            public Brush Background => MakeBrush(ColorState switch
            {
                2 => ColorRedBackgroundHex,
                1 => ColorYellowBackgroundHex,
                _ => ColorGreenBackgroundHex
            });

            public Brush Border => MakeBrush(ColorState switch
            {
                2 => ColorRedBorderHex,
                1 => ColorYellowBorderHex,
                _ => ColorGreenBorderHex
            });

            public Brush HeaderBackground => MakeBrush(ColorState switch
            {
                2 => "#482626",
                1 => "#D6A505",
                _ => "#294B37"
            });

            public Brush HeaderBorder => MakeBrush(ColorState switch
            {
                2 => "#874343",
                1 => "#BA8F02",
                _ => "#3D7950"
            });

            public Brush ItemBackground => MakeBrush(ColorState switch
            {
                2 => "#512B2B",
                1 => "#D6A505",
                _ => "#30583F"
            });

            public Brush ItemBorder => MakeBrush(ColorState switch
            {
                2 => "#975050",
                1 => "#BA8F02",
                _ => "#4B8860"
            });

            private bool _isBusy;
            public bool IsBusy
            {
                get => _isBusy;
                set
                {
                    if (_isBusy == value) return;
                    _isBusy = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanFinish));

                    foreach (var item in Items)
                        item.IsBusy = value;
                }
            }

            private bool _isKeyboardSelected;
            public bool IsKeyboardSelected
            {
                get => _isKeyboardSelected;
                set
                {
                    if (_isKeyboardSelected == value) return;
                    _isKeyboardSelected = value;
                    OnPropertyChanged();
                }
            }

            public bool CanFinish => !IsBusy;

            private bool _isNote;
            public bool IsNote
            {
                get => _isNote;
                set
                {
                    if (_isNote == value) return;
                    _isNote = value;
                    OnPropertyChanged();
                }
            }

            public event PropertyChangedEventHandler? PropertyChanged;

            protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        // Komande za tastaturu, miš i touch.

        private sealed class KitchenCommand : ICommand
        {
            private readonly Action<object?> _execute;
            private readonly Predicate<object?> _canExecute;

            public KitchenCommand(Action<object?> execute, Predicate<object?> canExecute)
            {
                _execute = execute;
                _canExecute = canExecute;
            }

            public bool CanExecute(object? parameter) => _canExecute(parameter);

            public void Execute(object? parameter)
            {
                if (CanExecute(parameter))
                    _execute(parameter);
            }

            public event EventHandler? CanExecuteChanged;

            public void Refresh() =>
                CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }

        public ICommand PreviousOrderCommand { get; }
        public ICommand NextOrderCommand { get; }
        public ICommand PreviousItemCommand { get; }
        public ICommand NextItemCommand { get; }
        public ICommand FinishSelectionCommand { get; }
        public ICommand FinishOrderCommand { get; }
        public ICommand FinishItemCommand { get; }
        public ICommand ToggleItemSelectionCommand { get; }
        public ICommand UndoCommand { get; }
        public ICommand ConfirmNewOrderCommand { get; }

        private readonly List<KitchenCommand> _commands = new();

        private KitchenCommand Register(Action<object?> execute, Predicate<object?> canExecute)
        {
            var command = new KitchenCommand(execute, canExecute);
            _commands.Add(command);
            return command;
        }

        private void RefreshCommands()
        {
            foreach (var command in _commands)
                command.Refresh();
        }

        public ObservableCollection<DisplayOrder> Orders { get; set; } = new();

        // Nove narudžbe čekaju F12.

        private readonly Queue<DisplayOrder> _pendingOrders = new();
        private readonly HashSet<int> _pendingOrderNumbers = new();

        private bool _initialOrdersLoaded;
        private int _lastKitchenBlockId;

        public bool IsKitchenDisplayOpen { get; set; }

        // Historija posljednjih 10 završavanja.

        private readonly Stack<(DisplayOrder Order, List<int> ItemIds)> _undoHistory = new();

        public event EventHandler? PendingOrdersChanged;

        public DisplayOrder? PendingOrder => _pendingOrders.Count == 0 ? null : _pendingOrders.Peek();
        public bool HasPendingOrders => _pendingOrders.Count > 0;
        public bool CanUndo => _undoHistory.Count > 0 && !HasPendingOrders && !_undoInProgress;

        private void NotifyPendingOrdersChanged()
        {
            OnPropertyChanged(nameof(PendingOrder));
            OnPropertyChanged(nameof(HasPendingOrders));
            OnPropertyChanged(nameof(CanUndo));
            PendingOrdersChanged?.Invoke(this, EventArgs.Empty);
            RefreshCommands();
        }

        private void InsertOrderSorted(DisplayOrder order)
        {
            if (Orders.Any(o => o.Number == order.Number))
                return;

            int index = 0;

            while (index < Orders.Count &&
                (Orders[index].OrderTime < order.OrderTime ||
                (Orders[index].OrderTime == order.OrderTime && Orders[index].Number < order.Number)))
            {
                index++;
            }

            Orders.Insert(index, order);
            RefreshCommands();
        }

        public bool ConfirmPendingOrder()
        {
            Application.Current.Dispatcher.VerifyAccess();

            if (_pendingOrders.Count == 0)
                return false;

            var order = _pendingOrders.Dequeue();
            _pendingOrderNumbers.Remove(order.Number);

            InsertOrderSorted(order);
            NotifyPendingOrdersChanged();

            return true;
        }

        private void RecordUndo(DisplayOrder order, List<int> ids)
        {
            if (ids.Count == 0)
                return;

            _undoHistory.Push((order, ids));
            OnPropertyChanged(nameof(CanUndo));
            RefreshCommands();

            if (_undoHistory.Count <= 10)
                return;

            var latest = _undoHistory.ToArray().Take(10).Reverse().ToArray();
            _undoHistory.Clear();

            foreach (var action in latest)
                _undoHistory.Push(action);
        }

        public async Task UndoLastFinishAsync()
        {
            if (!CanUndo)
                return;

            _undoInProgress = true;
            OnPropertyChanged(nameof(CanUndo));
            RefreshCommands();

            await _operationGate.WaitAsync();

            try
            {
                if (HasPendingOrders || _undoHistory.Count == 0)
                    return;

                var action = _undoHistory.Peek();

                using var db = new AppDbContext();

                var items = await db.KuhinjaStavke
                    .Where(s => s.IdKuhinje == action.Order.Number &&
                        action.ItemIds.Contains(s.IdStavke) && s.Zavrseno == "DA")
                    .ToListAsync();

                if (items.Count != action.ItemIds.Count)
                {
                    Debug.WriteLine($"[KUHINJA] Undo odbijen: promijenjeno stanje bloka {action.Order.Number}.");
                    return;
                }

                foreach (var item in items)
                    item.Zavrseno = "NE";

                await db.SaveChangesAsync();

                var names = items.Select(s => $"{s.Kolicina}x  {s.Artikl}").ToList();

                _undoHistory.Pop();
                OnPropertyChanged(nameof(CanUndo));
                RefreshCommands();

                foreach (var item in action.Order.Items.Where(i => action.ItemIds.Contains(i.IdStavke)))
                    item.IsFinished = false;

                InsertOrderSorted(action.Order);
                RefreshKeyboardSelection();

                var notificationId = Guid.NewGuid();

                try
                {
                    Caupo.MainWindow.Instance?.ShowKitchenNotification(notificationId,
                        action.Order.Waiter, action.Order.TableName,
                        action.Order.Number, names, action.ItemIds, true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[KUHINJA] Undo notifikacija: {ex}");
                }

                await SendUndoCorrectionAsync(notificationId, action.Order, names);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KUHINJA] Undo greška: {ex}");
            }
            finally
            {
                _operationGate.Release();
                _undoInProgress = false;
                OnPropertyChanged(nameof(CanUndo));
                RefreshCommands();
            }
        }

        private readonly DispatcherTimer timer;
        private readonly SemaphoreSlim _operationGate = new(1, 1);

        private int? _selectedOrderNumber;
        private int? _selectedItemId;
        private bool _finishingKeyboardSelection;
        private bool _undoInProgress;

        public KitchenDisplayViewModel()
        {
            PreviousOrderCommand = Register(
                _ => SelectPreviousOrder(),
                _ => !HasPendingOrders && Orders.Any(o => o.CanFinish));

            NextOrderCommand = Register(
                _ => SelectNextOrder(),
                _ => !HasPendingOrders && Orders.Any(o => o.CanFinish));

            PreviousItemCommand = Register(
                _ => SelectPreviousItem(),
                _ => !HasPendingOrders && Orders.Any(o => o.Items.Any(i => i.CanFinish)));

            NextItemCommand = Register(
                _ => SelectNextItem(),
                _ => !HasPendingOrders && Orders.Any(o => o.Items.Any(i => i.CanFinish)));

            FinishSelectionCommand = Register(
                _ => _ = FinishKeyboardSelectionAsync(),
                _ => !HasPendingOrders && !_finishingKeyboardSelection && _selectedOrderNumber.HasValue);

            FinishOrderCommand = Register(
                p => _ = FinishOrderAsync((DisplayOrder)p!),
                p => p is DisplayOrder o && !HasPendingOrders && o.CanFinish && Orders.Contains(o));

            FinishItemCommand = Register(
                p => _ = FinishItemFromCommandAsync((OrderItem)p!),
                p => p is OrderItem i && !HasPendingOrders && i.CanFinish &&
                    Orders.Any(o => o.Items.Contains(i) && o.CanFinish));

            ToggleItemSelectionCommand = Register(
                p => { if (p is OrderItem item) item.IsMarked = !item.IsMarked; },
                p => p is OrderItem i && !HasPendingOrders && i.CanFinish &&
                    Orders.Any(o => o.Items.Contains(i) && o.CanFinish));

            UndoCommand = Register(
                _ => _ = UndoLastFinishAsync(),
                _ => CanUndo);

            ConfirmNewOrderCommand = Register(
                _ => ConfirmPendingOrder(),
                _ => HasPendingOrders);

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

            timer.Tick += async (s, e) =>
            {
                foreach (var order in Orders)
                    order.Elapsed = DateTime.Now - order.OrderTime;

                if (IsKitchenDisplayOpen)
                    await LoadPendingOrdersAsync();
            };

            Orders.CollectionChanged += Orders_CollectionChanged;

            timer.Start();
            _ = LoadPendingOrdersAsync();
        }

        // =====================================================
        // SELEKCIJA TASTATUROM
        // =====================================================

        private void Orders_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Reset)
                RefreshKeyboardSelection();

            RefreshCommands();
        }

        private void RefreshKeyboardSelection()
        {
            var order = _selectedOrderNumber.HasValue
                ? Orders.FirstOrDefault(o => o.Number == _selectedOrderNumber.Value)
                : null;

            if (!_finishingKeyboardSelection)
            {
                if (order == null || order.IsBusy)
                {
                    order = null;
                    _selectedOrderNumber = null;
                    _selectedItemId = null;
                }

                if (order != null && _selectedItemId.HasValue &&
                    !order.Items.Any(i => i.IdStavke == _selectedItemId.Value && i.CanFinish))
                {
                    _selectedItemId = null;
                }
            }

            foreach (var currentOrder in Orders)
            {
                bool selectedOrder = ReferenceEquals(currentOrder, order) && !currentOrder.IsBusy;

                currentOrder.IsKeyboardSelected = selectedOrder && !_selectedItemId.HasValue;

                foreach (var item in currentOrder.Items)
                {
                    item.IsKeyboardSelected = selectedOrder && _selectedItemId.HasValue &&
                        item.IdStavke == _selectedItemId.Value && item.CanFinish;
                }
            }
        }

        private void SelectOrder(int direction)
        {
            var available = Orders.Where(o => o.CanFinish).ToList();

            if (available.Count == 0)
            {
                _selectedOrderNumber = null;
                _selectedItemId = null;
                RefreshKeyboardSelection();
                return;
            }

            int index = available.FindIndex(o => o.Number == _selectedOrderNumber);

            index = index < 0
                ? (direction > 0 ? 0 : available.Count - 1)
                : (index + direction + available.Count) % available.Count;

            _selectedOrderNumber = available[index].Number;
            _selectedItemId = null;

            RefreshKeyboardSelection();
        }

        private void SelectItem(int direction)
        {
            var order = _selectedOrderNumber.HasValue
                ? Orders.FirstOrDefault(o => o.Number == _selectedOrderNumber.Value && o.CanFinish)
                : null;

            if (order == null)
            {
                order = Orders.FirstOrDefault(o => o.CanFinish && o.Items.Any(i => i.CanFinish));

                if (order == null)
                    return;

                _selectedOrderNumber = order.Number;
            }

            var available = order.Items.Where(i => i.CanFinish).ToList();

            if (available.Count == 0)
            {
                _selectedItemId = null;
                RefreshKeyboardSelection();
                return;
            }

            int index = available.FindIndex(i => i.IdStavke == _selectedItemId);

            index = index < 0
                ? (direction > 0 ? 0 : available.Count - 1)
                : (index + direction + available.Count) % available.Count;

            _selectedItemId = available[index].IdStavke;

            RefreshKeyboardSelection();
        }

        // F1

        public void SelectPreviousOrder()
        {
            SelectOrder(-1);
        }

        // F2

        public void SelectNextOrder()
        {
            SelectOrder(1);
        }

        // F3

        public void SelectPreviousItem()
        {
            SelectItem(-1);
        }

        // F4

        public void SelectNextItem()
        {
            SelectItem(1);
        }

        // =====================================================
        // F5 - ZAVRŠAVANJE SELEKTOVANOG ELEMENTA
        // =====================================================

        public async Task FinishKeyboardSelectionAsync()
        {
            if (HasPendingOrders || _finishingKeyboardSelection || !_selectedOrderNumber.HasValue)
                return;

            var order = Orders.FirstOrDefault(o => o.Number == _selectedOrderNumber.Value);

            if (order == null || !order.CanFinish)
                return;

            OrderItem? item = _selectedItemId.HasValue
                ? order.Items.FirstOrDefault(i => i.IdStavke == _selectedItemId.Value)
                : null;

            if (_selectedItemId.HasValue && (item == null || !item.CanFinish))
                return;

            if (order.Items.Any(i => i.IsMarked && i.CanFinish))
                item = null;

            var orderNumbers = Orders.Where(o => o.CanFinish).Select(o => o.Number).ToList();

            int oldOrderIndex = orderNumbers.IndexOf(order.Number);
            int oldItemIndex = item != null ? order.Items.IndexOf(item) : -1;

            _finishingKeyboardSelection = true;
            RefreshCommands();

            try
            {
                if (item != null)
                    await FinishItemAsync(item, order);
                else
                    await FinishOrderAsync(order);

                if (Orders.Contains(order))
                {
                    _selectedOrderNumber = order.Number;

                    if (item != null)
                    {
                        if (!item.IsFinished)
                        {
                            _selectedItemId = item.IdStavke;
                        }
                        else
                        {
                            var nextItem = order.Items.Skip(oldItemIndex + 1).FirstOrDefault(i => i.CanFinish);

                            nextItem ??= order.Items.FirstOrDefault(i => i.CanFinish);

                            _selectedItemId = nextItem?.IdStavke;
                        }
                    }
                    else
                    {
                        _selectedItemId = null;
                    }
                }
                else
                {
                    int? nextOrderNumber = null;

                    if (oldOrderIndex >= 0)
                    {
                        for (int offset = 1; offset < orderNumbers.Count; offset++)
                        {
                            int index = (oldOrderIndex + offset) % orderNumbers.Count;
                            int candidate = orderNumbers[index];

                            if (Orders.Any(o => o.Number == candidate && o.CanFinish))
                            {
                                nextOrderNumber = candidate;
                                break;
                            }
                        }
                    }

                    nextOrderNumber ??= Orders.FirstOrDefault(o => o.CanFinish)?.Number;

                    _selectedOrderNumber = nextOrderNumber;
                    _selectedItemId = null;
                }
            }
            finally
            {
                _finishingKeyboardSelection = false;
                RefreshKeyboardSelection();
                RefreshCommands();
            }
        }

        // =====================================================
        // UČITAVANJE I SINHRONIZACIJA NARUDŽBI
        // =====================================================

        public async Task LoadPendingOrdersAsync()
        {
            if (!await _operationGate.WaitAsync(0))
                return;

            try
            {
                bool initialLoad = !_initialOrdersLoaded;
                int previousBlockId = _lastKitchenBlockId;

                int[] knownIds = Orders.Select(o => o.Number)
                    .Concat(_pendingOrderNumbers)
                    .Distinct()
                    .ToArray();

                var result = await Task.Run(async () =>
                {
                    using var db = new AppDbContext();

                    int latestBlockId = await db.Kuhinja
                        .MaxAsync(k => (int?)k.IdKuhinje) ?? 0;

                    if (!initialLoad && latestBlockId == previousBlockId)
                        return (LatestBlockId: latestBlockId, Orders: new List<DisplayOrder>());

                    var query = db.Kuhinja.AsNoTracking()
                        .Where(k => k.IdKuhinje <= latestBlockId && !knownIds.Contains(k.IdKuhinje));

                    if (!initialLoad)
                        query = query.Where(k => k.IdKuhinje > previousBlockId);

                    var headers = await query
                        .Where(k => db.KuhinjaStavke.Any(s => s.IdKuhinje == k.IdKuhinje && s.Zavrseno == "NE"))
                        .OrderBy(k => k.Datum)
                        .ThenBy(k => k.IdKuhinje)
                        .ToListAsync();

                    if (headers.Count == 0)
                        return (LatestBlockId: latestBlockId, Orders: new List<DisplayOrder>());

                    var ids = headers.Select(h => h.IdKuhinje).ToList();

                    var allItems = await db.KuhinjaStavke.AsNoTracking()
                        .Where(s => ids.Contains(s.IdKuhinje))
                        .OrderBy(s => s.IdStavke)
                        .ToListAsync();

                    var loaded = headers.Select(h => new DisplayOrder
                    {
                        Number = h.IdKuhinje,
                        Waiter = h.Radnik ?? string.Empty,
                        TableName = h.NazivStola ?? string.Empty,
                        OrderTime = h.Datum,
                        Elapsed = DateTime.Now - h.Datum,
                        Items = new ObservableCollection<OrderItem>(
                            allItems.Where(s => s.IdKuhinje == h.IdKuhinje)
                                .Select(s => new OrderItem
                                {
                                    IdStavke = s.IdStavke,
                                    Name = s.Artikl ?? string.Empty,
                                    Note = s.Note ?? string.Empty,
                                    Quantity = s.Kolicina,
                                    IsFinished = s.Zavrseno == "DA"
                                }))
                    })
                    .Where(o => o.Items.Any(i => !i.IsFinished))
                    .ToList();

                    return (LatestBlockId: latestBlockId, Orders: loaded);
                });

                foreach (var order in result.Orders)
                {
                    if (initialLoad)
                    {
                        if (!_pendingOrderNumbers.Contains(order.Number))
                            InsertOrderSorted(order);
                    }
                    else
                    {
                        AddOrder(order);
                    }
                }

                _lastKitchenBlockId = result.LatestBlockId;
                _initialOrdersLoaded = true;

                if (initialLoad || result.Orders.Count > 0)
                    RefreshKeyboardSelection();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KUHINJA] Učitavanje nije uspjelo: {ex}");
            }
            finally
            {
                _operationGate.Release();
            }
        }

        public void AddOrder(DisplayOrder order)
        {
            if (order == null || order.Number <= 0)
                return;

            Application.Current.Dispatcher.VerifyAccess();

            if (_pendingOrderNumbers.Contains(order.Number))
                return;

            if (Orders.Any(o => o.Number == order.Number))
                return;

            _pendingOrderNumbers.Add(order.Number);
            _pendingOrders.Enqueue(order);
            NotifyPendingOrdersChanged();
        }

        public async void RemoveOrder(DisplayOrder order)
        {
            await FinishOrderAsync(order);
        }

        // =====================================================
        // ZAVRŠAVANJE CIJELE NARUDŽBE I OZNAČENE GRUPE
        // =====================================================

        public async Task FinishOrderAsync(DisplayOrder order)
        {
            if (HasPendingOrders || order == null || order.IsBusy || !Orders.Contains(order))
                return;

            var selectedIds = order.Items.Where(i => i.IsMarked && i.CanFinish)
                .Select(i => i.IdStavke).ToHashSet();

            order.IsBusy = true;
            RefreshCommands();

            await _operationGate.WaitAsync();

            try
            {
                using var db = new AppDbContext();

                var remaining = await db.KuhinjaStavke
                    .Where(s => s.IdKuhinje == order.Number && s.Zavrseno == "NE")
                    .ToListAsync();

                if (selectedIds.Count > 0)
                {
                    remaining = remaining.Where(s => selectedIds.Contains(s.IdStavke)).ToList();

                    if (remaining.Count != selectedIds.Count)
                    {
                        Debug.WriteLine($"[KUHINJA] Grupno završavanje odbijeno: promijenjeno stanje bloka {order.Number}.");
                        return;
                    }
                }

                if (remaining.Count == 0)
                {
                    if (selectedIds.Count == 0)
                        Orders.Remove(order);

                    return;
                }

                foreach (var item in remaining)
                    item.Zavrseno = "DA";

                await db.SaveChangesAsync();

                var itemIds = remaining.Select(s => s.IdStavke).ToList();
                RecordUndo(order, itemIds);

                var finishedIds = itemIds.ToHashSet();

                foreach (var item in order.Items)
                {
                    if (finishedIds.Contains(item.IdStavke))
                        item.IsFinished = true;

                    item.IsMarked = false;
                }

                bool hasRemaining = await db.KuhinjaStavke.AnyAsync(s =>
                    s.IdKuhinje == order.Number && s.Zavrseno == "NE");

                if (!hasRemaining)
                    Orders.Remove(order);

                var names = remaining.Select(s => $"{s.Kolicina}x  {s.Artikl}").ToList();

                var notificationId = Guid.NewGuid();

                ShowCompletedPopup(notificationId, order, names, itemIds);

                await SendNotificationAsync(notificationId, order, names, !hasRemaining);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KUHINJA] Završavanje narudžbe {order.Number}: {ex}");
            }
            finally
            {
                order.IsBusy = false;
                _operationGate.Release();
                RefreshKeyboardSelection();
                RefreshCommands();
            }
        }

        private async Task FinishItemFromCommandAsync(OrderItem item)
        {
            var order = Orders.FirstOrDefault(o => o.Items.Contains(item));

            if (order != null)
                await FinishItemAsync(item, order);
        }

        // =====================================================
        // ZAVRŠAVANJE POJEDINAČNE STAVKE
        // =====================================================

        public async Task FinishItemAsync(OrderItem item, DisplayOrder order)
        {
            if (HasPendingOrders || item == null || order == null || item.IdStavke <= 0 ||
                item.IsFinished || order.IsBusy || !Orders.Contains(order))
                return;

            order.IsBusy = true;
            RefreshCommands();

            await _operationGate.WaitAsync();

            try
            {
                using var db = new AppDbContext();

                var dbItem = await db.KuhinjaStavke
                    .FirstOrDefaultAsync(s => s.IdStavke == item.IdStavke && s.IdKuhinje == order.Number);

                if (dbItem == null)
                    return;

                if (dbItem.Zavrseno == "DA")
                {
                    item.IsFinished = true;
                    item.IsMarked = false;

                    if (!await db.KuhinjaStavke.AnyAsync(s =>
                        s.IdKuhinje == order.Number && s.Zavrseno == "NE"))
                    {
                        Orders.Remove(order);
                    }

                    return;
                }

                if (dbItem.Zavrseno != "NE")
                    return;

                dbItem.Zavrseno = "DA";

                await db.SaveChangesAsync();

                var itemIds = new List<int> { dbItem.IdStavke };
                RecordUndo(order, itemIds);

                item.IsFinished = true;
                item.IsMarked = false;

                var names = new List<string> { $"{dbItem.Kolicina}x  {dbItem.Artikl}" };

                var hasRemaining = await db.KuhinjaStavke.AnyAsync(s =>
                    s.IdKuhinje == order.Number && s.Zavrseno == "NE");

                if (!hasRemaining)
                    Orders.Remove(order);

                var notificationId = Guid.NewGuid();

                ShowCompletedPopup(notificationId, order, names, itemIds);

                await SendNotificationAsync(notificationId, order, names, !hasRemaining);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KUHINJA] Završavanje stavke {item.IdStavke}: {ex}");
            }
            finally
            {
                order.IsBusy = false;
                _operationGate.Release();
                RefreshKeyboardSelection();
                RefreshCommands();
            }
        }

        // =====================================================
        // ZVUK I POPUP
        // =====================================================

        private static void ShowCompletedPopup(Guid notificationId, DisplayOrder order, List<string> names, IEnumerable<int> itemIds)
        {
            try
            {
                var uri = new Uri("pack://application:,,,/Caupo;component/Sounds/notificationbell.mp3");
                var player = new MediaPlayer();

                player.MediaEnded += (s, e) => player.Close();

                player.MediaFailed += (s, e) =>
                {
                    Debug.WriteLine(e.ErrorException);
                    player.Close();
                };

                player.Open(uri);
                player.Play();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KUHINJA] Zvuk: {ex.Message}");

                try
                {
                    SystemSounds.Beep.Play();
                }
                catch
                {
                }
            }

            try
            {
                Caupo.MainWindow.Instance?.ShowKitchenNotification(notificationId,
                    order.Waiter, order.TableName, order.Number, names, itemIds);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KUHINJA] Notifikacija: {ex}");
            }
        }

        // =====================================================
        // ANDROID NOTIFIKACIJE - SIGNALR
        // =====================================================

        private static Task SendUndoCorrectionAsync(Guid notificationId, DisplayOrder order, List<string> names)
        {
            string message =
                $"ISPRAVKA IZ KUHINJE: Prethodna obavijest o završetku za narudžbu broj {order.Number}, " +
                $"{order.TableName}, poslana je greškom.\nPonovo je u pripremi:\n{string.Join("\n", names)}";

            return MobileUpdatesService.NotifyKitchenAsync(notificationId,
                order.Waiter, order.Number, order.TableName, message, false, true);
        }

        private static Task SendNotificationAsync(Guid notificationId, DisplayOrder order, List<string> names, bool complete)
        {
            string message = complete
                ? $"Narudžba broj {order.Number} za {order.TableName} je spremna.\nUpravo završeno:\n{string.Join("\n", names)}"
                : $"Za narudžbu broj {order.Number}, {order.TableName}, spremno:\n{string.Join("\n", names)}";

            return MobileUpdatesService.NotifyKitchenAsync(notificationId,
                order.Waiter, order.Number, order.TableName, message, complete, false);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}