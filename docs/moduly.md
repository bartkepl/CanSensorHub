# Dodawanie modułu urządzenia

Moduł to osobny projekt WPF odwołujący się do `CanSensorHub.Core`. Cała otoczka
protokołu — identyfikator, klasy komunikatów, transfery segmentowane, status,
tożsamość urządzenia, bootloader — jest już w rdzeniu. Moduł dostarcza wyłącznie
to, czym jego urządzenie się różni.

## Zakres do dostarczenia

| Element | Rola |
|---|---|
| tablice protokołu | kanały telemetrii, czujniki, opcode'y i zdarzenia specyficzne, rejestr parametrów |
| `XxxDeviceClient` | typowana warstwa nad `CanBusService` dla jednego węzła |
| `XxxDeviceViewModel` | implementacja `IDeviceModuleInstance` |
| `XxxModuleDescriptor` | implementacja `IDeviceModuleDescriptor`, rejestrowana w `MainViewModel` |
| `XxxSimulator` | opcjonalnie: fałszywy węzeł do pracy bez sprzętu |

## `IDeviceModuleDescriptor`

Opis typu modułu w katalogu „Dodaj urządzenie".

| Składowa | Znaczenie |
|---|---|
| `ModuleId` | stabilny klucz maszynowy, np. `"MPCC"` |
| `DisplayName`, `ShortName`, `Summary` | teksty interfejsu |
| `DefaultNodeId` | adres domyślny, podpowiadany w oknie dodawania |
| `DeviceType` | wartość z rejestru typów urządzeń warstwy wspólnej |
| `BootloaderNodeId` | adres wkompilowany w bootloader, niezależny od `NODE_ID` aplikacji |
| `EnterBootloaderOpcode` | opcode wejścia w bootloader — `0x0D` w profilu 2 |
| `SupportsSimulation`, `StartSimulator` | obsługa trybu bez sprzętu |
| `CreateInstance` | utworzenie instancji urządzenia |

Instancja urządzenia (`IDeviceModuleInstance`) udostępnia także `Values`, czyli
ostatnie wartości z jednostką, oraz `RequestValuesAsync`, które odpytuje czujniki.
Korzysta z nich [serwer MCP](mcp.md): moduł, który nie zapisuje wartości do
magazynu, będzie dla asystenta pusty.

!!! note "`DeviceType` nie jest polem opisowym"
    Wartość służy do potwierdzenia, że pod danym adresem pracuje urządzenie
    tego rodzaju — zarówno przed zinterpretowaniem telemetrii, jak i przed
    wgraniem obrazu firmware. Wartość niezgodna z rejestrem typów urządzeń
    uczyni obie kontrole bezużytecznymi.

## Źródło tablic protokołu

Tablice modułu muszą odpowiadać plikowi `protocol/device.yaml` odnośnego
repozytorium urządzenia. Zgodność da się potwierdzić na żywym węźle:

| Komenda | Kontrola |
|---|---|
| `LIST_PARAMS` (`0x13`) | tablica parametrów w węźle odpowiada tablicy w module |
| `LIST_CHANNELS` (`0x14`) | zestaw nadawanych kanałów odpowiada oczekiwanemu |
| `GET_CAPABILITIES` (`0x12`) | węzeł obsługuje funkcje, których moduł używa |

Kontrole te są tańsze niż wykrycie rozbieżności na podstawie błędnych odczytów.

## Identyfikatory kanałów telemetrii

Kanał telemetrii jest adresowany **globalnym identyfikatorem wielkości
fizycznej** z rejestru warstwy wspólnej. Moduł nie nadaje własnych numerów:
`TEMP` to `0x01` na każdym węźle, `VOLTAGE_CH0` to `0x20` na każdym węźle.

Skutkiem ubocznym jest to, że host generyczny dekoduje telemetrię modułu bez
znajomości modułu. Własność ta jest wykorzystana przez rejestrator
`CanSensorLoggerPi`.

## Narzędzie serwisowe urządzenia

Czynności okazjonalne dla danego typu urządzenia — np. kalibracja — należą do
osobnego projektu narzędzia, nie do modułu
([ADR 0001](adr/0001-narzedzia-jako-osobne-projekty.md),
[ADR 0002](adr/0002-jedno-narzedzie-jedna-wielkosc.md)):

1. Projekt `CanSensorHub.Tools.<Urządzenie><Wielkość>Cal`; nazwa zestawu musi
   zaczynać się od `CanSensorHub.Tools.`.
2. Klasa implementująca `IHubTool` i atrybut zestawu
   `[assembly: HubTool(typeof(...))]`.
3. Warunkowa referencja w `CanSensorHub.App.csproj`, w grupie
   `Condition="'$(WithTools)' == 'true'"`.
4. Przyrządy i obliczenia z `CanSensorHub.Metrology`. Nowy sterownik przyrządu
   trafia tam, a nie do projektu narzędzia.

## Rejestracja

Deskryptor rejestruje się w `MainViewModel`, obok modułów istniejących.
`ModuleRegistry` udostępnia go w oknie dodawania urządzenia; lista jest zamknięta,
więc adres węzła podaje operator, a typ modułu wybiera z katalogu.

## Wygląd widoku

Widok używa kolorów `{DynamicResource Brush.*}` i stylów z `Themes/Controls.xaml`
powłoki; dzięki temu działa w motywie jasnym i ciemnym. Lokalny styl domyślny
musi mieć `BasedOn="{StaticResource {x:Type …}}"`, a wykres ScottPlot rejestruje
się przez `ChartTheme.Attach` z projektu `CanSensorHub.Ui`
([ADR 0008](adr/0008-motyw-jasny-i-ciemny.md)).
