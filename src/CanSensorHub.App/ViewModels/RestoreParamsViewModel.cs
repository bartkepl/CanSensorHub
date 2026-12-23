using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CanSensorHub.App.Services;
using CanSensorHub.Core.Can;
using CanSensorHub.Core.Modules;
using CanSensorHub.Core.Nodes;
using CanSensorHub.Core.Protocol;
using Microsoft.Win32;

namespace CanSensorHub.App.ViewModels;

/// <summary>Jedna różnica między kopią a węzłem na liście okna odtwarzania.</summary>
public sealed partial class RestoreRowVm(RestoreItem item, Action selectionChanged) : ObservableObject
{
    public RestoreItem Item { get; } = item;
    public string Name => Item.Param.Name;
    public string Description => Item.Param.Description;
    public string CurrentText => Format(Item.Param, Item.CurrentValue);
    public string SavedText => Format(Item.Param, Item.SavedValue);
    public string KindText => Item.Kind switch
    {
        RestoreItemKind.Calibration => "Kalibracja",
        RestoreItemKind.NodeAddress => "Adres (na końcu)",
        _ => "Ustawienie",
    };

    public bool IsSelected
    {
        get => Item.Selected;
        set
        {
            if (Item.Selected == value) return;
            Item.Selected = value;
            OnPropertyChanged();
            selectionChanged();
        }
    }

    internal static string Format(ParamDescriptor p, double value)
    {
        if (p.Options?.FirstOrDefault(o => o.Value == (int)value) is { Label: { } label }) return label;
        if (p.Control == ParamControlKind.Checkbox) return value != 0 ? "włączone" : "wyłączone";
        if (p.DisplayHex) return $"0x{(int)value:X2}";
        if (p.DisplayAsUnixDate)
            return value == 0 ? "brak" : DateTimeOffset.FromUnixTimeSeconds((long)value).ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        // G7 zamiast stałej liczby miejsc: współczynniki rzędu 1e-6 wyglądałyby na niezmienione.
        var text = p.Type == ParamValueType.F32 ? value.ToString("G7", CultureInfo.CurrentCulture) : value.ToString("F0", CultureInfo.CurrentCulture);
        return p.Unit is "-" or "" or "0/1" ? text : $"{text} {p.Unit}";
    }
}

/// <summary>Okno „Odtwórz parametry z kopii”: lista różnic do zatwierdzenia i ich zapis do węzła.</summary>
public sealed partial class RestoreParamsViewModel : ObservableObject
{
    private readonly CanBusService _bus;
    private readonly ModuleRegistry _registry;
    private IDeviceModuleDescriptor? _module;
    private ParamBackup? _backup;
    private ParamRestorePlan? _plan;

    public ObservableCollection<RestoreRowVm> Rows { get; } = [];

