# 3DI AI relay

Small Node 20+ (no dependencies) HTTPS relay so the FundingRadar container on
Coolify node2 can reach 3DI's office-network model servers:

- Chat: vLLM `3DI-current` at `192.168.5.189:8000` (key injected by the relay)
- Embeddings: Ollama `bge-m3` at `192.168.5.189:11434` (no key)

The relay listens on `127.0.0.1:8788` on the host running it (currently
"dovin") and is exposed over HTTPS with a Cloudflare quick tunnel
(`cloudflared tunnel --url http://127.0.0.1:8788`, log in `tunnel.log`).
The quick-tunnel URL is random and changes on every restart; the current one
is recorded in `relay/.env` as `TUNNEL_URL` once known. Tailscale Funnel is an
alternative once a tailnet admin enables it (then the URL is stable:
`https://dovin.tail5570c0.ts.net`).

## Run

```
copy .env.example .env   # fill in RELAY_TOKEN and CHAT_API_KEY
node relay.mjs
bin\cloudflared.exe tunnel --url http://127.0.0.1:8788
```

`bin/cloudflared.exe` is downloaded from GitHub releases (gitignored).

## Coolify settings (FundingRadar app on node2)

- `PROPOSAL_AI_BASE_URL=https://<tunnel-host>/v1`
- `PROPOSAL_AI_API_KEY=<RELAY_TOKEN>`
- `PROPOSAL_EMBEDDINGS_BASE_URL=https://<tunnel-host>/v1`
- `PROPOSAL_EMBEDDINGS_API_KEY=<RELAY_TOKEN>`
- `PROPOSAL_EMBEDDINGS_MODEL=bge-m3`

Every relay request needs `Authorization: Bearer <RELAY_TOKEN>`; a wrong or
missing token gets 401. The real model key never leaves the host.

## Caveat

The relay runs on a desktop with an ephemeral quick-tunnel URL. If "dovin" is
off, the assistant falls back to recent library entries (embeddings) or
returns a 502 (chat). For production, move to an always-on machine and a
stable URL (named Cloudflare tunnel or Tailscale Funnel).