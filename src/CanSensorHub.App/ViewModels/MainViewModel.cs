using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO.Ports;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CanSensorHub.Core.Can;
using CanSensorHub.Core.Modules;
using CanSensorHub.Core.Nodes;
using CanSensorHub.Core.Time;
using CanSensorHub.Core.Tools;
using CanSensorHub.Modules.CanGeigerProbe;
using CanSensorHub.Modules.CanGnssNode;
using CanSensorHub.Modules.Mpcc;
using CanSensorHub.Modules.Mpswp;
using CanSensorHub.App.Services;

namespace CanSensorHub.App.ViewModels;

public sealed record TransportKindOption(string Key, string Label);
public sealed record ThemeOption(AppTheme Theme, string Label);

/// <summary>
/// Shell view model: owns the single shared <see cref="CanBusService"/> connection (the app's core
/// responsibility per the brief — manage the WeAct adapter and the bus traffic log), the module catalog,
/// and the list of device instances the user has added. Individual device UIs live entirely inside each
/// module's own view model; this class only creates/destroys/tracks them.
/// </summary>
public partial class MainViewModel : ObservableObject, IDisposable
{
    public CanBusService Bus { get; } = new();
    public ModuleRegistry Registry { get; } = new();
    public BusMonitorViewModel BusMonitor { get; }
    /// <summary>Hub jako źródło czasu magistrali (zgłoszenie 2026-12-13-CanGeigerProbe-host-zrodlem-czasu.md) — żyje tu, nie w module, bo dotyczy całej magistrali.</summary>
    public BusTimeSyncService BusTime { get; }
    public ObservableCollection<DeviceEntry> Devices { get; } = [];

    /// <summary>Narzędzia wykryte w katalogu aplikacji (zestawy <c>CanSensorHub.Tools.*</c>). Pusta lista, gdy build pominął narzędzia.</summary>
    public IReadOnlyList<IHubTool> Tools { get; }
    public bool HasTools => Tools.Count > 0;

    /// <summary>Serwer MCP (<c>McpViewModel</c>) albo <c>null</c>, gdy build go pominął (WithMcp=false). Typ <c>object</c>, bo klasa wtedy nie istnieje.</summary>
    public object? Mcp { get; }
    public bool HasMcp => Mcp is not null;

    /// <summary>
    /// What the shell's single TabControl actually binds to: <see cref="BusMonitor"/> pinned as item 0
    /// (module-agnostic bus log — always present, never closable), followed by <see cref="Devices"/> in
    /// order. Kept in sync with <see cref="Devices"/> via <see cref="OnDevicesChanged"/> rather than
    /// merged in XAML (a CompositeCollection) so both item types can use plain implicit DataTemplates.
    /// </summary>
    public ObservableCollection<object> TabItems { get; } = [];
    [ObservableProperty] private object? _selectedTabItem;

    public IReadOnlyList<int> AvailableBitrates { get; } = SlcanTransport.SupportedBitrates;
    public IReadOnlyList<TransportKindOption> TransportKinds { get; } =
    [
        new("Simulated", "Symulator (bez sprzętu)"),
        new("Slcan", "Adapter WeAct USB2CANFDV1 (slcan)"),
    ];

    public IReadOnlyList<ThemeOption> ThemeOptions { get; } =
        [new(AppTheme.System, "Jak Windows"), new(AppTheme.Light, "Jasny"), new(AppTheme.Dark, "Ciemny")];

    [ObservableProperty] private AppTheme _selectedTheme;

    partial void OnSelectedThemeChanged(AppTheme value)
    {
        ThemeService.SetTheme(value);
        SaveSettings();
    }

