# 0008. Motyw jasny i ciemny z własnymi stylami kontrolek

**Stan:** przyjęta · **Data:** 2026-12-23
**Dotyczy:** CanSensorHub.App, widoki modułów i narzędzi, nowy projekt `CanSensorHub.Ui`

## Kontekst

Motyw ciemny zmieniał tylko tło, panele i tekst. Przyciski, pola, listy, pola
wyboru, kalendarz, paski przewijania, wykresy i pasek tytułu pozostawały jasne,
bo szablony Windows mają kolory wpisane na stałe. Widoki modułów definiowały do
tego własne style domyślne, które zastępowały style aplikacji w całości.

## Rozważane warianty

Operator wybierał spośród trzech makiet w obu motywach:

- **A. Dopracowany obecny** — dotychczasowa gęstość, małe zaokrąglenia.
- **B. Fluent** — wygląd zbliżony do Windows 11: wyższe kontrolki, większe
  zaokrąglenia, zakładki z podkreśleniem.
- **C. Przyrząd** — lista urządzeń z boku, duże liczby, akcent turkusowy.

Dla wariantu B istniały dwie drogi wykonania: wbudowany motyw Fluent
(`Application.ThemeMode`) albo własne szablony.

## Decyzja

**Wariant B z tłem jasnego motywu z wariantu A (`#F3F4F6`)**; pozostałe kolory
z B. Wykonanie **własnymi szablonami**: `ThemeMode` jest w .NET 10 oznaczony jako
eksperymentalny (`WPF0001`), a jego wygląd zmienia się wraz ze środowiskiem.

- `Themes/Light.xaml` i `Themes/Dark.xaml` zawierają wyłącznie kolory, pod tymi
  samymi kluczami. `Themes/Controls.xaml` zawiera wygląd wszystkich kontrolek.
- Motyw wybiera operator: „Jak Windows” (domyślnie), „Jasny” albo „Ciemny”.
  Wybór jest zapisywany i działa od razu, bez ponownego uruchamiania.
- Kolory wykresów nadaje `ChartTheme` z projektu `CanSensorHub.Ui`. Krzywa
  czarna przyjmuje kolor tekstu, pozostałe są w ciemnym motywie rozjaśniane do
  kontrastu 4,5 : 1. Osobny projekt jest potrzebny, bo z ScottPlot korzystają
  dwa moduły i narzędzie, a Core nie zależy od WPF.
- Lokalny styl domyślny w widoku musi mieć `BasedOn="{StaticResource {x:Type …}}"`.
  Pilnuje tego test `ThemeTests`, podobnie jak kontrastu kolorów obu motywów.

## Konsekwencje

- Nowy widok dostaje oba motywy bez dodatkowej pracy, jeśli używa kluczy
  `Brush.*` zamiast stałych kolorów.
- Kontrolki są wyższe (32 px), więc na ekranie mieści się nieco mniej wierszy.
- Rodzaj kontrolki, którego dotąd nie używano (np. `RadioButton`, `Slider`,
  `TreeView`), wymaga dodania stylu w `Controls.xaml`.
- Okna komunikatów i wyboru pliku rysuje Windows; aplikacja nie zmienia ich
  kolorów. Zastąpienie komunikatów własnym oknem wymaga osobnej decyzji.
