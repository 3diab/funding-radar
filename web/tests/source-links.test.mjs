import assert from 'node:assert/strict';
import test from 'node:test';
import { publicSourceLink } from '../app/source-links.ts';

test('links known calls to public pages and leaves raw feeds unlinked', () => {
  const vinnova = 'https://data.vinnova.se/api/ansokningsomgangar/';
  assert.equal(publicSourceLink(vinnova + '2025-04831'),
    'https://www.vinnova.se/e/innovativa-startups/innovativa-startups-2026/');
  assert.equal(publicSourceLink(vinnova + '9999-99999'), null);
  assert.equal(publicSourceLink('https://api.tech.ec.europa.eu/search-api/prod/rest/search'), null);
  assert.equal(publicSourceLink('https://www.esf.se/wp-json/esf/v1/load-announcements'), null);
  assert.equal(publicSourceLink('https://example.org/calls.JSON'), null);
  assert.equal(publicSourceLink('https://example.org/calls?format=json'), null);
  assert.equal(publicSourceLink('javascript:alert(1)'), null);
  const document = 'https://data.vinnova.se/api/file/2025-04831_9';
  assert.equal(publicSourceLink(document), document);
});

test('uses the public EU topic slug and preserves cascade links', () => {
  const eu = 'https://ec.europa.eu/info/funding-tenders/opportunities/portal/screen/opportunities/';
  assert.equal(publicSourceLink(eu + 'topic-details/HORIZON-CL5-2027-07-D3-28'),
    eu + 'topic-details/horizon-cl5-2027-07-d3-28');
  const cascade = eu + 'competitive-calls-cs/123';
  assert.equal(publicSourceLink(cascade), cascade);
});
