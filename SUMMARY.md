# FundingRadar — Status Report

**Last updated:** 10 December 2026 (Proposal Studio chat workspace: call context, document reading, long-document support; two commits pushed, awaiting deploy)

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
- **Proposal Studio:** protected pilot tab, reworked 10 Dec 2026 from a form into a chat-first workspace (Samtal / Utkast / Arbetsanteckningar views). Chat with follow-up questions is the primary interface; the draft opens in a rich-text editor (bold, italic, underline, headings, lists, undo/redo, formatted copy/paste) that autosaves as you type. The draft editor handles very long proposals: a 2-million-character limit for rich text and Markdown, keystroke-path serialization moved off autosave, conflict-safe saving, and a verified 40,000-word round-trip. Markdown rendering for replies and drafts with Copy / Add to draft controls. Shared drafts with autosave, call snapshots, reopen after a call leaves the inbox, download as labelled text. Drafts are marked REHEARSAL — NOT FOR SUBMISSION.
- **Attached files:** up to three per proposal via **Bifoga fil** (PDF, DOCX, DOTX, XLSX, TXT; 10 MB each) — any relevant proposal material, not only templates; the AI works from them.
- **Call context for the assistant:** the saved deadline, source link, eligibility and funding terms are sent automatically, and the assistant reads the public documents linked from the call (shown under **Lästa källor**, including read failures). A reply policy retries once if the model asks for call material it already has or returns unexpected output (e.g. stray Chinese characters — root cause not yet confirmed, needs a live `3DI-current` retest).
- **Working notes per proposal:** the assistant maintains a notes file (tasks, next steps, history) that it reads and updates on every AI run to keep context. Stored with the proposal, downloadable as `.txt`, deleted together with the proposal.
- **Local AI drafting assistant:** vLLM serves `3DI-current` at `http://192.168.5.189:8000/v1` and requires a Bearer key. Ollama serves `bge-m3` at `http://192.168.5.189:11434/v1` with 1,024-dimensional embeddings and no key. The assistant reads the opportunity, current draft, and up to 12 labelled excerpts from approved company library entries and attachments. pgvector ranks evidence against the call and drafting task. The default cosine threshold is 0.50, with 0.60 as a tuning reference for Swedish and English documents. If embeddings are unavailable, the assistant uses up to 12 of the most recently updated approved text entries. Token use is bounded: only the three most recent exchanges, capped source excerpts, and an opt-in plain-text draft excerpt are sent.
- **AI relay (`relay/`):** dependency-free Node relay on the office desktop ("dovin", `127.0.0.1:8788`) that injects the model key and proxies chat and embeddings to the office network, exposed over an HTTPS Cloudflare quick tunnel. Coolify uses `PROPOSAL_AI_BASE_URL` / `PROPOSAL_EMBEDDINGS_BASE_URL` pointing at the tunnel. The quick-tunnel URL changes on every restart — update `relay/.env` and the Coolify env vars when that happens (Tailscale Funnel is the stable alternative).
- **Company Library:** shared evidence library with original-file storage (50 MB attachment limit).
- **Sources, Digest, Keywords:** administration tabs.
- **Design:** 3DI brand styling, Albert Sans, responsive.

## Infrastructure

- **Production URL:** `https://fundingradar.node2.3dinteractive.cloud` (web: 200 OK, `/api/opportunities`: 401 without access — verified 9 Dec 2026)
- **Coolify:** app deployed on node2; nginx serves the static frontend and proxies `/api` to the API container.
- **Database:** external Coolify PostgreSQL (`epgdxst46gm9nscr5vwleugm`), pgvector image, DNS 8.8.8.8/8.8.4.8 configured in `docker-compose.yaml`.
- **Repo:** `main` branch, clean apart from local logs, fully pushed to `3diab/funding-radar`. Latest commits: `5c3244e` (call context, document reading, general file upload) and `2445d20` (long-proposal support) — **not yet deployed**, Jonat deploys via Coolify himself. Previously deployed: `cfc0234` "Rework Proposal Studio as an AI chat workspace".

## Going forward

- [x] **Production connectivity:** done via `relay/` — see the relay bullet under What is built. Caveat: the desktop relay and quick tunnel are fragile; a stable URL (Tailscale Funnel or a named tunnel) is still worth setting up.
- [ ] **Deploy the two pending commits** (`5c3244e`, `2445d20`) via Coolify, then verify the reworked workspace end to end: live AI chat, document reading (**Lästa källor**), the stray-Chinese-character issue and a real ~80-page document. Mocked/simulated tests passed, but not against the real model on the deployed site.
- [ ] **Make JohnBot the proposal assistant on the website** (see `PROPOSAL_STUDIO_PILOT.md`):
  - **JohnBot reads Funding Radar's data:** the assistant must be able to read what is stored in Funding Radar — calls in the inbox, Company Library entries and files, and saved drafts — so drafts are built on real data. This needs an access path for JohnBot to the API (a dedicated access token added to `FundingRadar.Api`, scoped and revocable, rather than the shared password).
  - Run the rehearsal cases with the Creative Europe MEDIA reference call through the assistant, and test retrieval/drafting with an approved company profile and redacted prior proposals.

## References

- `FUNDING_SOURCES.md` — verified funding sources for 3DI's stack (mock data removed)
- `SOURCES.md` — configuration, database and deployment references
- `PROPOSAL_STUDIO_PILOT.md` — Proposal Studio pilot plan and rehearsal cases
