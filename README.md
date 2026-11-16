# AnomalyGuard

Demo do prezentacji o [Dapr](https://dapr.io): serwis .NET rejestruje transakcje kont i zleca ich analizę pod kątem nietypowych zachowań. Celem projektu jest pokazanie, co zapewnia Dapr, a co nadal musi zrobić aplikacja.

To symulacja na potrzeby prezentacji. Nie wykrywa prawdziwych oszustw.

## Stan projektu

| Część | Stan |
|---|---|
| API .NET: zapis i odczyt transakcji w PostgreSQL | działa |
| Tabele profili zachowań i wyników analizy | gotowe, jeszcze nieużywane przez API |
| Dapr Pub/Sub (zlecenie analizy i odbiór wyniku) | planowane |
| Worker w Pythonie ze scoringiem | planowane |
| Dapr Service Invocation (synchroniczny podgląd analizy) | planowane |

## Wymagania

- Docker z Docker Compose
- .NET SDK 10 (do uruchamiania API poza kontenerem i do testów)

## Uruchomienie

Całość w kontenerach (API i baza):

```bash
docker compose -f infrastructure/compose.yaml up -d --build
```

Albo sama baza w kontenerze, a API lokalnie:

```bash
docker compose -f infrastructure/compose.yaml up -d postgres
dotnet run --project src/AnomalyGuard.Api --launch-profile http
```

W obu wariantach API działa pod `http://localhost:5261`, więc nie da się ich uruchomić jednocześnie. PostgreSQL jest dostępny z hosta na porcie `5433` (użytkownik i hasło: `postgres`).

Przy starcie w środowisku `Development` API samo nakłada migracje i dodaje dane demo.

## API

Interaktywna dokumentacja: <http://localhost:5261/swagger> (dokument OpenAPI: `/openapi/v1.json`).

| Metoda | Ścieżka | Opis |
|---|---|---|
| `POST` | `/transactions` | Rejestruje transakcję na aktywnym koncie tenanta |
| `GET` | `/transactions/{transactionId}` | Zwraca transakcję razem z kontekstem |

Każde żądanie musi mieć nagłówek `X-Tenant-Id`. Konto lub transakcja innego tenanta dają `404`.

Dane demo:

| | Tenant A | Tenant B |
|---|---|---|
| `X-Tenant-Id` | `33333333-3333-4333-8333-333333333333` | `33333333-3333-4333-8333-3333333333bb` |
| `accountId` | `55555555-5555-4555-8555-555555555555` | `55555555-5555-4555-8555-5555555555bb` |
| Profil zachowań | jest (`77777777-7777-4777-8777-777777777777`) | brak (cold start) |

Przykład:

```bash
curl -i -X POST http://localhost:5261/transactions \
  -H "X-Tenant-Id: 33333333-3333-4333-8333-333333333333" \
  -H "Content-Type: application/json" \
  -d '{
    "accountId": "55555555-5555-4555-8555-555555555555",
    "externalTransactionId": "ext-1",
    "amount": 5400.00,
    "currency": "PLN",
    "merchantId": "merchant-17",
    "merchantCategory": "electronics",
    "occurredAt": "2026-11-16T10:00:00Z"
  }'
```

Odpowiedź `201` zawiera `transactionId` i nagłówek `Location`. Gotowe żądania są też w pliku `src/AnomalyGuard.Api/AnomalyGuard.Api.http`.

### Kwoty transakcji

Kwota transakcji ma typ `decimal` w C# i `numeric(18,2)` w PostgreSQL. Dozwolony zakres to `0.01–9999999999999999.99`; kwota musi być dokładnie wyrażalna z dwoma miejscami po przecinku. Przykładowo `1.2300` jest poprawne, a `1.234` zwraca HTTP `400`. API nie zaokrągla danych klienta. To przyjęta dla tego demo polityka precyzji kwot transakcji: jest taka sama dla każdej waluty, więc waluty z trzema miejscami po przecinku (np. KWD) nie są obsługiwane w pełnej precyzji.

Wyjątek: liczba zapisana z więcej niż 28 cyframi znaczącymi nie mieści się w typie `decimal` i jest zaokrąglana już przy odczycie JSON-a, zanim trafi do walidacji.

Migracja `TransactionAmountTwoDecimalPlaces` sprawdza istniejące dane przed zmianą kolumny. Jeśli znajdzie kwoty niedodatnie lub wymagające zaokrąglenia, przerywa się bez zmiany danych. W środowisku Development zatrzyma to także start API, które automatycznie uruchamia migracje. Takie historyczne rekordy wymagają jawnego rozstrzygnięcia przed ponowieniem migracji; aplikacja nie koryguje ich automatycznie.

### Kontekst transakcji

Przy rejestracji API zapisuje razem z transakcją migawkę wcześniejszej historii konta: liczbę transakcji z ostatnich 5 minut, godziny i 24 godzin, sumę wydatków z bieżącej doby w tej samej walucie, czas od poprzedniej transakcji i informację, czy sprzedawca jest nowy. Migawka jest liczona raz i nie zmienia się później; ma być wejściem dla modelu.

## Testy

```bash
dotnet test
```

Testy integracyjne uruchamiają prawdziwe API na jednorazowym PostgreSQL w kontenerze (Testcontainers), więc wymagają działającego Dockera, ale nie wymagają uruchomionego `compose`.

## Struktura

```text
src/AnomalyGuard.Api/
  Domain/           encje i reguły biznesowe, bez zależności od EF Core i Dapr
  Application/      przypadki użycia i porty (interfejsy) do infrastruktury
  Infrastructure/   EF Core, mapowania, migracje, repozytoria
  Presentation/     endpointy Minimal API
tests/              testy integracyjne
infrastructure/     Docker Compose
```

Migracje tworzy się narzędziem zapisanym w repozytorium:

```bash
dotnet tool restore
dotnet ef migrations add <Nazwa> --project src/AnomalyGuard.Api -o Infrastructure/Persistence/Migrations
```

## Znane ograniczenia

- **Tenant z nagłówka.** `X-Tenant-Id` może ustawić każdy klient. To uproszczenie na demo, nie mechanizm bezpieczeństwa.
- **Kolejność napływu.** Rejestracje dla jednego konta są szeregowane (transakcja z blokadą konta), więc każda widzi wszystkie wcześniej zarejestrowane. Transakcja, która dotrze później z wcześniejszym `occurredAt`, nie zmienia jednak kontekstów już zapisanych.
- **Czas.** Do historii liczą się tylko transakcje ściśle wcześniejsze; transakcja z identycznym `occurredAt` nie jest jej częścią. „Bieżąca doba” to doba UTC.
- **Waluty.** Kwoty w różnych walutach nie są przeliczane ani sumowane.
