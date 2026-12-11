# FundingRadar - Källlista & Referenser

**Senast uppdaterad:** 4 december 2026

## 1. Projekt-konfiguration & Kod
Källkoden som analyserats och modifierats under sessionen:
- **`docker-compose.yaml`** – Innehåller konfiguration för `funding-radar`-tjänsten, databasanslutningar och DNS-inställningar.
- **`src/FundingRadar.Api/Controllers/OpportunitiesController.cs`** – Backend API-kontrollern där "mock-data fallback"-logiken togs bort.
- **`src/FundingRadar.Api/HostedServices/DiscoveryWorker.cs`** – Bakgrundstjänsten där den automatiserade mock-data-inmatningen inaktiverades.
- **`src/FundingRadar.Api/Services/MatchingService.cs`** – Tjänst för regelbaserad matchning.
- **`web/`** – Next.js-mappen för frontend-applikationen.

## 2. Databas & Infrastruktur
Resurser i Coolig som ingår i lösningen:
- **Databasvärd:** `epgdxst46gm9nscr5vwleugm`
- **Databasport:** `5432`
- **Databasnamn:** `fundingradar`
- **Användaridentitet:** `postgres`
- **Databastyp:** PostgreSQL (Extern/Managed via Coolig)
- **Network:** Docker-predefined network inställt i Coolig.

## 3. Deployment & URL:er
Platser där projektet deployas och testas:
- **Produktions-URL:** `https://fundingradar.node2.3dinteractive.cloud`
- **API-endpoints:** 
  - `https://fundingradar.node2.3dinteractive.cloud/api/opportunities` (Hämtar alla)
  - `https://fundingradar.node2.3dinteractive.cloud/api/opportunities/{id}` (Hämtar enskild)
- **Coolig Dashboard:** `https://cloud.3dinteractive.cloud` (Webbläsarverktyg använt för deployment)
- **GitHub Repository:** `https://github.com/JoinyC/funding-radar.git`

## 4. Verksamhetsdata & Varumärke
Lokala filer och dokument som använts som referens:
- **`C:/Users/jonat/Downloads/3DI Brandbook 2026.pdf`** – Källa för färgkoder, logotyper och typsnitt (behöver importeras till frontend).
- **Mock-källor (inaktiverade):** 
  - STIM (Stockholm International Marketing)
  - Fiktiva partners ("Nackademin")
  - Testscenarier för Gaussian Splatting.

## 5. Verktyg & Metoder
Program och metoder som använts:
- **Git** – För versionhantering och push av ändringar till `main`-grenen.
- **Node.js / `curl.exe`** – För att testa HTTP-anrop och kontrollera HTTP-statuskoder.
- **Coolig** – För hosting, database-drift och applikationsoverseeing.

## 6. JohnBot API för Proposal Studio

Sätt `JOHNBOT_API_KEY` i API-tjänstens miljö och skicka `Authorization: Bearer <token>` över HTTPS.
Åtkomsten är avstängd om variabeln saknas eller är tom. Ta bort eller byt värdet och starta om API-tjänsten för att återkalla nyckeln.
Saknad eller felaktig nyckel ger `401`. Giltiga anrop har en gräns på 60 per minut och API-instans. Överskriden gräns ger `429`.

Alla sökvägar är skrivskyddade och använder `GET`.

| Sökväg | Innehåll |
| --- | --- |
| `/api/johnbot/opportunities` | Inkorgens utlysningar med deadline, källänkar, behörighetskrav och finansieringsvillkor |
| `/api/johnbot/company-library` | Poster i företagsbiblioteket |
| `/api/johnbot/company-library/{entryId}` | En post med innehåll |
| `/api/johnbot/company-library/{entryId}/files` | Metadata för postens bilagor |
| `/api/johnbot/company-library/{entryId}/files/{fileId}/text` | Bilagans metadata och extraherade text |
| `/api/johnbot/proposal-drafts` | Sparade ansökningsutkast |
| `/api/johnbot/proposal-drafts/{opportunityId}` | Ett sparat utkast med innehåll |
