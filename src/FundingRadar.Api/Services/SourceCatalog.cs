using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FundingRadar.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FundingRadar.Api.Services;

public class SourceCatalog(AppDbContext db)
{
    public const string VinnovaUrl = "https://www.vinnova.se/sok-finansiering/hitta-finansiering/";
    internal const string EurostarsUrl = "https://www.eurekanetwork.org/programmes-and-calls/eurostars/";
    internal const string EuUrl = "https://ec.europa.eu/info/funding-tenders/opportunities/portal/screen/opportunities/calls-for-proposals";
    internal const string FormasUrl = "https://formas.se/";
    private static readonly (string Name, string Url, string Kind)[] Seeds =
    [
        ("Vinnova", VinnovaUrl, "vinnova"),
        ("EU Funding & Tenders · Horizon Europe, EIC, Digital Europe och Creative Europe MEDIA",
            EuUrl, "eu"),
        ("Formas", FormasUrl, "formas"),
        ("Tillväxtverket · Regionalfonden", "https://tillvaxtverket.se/tillvaxtverket/sokfinansiering/planeradeutlysningar.1954.html", "funding"),
        ("Svenska ESF-rådet · ESF+", "https://www.esf.se/utlysningar/", "funding"),
        ("Region Stockholm · Regional utveckling", "https://www.regionstockholm.se/regional-utveckling/finansiering-och-stod-for-regional-utveckling/", "funding"),
        ("Almi · Innovationslån", "https://www.almi.se/lan-finansiering/innovationslan/", "loan"),
        ("Business Region Göteborg · Finansieringsrådgivning", "https://www.businessregiongoteborg.se/foretagande/finansiering", "partner"),
        ("Västra Götalandsregionen · Företagsstöd", "https://www.vgregion.se/regional-utveckling/omraden/naringsliv/foretagsfinansiering/sa-arbetar-vgr-med-foretagsfinansiering/", "funding"),
        ("Eureka · Eurostars", EurostarsUrl, "eurostars"),
        ("Nordic Innovation", "https://www.nordicinnovation.org/", "funding"),
        ("Nordic Innovation House", "https://www.nordicinnovationhouse.com/", "partner"),
        ("Region Skåne · Affärsutvecklingscheckar", "https://utveckling.skane.se/regional-utveckling/verksamhetsomraden/naringsliv/affarsutvecklingscheckar", "funding"),
        ("KK-stiftelsen · Spelutvecklingsforskning", "https://www.kks.se/program/centrum-for-spelutvecklingsforskning/", "partner"),
        ("Knut och Alice Wallenbergs Stiftelse", "https://kaw.wallenberg.org/", "funding"),
        ("Handelsbankens forskningsstiftelser · Samhällsvetenskap", "https://www.forskningsstiftelserna.handelsbanken.se/sv/", "funding"),
        ("Sverige-Amerika Stiftelsen · Forskningsstipendier", "https://sweamfo.se/en/about-us/", "funding"),
        ("European Digital Innovation Hubs", "https://european-digital-innovation-hubs.ec.europa.eu/edih-catalogue", "partner"),
        ("Global Game Jam", "https://globalgamejam.org/", "event"),
        ("Nordic Game Jam", "https://nordicgamejam.com/", "event"),
        ("NASA Space Apps Challenge", "https://www.spaceappschallenge.org/", "event"),
        ("Game Habitat", "https://gamehabitat.se/about", "partner"),
        ("AI Sweden · Partnernätverk", "https://www.ai.se/en/partnership", "partner"),
        ("KTH · Visualization Studio (VIC)", "https://www.kth.se/cst/resenvstruct/vicstudio", "partner"),
        ("InfraVis · 3D, punktmoln och forskningsvisualisering", "https://infravis.se/services-resources/", "partner"),
        ("RISE · EU SME Support", "https://www.ri.se/sv/systeminnovation/innovationsledning/projekt/stod-for-sme-bolag-att-soka-finansiering-inom-eu-och", "partner"),
        ("Enterprise Europe Network · Partnersök", "https://een.ec.europa.eu/partnering-opportunities", "partner"),
        ("Epic MegaGrants", "https://www.unrealengine.com/megagrants", "funding"),
        ("Filminstitutet · Creative Europe MEDIA för spel och immersivt innehåll",
            "https://www.filminstitutet.se/sv/sok-stod/kreativa-europa/vara-stod-utlysningar-och-deadlines/innehallskluster/stod-till-utveckling-av-dataspel-och-immersivt-innehall/", "funding"),
        ("EU Funding & Tenders · Partnersök",
            "https://ec.europa.eu/info/funding-tenders/opportunities/portal/screen/how-to-participate/partner-search", "partner"),
        ("CORDIS · EU-finansierade forskningsprojekt", "https://cordis.europa.eu/projects", "partner"),
        ("European Partnership for Virtual Worlds",
            "https://digital-strategy.ec.europa.eu/en/news/european-commission-launches-european-partnership-virtual-worlds", "partner"),
        ("itch.io · Game jams", "https://itch.io/jams", "event"),
        ("Devpost · Hackathons", "https://devpost.com/hackathons", "event")
    ];

    internal static (string Address, string Kind) Resolve(Uri url, string manualKind)
    {
        var address = new UriBuilder(url) { Fragment = "" }.Uri.AbsoluteUri;
        var normalized = address.TrimEnd('/');
        if (url.Host is "formas.se" or "www.formas.se") return (FormasUrl, "formas");
        if (url.Host is "vinnova.se" or "www.vinnova.se" &&
            url.AbsolutePath.TrimEnd('/') is "" or "/sok-finansiering/hitta-finansiering") return (VinnovaUrl, "vinnova");
        if (url.Host is "eurekanetwork.org" or "www.eurekanetwork.org" &&
            url.AbsolutePath.TrimEnd('/') == "/programmes-and-calls/eurostars") return (EurostarsUrl, "eurostars");
        if (url.Host == "ec.europa.eu" &&
            url.AbsolutePath.TrimEnd('/') == new Uri(EuUrl).AbsolutePath) return (EuUrl, "eu");

        foreach (var seed in Seeds)
            if (seed.Url.TrimEnd('/') == normalized) return (seed.Url, seed.Kind);
        return (address, manualKind);
    }

    public Task EnsureAsync(CancellationToken cancellationToken) => db.Database.ExecuteSqlInterpolatedAsync($"""
        SELECT pg_advisory_xact_lock(823157451);
        CREATE TABLE IF NOT EXISTS "FundingSources" (
            "Id" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            "Name" text NOT NULL,
            "Url" text NOT NULL UNIQUE,
            "Kind" text NOT NULL,
            "Active" boolean NOT NULL
        );
        ALTER TABLE "FundingSources"
            ADD COLUMN IF NOT EXISTS "LastCheckedAt" timestamptz,
            ADD COLUMN IF NOT EXISTS "ScanStatus" text;
        INSERT INTO "FundingSources" ("Name", "Url", "Kind", "Active")
        SELECT name, url, kind, TRUE
        FROM unnest({Seeds.Select(item => item.Name).ToArray()}, {Seeds.Select(item => item.Url).ToArray()},
            {Seeds.Select(item => item.Kind).ToArray()}) AS seed(name, url, kind)
        ON CONFLICT ("Url") DO UPDATE SET "Kind" = EXCLUDED."Kind"
        WHERE "FundingSources"."Kind" <> EXCLUDED."Kind";
        """, cancellationToken);
}
