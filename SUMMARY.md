# FundingRadar — Status Report

**Last updated:** 11 December 2026 (Proposal Studio: .docx/.pdf export, in-place draft editing by the assistant, streaming AI replies end to end; awaiting Coolify redeploy of `a2517a5`)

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
- **Proposal Studio:** protected pilot tab, reworked 10 Dec 2026 from a form into a chat-first workspace (Samtal / Utkast / Arbetsanteckningar views). Chat with follow-up questions is the primary interface; the draft opens in a rich-text editor (bold, italic, underline, headings, lists, undo/redo, formatted copy/paste) that autosaves as you type. The draft editor handles very long proposals: a 2-million-character limit for rich text and Markdown, keystroke-path serialization moved off autosave, conflict-safe saving, and a verified 40,000-word round-trip. Markdown rendering for replies and drafts with Copy / Add to draft controls. **ChatGPT-style draft editing (11 Dec):** the current draft travels with every message, the assistant is instructed to return the *entire* updated draft with the change integrated (never an appended patch), the Utkast pane updates in place without any button press, and the latest AI turn offers **"Ångra AI-skrivningen"**. **Export (11 Dec):** "Hämta .pdf" (primary) and ".docx" buttons replace the old text download — both generated client-side (html2canvas + pdf-lib for A4-paginated PDF, `docx` package for Word), verified end to end; PDF export renders in absolute flow with full height so long drafts are never clipped. Drafts are marked REHEARSAL — NOT FOR SUBMISSION.
- **Attached files:** up to three per proposal via **Bifoga fil** (PDF, DOCX, DOTX, XLSX, TXT; 10 MB each) — any relevant proposal material, not only templates; the AI works from them.
- **Call context for the assistant:** the saved deadline, source link, eligibility and funding terms are sent automatically, and the assistant reads the public documents linked from the call (shown under **Lästa källor**, including read failures). A reply policy retries up to three times if the model asks for call material it already has or returns unexpected output. The stray-Chinese-character issue is root-caused (Qwen4 leaks reasoning tokens into long Swedish generations) and handled: `ProposalReplyPolicy.Repair` strips short stray Han runs while still rejecting genuinely Chinese replies; empty/network-failure retries nudge the model instead of failing the turn.
- **Working notes per proposal:** the assistant maintains a notes file (tasks, next steps, history) that it reads and updates on every AI run to keep context. Stored with the proposal, downloadable as `.txt`, deleted together with the proposal.
- **Local AI drafting assistant:** vLLM serves `3DI-current` at `http://192.168.5.189:8000/v1` and requires a Bearer key (context length 131,072 tokens — plenty for the 16,384-token reply budget). Ollama serves `bge-m3` at `http://192.168.5.189:11434/v1` with 1,024-dimensional embeddings and no key. The assistant reads the opportunity, current draft, and up to 12 labelled excerpts from approved company library entries and attachments. pgvector ranks evidence against the call and drafting task. The default cosine threshold is 0.50, with 0.60 as a tuning reference for Swedish and English documents. If embeddings are unavailable, the assistant uses up to 12 of the most recently updated approved text entries.
- **Streaming AI replies (11 Dec):** full-draft rewrites take minutes. The assistant endpoint streams server-sent events with 15-second heartbeats to the browser, reads the model with `stream: true`, and auto-continues up to four times when generation hits the token limit; the HTTP/AI budget is 8 minutes. Chunk parsing must use case-insensitive JSON options — the model's stream uses lowercase keys (fixed in `a2517a5` after live testing showed every reply being dropped).
- **Direct LAN model access (11 Dec — replaces the relay):** the Coolify nodes run on the office network (`192.168.5.x`), the same subnet as the GPU server, so the API container calls vLLM and Ollama directly: `PROPOSAL_AI_BASE_URL=http://192.168.5.189:8000/v1` and `PROPOSAL_EMBEDDINGS_BASE_URL=http://192.168.5.189:11434/v1` (Coolify env vars, redeployed 11 Dec). This removes the Cloudflare 524/idle-cut failures, the changing quick-tunnel URL and the dovin single point of failure in one move. The old relay (`relay/`, Node on dovin port 8788) and its cloudflared quick tunnel were **retired 11 Dec** — processes killed, no longer needed. `relay/` is kept in the repo for reference only.
- **Company Library:** shared evidence library with original-file storage (50 MB attachment limit).
- **Sources, Digest, Keywords:** administration tabs.
- **Design:** 3DI brand styling, Albert Sans, responsive.