    [ObservableProperty] private ObservableCollection<string> _availablePorts = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSlcanMode))]
    private string _selectedTransportKind = "Simulated"; // "Simulated" | "Slcan"

    public bool IsSlcanMode => SelectedTransportKind == "Slcan";
    [ObservableProperty] private string? _selectedPort;
    [ObservableProperty] private int _selectedBitrate = 500000;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisconnectCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddDeviceCommand))]
    [NotifyCanExecuteChangedFor(nameof(SyncTimeNowCommand))]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private bool _isConnecting;
    [ObservableProperty] private string _connectionStatusText = "Rozłączono";
    [ObservableProperty] private string? _lastError;

    private List<DeviceSettingsEntry> _pendingDevices = [];

    /// <summary>Raised when the user clicks "Add device"; MainWindow's code-behind owns showing the dialog (kept out of the view model to avoid a View dependency here).</summary>
    public event EventHandler? AddDeviceRequested;

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private void AddDevice() => AddDeviceRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private Task SyncTimeNow() => BusTime.SendNowAsync();

    public MainViewModel()
    {
        Registry.Register(new MpccModuleDescriptor());
        Registry.Register(new MpswpModuleDescriptor());
        Registry.Register(new CanGnssNodeModuleDescriptor());
        Registry.Register(new CanGeigerProbeModuleDescriptor());
        BusMonitor = new BusMonitorViewModel(Bus);
        BusTime = new BusTimeSyncService(Bus);
        BusTime.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BusTimeSyncService.PeriodSeconds)) SaveSettings(); };
        var toolErrors = new List<string>();
        Tools = HubToolDiscovery.DiscoverInDirectory(AppContext.BaseDirectory, toolErrors.Add);
        if (toolErrors.Count > 0) LastError = $"Nie wczytano narzędzia: {string.Join("; ", toolErrors)}";
        TabItems.Add(BusMonitor);
        SelectedTabItem = BusMonitor;
        Devices.CollectionChanged += OnDevicesChanged;
        Bus.ConnectionChanged += (_, _) =>
        {
            IsConnected = Bus.IsConnected;
            ConnectionStatusText = Bus.IsConnected ? $"Połączono — {Bus.ConnectionDescription}" : "Rozłączono";
        };

        RefreshPorts();

        var settings = AppSettingsService.Load();
        SelectedTransportKind = settings.TransportKind;
        SelectedPort = settings.Port ?? AvailablePorts.FirstOrDefault();
        SelectedBitrate = AvailableBitrates.Contains(settings.Bitrate) ? settings.Bitrate : 500000;
        _pendingDevices = settings.Devices;
        _selectedTheme = settings.Theme; // pole, nie właściwość: motyw nadał już App.OnStartup
        BusTime.PeriodSeconds = settings.TimeSyncPeriodSeconds;
#if WITH_MCP
        Mcp = new Mcp.McpViewModel(this);
