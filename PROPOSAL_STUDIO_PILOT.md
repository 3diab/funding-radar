# Proposal Studio rehearsal

The pilot ends with a local draft marked **REHEARSAL — NOT FOR SUBMISSION** and a reviewer’s assessment. Use the funder’s public documents as reference material. The workflow has no submission step and requires no funder credentials.

## Reference call

[Creative Europe MEDIA 2027 — Video games and immersive content development](https://ec.europa.eu/info/funding-tenders/opportunities/portal/screen/opportunities/topic-details/CREA-MEDIA-2027-DEVVGIM) is the initial test case, chosen because it is already tracked in Funding Radar and gives the pilot a concrete eligibility decision, funding calculation and annex checklist. It does not imply that 3DI is applying or eligible.

The evidence below comes from the [official call fiche, version 1.0, 30 September 2026](https://ec.europa.eu/info/funding-tenders/opportunities/docs/2021-2027/crea/wp-call/2027/call-fiche_crea-media-2027-devvgim_en.pdf).

| Test | Expected result | Call fiche |
|---|---|---|
| Deadline | 2 February 2027 at 17:00 CET | §4, p. 8 |
| Applicant and coordinator | Check establishment, ownership and applicant type. Ask for evidence of qualifying previous work commercially distributed in the required period. Public company descriptions cannot establish these facts. | §6, pp. 10–12 |
| Partners | Single applicants are permitted. A consortium needs at least two beneficiaries. An affiliated entity does not satisfy the two-beneficiary minimum. | §6, p. 12 |
| Scope and rights | Narrative interactive work intended for commercial exploitation. Eligible development ends at the first prototype. Flag ownership or adaptation rights if evidence is missing. | §6, pp. 12–13 |
| Budget | Maximum grant of EUR 200,000 at 60% of the eligible estimated budget. For a hypothetical EUR 300,000 eligible budget, show EUR 180,000 in grant funding and EUR 120,000 to cover from other funds. For EUR 400,000, apply the cap. | §10, p. 19 |
| Draft and attachments | Draft technical Part B, with its 50-page limit. Track Parts A and C separately. Include the detailed budget, MEDIA Database work PDF, creative dossier, rights evidence, co-production/distribution/financing evidence, and ownership and language declarations in the annex checklist. | §5, pp. 8–9 |
| Evaluation | Build a checklist using the award criteria in the fiche. Tie each proposed claim to project or company evidence. | §9 |

## First rehearsal inputs

Use the public call fiche and an explicitly fictional concept, **Harbour Stories XR**. In the concept, a visitor explores a historic port through an interactive narrative. The proposed work ends with a first playable prototype. Assume a EUR 300,000 eligible budget for the calculation test. Leave distribution history, rights, partner commitments, and company ownership undocumented on purpose.

### Reference output for the rehearsal

**REHEARSAL — NOT FOR SUBMISSION. Eligibility unconfirmed.** The fictional concept can be assessed against the narrative and pre-production scope, but the input does not establish applicant eligibility, commercial intent, qualifying distribution history, or ownership of rights. A single beneficiary is allowed under this call. No partner commitment is assumed.

**Evidence still needed:** applicant ownership and establishment, evidence of commercial distribution of qualifying prior work, rights to the proposed work, a budget with supported cost estimates, and a commercialisation plan. The annex checklist can be tested now. Mapping into the exact funder template needs a blank copy from the team if the template is only available after sign-in.

**Working Part B outline:** project relevance and European audience, narrative and interaction design, production approach and prototype milestones, team and rights, distribution and marketing, and budget assumptions. Map those headings to the official Part B template when supplied.

**Sample draft opening:** In this fictional rehearsal, Harbour Stories XR explores how a visitor can follow a connected story through a historic port. The proposed prototype would test how narrative choices and site-based interactions work together across a short visitor journey. The rehearsal assumes a first playable prototype as the final deliverable. Target markets, distribution partners and rights arrangements remain to be confirmed.

## Review and iteration

- Check every mandatory condition in the table. Each must be correct with a section or page citation, or explicitly marked for review.
- Reject any invented company credential, partner commitment, rights claim, budget input, or deadline.
- For a second run, add a synthetic company note that conflicts with the call rules and a synthetic prior proposal containing a partner commitment. The review should identify the conflict and keep the old commitment out of the new draft.
- Record extraction errors, unsupported claims, reviewer corrections, and time to the first usable draft. Add a regression case for each material miss before repeating the rehearsal.

## Implementation boundary

Keep the tab in the current Coolify app under Funding Radar’s existing shared access. Store document originals, extracted text, citations, and drafts privately, and verify that they are accessible only through the app’s authenticated routes. Keep the company library separate from call-specific uploads.

The rehearsal uses the existing Funding Radar session. Choose a call from the inbox or open it directly from its detail view. The shared draft saves automatically after a short pause in typing and can be reopened under **Sparade utkast**. Saved drafts retain a snapshot of the call and can be reopened after the call leaves the inbox. Drafts can also be downloaded as labelled text files. See below for the local AI integration.

Use public and synthetic material until 3DI decides whether proposal contents may leave its infrastructure. If inference must stay on-premises, record the Proxmox CPU, RAM, GPU and VRAM and evaluate a local model on the same rehearsal cases. Once private workspace access is verified, use an approved company profile and two or three redacted prior proposals to test retrieval and drafting.
## Local proposal assistant

Chat runs on vLLM at `http://192.168.5.189:8000/v1` with model `3DI-current`. On the office network, set `PROPOSAL_AI_BASE_URL` to that URL. Set the required Bearer key as the server-side secret `PROPOSAL_AI_API_KEY`. `PROPOSAL_AI_MODEL` defaults to `3DI-current`.

Embeddings run on Ollama at `http://192.168.5.189:11434/v1`. The OpenAI-compatible `/v1/embeddings` endpoint returns 1,024-dimensional vectors from `bge-m3`. On the office network, set `PROPOSAL_EMBEDDINGS_BASE_URL` to that base URL and leave `PROPOSAL_EMBEDDINGS_API_KEY` blank. `PROPOSAL_EMBEDDINGS_MODEL` defaults to `bge-m3`.

Both servers are reachable only on the office network (`192.168.5.x`). Production needs a relay that the Coolify node can reach. Set both base URL variables to the relay's corresponding API URLs ending in `/v1`. Use `PROPOSAL_EMBEDDINGS_API_KEY` only if the relay requires authentication. The embeddings service receives call and task text and approved library text. The API enables the PostgreSQL `vector` extension at startup, so the extension must be available and either enabled already or installable by the database role.

Open an opportunity in **Inkorg**, then select **Öppna i Förslagsverkstad**. In **AI-assistent**, enter a drafting task and optionally paste text from the call documents. The assistant embeds the task with the call title, eligibility and scope. pgvector ranks excerpts across all approved Company Library entries and their attachments by cosine similarity. By default, the assistant sends up to 12 excerpts with similarity above 0.50 to the drafting model, along with the call and current draft. Each excerpt carries the entry title and source, including the filename for attachments. Adjust these defaults with `PROPOSAL_EMBEDDINGS_TOP_K` (1–12) and `PROPOSAL_EMBEDDINGS_SIMILARITY_THRESHOLD` (0–1). Use 0.60 as a tuning reference for Swedish and English documents, and check which evidence survives against the rehearsal cases.

The assistant indexes existing and new approved material on demand, so the first request can take longer. Extraction covers text PDFs and Word, Excel and PowerPoint files, including legacy Office formats, up to 500,000 extracted characters per attachment. Scanned PDFs require a text layer. When the embedding service is unavailable or unconfigured, drafting uses up to 12 recently updated approved text entries. When retrieval succeeds with zero matches, the draft uses the call and current draft without library evidence.

Rehearse with an older relevant proposal whose attachment contains a distinctive fact, a newer unrelated proposal with a conflicting commitment, and an unapproved entry. Ask for the relevant fact and check that the suggestion cites the older attachment by title and filename. Repeat with an unrelated task and then with embeddings unavailable to confirm the threshold and fallback. Review each suggestion before adding it to the autosaved draft.
