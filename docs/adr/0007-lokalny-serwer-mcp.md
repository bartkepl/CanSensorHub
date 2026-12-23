# 0007. Lokalny serwer MCP w aplikacji

**Stan:** przyjęta · **Data:** 2026-12-23
**Dotyczy:** CanSensorHub.App, CanSensorHub.Core, nowy projekt `CanSensorHub.Mcp`

## Kontekst

Przy pracy nad firmware węzłów asystent (np. Claude Code) zna kod, ale nie widzi
magistrali. Ramki, wartości i wyniki wgrywania operator przepisuje ręcznie. MCP
(Model Context Protocol) pozwala udostępnić asystentowi takie czynności jako
nazwane narzędzia z opisem i typowanymi argumentami.

Decyzję ograniczają cztery fakty:

1. **Port COM adaptera ma jednego właściciela.** Gdy Hub jest połączony, inny
   proces nie otworzy adaptera. Serwer musi więc korzystać z połączenia Huba
   (`CanBusService`).
2. **Zapis bywa kosztowny w skutkach.** Zły obraz, zmiana adresu albo skasowana
   kalibracja wymagają pracy na stanowisku. Bootloader 1.0 w zalanym MPSWP nie
   zgłasza typu urządzenia, więc Hub nie wykryje obrazu od innego węzła.
3. **Asystent może się pomylić lub zostać wprowadzony w błąd** treścią pliku albo
   strony, którą czyta. Sam opis narzędzia nie jest zabezpieczeniem.
4. **Port na `localhost` jest dostępny dla każdego procesu na komputerze**, a przez
   podmianę nazwy DNS także dla strony otwartej w przeglądarce.

„Wgrywanie bootloaderem” oznacza tu wgranie **aplikacji** węzła przez jego
bootloader. Samego bootloadera przez CAN się nie wymienia i MCP tego nie zmieni.

## Rozważane warianty

**A. Serwer HTTP w procesie Huba, tylko `127.0.0.1`.** Oficjalny pakiet C#
`ModelContextProtocol.AspNetCore`. Jedno połączenie CAN, jeden proces, klient
dodawany jednym poleceniem. Wymaga tokenu i kontroli nagłówka `Host`, a do
samodzielnego pakietu dochodzi środowisko ASP.NET Core.

**B. Osobny program stdio, połączony z Hubem nazwanym potokiem.** Bez portu
sieciowego; dostęp ogranicza system uprawnieniami potoku. Kosztem jest drugi
plik wykonywalny, własny protokół między nim a Hubem i zgodność ich wersji po
aktualizacji.

**C. Niezależny serwer z własnym połączeniem CAN.** Działa bez okna Huba, ale nie
razem z nim (fakt 1). Operator traci podgląd tego, co robi asystent.

**D. Bez MCP: polecenia wiersza poleceń.** Prostsze, lecz ma ten sam konflikt o port
co C i nie daje asystentowi podglądu na żywo.

## Decyzja

Wariant **A**. B pozostaje drogą odwrotu, jeśli port sieciowy okaże się
niedopuszczalny: narzędzia są te same, zmienia się tylko transport.

### Narzędzia

| Poziom | Narzędzia | Zgoda |
|---|---|---|
| Odczyt | `get_connection`, `list_devices`, `get_node_info`, `get_values`, `get_status`, `read_params`, `get_frames` (filtr: węzeł, FUNC, czas, limit), `wait_for_frame` | po włączeniu serwera |
| Zapis | `write_param`, `save_config`, `backup_params`, `restore_params`, `set_time` | przełącznik „Zezwól na zapis” oraz potwierdzenie w Hubie |
| Wgrywanie | `flash_firmware`, `get_flash_status`, `cancel_flash` | przełącznik „Zezwól na wgrywanie” oraz potwierdzenie każdego wgrania |

