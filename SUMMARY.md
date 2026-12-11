# FundingRadar — Status Report

**Last updated:** 11 December 2026 (relay restarted with new tunnel URL, library indexing moved to a background worker, read-only JohnBot API added; awaiting Coolify env update and redeploy)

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
- **Repo:** `main` branch, fully pushed to `3diab/funding-radar`. Deployed through `898f8cb` (Jonat, via Coolify). Awaiting next deploy: `79804ed` (company library indexed by a background worker instead of inside the assistant request) and `98bf340` (read-only JohnBot API, `JOHNBOT_API_KEY`, `/api/johnbot/...`).
- **Relay:** restarted 11 Dec 2026; new quick-tunnel URL `https://theta-storage-logo-yellow.trycloudflare.com` recorded in `relay/.env`. Chat and embeddings verified through the tunnel (200 with key, 401 without). Coolify `PROPOSAL_AI_BASE_URL` / `PROPOSAL_EMBEDDINGS_BASE_URL` must be updated to this URL before the AI assistant works again. Tailscale Funnel is installed on dovin but blocked: funnel is not enabled on the tailnet (admin console needed).

## Going forward

- [x] **Production connectivity:** done via `relay/` — see the relay bullet under What is built. Caveat: the desktop relay and quick tunnel are fragile; a stable URL (Tailscale Funnel or a named tunnel) is still worth setting up.
- [ ] **Update Coolify env vars, then redeploy** the pending commits (`79804ed`, `98bf340`): set `PROPOSAL_AI_BASE_URL` and `PROPOSAL_EMBEDDINGS_BASE_URL` to `https://theta-storage-logo-yellow.trycloudflare.com/v1`, and add `JOHNBOT_API_KEY` (a secret only 3DI and JohnBot know; rotate/remove it to revoke). Then verify the reworked workspace end to end: live AI chat, document reading (**Lästa källor**), the stray-Chinese-character issue and a real ~80-page document.
- [x] **JohnBot API access path:** done in `98bf340` — read-only `/api/johnbot` endpoints for opportunities, Company Library entries/attachments and proposal drafts, dedicated bearer key (`JOHNBOT_API_KEY`, empty disables it), 60 req/min rate limit. Documented in `SOURCES.md`.
- [ ] **Enable Tailscale Funnel** on the tailnet (admin console) to replace the ephemeral quick tunnel with `https://dovin.tail5570c0.ts.net`.
- [ ] Run the rehearsal cases with the Creative Europe MEDIA reference call through the assistant, and test retrieval/drafting with an approved company profile and redacted prior proposals.

## References

- `FUNDING_SOURCES.md` — verified funding sources for 3DI's stack (mock data removed)
- `SOURCES.md` — configuration, database and deployment references
- `PROPOSAL_STUDIO_PILOT.md` — Proposal Studio pilot plan and rehearsal cases
