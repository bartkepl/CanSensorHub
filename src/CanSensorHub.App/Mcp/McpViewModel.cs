using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CanSensorHub.App.Services;
using CanSensorHub.App.ViewModels;
using CanSensorHub.Core.Can;
using CanSensorHub.Core.Modules;
using CanSensorHub.Mcp;

namespace CanSensorHub.App.Mcp;

/// <summary>
/// Łączy serwer MCP z powłoką: daje mu magistralę i listę urządzeń, przechowuje ustawienia
/// i pokazuje operatorowi stan oraz wywołania. Pliki tego katalogu znikają z buildu przy WithMcp=false.
/// </summary>
public sealed partial class McpViewModel : ObservableObject, IMcpHost, IDisposable
{
    private const int MaxShownCalls = 200;

    private static readonly string SettingsPath = Path.Combine(AppSettingsService.DataDirectory, "mcp.json");
    public static string LogPath { get; } = Path.Combine(AppSettingsService.DataDirectory, "mcp-dziennik.log");

    private readonly MainViewModel _shell;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly McpSettings _settings = McpSettings.Load(SettingsPath);
    private readonly McpCallLog _log = new(LogPath);
    private readonly HubMcpServer _server;

    public ObservableCollection<McpCall> Calls { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleLabel), nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(CopyCommandCommand))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleCommand))]
    private bool _isBusy;

    [ObservableProperty] private string _portText;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _error = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private McpCall? _lastCall;

    public string ToggleLabel => IsRunning ? "Wyłącz serwer" : "Włącz serwer";

    /// <summary>Tekst na pasku stanu okna głównego.</summary>
    public string StatusText => !IsRunning
        ? "MCP: wyłączony"
        : LastCall is null
            ? $"MCP: włączony, port {_server.Port}"
            : $"MCP: włączony, port {_server.Port} · {LastCall.Time:HH:mm:ss} {LastCall.Tool}{(LastCall.Ok ? "" : " (błąd)")}";

    /// <summary>Polecenie dla klienta; okno pokazuje je bez tokenu, schowek dostaje pełne.</summary>
    public string ShownCommand => ClientCommand("<token>");

    private string ClientCommand(string token) =>
        $"claude mcp add --transport http cansensorhub {HubMcpServer.UrlFor(_settings.Port)} --header \"Authorization: Bearer {token}\"";

    public McpViewModel(MainViewModel shell)
    {
        _shell = shell;
        _portText = _settings.Port.ToString();
        _server = new HubMcpServer(this, _log);
        _log.Added += OnCall;
        if (_settings.Enabled) _ = StartAsync();
    }

    // --- IMcpHost --------------------------------------------------------------------------------

    CanBusService IMcpHost.Bus => _shell.Bus;
    IReadOnlyList<IDeviceModuleDescriptor> IMcpHost.Modules => _shell.Registry.Modules;

    async Task<IReadOnlyList<McpDevice>> IMcpHost.GetDevicesAsync() =>
        await _dispatcher.InvokeAsync(() => _shell.Devices.Select(d => new McpDevice(d.Descriptor, d.Instance)).ToList());

    // --- polecenia -------------------------------------------------------------------------------

    private bool CanToggle() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanToggle))]
    private async Task Toggle()
    {
        Message = Error = "";
        if (IsRunning)
        {
            IsBusy = true;
            await Task.Run(_server.StopAsync);
            IsRunning = false;
            IsBusy = false;
        }
        else
        {
            if (!int.TryParse(PortText, out var port) || port is < 1024 or > 65535)
            {
                Error = "Port musi być liczbą z zakresu 1024–65535.";
                return;
            }
            _settings.Port = port;
            OnPropertyChanged(nameof(ShownCommand));
            await StartAsync();
            if (!IsRunning) return; // nieudane włączenie nie zmienia zapisanego wyboru
        }
        _settings.Enabled = IsRunning;
        Save();
    }

    private async Task StartAsync()
    {
        IsBusy = true;
        try
        {
            await Task.Run(() => _server.StartAsync(_settings.Port, _settings.Token));
            LastCall = null;
            IsRunning = true;
        }
        catch (Exception ex)
        {
            Error = $"Nie udało się włączyć serwera na porcie {_settings.Port}: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void CopyCommand()
    {
        Error = "";
        try
        {
            // Bez zapisu token zmieniłby się po ponownym uruchomieniu, a skopiowane polecenie przestałoby działać.
            Save();
            Clipboard.SetText(ClientCommand(_settings.Token));
            Message = "Skopiowano polecenie z tokenem. Wykonaj je w terminalu, w katalogu projektu.";
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            Error = $"Schowek jest niedostępny: {ex.Message}";
        }
    }

    [RelayCommand]
    private void NewToken()
    {
        Error = "";
        _settings.Token = McpSettings.NewToken();
        _server.SetToken(_settings.Token);
        Message = "Poprzedni token już nie działa. Dodaj serwer w kliencie ponownie, z nowym poleceniem.";
        Save();
    }

    [RelayCommand]
    private void OpenLog()
    {
        Error = "";
        try
        {
            if (File.Exists(LogPath)) Process.Start(new ProcessStartInfo("notepad.exe", $"\"{LogPath}\""));
            else Message = "Dziennik jest jeszcze pusty.";
        }
        catch (Win32Exception ex)
        {
            Error = $"Nie udało się otworzyć dziennika: {ex.Message}";
        }
    }

    private void Save()
    {
        try { _settings.Save(SettingsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"Nie zapisano ustawień serwera: {ex.Message}";
        }
    }

    private void OnCall(McpCall call) => _dispatcher.BeginInvoke(() =>
    {
        Calls.Insert(0, call);
        if (Calls.Count > MaxShownCalls) Calls.RemoveAt(Calls.Count - 1);
        LastCall = call;
        if (_log.FileError is { } problem) Error = $"Dziennik nie jest zapisywany do pliku: {problem}";
    });

    public void Dispose()
    {
        _log.Added -= OnCall;
        // Poza wątkiem interfejsu: trwające narzędzie może czekać na odpowiedź dyspozytora.
        Task.Run(_server.StopAsync).Wait(TimeSpan.FromSeconds(3));
    }
}
