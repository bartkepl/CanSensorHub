using CanSensorHub.Core.Bootloader;

namespace CanSensorHub.Core.Tests;

/// <summary>
/// Regresja z .local/zgloszenia/2026-12-13-BL-SEQ-NAK-bez-PROG_START.md: wgrywanie CanGnssNode przez CAN
/// gubiło ramkę w pierwszym bloku, bootloader odpowiadał PROG_END = BL_ST_SEQ, Hub dosyłał tylko brakujące
/// ramki bez nowego PROG_START — a bootloader (bl_can.c) zeruje s_prog_active w chwili wysyłki NAK, więc
/// kolejny PROG_END dostawał BL_ST_STATE. Standard (CanBusCommon/docs/UPDATE_SEALED.md, krok 5) wymaga
/// powtórzenia CAŁEGO bloku (nowy PROG_START) zarówno dla BL_ST_SEQ, jak i BL_ST_CRC.
/// </summary>
public class BootloaderFlasherTests
{
    private static FirmwareImage Image(byte[] data) => new() { Data = data, Crc32Value = 0, LoadAddress = 0, SourcePath = "test" };

    [Fact]
    public async Task BL_ST_SEQ_powtarza_caly_blok_z_nowym_PROG_START()
    {
        var link = new FakeBlLink();
        link.ProgEndResponses.Enqueue([(byte)BlStatus.Seq, 0x01]); // pierwsza proba: brak ramki #1
        var flasher = new BootloaderFlasher(link);

        await flasher.ProgramAsync(Image(new byte[16]), blockSizeHint: 512, progress: null, CancellationToken.None);

        Assert.Equal(2, link.ProgStartCalls);              // nowy PROG_START przy ponowieniu, nie tylko przy pierwszej probie
        Assert.Equal(4, link.ProgDataPayloads.Count);       // caly blok (2 ramki) wyslany DWA razy, nie tylko brakujaca ramka
        Assert.Equal(2, link.ProgEndCalls);
    }

    [Fact]
    public async Task BL_ST_CRC_tez_powtarza_caly_blok_zamiast_przerywac()
    {
        var link = new FakeBlLink();
        link.ProgEndResponses.Enqueue([(byte)BlStatus.Crc]); // blok doszedl uszkodzony
        var flasher = new BootloaderFlasher(link);

        await flasher.ProgramAsync(Image(new byte[16]), blockSizeHint: 512, progress: null, CancellationToken.None);

        Assert.Equal(2, link.ProgStartCalls);
        Assert.Equal(2, link.ProgEndCalls);
    }

    [Fact]
    public async Task Uporczywy_BL_ST_SEQ_konczy_sie_wyjatkiem_po_wyczerpaniu_prob()
    {
        var link = new FakeBlLink();
        for (var i = 0; i < 10; i++) link.ProgEndResponses.Enqueue([(byte)BlStatus.Seq, 0x00]);
        var flasher = new BootloaderFlasher(link);

        await Assert.ThrowsAsync<BootloaderException>(() =>
            flasher.ProgramAsync(Image(new byte[16]), blockSizeHint: 512, progress: null, CancellationToken.None));
    }

    [Fact]
    public async Task Inny_blad_PROG_END_przerywa_od_razu_bez_ponawiania()
    {
        var link = new FakeBlLink();
        link.ProgEndResponses.Enqueue([(byte)BlStatus.Flash]); // blad zapisu flasha - nie jest to ARQ, nie da sie naprawic ponowieniem
        var flasher = new BootloaderFlasher(link);

        await Assert.ThrowsAsync<BootloaderException>(() =>
            flasher.ProgramAsync(Image(new byte[16]), blockSizeHint: 512, progress: null, CancellationToken.None));

        Assert.Equal(1, link.ProgStartCalls); // bez ponawiania - jeden PROG_START wystarczy do odtworzenia bledu
    }

    private sealed class FakeBlLink : IBlLink
    {
        public int ProgStartCalls { get; private set; }
        public int ProgEndCalls { get; private set; }
        public List<byte[]> ProgDataPayloads { get; } = [];
        public Queue<byte[]> ProgEndResponses { get; } = new();

        public Task<byte[]?> RequestAsync(byte opcode, byte arg, ReadOnlyMemory<byte> payload, TimeSpan timeout, CancellationToken ct)
        {
            if (opcode == BlOpcodes.ProgStart)
            {
                ProgStartCalls++;
                return Task.FromResult<byte[]?>([(byte)BlStatus.Ok]);
            }
            if (opcode == BlOpcodes.ProgEnd)
            {
                ProgEndCalls++;
                return Task.FromResult<byte[]?>(ProgEndResponses.Count > 0 ? ProgEndResponses.Dequeue() : [(byte)BlStatus.Ok]);
            }
            return Task.FromResult<byte[]?>([(byte)BlStatus.Ok]);
        }

        public Task SendNoResponseAsync(byte opcode, byte arg, ReadOnlyMemory<byte> payload, CancellationToken ct)
        {
            if (opcode == BlOpcodes.ProgData) ProgDataPayloads.Add(payload.ToArray());
            return Task.CompletedTask;
        }

        public void Dispose() { }
    }
}
