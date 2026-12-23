using CanSensorHub.Core.Can;
using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Core.Nodes;

public enum RestoreItemKind
{
    /// <summary>Zwykły parametr — domyślnie zaznaczony.</summary>
    Normal,
    /// <summary>Kalibracja: po zmianie firmware tory mogą liczyć inaczej, więc domyślnie niezaznaczona.</summary>
    Calibration,
    /// <summary>Adres węzła — zapisywany jako ostatni.</summary>
    NodeAddress,
}

/// <summary>Różnica między kopią a węzłem. <see cref="Selected"/> ustawia operator.</summary>
public sealed class RestoreItem
{
    public required ParamDescriptor Param { get; init; }
    public required byte[] Saved { get; init; }
    public required byte[] Current { get; init; }
    public required RestoreItemKind Kind { get; init; }
    public bool Selected { get; set; }

    public double SavedValue => ParamCodec.Decode(Param.Type, Saved);
    public double CurrentValue => ParamCodec.Decode(Param.Type, Current);
}

/// <summary>Parametr z kopii, którego nie da się odtworzyć, wraz z powodem.</summary>
public sealed record RestoreSkipped(ParamBackupEntry Entry, string Reason);

public sealed record RestoreItemResult(ParamDescriptor Param, StatusCode Status)
{
    public bool Ok => Status == StatusCode.Ok;
}

/// <summary>Wynik odtworzenia. <see cref="FinalAddress"/> — adres, pod którym węzeł odpowiada po zakończeniu; <c>null</c>, gdy po zmianie adresu nie został odnaleziony.</summary>
public sealed record RestoreResult(IReadOnlyList<RestoreItemResult> Items, byte? FinalAddress)
{
    public bool Ok => FinalAddress is not null && Items.All(i => i.Ok);
}

/// <summary>Plan odtworzenia parametrów z kopii: lista różnic do zatwierdzenia i ich zapis we właściwej kolejności.</summary>
public sealed class ParamRestorePlan
{
    public required ParamBackup Backup { get; init; }
    public required IReadOnlyList<RestoreItem> Items { get; init; }
    public required IReadOnlyList<RestoreSkipped> Skipped { get; init; }

    /// <summary>Porównuje kopię z bieżącymi wartościami węzła. Parametry o tej samej wartości nie trafiają do planu.</summary>
    public static async Task<ParamRestorePlan> BuildAsync(ParamBackup backup, NodeLink link,
        IReadOnlyList<ParamDescriptor> registry, CancellationToken ct = default)
    {
        var known = registry.ToDictionary(p => p.Id);
        var items = new List<RestoreItem>();
        var skipped = new List<RestoreSkipped>();

        foreach (var entry in backup.Params)
        {
            // Numer parametru mógł zostać użyty ponownie w innym znaczeniu, stąd porównanie także nazwy i typu.
            if (!known.TryGetValue(entry.Id, out var p) || p.IsReadOnly || p.Name != entry.Name)
            {
                skipped.Add(new RestoreSkipped(entry, "firmware węzła nie ma już tego parametru"));
                continue;
            }
            if (p.Type != entry.Type)
            {
                skipped.Add(new RestoreSkipped(entry, $"zmienił się typ: {entry.Type} → {p.Type}"));
                continue;
            }

            byte[] current;
            try
            {
                current = await link.ReadParamRawAsync(p.Id, p.Type, p.Name, ct).ConfigureAwait(false);
            }
            catch (NodeRequestException ex) when (ex.Status is StatusCode.ErrBadParam)
            {
                skipped.Add(new RestoreSkipped(entry, "węzeł nie obsługuje tego parametru"));
                continue;
            }
            if (current.AsSpan().SequenceEqual(entry.RawBytes)) continue;

            var value = ParamCodec.Decode(p.Type, entry.RawBytes);
            if (!(value >= Bound(p, p.Min) && value <= Bound(p, p.Max)))
            {
                skipped.Add(new RestoreSkipped(entry, $"wartość {value} spoza zakresu {p.Min}…{p.Max}"));
                continue;
            }

            var kind = p.Id == UniversalParam.NodeId ? RestoreItemKind.NodeAddress
                : p.Calibration ? RestoreItemKind.Calibration
                : RestoreItemKind.Normal;
            items.Add(new RestoreItem
            {
                Param = p, Saved = entry.RawBytes, Current = current, Kind = kind,
                Selected = kind != RestoreItemKind.Calibration,
            });
        }

        return new ParamRestorePlan
        {
            Backup = backup,
            Items = items.OrderBy(i => i.Kind == RestoreItemKind.NodeAddress).ToList(),
            Skipped = skipped,
        };
    }

