# FundingRadar — Status Report

**Last updated:** 9 December 2026 (proposal evidence retrieval)

## Summary

FundingRadar is working end to end: it imports EU and Swedish funding calls, scores them against 3DI's company profile, and presents them in a shared inbox with a workflow status. The Proposal Studio pilot is the current active workstream. The app is live on Coolify and protected by a shared password.

## What is built

### Backend (.NET 8, `src/`)
- **Importers:** Vinnova, Creative Europe / European Funding Portal, Eurostars, Formas, and generic website sources. Public call listings are used as a fallback when source imports fail.
- **Matching:** rule-based `MatchingService` scores calls against the company profile (keywords, eligibility, funding rates), with match rationale shown in the UI.
- **Discovery:** `DiscoveryWorker` background service finds and imports new calls automatically.
- **Weekly digest:** scheduled mail digest with configurable recipients.
- **Access:** shared-password gate (PBKDF2, 600k iterations, rate-limited unlock, 12-hour secure cookie). No mock-data fallback remains — the API returns real data or errors.

### Frontend (Next.js static export, `web/`)
- **Inbox:** opportunities with deadlines, grant amounts, funding rates, match score bands, and workflow statuses (Ogranskad / Intressant / Söker partner / Ansöker / Avstår).
- **Proposal Studio:** protected pilot tab. Shared drafts with autosave, call snapshots, reopen after a call leaves the inbox, download as labelled text. Drafts are marked REHEARSAL — NOT FOR SUBMISSION.
- **Local AI drafting assistant:** vLLM serves `3DI-current` at `http://192.168.5.189:8000/v1` and requires a Bearer key. Ollama serves `bge-m3` at `http://192.168.5.189:11434/v1` with 1,024-dimensional embeddings and no key. The assistant reads the opportunity, current draft, and up to 12 labelled excerpts from approved company library entries and attachments. pgvector ranks evidence against the call and drafting task. The default cosine threshold is 0.50, with 0.60 as a tuning reference for Swedish and English documents. If embeddings are unavailable, the assistant uses up to 12 of the most recently updated approved text entries. Suggestions are reviewed before being added to the autosaved draft.
- **Company Library:** shared evidence library with original-file storage (50 MB attachment limit).
- **Sources, Digest, Keywords:** administration tabs.
- **Design:** 3DI brand styling, Albert Sans, responsive.

## Infrastructure

- **Production URL:** `https://fundingradar.node2.3dinteractive.cloud` (web: 200 OK, `/api/opportunities`: 401 without access — verified 9 Dec 2026)
- **Coolify:** app deployed on node2; nginx serves the static frontend and proxies `/api` to the API container.
- **Database:** external Coolify PostgreSQL (`epgdxst46gm9nscr5vwleugm`), pgvector image, DNS 8.8.8.8/8.8.4.8 configured in `docker-compose.yaml`.
- **Repo:** `main` branch, clean, fully pushed to `3diab/funding-radar` (79 commits).

## Going forward

- [ ] **Make JohnBot the proposal assistant on the website** (see `PROPOSAL_STUDIO_PILOT.md`):
  - **Production connectivity:** vLLM and Ollama are reachable only on the office network (`192.168.5.x`). Set up a relay that the Coolify node can reach, then configure `PROPOSAL_AI_BASE_URL` and `PROPOSAL_EMBEDDINGS_BASE_URL` with the relay's API URLs. The chat endpoint uses `PROPOSAL_AI_API_KEY`. Leave `PROPOSAL_EMBEDDINGS_API_KEY` blank for Ollama unless the relay requires a key.
  - **JohnBot reads Funding Radar's data:** the assistant must be able to read what is stored in Funding Radar — calls in the inbox, Company Library entries and files, and saved drafts — so drafts are built on real data. This needs an access path for JohnBot to the API (a dedicated access token added to `FundingRadar.Api`, scoped and revocable, rather than the shared password).
  - Run the rehearsal cases with the Creative Europe MEDIA reference call through the assistant, and test retrieval/drafting with an approved company profile and redacted prior proposals.

## References

- `FUNDING_SOURCES.md` — verified funding sources for 3DI's stack (mock data removed)
- `SOURCES.md` — configuration, database and deployment references
- `PROPOSAL_STUDIO_PILOT.md` — Proposal Studio pilot plan and rehearsal cases
