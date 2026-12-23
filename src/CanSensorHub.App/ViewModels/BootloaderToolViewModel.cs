using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CanSensorHub.Core.Bootloader;
using CanSensorHub.Core.Can;
using CanSensorHub.Core.Modules;
using CanSensorHub.Core.Nodes;
using CanSensorHub.Core.Protocol;
using CanSensorHub.App.Services;
using Microsoft.Win32;

namespace CanSensorHub.App.ViewModels;

/// <summary>
/// Shell-level firmware flashing tool, shared by every module instead of duplicated per-device: the
/// CAN bootloader protocol (HELLO/ERASE/PROG/VERIFY/GO) is byte-for-byte identical between
/// MPCC_BL and MPSWP_BL (a deliberate 1:1 port — see each firmware's PROTOCOL.md), so one implementation
/// parameterized by the selected module's <see cref="IDeviceModuleDescriptor.BootloaderNodeId"/> and
/// <see cref="IDeviceModuleDescriptor.EnterBootloaderOpcode"/> covers both. Mirrors the reference Python
/// apps' Bootloader tab: one combined "Programuj" sequence (ENTER → wait → HELLO → [ERASE] → program →
/// VERIFY → [GO]) gated by checkboxes, plus a running log — rather than separate buttons per step.
/// </summary>
public partial class BootloaderToolViewModel : ObservableObject
{
    private readonly CanBusService _bus;
    private readonly ModuleRegistry _registry;
    private readonly Func<IDeviceModuleDescriptor, byte, FoundNode, bool> _offerAddressSwitch;

    /// <summary>Prośba o pokazanie okna odtwarzania (modalnie); okno jest po stronie widoku.</summary>
    public event Action<RestoreParamsViewModel>? RestoreRequested;

    public IReadOnlyList<IDeviceModuleDescriptor> Modules { get; }
    public ObservableCollection<string> LogLines { get; } = [];

    [ObservableProperty] private IDeviceModuleDescriptor? _selectedModule;
    [ObservableProperty] private string _appNodeIdText = "";
    [ObservableProperty] private string? _firmwareFilePath;
    [ObservableProperty] private double _flashProgress;
    [ObservableProperty] private bool _isFlashing;
    [ObservableProperty] private bool _backupParams = true;
    [ObservableProperty] private bool _enterBootloader = true;
    [ObservableProperty] private bool _eraseBeforeProgram = true;
    [ObservableProperty] private bool _goAfterProgram = true;

    public BootloaderToolViewModel(CanBusService bus, ModuleRegistry registry, Func<IDeviceModuleDescriptor, byte, FoundNode, bool> offerAddressSwitch)
    {
        _bus = bus;
        _registry = registry;
        _offerAddressSwitch = offerAddressSwitch;
        Modules = registry.Modules;
        SelectedModule = Modules.FirstOrDefault();
        Log("Gotowy.");
    }

    partial void OnSelectedModuleChanged(IDeviceModuleDescriptor? value)
    {
        if (value is not null) AppNodeIdText = $"0x{value.DefaultNodeId:X2}";
    }

    [RelayCommand]
    private void BrowseFirmwareFile()
    {
        var dlg = new OpenFileDialog { Filter = "Obrazy firmware (*.bin;*.hex)|*.bin;*.hex|Wszystkie pliki (*.*)|*.*" };
        if (dlg.ShowDialog() == true) FirmwareFilePath = dlg.FileName;
    }

    [RelayCommand]
    private void RestoreParams() => RestoreRequested?.Invoke(new RestoreParamsViewModel(_bus, _registry, AppNodeIdText));

    [RelayCommand]
    private async Task ProgramViaCan()
    {
        if (SelectedModule is null) { Log("Wybierz typ modułu."); return; }
        if (!_bus.IsConnected) { Log("Brak połączenia CAN — połącz się w oknie głównym (pasek u góry)."); return; }
        if (!ValidateFirmwareFile()) return;
        if (EnterBootloader && !TryParseNodeId(out _)) return;

        await RunProgramSequenceAsync(() => new BlCanLink(_bus, SelectedModule.BootloaderNodeId), sendEnter: EnterBootloader);
    }

