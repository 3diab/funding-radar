# FundingRadar - Statusrapport & Uppdatering

**Senast uppdaterad:** 4 december 2026

## Sammanfattning
Vi har arbetat med att få FundingRadar att fungera korrekt på Coolig, fixa databasanslutning och ta bort mock-data. Frontend-designen behöver dock uppdateras för att matcha 3DI:s varumärke.

## Vad vi har gjort

### 1. Databas & Backend
- **Databas:** Bytt från lokal Docker-databas till Cooligs externa PostgreSQL (`epgdxst46gm9nscr5vwleugm`).
- **DNS-inställningar:** Lade till Google DNS (`8.8.8.8`, `8.8.4.4`) i `docker-compose.yaml` för att lösa problemet att containern inte kunde hitta databasens värdnamn.
- **Nätverk:** Kontrollerat och konfigurerat nätverksinställningar i Coolig.
- **Mock-data borttaget:** 
  - Tog bort mock-data-fallbacken i `OpportunitiesController.cs` (så att API:t inte gömmer databasfel).
  - Inaktiverade den bakgrundstjänst som automatiskt fyllde på falska data.
  - Förhindrade att databasen fortsätter fylldas med falsk data.
- **Kodcommit:** Alla ändringar är pushade till GitHub (`main`-grenen).

### 2. Deployments (Coolig)
- **Deployment:** Vi har kört manuell redeploy för att säkerställa att alla kodändringar har applicerats i produktion.
- **API:** API:et `/api/opportunities` svarar nu med en tom lista `[]` (eftersom databasen rensades från mock-data).

## Vad som behöver göras

### 1. Frontend-design (Prioritet: Hög)
För närvarande är startsidan vit och tom. Den behöver se proffsig ut enligt 3DI:s varumärke.

**Handlingar:**
- [ ] Hämta färgkoder och typsnitt från **3DI Brandbook 2026** (`C:/Users/jonat/Downloads/3DI Brandbook 2026.pdf`).
- [ ] Uppdatera CSS och UI-komponenter i `web`-mappen (Next.js frontend).
- [ ] Se till att sidan visar rätt färger, typsnitt och layout.
- [ ] Testa att designen ser bra ut på både dator och mobil.

### 2. Verifiering
- [ ] Kontrollera att API:et `/api/opportunities` fortfarande returnerar `[]` (tom lista).
- [ ] Kontrollera att API:et `/api/opportunities/123` returnerar 404 (om inga data finns).

### 3. Följdfrågor
- Hur ska verkliga utlysningar (från t.ex. STIM/Vinnova) importeras till databasen i framtiden?
- Behövs en admin-panel för att lägga till/manually hantera utlysningar?

---
**Obs:** Vid frågor eller behov av hjälp med frontend-designen, se till att ta del av brandboken för rätt färgkod (hex) och typsnitt.