- Odczyty wysyłają na magistralę tylko komendy, które nie zmieniają stanu węzła.
- `backup_params` zapisuje plik, a nie węzeł, więc nie wymaga potwierdzenia.
- **Nie ma narzędzia „wyślij dowolną ramkę”.** Omijałoby wszystkie poziomy zgody.
- `flash_firmware` zwraca numer zadania od razu; postęp podaje `get_flash_status`.
  Wgrywanie trwa dłużej niż rozsądny czas oczekiwania na odpowiedź narzędzia.
- `cancel_flash` działa tylko przed kasowaniem. Później przerwanie zostawiłoby
  węzeł bez aplikacji.

### Zabezpieczenia

1. Serwer jest **domyślnie wyłączony**. Włącza go operator; stan i ostatnie
   wywołanie widać na pasku okna głównego.
2. Nasłuch wyłącznie na `127.0.0.1`, dozwolone nazwy hosta wpisane na sztywno,
   żądania z nagłówkiem `Origin` odrzucane.
3. Losowy token w nagłówku `Authorization`, zapisany w profilu użytkownika
   i możliwy do unieważnienia z okna ustawień.
4. Przełączniki zapisu i wgrywania **gasną po zamknięciu aplikacji**.
5. Potwierdzenie pokazuje **Hub, nie asystent**: węzeł, UID, adres, a przy wgrywaniu
   plik, rozmiar i CRC32. Brak odpowiedzi przez 60 s oznacza odmowę.
6. Wgrywanie zawsze wykonuje kopię parametrów i kontrolę typu. Gdy bootloader nie
   zgłasza typu, okno mówi to wprost i wymaga wpisania nazwy modułu.
7. Zapis kalibracji przez MCP jest niedostępny: `CAL_LOCK` i parametry
   kalibracyjne są tylko do odczytu.
8. Każde wywołanie trafia do dziennika (czas, narzędzie, argumenty, wynik, zgoda).

### Budowa

- Projekt `CanSensorHub.Mcp` bez WPF. Powłoka dostarcza mu interfejs z listą
  urządzeń i pytaniem o zgodę. Właściwość `WithMcp` wyłącza go z buildu, jak
  `WithTools` w [ADR 0001](0001-narzedzia-jako-osobne-projekty.md).
- Sekwencja wgrywania przechodzi z `BootloaderToolViewModel` do Core, aby okno
  i MCP używały **tego samego** kodu.
- `NodeLink`, `NodeFinder` i `ParamBackup` są gotowe i działają bez okien.
- Wartości na żywo mają dziś wspólny magazyn (`LiveValueStore`) tylko w MPCC
  i MPSWP. GNSS i Geiger trzeba uzupełnić, inaczej `get_values` będzie tam puste.

### Kolejność

1. Odczyt: serwer, token, dziennik, narzędzia odczytu, testy na symulatorze.
2. Wydzielenie wgrywania do Core, potem wgrywanie ze zgodą.
3. Zapis parametrów.

Etap 1 jest zrealizowany ([opis](../mcp.md)). Każdy etap jest użyteczny osobno. Po pierwszym można ocenić, czy pozostałe są
potrzebne.

## Konsekwencje

- Asystent sam sprawdzi skutek zmiany firmware: wgra obraz po zgodzie operatora,
  odczyta wersję, wartości i ramki.
- Hub musi być uruchomiony i połączony. Bez niego narzędzia zwracają błąd z tą
  informacją.
- Dane z magistrali trafiają do dostawcy modelu, którego używa asystent. Dla
  węzła GNSS oznacza to także położenie. Operator zdecydował, że nie wymaga to
  osobnego przełącznika.
- Dochodzi zależność od pakietu MCP i środowiska ASP.NET Core. Zmierzony
  wpływ na pakiet samodzielny: +29 MB na dysku, +13 MB po spakowaniu.
- Token nie chroni przed programem działającym na koncie tego samego użytkownika,
  bo może on odczytać plik. Przed skutkiem chroni wtedy potwierdzenie w Hubie.
- Potwierdzanie każdego wgrania wyklucza pracę bez operatora. To zamierzone;
  zniesienie wymaga osobnej decyzji.
- Opisy narzędzi stają się interfejsem: zmiana nazwy lub argumentu może zepsuć
  zapisane procedury asystenta.
