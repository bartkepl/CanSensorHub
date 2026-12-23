using CanSensorHub.Core.Can;
using CanSensorHub.Core.Nodes;
using CanSensorHub.Core.Protocol;
using CanSensorHub.Modules.Mpswp.Protocol;

namespace CanSensorHub.Modules.Mpswp.Tests;

/// <summary>Kopia, szukanie i odtworzenie parametrów na magistrali symulowanej — przebieg jak przy aktualizacji 3.4 → 4.0.</summary>
public sealed class ParamBackupRestoreTests : IAsyncLifetime
{
    private const byte Address = 0x05;
    private const byte TempC0 = 0x71;
    private readonly CanBusService _bus = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "csh-" + Guid.NewGuid().ToString("N"));
    private MpswpSimulator _sim = null!;

    public async Task InitializeAsync()
    {
        await _bus.ConnectSimulatedAsync();
        _sim = new MpswpSimulator(_bus.SimulatedBus!, Address);
    }

    public Task DisposeAsync()
    {
        _sim.Dispose();
        _bus.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        return Task.CompletedTask;
    }

    private static ParamDescriptor Param(string name) => MpswpParams.All.Single(p => p.Name == name);

    private async Task<double> Read(byte node, string name)
    {
        using var link = new NodeLink(_bus, node);
        return await link.ReadParamAsync(Param(name));
    }

    /// <summary>Węzeł z własnymi ustawieniami i kalibracją, blokada kalibracji założona.</summary>
    private async Task<ParamBackup> ConfigureAndBackupAsync()
    {
        using var link = new NodeLink(_bus, Address);
        Assert.Equal(StatusCode.Ok, await link.WriteParamAsync(Param("TELEMETRY_PERIOD"), 5000));
        Assert.Equal(StatusCode.Ok, await link.WriteParamAsync(Param("CAL_LOCK"), 0));
        Assert.Equal(StatusCode.Ok, await link.WriteParamAsync(Param("CAL_TEMP_C0"), 0.3));
        Assert.Equal(StatusCode.Ok, await link.WriteParamAsync(Param("CAL_LOCK"), 1));
        return await ParamBackup.ReadAsync(link, "MPSWP", MpswpInfo.DeviceType, MpswpParams.All);
    }

    private Task LoadDefaultsAsync() =>
        _bus.SendAsync(EnvelopeCodec.BuildRequest(Address, (byte)UniversalOpcode.LoadDefaults, 0, [CommandGuard.LoadDefaults]));

    private Task<FoundNode?> FindAsync(byte[]? uid, int ms = 1000) =>
        NodeFinder.FindAsync(_bus, uid, MpswpInfo.DeviceType, [Address, MpswpNodes.Default], TimeSpan.FromMilliseconds(ms));

    [Fact]
    public async Task Kopia_pomija_parametry_ulotne_i_przechodzi_przez_plik_bez_zmian()
    {
        var backup = await ConfigureAndBackupAsync();
        Assert.Equal(MpswpParams.All.Count(p => p.Storage == ParamStorage.NonVolatile && !p.IsReadOnly), backup.Params.Count);
        Assert.DoesNotContain(backup.Params, p => p.Name == "AS_LCO_OUT");

        var loaded = ParamBackup.Load(backup.SaveTo(_dir));
        Assert.Equal(backup.Params, loaded.Params);
        Assert.Equal(backup with { Params = [] }, loaded with { Params = [] });
    }

    [Fact]
    public async Task Po_wartosciach_domyslnych_wezel_jest_znajdowany_po_UID_i_wraca_pod_stary_adres()
    {
        var backup = await ConfigureAndBackupAsync();
        await LoadDefaultsAsync();

        var found = await FindAsync(backup.UidBytes);
        Assert.NotNull(found);
        Assert.Equal((MpswpNodes.Default, NodeMatch.ByUid), (found.Address, found.Match));

        ParamRestorePlan plan;
        using (var link = new NodeLink(_bus, found.Address))
            plan = await ParamRestorePlan.BuildAsync(backup, link, MpswpParams.All);

        Assert.Empty(plan.Skipped);
        Assert.Equal(["TELEMETRY_PERIOD", "CAL_TEMP_C0", "NODE_ID"], plan.Items.Select(i => i.Param.Name).OrderBy(n => n == "NODE_ID" ? 2 : n == "CAL_TEMP_C0" ? 1 : 0));
        Assert.Equal("NODE_ID", plan.Items[^1].Param.Name);
        Assert.False(plan.Items.Single(i => i.Param.Id == TempC0).Selected);

        var result = await plan.ApplyAsync(_bus, found.Address);
        Assert.True(result.Ok);
        Assert.Equal(Address, result.FinalAddress);
        Assert.Equal(5000, await Read(Address, "TELEMETRY_PERIOD"));
        Assert.Equal(0, await Read(Address, "CAL_TEMP_C0")); // niezaznaczona kalibracja pozostaje domyślna
    }

    [Fact]
    public async Task Zaznaczona_kalibracja_jest_odtwarzana_a_blokada_wraca_na_miejsce()
    {
        var backup = await ConfigureAndBackupAsync();
        await LoadDefaultsAsync();
        using var link = new NodeLink(_bus, MpswpNodes.Default);
        var plan = await ParamRestorePlan.BuildAsync(backup, link, MpswpParams.All);
        foreach (var item in plan.Items) item.Selected = item.Kind == RestoreItemKind.Calibration;

        var result = await plan.ApplyAsync(_bus, MpswpNodes.Default);
        Assert.True(result.Ok);
        Assert.Equal(MpswpNodes.Default, result.FinalAddress);
        Assert.Equal(0.3, await Read(MpswpNodes.Default, "CAL_TEMP_C0"), 6);
        Assert.Equal(1, await Read(MpswpNodes.Default, "CAL_LOCK"));
    }

    [Fact]
    public async Task Zajety_adres_docelowy_blokuje_zmiane_adresu()
    {
        var backup = await ConfigureAndBackupAsync();
        await LoadDefaultsAsync();
        using var other = new MpswpSimulator(_bus.SimulatedBus!, Address);
        using var link = new NodeLink(_bus, MpswpNodes.Default);
        var plan = await ParamRestorePlan.BuildAsync(backup, link, MpswpParams.All);

        var result = await plan.ApplyAsync(_bus, MpswpNodes.Default);
        Assert.False(result.Ok);
        Assert.Equal(MpswpNodes.Default, result.FinalAddress);
        Assert.Equal(StatusCode.ErrBusy, result.Items.Single(i => i.Param.Name == "NODE_ID").Status);
        Assert.Equal(5000, await Read(MpswpNodes.Default, "TELEMETRY_PERIOD"));
    }

    [Fact]
    public async Task Inny_egzemplarz_pod_adresem_nie_jest_brany_za_szukany()
    {
        Assert.Null(await FindAsync(new byte[DeviceIdentity.UidLength], ms: 300));
        Assert.Equal(NodeMatch.ByDeviceType, (await FindAsync(null))!.Match);
    }

    [Fact]
    public async Task Parametr_o_innej_nazwie_typie_lub_spoza_zakresu_nie_jest_odtwarzany()
    {
        var backup = await ConfigureAndBackupAsync();
        ParamBackupEntry Entry(string name) => backup.Params.Single(p => p.Name == name);
        var changed = backup with
        {
            Params =
            [
                Entry("TELEMETRY_PERIOD") with { Name = "DAWNA_NAZWA" },
                Entry("MEASURE_PERIOD") with { Type = ParamValueType.U8, Raw = "05" },
                Entry("HEARTBEAT_PERIOD") with { Raw = "0100" },
            ],
        };
        using var link = new NodeLink(_bus, Address);
        var plan = await ParamRestorePlan.BuildAsync(changed, link, MpswpParams.All);
        Assert.Empty(plan.Items);
        Assert.Equal(3, plan.Skipped.Count);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("to nie jest json")]
    [InlineData("""{"Format":1,"ModuleId":"MPSWP","DeviceType":1,"NodeId":5,"Firmware":"3.4","SavedAt":"2026-12-23T10:00:00+00:00","Params":[{"Id":2,"Name":"TELEMETRY_PERIOD","Type":"U16","Raw":"D0","Value":2000}]}""")]
    public void Uszkodzony_plik_jest_odrzucany_przy_wczytaniu(string content)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "kopia.json");
        File.WriteAllText(path, content);
        Assert.Throws<InvalidDataException>(() => ParamBackup.Load(path));
    }
}