#endif
    }

    private void OnDevicesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                foreach (DeviceEntry item in e.NewItems!) TabItems.Add(item);
                break;
            case NotifyCollectionChangedAction.Remove:
                foreach (DeviceEntry item in e.OldItems!) TabItems.Remove(item);
                break;
            case NotifyCollectionChangedAction.Replace:
                TabItems[TabItems.IndexOf(e.OldItems![0]!)] = e.NewItems![0]!;
                break;
            case NotifyCollectionChangedAction.Reset:
                TabItems.Clear();
                TabItems.Add(BusMonitor);
                foreach (var d in Devices) TabItems.Add(d);
                break;
        }
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        var current = SelectedPort;
        AvailablePorts = new ObservableCollection<string>(SerialPort.GetPortNames().OrderBy(p => p));
        if (current is not null && AvailablePorts.Contains(current)) SelectedPort = current;
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task Connect()
    {
        LastError = null;
        IsConnecting = true;
        try
        {
            if (SelectedTransportKind == "Slcan")
            {
                if (string.IsNullOrWhiteSpace(SelectedPort))
                {
                    LastError = "Wybierz port COM adaptera WeAct.";
                    return;
                }
                await Bus.ConnectSlcanAsync(SelectedPort, SelectedBitrate);
            }
            else
            {
                await Bus.ConnectSimulatedAsync();
            }

            RestorePendingDevices();
            SaveSettings();
        }
        catch (Exception ex)
        {
            LastError = $"Nie udało się połączyć: {ex.Message}";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private bool CanConnect() => !IsConnected && !IsConnecting;

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private void Disconnect()
    {
        foreach (var entry in Devices.ToList())
            RemoveDeviceInternal(entry);
        Bus.Disconnect();
    }

    private void RestorePendingDevices()
    {
        if (_pendingDevices.Count == 0) return;
        foreach (var d in _pendingDevices)
        {
            var descriptor = Registry.Find(d.ModuleId);
            if (descriptor is not null) AddDeviceInstance(descriptor, d.NodeId, d.InstanceName);
        }
        _pendingDevices = [];
    }

    public void AddDeviceInstance(IDeviceModuleDescriptor descriptor, byte nodeId, string instanceName)
    {
        var entry = CreateEntry(descriptor, nodeId, instanceName);
        Devices.Add(entry);
        SelectedTabItem = entry;
        SaveSettings();
    }

    private DeviceEntry CreateEntry(IDeviceModuleDescriptor descriptor, byte nodeId, string instanceName)
    {
        DeviceEntry? entry = null;
        var context = new DeviceModuleContext
        {
            Bus = Bus,
            NodeId = nodeId,
            InstanceName = instanceName,
            FollowAddressAsync = async uid => entry is not null && await FollowAfterDefaultsAsync(entry, uid),
        };
        entry = new DeviceEntry(descriptor, descriptor.CreateInstance(context));
        return entry;
    }

    /// <summary>Po LOAD_DEFAULTS: szuka węzła pod dotychczasowym i domyślnym adresem, proponuje przełączenie karty.</summary>
    private async Task<bool> FollowAfterDefaultsAsync(DeviceEntry entry, string? uidHex)
    {
        var oldAddress = entry.Instance.NodeId;
        if (oldAddress == entry.Descriptor.DefaultNodeId) return false;

        var found = await NodeFinder.FindAsync(Bus, uidHex is null ? null : Convert.FromHexString(uidHex),
            entry.Descriptor.DeviceType, [oldAddress, entry.Descriptor.DefaultNodeId], TimeSpan.FromSeconds(3));
        if (found is null)
        {
            MessageBox.Show($"Po przywróceniu wartości domyślnych węzeł nie odpowiada ani pod 0x{oldAddress:X2}, " +
                $"ani pod 0x{entry.Descriptor.DefaultNodeId:X2}.", "Wartości domyślne", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return found.Address != oldAddress && OfferAddressSwitch(entry.Descriptor, oldAddress, found);
    }

    /// <summary>
    /// Proponuje przestawienie karty urządzenia ze starego adresu na ten, pod którym węzeł został
    /// znaleziony. Zwraca <c>true</c>, gdy karta została przełączona.
    /// </summary>
    public bool OfferAddressSwitch(IDeviceModuleDescriptor descriptor, byte oldAddress, FoundNode found)
    {
        var entry = Devices.FirstOrDefault(d => d.Descriptor == descriptor && d.Instance.NodeId == oldAddress);
        if (entry is null) return false;

        var certainty = found.Match == NodeMatch.ByUid
            ? "Numer UID potwierdza, że to ten sam egzemplarz."
            : "UID nie był wcześniej znany — zgadza się tylko typ urządzenia.";
        var where = $"Węzeł „{entry.Instance.InstanceName}” odpowiada teraz pod adresem 0x{found.Address:X2} (poprzednio 0x{oldAddress:X2}).\n{certainty}";

        if (Devices.Any(d => d != entry && d.Instance.NodeId == found.Address))
        {
            MessageBox.Show($"{where}\n\nInna karta używa już tego adresu, więc ta pozostaje bez zmian.",
                "Zmiana adresu węzła", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (MessageBox.Show($"{where}\n\nPrzełączyć kartę na nowy adres? Trwające nagrywanie CSV zostanie zakończone.",
                "Zmiana adresu węzła", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;

        var index = Devices.IndexOf(entry);
        if (index < 0) return false; // kartę zamknięto, gdy pytanie było otwarte
        entry.Instance.Dispose();
        var replacement = CreateEntry(descriptor, found.Address, entry.Instance.InstanceName);
        Devices[index] = replacement;
        SelectedTabItem = replacement;
        SaveSettings();
        return true;
    }

    /// <summary>Kontekst dla narzędzia: wspólna magistrala i migawka dodanych urządzeń w chwili zapytania.</summary>
    public HubToolContext CreateToolContext(object? owner) => new()
    {
        Bus = Bus,
        GetDevices = () => Devices
            .Select(d => new HubToolDevice(d.Descriptor.ModuleId, d.Instance.NodeId, d.Instance.InstanceName))
            .ToList(),
        Owner = owner,
    };

    [RelayCommand]
    private void RemoveDevice(DeviceEntry? entry)
    {
        if (entry is null) return;
        RemoveDeviceInternal(entry);
        SaveSettings();
    }

    private void RemoveDeviceInternal(DeviceEntry entry)
    {
        Devices.Remove(entry);
        entry.Instance.Dispose();
    }

    private void SaveSettings()
    {
        AppSettingsService.Save(new AppSettings
        {
            TransportKind = SelectedTransportKind,
            Port = SelectedPort,
            Bitrate = SelectedBitrate,
            Devices = Devices.Select(d => new DeviceSettingsEntry
            {
                ModuleId = d.Descriptor.ModuleId,
                NodeId = d.Instance.NodeId,
                InstanceName = d.Instance.InstanceName,
            }).ToList(),
            TimeSyncPeriodSeconds = BusTime.PeriodSeconds,
            Theme = SelectedTheme,
        });
    }

    public void Dispose()
    {
        (Mcp as IDisposable)?.Dispose();
        foreach (var entry in Devices) entry.Instance.Dispose();
        BusTime.Dispose();
        Bus.Dispose();
    }
}