    /// <summary>Granica w precyzji typu parametru: 0,001 zapisane jako f32 jest minimalnie większe od 0,001 w double.</summary>
    private static double Bound(ParamDescriptor p, double bound) => p.Type == ParamValueType.F32 ? (float)bound : bound;

    /// <summary>
    /// Zapisuje zaznaczone pozycje: zwykłe parametry, potem kalibrację (z czasowym zdjęciem CAL_LOCK),
    /// następnie CAL_LOCK i SAVE_CONFIG, a na końcu adres. Adres jest ostatni, bo węzeł zmienia go
    /// natychmiast i dalsze zapisy trafiałyby w próżnię; po zmianie konfiguracja jest zapisywana jeszcze raz,
    /// już pod nowym adresem.
    /// </summary>
    /// <remarks>Odmowa zapisu pojedynczego parametru nie przerywa pracy — trafia do wyniku. Brak odpowiedzi przerywa ją wyjątkiem.</remarks>
    public async Task<RestoreResult> ApplyAsync(CanBusService bus, byte nodeId, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var selected = Items.Where(i => i.Selected).ToList();
        var address = selected.FirstOrDefault(i => i.Kind == RestoreItemKind.NodeAddress);
        var calLock = selected.FirstOrDefault(i => i.Param.Id == UniversalParam.CalLock);
        var calibration = selected.Where(i => i.Kind == RestoreItemKind.Calibration).ToList();
        var normal = selected.Where(i => i.Kind == RestoreItemKind.Normal && i != calLock).ToList();
        var results = new List<RestoreItemResult>();

        using var link = new NodeLink(bus, nodeId);

        async Task Write(RestoreItem item)
        {
            results.Add(new RestoreItemResult(item.Param, await link.WriteParamRawAsync(item.Param.Id, item.Saved, ct).ConfigureAwait(false)));
            progress?.Report((double)results.Count / selected.Count);
        }

        foreach (var item in normal) await Write(item).ConfigureAwait(false);

        if (calibration.Count > 0)
        {
            var previous = await link.ReadParamRawAsync(UniversalParam.CalLock, ParamValueType.U8, "CAL_LOCK", ct).ConfigureAwait(false);
            await link.WriteParamRawAsync(UniversalParam.CalLock, [0], ct).ConfigureAwait(false);
            try
            {
                foreach (var item in calibration) await Write(item).ConfigureAwait(false);
            }
            finally
            {
                // Także po anulowaniu: węzeł nie może zostać z otwartą blokadą kalibracji.
                await link.WriteParamRawAsync(UniversalParam.CalLock, previous, CancellationToken.None).ConfigureAwait(false);
            }
        }
        if (calLock is not null) await Write(calLock).ConfigureAwait(false);
        if (results.Any(r => r.Ok)) await link.SaveConfigAsync(ct).ConfigureAwait(false);

        if (address is null) return new RestoreResult(results, nodeId);

        // Przed zmianą adresu: pod docelowym nie może pracować nikt inny, inaczej oba węzły zaczną nadawać z tym samym identyfikatorem.
        var target = address.Saved[0];
        var self = await link.GetInfoAsync(ct).ConfigureAwait(false);
        if (await NodeFinder.ProbeAsync(bus, target, ct).ConfigureAwait(false) is not null)
        {
            results.Add(new RestoreItemResult(address.Param, StatusCode.ErrBusy));
            return new RestoreResult(results, nodeId);
        }

        await Write(address).ConfigureAwait(false);
        if (!results[^1].Ok) return new RestoreResult(results, nodeId);

        var found = await NodeFinder.FindAsync(bus, self.Uid, Backup.DeviceType, [target, nodeId], TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        if (found is null) return new RestoreResult(results, null);

        using var moved = new NodeLink(bus, found.Address);
        await moved.SaveConfigAsync(ct).ConfigureAwait(false);
        return new RestoreResult(results, found.Address);
    }
}
