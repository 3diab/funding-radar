const publicPaths: Record<string, string> = {
  '2025-04692': '/e/chips-ju/chips-ju-test-och-validering-av-ny-2025-04692/',
  '2025-04831': '/e/innovativa-startups/innovativa-startups-2026/',
  '2026-00518': '/e/chips-ju/chips-ju-calls-2026-europeiska-2026-00518/',
  '2026-01106': '/e/eureka-kluster-inom-hallbar-industri/eureka-smart-internationella-2026-01106/',
  '2026-01806': '/e/utlysning-2025-04404/forberedande-projekt-for-det-2026-01806/',
  '2026-01891': '/e/avancerad-digitalisering-industriell-2024-04161/cybersakerhet-ai-och-resiliens/',
  '2026-01892': '/e/avancerad-digitalisering-industriell-2024-04161/effektiv-produktutveckling-av-2026-01892/',
  '2026-01895': '/e/utlysning-for-initiering-av-2026-01816/framtidens-innovativa-losningar-inom-2026-01895/',
  '2026-02019': '/e/avancerad-digitalisering-industriell-2024-04161/industriell-flexibel-energistyrning-med-2026-02019/',
  '2026-02219': '/e/avancerad-digitalisering-industriell-2024-04161/5g-och-automatisering-for-operativ-industrinytta/',
  '2026-03892': '/e/europeiskt-partnerskap-inom-2021-04954/europeiskt-samarbete-for-cell--och-2026-03892/',
  '2026-03975': '/e/partnerskapet-futurefoods/europeiska-samarbeten-for-hallbara-2026-03975/',
};

// Vinnova's data endpoint identifies calls by reference number. Public page slugs vary independently.
export function vinnovaPage(source: URL) {
  const match = /^\/api\/ansokningsomgangar\/(\d{4}-\d{5})\/?$/.exec(source.pathname);
  const path = match && publicPaths[match[1]];
  return path ? `https://www.vinnova.se${path}` : null;
}