## Infrastructure

- **Production URL:** `https://fundingradar.node2.3dinteractive.cloud` (web: 200 OK, `/api/opportunities`: 401 without access — verified 9 Dec 2026)
- **Coolify:** app deployed on node2; nginx serves the static frontend and proxies `/api` to the API container.
- **Database:** external Coolify PostgreSQL (`epgdxst46gm9nscr5vwleugm`), pgvector image, DNS 8.8.8.8/8.8.4.8 configured in `docker-compose.yaml`.
- **Repo:** `main` branch, fully pushed to `3diab/funding-radar`. Deployed through `e8c2690` (all 11 Dec work is live: in-place draft editing, SSE streaming, case-insensitive stream parsing, brand-styled .docx/.pdf export, stray-token repair, retry hardening).
- **Model connectivity:** direct LAN from the API container to `192.168.5.189` (vLLM `:8000`, Ollama `:11434`), verified live 11 Dec — assistant answered a strategy request end to end. A 4,000-token stress generation completed in 56 s with `finish_reason: stop` and zero stray characters. If the GPU server ever moves off this subnet, the Coolify env vars `PROPOSAL_AI_BASE_URL` / `PROPOSAL_EMBEDDINGS_BASE_URL` (and their API keys) are the only thing that needs to change.

## Going forward

- [x] **Production connectivity:** done — direct LAN from the Coolify API container to the GPU server (11 Dec). The relay/quick-tunnel setup is retired; no tunnel, no dovin dependency, no URL churn.
- [x] **Coolify env vars updated and redeployed** (11 Dec 2026): `79804ed` and `98bf340` are live; `/api/johnbot/opportunities` returns 200 with the key and 401 without or with a wrong one.
- [x] **Verify the reworked workspace end to end in a browser (11 Dec):** live AI chat confirmed working on the deployed site after the direct-LAN switch; stray-character handling proven (repair + retry). Remaining: a real ~80-page document rehearsal.
- [x] **JohnBot API access path:** done in `98bf340` — read-only `/api/johnbot` endpoints for opportunities, Company Library entries/attachments and proposal drafts, dedicated bearer key (`JOHNBOT_API_KEY`, empty disables it), 60 req/min rate limit. Documented in `SOURCES.md`.
- [x] **Long-reply reliability (11 Dec):** SSE heartbeat streaming browser↔API, streaming model calls, 8-minute budget. Root cause of "AI keeps failing" was Cloudflare's ~100 s idle cut, then a case-sensitive JSON bug in the new stream parser (both fixed and committed). The streaming relay was later made obsolete by direct LAN access.
- [x] **Redeploy via Coolify and retest (11 Dec):** deployed through `e8c2690` plus the direct-LAN env vars; assistant retest passed. PDF/.docx export of a long draft still worth a visual check.
- [x] ~~Enable Tailscale Funnel~~ — **obsolete:** direct LAN access removed the need for any tunnel (11 Dec).
- [ ] Run the rehearsal cases with the Creative Europe MEDIA reference call through the assistant, and test retrieval/drafting with an approved company profile and redacted prior proposals.

## References

- `FUNDING_SOURCES.md` — verified funding sources for 3DI's stack (mock data removed)
- `SOURCES.md` — configuration, database and deployment references
- `PROPOSAL_STUDIO_PILOT.md` — Proposal Studio pilot plan and rehearsal cases
