using System.Text.Json;
using System.Text.Json.Serialization;
using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Core.Nodes;

/// <summary>Jeden parametr w kopii. <see cref="Raw"/> (hex, kolejność bajtów z magistrali) jest wiążący; <see cref="Value"/> służy do czytania pliku.</summary>
public sealed record ParamBackupEntry(byte Id, string Name, ParamValueType Type, string Raw, double Value)
{
    [JsonIgnore] public byte[] RawBytes => Convert.FromHexString(Raw);
}

/// <summary>Kopia parametrów jednego egzemplarza węzła, zapisywana w pliku JSON.</summary>
public sealed record ParamBackup
{
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;
    public required string ModuleId { get; init; }
    public required ushort DeviceType { get; init; }
    /// <summary>UID układu (hex); pusty dla węzłów profilu, który go nie zgłasza.</summary>
    public string? Uid { get; init; }
    public required byte NodeId { get; init; }
    public required string Firmware { get; init; }
    public required DateTimeOffset SavedAt { get; init; }
    public required IReadOnlyList<ParamBackupEntry> Params { get; init; }

    [JsonIgnore] public byte[]? UidBytes => Uid is null ? null : Convert.FromHexString(Uid);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    /// <summary>
    /// Odczytuje z węzła wszystkie parametry nieulotne. Listę i typy podaje sam węzeł (LIST_PARAMS), bo
    /// kopię robi się zwykle z obrazu starszego niż ten, który opisuje <paramref name="registry"/>;
    /// rejestr dostarcza nazw i zastępuje listę, gdy węzeł jej nie obsługuje.
    /// </summary>
    /// <exception cref="NodeRequestException">Węzeł przestał odpowiadać — kopia byłaby niepełna.</exception>
    public static async Task<ParamBackup> ReadAsync(NodeLink link, string moduleId, ushort deviceType,
        IReadOnlyList<ParamDescriptor> registry, TimeProvider? time = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var identity = await link.GetInfoAsync(ct).ConfigureAwait(false);
        if (identity.DeviceType is { } reported && reported != deviceType)
            throw new NodeRequestException($"Pod adresem 0x{link.NodeId:X2} pracuje urządzenie typu 0x{reported:X4}, a nie 0x{deviceType:X4}.");

        var names = registry.ToDictionary(p => p.Id, p => p.Name);
        List<(byte Id, ParamValueType Type)> toRead;
        try
        {
            toRead = (await link.ListParamsAsync(ct).ConfigureAwait(false))
                .Where(p => p is { IsWritable: true, IsNonVolatile: true }).Select(p => (p.Id, p.Type)).ToList();
        }
        catch (NodeRequestException)
        {
            toRead = [];
        }
        if (toRead.Count == 0)
            toRead = registry.Where(p => !p.IsReadOnly && p.Storage == ParamStorage.NonVolatile).Select(p => (p.Id, p.Type)).ToList();

        var entries = new List<ParamBackupEntry>();
        for (var i = 0; i < toRead.Count; i++)
        {
            var (id, type) = toRead[i];
            var name = names.GetValueOrDefault(id, $"0x{id:X2}");
            try
            {
                var raw = await link.ReadParamRawAsync(id, type, name, ct).ConfigureAwait(false);
                entries.Add(new ParamBackupEntry(id, name, type, Convert.ToHexString(raw), ParamCodec.Decode(type, raw)));
            }
            catch (NodeRequestException ex) when (ex.Status is StatusCode.ErrBadParam)
            {
                // Rejestr Huba zna parametr, którego ten obraz jeszcze nie ma.
            }
            progress?.Report((i + 1.0) / toRead.Count);
        }
        if (entries.Count == 0) throw new NodeRequestException("Węzeł nie udostępnił żadnego parametru.");

        return new ParamBackup
        {
            ModuleId = moduleId,
            DeviceType = deviceType,
            Uid = identity.UidHex,
            NodeId = link.NodeId,
            Firmware = $"{identity.FwMajor}.{identity.FwMinor}" + (identity.BuildRevision is { } b ? $" build {b}" : ""),
            SavedAt = (time ?? TimeProvider.System).GetUtcNow(),
            Params = entries,
        };
    }

    /// <summary>Zapisuje kopię w katalogu pod nazwą zawierającą moduł, egzemplarz i czas; zwraca ścieżkę.</summary>
    public string SaveTo(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{ModuleId}_{Uid ?? $"node{NodeId:X2}"}_{SavedAt.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
        return path;
    }

    /// <exception cref="InvalidDataException">Plik nie jest kopią parametrów w obsługiwanym formacie.</exception>
    public static ParamBackup Load(string path)
    {
        ParamBackup? backup;
        try
        {
            backup = JsonSerializer.Deserialize<ParamBackup>(File.ReadAllText(path), Json);
            // Uszkodzona wartość ma wyjść na jaw przy wczytaniu, a nie w połowie zapisu do węzła.
            if (backup?.Params is null || backup.Params.Any(p => p.RawBytes.Length != ParamCodec.ByteSize(p.Type)))
                backup = null;
            _ = backup?.UidBytes;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            throw new InvalidDataException($"Plik {Path.GetFileName(path)} nie jest kopią parametrów.", ex);
        }
        if (backup is null) throw new InvalidDataException($"Plik {Path.GetFileName(path)} nie jest kopią parametrów.");
        if (backup.Format != CurrentFormat)
            throw new InvalidDataException($"Plik {Path.GetFileName(path)} ma nieobsługiwany format {backup.Format}.");
        return backup;
    }
}
