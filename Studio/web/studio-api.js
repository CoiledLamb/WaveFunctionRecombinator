// The one place the studio page talks to the engine. Locally that is the WFR Studio server
// (Studio/StudioServer.cs) over http; the hosted web build swaps this file for one that answers the
// same /api calls from a WebAssembly worker, so studio.js never needs to know which it is.
// WFR_TOKEN is set inline by index.html.

// Every POST carries the per-run token the server baked into this page.
function postApi(url, body, opts = {}) {
  const headers = { 'X-Wfr-Token': WFR_TOKEN };
  if (typeof body === 'string') headers['Content-Type'] = 'application/json';
  return fetch(url, { method: 'POST', headers, body, signal: opts.signal });
}

// GET for the read-only lists (examples, snippets).
function getApi(url) {
  return fetch(url);
}