    private async Task RunProgramSequenceAsync(Func<IBlLink> linkFactory, bool sendEnter)
    {
        IsFlashing = true;
        FlashProgress = 0;
        LogLines.Clear();
        IDisposable? reservation = null;
        try
        {
            reservation = _bus.Reserve("wgrywanie firmware");
            var image = FirmwareImage.LoadFromFile(FirmwareFilePath!);
            var module = SelectedModule;
            byte appNodeId = 0;
            var appWasRunning = sendEnter && module is not null && TryParseNodeId(out appNodeId);
            byte[]? uid = null;
            string? backupPath = null;

            if (appWasRunning)
            {
                // UID jest potrzebny także bez kopii: po nim rozpoznawany jest węzeł, który wrócił pod inny adres.
                uid = (await NodeFinder.ProbeAsync(_bus, appNodeId))?.Uid;
                if (BackupParams)
                {
                    backupPath = await TryBackupAsync(module!, appNodeId);
                    if (backupPath is null && MessageBox.Show(
                            "Nie udało się zapisać kopii parametrów węzła. Jeśli nowy obraz ma inny zestaw parametrów, " +
                            "węzeł wystartuje z wartościami domyślnymi, a obecnych ustawień nie będzie z czego odtworzyć.\n\nWgrać mimo to?",
                            "Kopia parametrów", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        Log("PRZERWANO przed wgraniem. Węzeł nie został zmieniony.");
                        return;
                    }
                }
            }
            else if (BackupParams)
            {
                Log("kopia parametrów pominięta: aplikacja węzła nie pracuje (bez ENTER_BOOTLOADER).");
            }

            if (appWasRunning)
            {
                Log("ENTER_BOOTLOADER -> aplikacja...");
                var frame = EnvelopeCodec.BuildRequest(appNodeId, module!.EnterBootloaderOpcode, 0,
                    [CommandGuard.EnterBootloader]);
                await _bus.SendAsync(frame);
                await Task.Delay(300); // daj węzłowi czas na odłożony reset i start bootloadera
            }

            using var link = linkFactory();
            var flasher = new BootloaderFlasher(link);

            Log("oczekiwanie na bootloader...");
            var hello = await flasher.WaitForBootloaderAsync(TimeSpan.FromSeconds(6), CancellationToken.None);
            Log($"BL v{hello.VersionText}, app_valid={hello.AppValid}, block={hello.BlockSize} B");

            // Typ urządzenia zgłaszany jest dopiero od wersji 1.1 bootloadera. Wersja 1.0 pracuje
            // w module zalanym i takiej informacji nie podaje — kontrola jest wtedy pomijana,
            // a odpowiedzialność za wybór obrazu spoczywa na operatorze.
            if (hello.DeviceType is { } reportedType && SelectedModule is not null)
            {
                Log($"typ urządzenia zgłoszony przez bootloader: 0x{reportedType:X4}");
                if (reportedType != SelectedModule.DeviceType)
                {
                    Log($"PRZERWANO: obraz przeznaczony dla 0x{SelectedModule.DeviceType:X4}, " +
                        $"a węzeł zgłasza 0x{reportedType:X4}. Pamięć nie została naruszona.");
                    return;
                }
            }
            else if (hello.VersionMinor == 0)
            {
                Log("bootloader 1.0 nie zgłasza typu urządzenia — sprawdź samodzielnie, " +
                    "czy obraz odpowiada węzłowi.");
            }

            Log($"obraz {image.Data.Length} B, CRC32 0x{image.Crc32Value:X8}");

            if (EraseBeforeProgram)
            {
                Log("kasowanie slotu aplikacji...");
                await flasher.EraseAsync(CancellationToken.None);
            }

            var startedAt = DateTime.UtcNow;
            // Logs every block's progress line (including SEQ/CRC retry diagnostics) — previously this
            // only updated the percentage, so a block silently retrying never showed up anywhere.
            var progress = new Progress<BlFlashProgress>(p =>
            {
                FlashProgress = p.Fraction * 100.0;
                Log(p.Message);
            });
            await flasher.ProgramAsync(image, hello.BlockSize, progress, CancellationToken.None);
            var seconds = Math.Max((DateTime.UtcNow - startedAt).TotalSeconds, 0.001);
            Log($"zapisano {image.Data.Length} B w {seconds:F1}s ({image.Data.Length / seconds / 1024:F1} KB/s)");

            Log("weryfikacja CRC...");
            await flasher.VerifyAsync((uint)image.Data.Length, image.Crc32Value, CancellationToken.None);
            Log("VERIFY OK");

            if (GoAfterProgram)
            {
                Log("skok do aplikacji (GO)...");
                await flasher.GoAsync(CancellationToken.None);
            }

            Log("OK: aplikacja wgrana i zweryfikowana.");

            reservation.Dispose(); // węzeł pracuje; dalej są tylko zwykłe zapytania i ewentualne okno
            if (GoAfterProgram && appWasRunning)
                await FindAfterFlashAsync(module!, appNodeId, uid, backupPath);
        }
        catch (Exception ex)
        {
            Log($"BŁĄD: {ex.Message}");
        }
        finally
        {
            reservation?.Dispose();
            IsFlashing = false;
        }
    }

    /// <summary>Zapisuje parametry pracującego węzła do pliku; <c>null</c>, gdy się nie udało (powód w logu).</summary>
    private async Task<string?> TryBackupAsync(IDeviceModuleDescriptor module, byte nodeId)
    {
        Log("kopia parametrów węzła...");
        try
        {
            using var link = new NodeLink(_bus, nodeId);
            var backup = await ParamBackup.ReadAsync(link, module.ModuleId, module.DeviceType, module.Parameters);
            var path = backup.SaveTo(AppSettingsService.BackupDirectory);
            Log($"zapisano {backup.Params.Count} parametrów (firmware {backup.Firmware}): {path}");
            return path;
        }
        catch (Exception ex) when (ex is NodeRequestException or IOException or UnauthorizedAccessException)
        {
            Log($"kopia nieudana: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Po starcie nowego obrazu węzeł może pracować z parametrami domyślnymi, także z domyślnym adresem
    /// (inna liczba parametrów unieważnia zapisaną konfigurację). Szukany jest więc pod oboma adresami.
    /// </summary>
    private async Task FindAfterFlashAsync(IDeviceModuleDescriptor module, byte oldAddress, byte[]? uid, string? backupPath)
    {
        Log("szukanie węzła po starcie aplikacji...");
        var found = await NodeFinder.FindAsync(_bus, uid, module.DeviceType, [oldAddress, module.DefaultNodeId], TimeSpan.FromSeconds(10));
        if (found is null)
        {
            Log($"węzeł nie odpowiada pod 0x{oldAddress:X2} ani 0x{module.DefaultNodeId:X2}. Obraz jest wgrany i zweryfikowany — sprawdź zasilanie i adres.");
            return;
        }

        var id = found.Identity;
        Log($"węzeł odpowiada pod 0x{found.Address:X2}, firmware {id.FwMajor}.{id.FwMinor}" + (id.BuildRevision is { } b ? $" build {b}" : ""));
        AppNodeIdText = $"0x{found.Address:X2}";
        if (backupPath is not null && await HasDifferencesAsync(module, found.Address, backupPath))
        {
            Log("parametry węzła różnią się od kopii — otwieram okno odtwarzania.");
            var restore = new RestoreParamsViewModel(_bus, _registry, AppNodeIdText);
            _ = restore.LoadAsync(backupPath);
            RestoreRequested?.Invoke(restore);
            if (restore.FinalAddress is { } address)
            {
                // Odtworzenie mogło przywrócić dawny adres — wtedy karta urządzenia jest już właściwa.
                found = found with { Address = address };
                AppNodeIdText = $"0x{address:X2}";
                Log($"parametry odtworzone, węzeł pod 0x{address:X2}.");
            }
        }
        if (found.Address != oldAddress) _offerAddressSwitch(module, oldAddress, found);
    }

    private async Task<bool> HasDifferencesAsync(IDeviceModuleDescriptor module, byte address, string backupPath)
    {
        try
        {
            using var link = new NodeLink(_bus, address);
            var plan = await ParamRestorePlan.BuildAsync(ParamBackup.Load(backupPath), link, module.Parameters);
            if (plan.Items.Count == 0) Log("parametry bez zmian względem kopii.");
            foreach (var skipped in plan.Skipped) Log($"   {skipped.Entry.Name}: {skipped.Reason}");
            return plan.Items.Count > 0;
        }
        catch (Exception ex) when (ex is NodeRequestException or InvalidDataException or IOException)
        {
            Log($"nie udało się porównać parametrów z kopią: {ex.Message}");
            return false;
        }
    }

    private bool ValidateFirmwareFile()
    {
        if (!string.IsNullOrWhiteSpace(FirmwareFilePath) && File.Exists(FirmwareFilePath)) return true;
        MessageBox.Show("Wybierz plik obrazu firmware (.bin lub .hex).", "Bootloader", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private bool TryParseNodeId(out byte nodeId)
    {
        var text = AppNodeIdText.Trim();
        var ok = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out nodeId)
            : byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out nodeId);
        if (!ok) Log("Nieprawidłowy adres węzła aplikacji (NODE_ID).");
        return ok;
    }

    private void Log(string message) => LogLines.Add(message);
}
