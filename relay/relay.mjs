// 3DI AI relay — lets the FundingRadar container (Coolify node2) reach the
// office-network model servers through Tailscale Funnel.
//
// Endpoints (all require `Authorization: Bearer <RELAY_TOKEN>`):
//   POST /v1/chat/completions  -> vLLM chat model (key injected server-side)
//   POST /v1/embeddings        -> Ollama bge-m3 (no upstream key needed)
//   GET  /v1/models            -> passthrough to the chat server
//
// Run: node relay.mjs   (reads relay/.env; see .env.example)

import { readFileSync } from 'node:fs'
import { createServer } from 'node:http'
import { fileURLToPath } from 'node:url'
import { dirname, join } from 'node:path'
import { timingSafeEqual } from 'node:crypto'

// Load .env next to this script (simple KEY=VALUE, no dependencies).
const here = dirname(fileURLToPath(import.meta.url))
try {
  for (const line of readFileSync(join(here, '.env'), 'utf8').split('\n')) {
    const m = line.match(/^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)\s*$/)
    if (m && !(m[1] in process.env)) process.env[m[1]] = m[2].replace(/^["']|["']$/g, '')
  }
} catch { /* env vars may already be set */ }

const RELAY_TOKEN = process.env.RELAY_TOKEN
const CHAT_URL = process.env.CHAT_URL || 'http://192.168.5.189:8000'
const CHAT_KEY = process.env.CHAT_API_KEY || ''
const EMBED_URL = process.env.EMBED_URL || 'http://192.168.5.189:11434'
const PORT = Number(process.env.PORT) || 8788
const MAX_BODY = 2 * 1024 * 1024 // 2 MB, matches the API's own request limits

if (!RELAY_TOKEN) {
  console.error('RELAY_TOKEN is required. Copy .env.example to .env and fill it in.')
  process.exit(1)
}

function safeEqual(a, b) {
  const ba = Buffer.from(a)
  const bb = Buffer.from(b)
  return ba.length === bb.length && timingSafeEqual(ba, bb)
}

const server = createServer(async (req, res) => {
  const send = (status, body, type = 'application/json') => {
    res.writeHead(status, { 'content-type': type })
    res.end(typeof body === 'string' ? body : JSON.stringify(body))
  }

  if (req.method !== 'POST' && req.method !== 'GET') return send(405, { error: 'Method not allowed' })

  const auth = req.headers.authorization || ''
  if (!auth.startsWith('Bearer ') || !safeEqual(auth.slice(7), RELAY_TOKEN)) {
    console.warn(`${new Date().toISOString()} ${req.method} ${req.url} -> 401 (bad token)`)
    return send(401, { error: 'Invalid relay token' })
  }

  // Route selection.
  let upstream, upstreamAuth, timeoutMs
  if (req.url.startsWith('/v1/chat/completions')) {
    if (!CHAT_KEY) return send(503, { error: 'Relay has no chat key configured' })
    upstream = `${CHAT_URL}/v1/chat/completions`
    upstreamAuth = `Bearer ${CHAT_KEY}`
    timeoutMs = 240_000
  } else if (req.url.startsWith('/v1/embeddings')) {
    upstream = `${EMBED_URL}/v1/embeddings` // Ollama ignores the bearer token
    upstreamAuth = auth
    timeoutMs = 180_000
  } else if (req.url.startsWith('/v1/models') && req.method === 'GET') {
    upstream = `${CHAT_URL}/v1/models`
    upstreamAuth = CHAT_KEY ? `Bearer ${CHAT_KEY}` : ''
    timeoutMs = 15_000
  } else {
    return send(404, { error: 'Unknown relay path' })
  }

  // Read and cap the request body.
  let body = ''
  for await (const chunk of req) {
    body += chunk
    if (body.length > MAX_BODY) {
      req.destroy()
      return send(413, { error: 'Request body too large' })
    }
  }

  // A streaming chat request can stay open for many minutes (a full draft
  // rewrite). Pipe the response through chunk by chunk so bytes keep flowing
  // and no proxy in the middle drops an idle connection.
  const wantsStream = req.url.startsWith('/v1/chat/completions') && /"stream"\s*:\s*true/.test(body)
  try {
    const response = await fetch(upstream, {
      method: req.method === 'GET' ? 'GET' : 'POST',
      headers: {
        ...(req.method === 'GET' ? {} : { 'content-type': 'application/json' }),
        ...(upstreamAuth ? { authorization: upstreamAuth } : {}),
      },
      body: req.method === 'GET' ? undefined : body,
      signal: wantsStream ? undefined : AbortSignal.timeout(timeoutMs),
    })
    console.log(`${new Date().toISOString()} ${req.url} -> ${response.status}${wantsStream ? ' (stream)' : ''}`)
    if (wantsStream && response.body) {
      res.writeHead(response.status, {
        'content-type': response.headers.get('content-type') || 'text/event-stream',
        'cache-control': 'no-cache',
        'x-accel-buffering': 'no',
      })
      for await (const chunk of response.body) res.write(chunk)
      res.end()
      return
    }
    const text = await response.text()
    res.writeHead(response.status, { 'content-type': response.headers.get('content-type') || 'application/json' })
    res.end(text)
  } catch (err) {
    console.error(`${new Date().toISOString()} ${req.url} -> relay error: ${err.message}`)
    if (!res.headersSent) send(502, { error: `Relay could not reach the model server: ${err.message}` })
    else res.end()
  }
})

server.listen(PORT, '127.0.0.1', () => console.log(`3DI AI relay listening on 127.0.0.1:${PORT}`))