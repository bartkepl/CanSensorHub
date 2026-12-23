using CanSensorHub.Core.Can;
using CanSensorHub.Core.Protocol;

namespace CanSensorHub.Core.Nodes;

public enum NodeMatch
{
    /// <summary>Numer UID układu zgadza się z szukanym — to na pewno ten sam egzemplarz.</summary>
    ByUid,
    /// <summary>Zgadza się tylko typ urządzenia; UID szukanego egzemplarza nie był znany.</summary>
    ByDeviceType,
}

/// <summary>Węzeł znaleziony pod <see cref="Address"/>.</summary>
public sealed record FoundNode(byte Address, DeviceIdentity Identity, NodeMatch Match);

/// <summary>
/// Odnajduje węzeł, którego adres mógł się zmienić: po wgraniu firmware z inną liczbą parametrów albo
/// po LOAD_DEFAULTS węzeł wraca pod adres domyślny swojego typu. Pytane są tylko podane adresy, a nie
/// cała magistrala.
/// </summary>
public static class NodeFinder
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(300);

    /// <param name="uid">UID szukanego egzemplarza. Gdy podany, węzeł z innym UID nie zostanie uznany za szukany.</param>
    /// <param name="deviceType">Typ urządzenia, sprawdzany gdy UID nie jest znany.</param>
    /// <param name="timeout">Łączny czas szukania; po wgraniu firmware węzeł potrzebuje chwili na start.</param>
    public static async Task<FoundNode?> FindAsync(CanBusService bus, byte[]? uid, ushort deviceType,
        IEnumerable<byte> addresses, TimeSpan timeout, CancellationToken ct = default)
    {
        var candidates = addresses.Distinct().ToList();
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            foreach (var address in candidates)
            {
                if (await ProbeAsync(bus, address, ct).ConfigureAwait(false) is { } identity &&
                    Match(identity, uid, deviceType) is { } match)
                    return new FoundNode(address, identity, match);
            }
            // Węzeł, który odpowiada, ale nie jest szukanym, odpowiada od razu — bez przerwy pętla zalałaby magistralę.
            await Task.Delay(100, ct).ConfigureAwait(false);
        } while (DateTime.UtcNow < deadline);
        return null;
    }

    /// <summary>Tożsamość węzła pod adresem albo <c>null</c>, gdy nikt nie odpowiada.</summary>
    public static async Task<DeviceIdentity?> ProbeAsync(CanBusService bus, byte address, CancellationToken ct = default)
    {
        using var link = new NodeLink(bus, address) { Timeout = ProbeTimeout, Retries = 0 };
        try
        {
            return await link.GetInfoAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NodeRequestException or ArgumentException)
        {
            return null;
        }
    }

    private static NodeMatch? Match(DeviceIdentity identity, byte[]? uid, ushort deviceType)
    {
        if (uid is not null)
            return identity.Uid is { } found && found.AsSpan().SequenceEqual(uid) ? NodeMatch.ByUid : null;
        return identity.DeviceType == deviceType ? NodeMatch.ByDeviceType : null;
    }
}