    [ObservableProperty] private string _nodeIdText;
    [ObservableProperty] private string _backupText = "Wybierz plik kopii.";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _skippedText = "";
    [ObservableProperty] private string? _warning;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _success;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _applyLabel = "Zapisz do węzła";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(CompareCommand), nameof(BrowseCommand))]
    private bool _isBusy;

    /// <summary>Adres, pod którym węzeł odpowiada po ostatnim zapisie; <c>null</c>, gdy nic nie zapisano albo węzeł zniknął.</summary>
    public byte? FinalAddress { get; private set; }

    public RestoreParamsViewModel(CanBusService bus, ModuleRegistry registry, string nodeIdText)
    {
        _bus = bus;
        _registry = registry;
        _nodeIdText = nodeIdText;
    }

    private bool IsIdle => !IsBusy;
    private bool CanCompare => !IsBusy && _backup is not null;
    private bool CanApply => !IsBusy && Rows.Any(r => r.IsSelected);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task Browse()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Kopie parametrów (*.json)|*.json|Wszystkie pliki (*.*)|*.*",
            InitialDirectory = Directory.Exists(AppSettingsService.BackupDirectory) ? AppSettingsService.BackupDirectory : "",
        };
        if (dlg.ShowDialog() == true) await LoadAsync(dlg.FileName);
    }

    public async Task LoadAsync(string path)
    {
        ClearPlan();
        Success = Error = null;
        _backup = null;
        CompareCommand.NotifyCanExecuteChanged();
        try
        {
            var backup = ParamBackup.Load(path);
            _module = _registry.Find(backup.ModuleId) ?? throw new InvalidDataException($"Kopia dotyczy nieznanego modułu {backup.ModuleId}.");
            _backup = backup;
            BackupText = $"{backup.ModuleId}, adres 0x{backup.NodeId:X2}, firmware {backup.Firmware}, " +
                $"{backup.SavedAt.LocalDateTime:yyyy-MM-dd HH:mm}, UID {backup.Uid ?? "nieznany"}";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            BackupText = "Wybierz plik kopii.";
            Error = ex.Message;
            return;
        }
        await Compare();
    }

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task Compare()
    {
        Success = Error = null;
        await CompareCoreAsync();
    }

    private async Task CompareCoreAsync()
    {
        ClearPlan();
        if (_backup is null || _module is null) return;
        if (!TryParseNodeId(out var node)) { Error = "Podaj adres węzła 1..254 (np. 0x05)."; return; }
        if (!_bus.IsConnected) { Error = "Brak połączenia CAN — połącz się w oknie głównym."; return; }

        IsBusy = true;
        try
        {
            using var link = new NodeLink(_bus, node);
            var identity = await link.GetInfoAsync();
            if (identity.DeviceType is { } type && type != _backup.DeviceType)
            {
                Error = $"Pod adresem 0x{node:X2} pracuje urządzenie innego typu (0x{type:X4}). Kopia dotyczy {_backup.ModuleId}.";
                return;
            }
            if (_backup.Uid is not null && identity.UidHex != _backup.Uid)
                Warning = $"To inny egzemplarz niż ten z kopii (UID {identity.UidHex ?? "nieznany"}). Jego współczynników kalibracji nie należy przenosić.";

            _plan = await ParamRestorePlan.BuildAsync(_backup, link, _module.Parameters);
            foreach (var item in _plan.Items) Rows.Add(new RestoreRowVm(item, UpdateSelection));
            Summary = Rows.Count == 0 ? "Węzeł ma te same wartości co kopia." : $"Różnice: {Rows.Count}";
            SkippedText = _plan.Skipped.Count == 0 ? "" : "Nie da się odtworzyć: " + string.Join("; ", _plan.Skipped.Select(s => $"{s.Entry.Name} ({s.Reason})"));
        }
        catch (Exception ex) when (ex is NodeRequestException or InvalidOperationException)
        {
            ClearPlan();
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
            UpdateSelection();
        }
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task Apply()
    {
        if (_plan is null || !TryParseNodeId(out var node)) return;
        Success = Error = null;
        Progress = 0;
        IsBusy = true;
        try
        {
            var result = await _plan.ApplyAsync(_bus, node, new Progress<double>(p => Progress = p * 100));
            FinalAddress = result.FinalAddress;
            var written = result.Items.Count(i => i.Ok);
            var refused = result.Items.Where(i => !i.Ok).Select(i =>
                i.Param.Id == UniversalParam.NodeId && i.Status == StatusCode.ErrBusy
                    ? "NODE_ID (pod docelowym adresem pracuje inny węzeł)"
                    : $"{i.Param.Name} ({i.Status})").ToList();

            if (result.FinalAddress is { } address)
            {
                NodeIdText = $"0x{address:X2}";
                if (written > 0) Success = $"Zapisano parametry: {written}. Węzeł odpowiada pod 0x{address:X2}.";
            }
            else
            {
                Error = "Po zmianie adresu węzeł nie odpowiada ani pod starym, ani pod nowym adresem.";
            }
            if (refused.Count > 0) Error = $"Nie zapisano: {string.Join(", ", refused)}.";
        }
        catch (Exception ex) when (ex is NodeRequestException or InvalidOperationException)
        {
            Error = $"Zapis przerwany, część parametrów mogła zostać zmieniona: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
        // Odświeżona lista pokazuje to, co naprawdę zostało różne; komunikat o wyniku zapisu ma pozostać.
        var error = Error;
        await CompareCoreAsync();
        Error = error ?? Error;
    }

    private void ClearPlan()
    {
        _plan = null;
        Rows.Clear();
        Summary = SkippedText = "";
        Warning = null;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var n = Rows.Count(r => r.IsSelected);
        ApplyLabel = n == 0 ? "Zapisz do węzła" : $"Zapisz do węzła ({n})";
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private bool TryParseNodeId(out byte nodeId)
    {
        var text = NodeIdText.Trim();
        var ok = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out nodeId)
            : byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out nodeId);
        return ok && nodeId is not (0 or 0xFF);
    }

    /// <summary>Zmiana adresu unieważnia listę: porównano ją z innym węzłem.</summary>
    partial void OnNodeIdTextChanged(string value) => ClearPlan();
}
