// Minimal ephemeral token server for vbams Gemini Live API voice Q&A.
// Keeps your real GEMINI_API_KEY on the server and issues short-lived single-use Live API tokens.
// Zero external dependencies (requires Node.js 18+).
//
// Usage:
//   GEMINI_API_KEY=your_key_here node server.mjs
//   POST http://<host>:8787/api/ephemeral-token

import http from 'node:http';

const PORT = Number(process.env.PORT || 8787);
const GEMINI_API_KEY = process.env.GEMINI_API_KEY || '';
const LIVE_MODEL = process.env.VBAMS_LIVE_MODEL || 'models/gemini-3.8-live';
const TOKEN_TTL_MINUTES = Number(process.env.TOKEN_TTL_MINUTES || 15);

if (!GEMINI_API_KEY) {
  console.error('Error: GEMINI_API_KEY environment variable is required.');
  process.exit(1);
}

const server = http.createServer(async (req, res) => {
  res.setHeader('Content-Type', 'application/json');

  if (req.method === 'GET' && req.url === '/health') {
    res.writeHead(200);
    res.end(JSON.stringify({ ok: true, model: LIVE_MODEL }));
    return;
  }

  if (req.method !== 'POST' || req.url !== '/api/ephemeral-token') {
    res.writeHead(404);
    res.end(JSON.stringify({ error: 'Not found. Use POST /api/ephemeral-token' }));
    return;
  }

  try {
    const expireTime = new Date(Date.now() + TOKEN_TTL_MINUTES * 60 * 1000).toISOString();
    const newSessionExpireTime = new Date(Date.now() + 2 * 60 * 1000).toISOString();

    const upstream = await fetch(
      'https://generativelanguage.googleapis.com/v1beta/auth_tokens',
      {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'x-goog-api-key': GEMINI_API_KEY,
        },
        body: JSON.stringify({
          uses: 1,
          expireTime,
          newSessionExpireTime,
          bidiGenerateContentSetup: {
            model: LIVE_MODEL,
          },
        }),
      }
    );

    const text = await upstream.text();
    if (!upstream.ok) {
      res.writeHead(upstream.status);
      res.end(JSON.stringify({ error: 'Gemini auth_tokens error', detail: text }));
      return;
    }

    const data = JSON.parse(text);
    res.writeHead(200);
    res.end(JSON.stringify({ token: data.name, expireTime }));
  } catch (err) {
    res.writeHead(500);
    res.end(JSON.stringify({ error: 'Failed to mint ephemeral token', detail: String(err) }));
  }
});

server.listen(PORT, '0.0.0.0', () => {
  console.log(`[vbams-token-server] Listening on http://0.0.0.0:${PORT}/api/ephemeral-token`);
});
