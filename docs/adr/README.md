# Rejestr decyzji architektonicznych

Decyzje dotyczące wyłącznie aplikacji CanSensorHub, których uzasadnienie
przestałoby być oczywiste po kilku miesiącach. Decyzje wiążące więcej niż jedno
repozytorium rodziny CANbusSensors są zapisywane w repozytorium `CanBusCommon`.

Zapis obejmuje **kontekst, rozważane warianty i konsekwencje**, nie samą treść
decyzji. Decyzja bez zapisanego powodu bywa po czasie odwracana przez kogoś, kto
nie zna ograniczenia, które ją wymusiło.

| Nr | Decyzja | Stan |
|---|---|---|
| [0001](0001-narzedzia-jako-osobne-projekty.md) | Narzędzia serwisowe jako osobne projekty wykrywane w czasie działania, włączane właściwością `WithTools` | przyjęta |
| [0002](0002-jedno-narzedzie-jedna-wielkosc.md) | Jedno narzędzie obsługuje jeden typ urządzenia i jedną wielkość; przyrządy i obliczenia we wspólnej bibliotece `Metrology` | przyjęta |
| [0003](0003-dostep-do-przyrzadow-przez-visa.md) | Dostęp do przyrządów przez bezpośrednie wywołania `visa64.dll`; build i testy bez VISA | przyjęta |
| [0004](0004-wspolczynniki-z-odczytow-skalibrowanych.md) | Współczynniki AFE MPCC wyznaczane przez złożenie z bieżącą korekcją; firmware bez zmian | przyjęta |
| [0005](0005-sekwencja-zapisu-kalibracji.md) | Zapis współczynników: blokada zdejmowana tylko w RAM, jeden `SAVE_CONFIG`, wycofanie bez zapisu | przyjęta |
| [0006](0006-raport-html-pdf-przez-chromium.md) | Raport HTML z wykresem SVG; PDF z tego samego HTML przez Chrome albo Edge bez okna, bez nowych zależności | przyjęta |
| [0007](0007-lokalny-serwer-mcp.md) | Lokalny serwer MCP w procesie Huba (HTTP na 127.0.0.1, token); zapis i wgrywanie za potwierdzeniem w Hubie | przyjęta |
| [0008](0008-motyw-jasny-i-ciemny.md) | Motyw jasny i ciemny z własnymi stylami wszystkich kontrolek; wybór „Jak Windows / Jasny / Ciemny” | przyjęta |
