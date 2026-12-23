# Serwer MCP dla asystenta

MCP (Model Context Protocol) to sposób udostępniania programowi z modelem
językowym, np. Claude Code, nazwanych narzędzi. Hub może być takim serwerem:
asystent czyta wtedy ramki, wartości, stan i parametry węzłów przez połączenie
Huba z magistralą. Decyzje i ich powody: [ADR 0007](adr/0007-lokalny-serwer-mcp.md).

Obecnie serwer **tylko odczytuje**. Zapis parametrów i wgrywanie firmware są
przewidziane w ADR jako dalsze etapy.

## Włączenie

1. W oknie głównym wybierz **Serwer MCP...**, a w nim **Włącz serwer**.
2. **Kopiuj z tokenem** i wykonaj polecenie w terminalu, w katalogu projektu,
   w którym pracuje asystent:

    ```
    claude mcp add --transport http cansensorhub http://127.0.0.1:47815/mcp --header "Authorization: Bearer <token>"
    ```

3. Połącz Hub z magistralą i dodaj urządzenia jak zwykle.

Hub pamięta wybór: serwer włączony przed zamknięciem aplikacji uruchomi się
z nią ponownie. Stan i ostatnie wywołanie widać po prawej stronie paska stanu.

!!! warning "Dokąd trafiają dane"
    Wszystko, co asystent odczyta, także położenie z węzła GNSS, trafia do
    dostawcy modelu, którego asystent używa.

## Narzędzia

| Narzędzie | Co zwraca | Ruch na magistrali |
|---|---|---|
| `get_connection` | stan połączenia, symulator czy sprzęt, trwające wgrywanie | brak |
| `list_devices` | urządzenia dodane w Hubie | brak |
| `get_node_info` | rodzaj, firmware, numer budowy, UID, zdolności | `GET_INFO` |
| `get_status` | flagi, maski czujników, czas pracy, liczniki łącza | `GET_INFO`, `GET_STATUS`, `GET_STATUS_EXT`, `GET_COUNTERS` |
| `get_values` | ostatnie wartości z jednostką i wiekiem | `GET_STATUS`, `READ_SENSOR`, w GNSS także `READ_FIX`; brak przy `refresh=false` |
| `read_params` | parametry z węzła i wartości domyślne z rejestru | `GET_INFO`, `LIST_PARAMS`, `READ_PARAM` |
| `get_frames` | ramki z historii Huba (do 50 000), z filtrem | brak |
| `wait_for_frame` | następna odebrana ramka pasująca do filtra, do 30 s | brak |

- `get_values` działa dla urządzeń dodanych w Hubie, pozostałe narzędzia dla
  każdego węzła na magistrali.
- Wartość nieważna nie jest zapisywana, więc zostaje poprzednia. O jej
  aktualności mówi `ageSeconds`.
- Narzędzia, które wysyłają żądania, działają pojedynczo, a w czasie wgrywania
  firmware z okna Bootloader odpowiadają błędem.

## Zabezpieczenia

- Serwer jest domyślnie wyłączony i nasłuchuje wyłącznie na `127.0.0.1`.
- Każde żądanie musi mieć token. **Nowy token** unieważnia poprzedni od razu.
- Żądania z przeglądarki (nagłówek `Origin`) i pod obcą nazwą hosta są odrzucane.
- Wywołania i odrzucone żądania zapisuje dziennik.

Token nie chroni przed programem działającym na tym samym koncie użytkownika, bo
taki program może odczytać plik ustawień.

| Plik w `%AppData%\CanSensorHub` | Zawartość |
|---|---|
| `mcp.json` | włączenie, port, token |
| `mcp-dziennik.log` | jeden wiersz JSON na wywołanie; powyżej 5 MB poprzedni plik dostaje końcówkę `.poprzedni` |

## Gdy coś nie działa

| Objaw | Przyczyna |
|---|---|
| Klient zgłasza 401 | token zmieniono albo skopiowano polecenie z `<token>` zamiast przycisku **Kopiuj z tokenem** |
| Klient nie łączy się | Hub nie jest uruchomiony, serwer jest wyłączony albo ma inny port |
| „Nie udało się włączyć serwera na porcie…” | port zajęty; wyłączony serwer pozwala wpisać inny, a polecenie trzeba wykonać ponownie |
| „Hub nie jest połączony z magistralą” | operator nie kliknął **Połącz** |
