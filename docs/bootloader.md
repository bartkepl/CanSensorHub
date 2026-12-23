# Narzędzie bootloadera

Programowanie firmware węzłów odbywa się przez CAN, przez adapter. Narzędzie
jest wspólne dla wszystkich modułów — protokół bootloadera należy do warstwy
wspólnej i jest identyczny na każdym węźle.

Kontrakt komunikacyjny opisuje
[dokumentacja wspólnej bazy](https://github.com/bartkepl/CanBusCommon/blob/main/docs/bootloader.md).

## Przebieg

```mermaid
sequenceDiagram
    participant A as CanSensorHub
    participant N as Węzeł (aplikacja)
    participant B as Węzeł (bootloader)
    A->>N: ENTER_BOOTLOADER (opcode modułu, guard 0xB0)
    N->>A: OK
    Note over N,B: znacznik w SRAM2, reset programowy
    A->>B: BL_OP_HELLO
    B->>A: wersja, app_valid, block_size, node_id, device_type
    Note over A: kontrola typu urządzenia — przed skasowaniem
    A->>B: BL_OP_ERASE
    loop każdy blok 512 B
        A->>B: PROG_START / PROG_DATA ×64 / PROG_END + CRC16
        B->>A: OK albo NAK
    end
    A->>B: BL_OP_VERIFY (app_len, app_crc32)
    B->>A: OK
    A->>B: BL_OP_GO (guard 0xA5)
```

## Kontrola typu urządzenia

Bootloader od wersji 1.1 zgłasza `DEVICE_TYPE` w odpowiedzi `HELLO`. Narzędzie
porównuje tę wartość z typem, dla którego przeznaczony jest obraz, i przy
niezgodności **przerywa wgrywanie przed skasowaniem pamięci**.

```csharp
if (expectDeviceType is { } expected && reported != expected)
    throw new BootloaderException(
        $"Bootloader zgłasza typ urządzenia 0x{reported:X4}, a obraz jest przeznaczony " +
        $"dla 0x{expected:X4}. Wgrywanie przerwane przed skasowaniem pamięci.");
```

!!! danger "Dlaczego odmowa, a nie ostrzeżenie"
    Obraz jednego typu węzła wgrany do innego **wystartuje** — sprzęt jest ten
    sam — lecz będzie sterował niewłaściwymi peryferiami. Stan taki nie zgłasza
    się sam: węzeł odpowiada na magistrali i wygląda na sprawny. Odmowa jest
    zatem jedynym momentem, w którym błąd da się wykryć bezkosztowo.

Bootloader wersji 1.0 typu nie podaje; kontrola jest wtedy pomijana, ponieważ
brak informacji nie jest tym samym co informacja o niezgodności.

Adres, na którym nasłuchuje bootloader, jest **wkompilowany w jego obraz**
i niezależny od `NODE_ID` skonfigurowanego w aplikacji. Moduł podaje obie
wartości: `BootloaderNodeId` oraz bieżący adres aplikacji, o który narzędzie
pyta osobno.

## Kolejność operacji

Kontrola typu poprzedza kasowanie. Kolejność ta jest istotna: po skasowaniu
slotu aplikacji jedyną drogą naprawy jest wgranie właściwego obrazu, co przy
błędnie wybranym węźle nie zawsze jest oczywiste. Przed kasowaniem odmowa nie
pozostawia żadnych skutków.

Weryfikacja (`BL_OP_VERIFY`) następuje po zaprogramowaniu całości i przed
skokiem do aplikacji. Umożliwia to potwierdzenie bajtowej tożsamości obrazu
**również przed nadpisaniem** — narzędzie może zweryfikować obraz dotychczasowy,
co jest jedyną kontrolą stwierdzającą, że archiwum odpowiada temu, co pracuje
w module.

## Kopia parametrów i szukanie węzła

Obraz z inną liczbą parametrów niż poprzedni unieważnia zapisaną konfigurację:
węzeł startuje z wartościami domyślnymi, **także z domyślnym adresem**. Narzędzie
zabezpiecza przed tym w dwóch krokach.

1. **Przed wejściem w bootloader** odczytuje wszystkie parametry nieulotne i zapisuje
   je w `%AppData%\CanSensorHub\kopie-parametrow`. Listę parametrów podaje sam węzeł
   (`LIST_PARAMS`), więc kopia jest pełna także dla obrazu starszego niż moduł Huba.
   Gdy odczyt się nie uda, narzędzie pyta, czy wgrywać mimo to.
2. **Po starcie aplikacji** szuka węzła pod dotychczasowym, a potem pod domyślnym
   adresem. Egzemplarz rozpoznaje po UID, otwiera okno odtwarzania, gdy
   parametry różnią się od kopii, a przy innym adresie proponuje przełączenie karty.

Okno odtwarzania pokazuje listę różnic do zatwierdzenia. Kalibracja jest domyślnie
odznaczona, bo po zmianie firmware tory mogą liczyć inaczej. `NODE_ID` zapisywany jest
na końcu, i tylko wtedy, gdy pod docelowym adresem nikt nie odpowiada. Okno można też
otworzyć przyciskiem „Odtwórz parametry z kopii…” i wskazać starszy plik.

Kopia jest pomijana, gdy węzeł jest już w bootloaderze — parametry odczytuje się
z pracującej aplikacji.

To samo szukanie działa po „Przywróć domyślne” na karcie parametrów.

## Odzyskiwalność

Bootloader ma trzy niezależne drogi wejścia w tryb programowania, a jedyną
operacją nieodwracalną jest zapis stron 0–7 pamięci — którego żadna procedura
aktualizacji nie wykonuje. Węzeł pozostaje zatem odzyskiwalny na każdym etapie,
także w obudowie zalanej.

Procedurę dla modułu bez dostępu do SWD opisuje
[`UPDATE_SEALED.md`](https://github.com/bartkepl/CanBusCommon/blob/main/docs/platforms/st/stm32l4/UPDATE_SEALED.md).

## Ograniczenia

- Programowanie odbywa się wyłącznie przez CAN; ścieżka UART została usunięta
  z aplikacji jako nieużywana. Sam bootloader transport UART zachowuje.
- Symulator nie implementuje bootloadera. W trybie symulatora zakładka pozwala
  wysłać `ENTER_BOOTLOADER`, lecz dalsze kroki wymagają węzła rzeczywistego.

Zagadnienia niezawodności tej ścieżki opisuje osobno
[Niezawodność wgrywania](BOOTLOADER_ROBUSTNESS.md).
