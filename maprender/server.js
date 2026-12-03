// Sim map renderer: MapLibre Native behind a loopback HTTP server, for the desktop head's
// IFleetMapSnapshotter (src/SimMapSnapshotter.cs). One map per id, one render at a time per map.
//   POST /open?id=N         body: style JSON
//   POST /render?id=N&lat=&lon=&zoom=&bearing=&pitch=&w=&h=   -> raw RGBA, top row first
//   POST /close?id=N
// argv: port, parent pid (the server exits when the parent does).
const http = require('http');
const zlib = require('zlib');
const mbgl = require('@maplibre/maplibre-gl-native');

process.on('uncaughtException', (e) => console.error('[maprender] ' + (e && e.stack || e)));

const port = parseInt(process.argv[2] || '8791', 10);
const parent = parseInt(process.argv[3] || '0', 10);
const maps = new Map();
let lastDump = 0;

// Node's http client, not fetch: undici asserts on the app's server's connection handling.
function request(req, callback) {
  let done = false;
  const finish = (err, data) => { if (done) return; done = true; err ? callback(err) : data ? callback(null, { data }) : callback(); };
  try {
    http.get(req.url, { agent: false, headers: { 'Accept-Encoding': 'gzip' } }, (res) => {
      const chunks = [];
      res.on('data', (c) => chunks.push(c));
      res.on('error', (e) => finish(e));
      res.on('end', () => {
        if (res.statusCode === 404 || res.statusCode === 204) return finish();
        if (res.statusCode < 200 || res.statusCode >= 300) return finish(new Error(`HTTP ${res.statusCode} ${req.url}`));
        let data = Buffer.concat(chunks);
        if (/gzip/i.test(res.headers['content-encoding'] || '')) {
          try { data = zlib.gunzipSync(data); } catch (e) { return finish(e); }
        }
        finish(null, data);
      });
      res.on('close', () => { if (!res.complete) finish(new Error('connection closed ' + req.url)); });
    }).on('error', (e) => finish(e));
  } catch (e) { finish(e); }
}

function body(req) {
  return new Promise((resolve) => {
    const chunks = [];
    req.on('data', (c) => chunks.push(c));
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
  });
}

function unpremultiply(buf) {
  for (let i = 0; i < buf.length; i += 4) {
    const a = buf[i + 3];
    if (a !== 0 && a !== 255) {
      buf[i] = Math.min(255, Math.round((buf[i] * 255) / a));
      buf[i + 1] = Math.min(255, Math.round((buf[i + 1] * 255) / a));
      buf[i + 2] = Math.min(255, Math.round((buf[i + 2] * 255) / a));
    }
  }
  return buf;
}

function close(id) {
  const m = maps.get(id);
  if (m) { try { m.release(); } catch { } maps.delete(id); }
}

http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://127.0.0.1');
  const id = url.searchParams.get('id') || '0';
  const fail = (code, msg) => { res.writeHead(code, { 'Content-Type': 'text/plain' }); res.end(msg); };
  try {
    if (url.pathname === '/open') {
      const style = await body(req);
      close(id);
      const map = new mbgl.Map({ request, ratio: 1 });
      map.load(JSON.parse(style));
      maps.set(id, map);
      res.writeHead(200); res.end('ok');
    } else if (url.pathname === '/render') {
      const map = maps.get(id);
      if (!map) return fail(404, 'not open');
      const q = (k) => parseFloat(url.searchParams.get(k) || '0');
      const options = {
        center: [q('lon'), q('lat')], zoom: q('zoom'), bearing: q('bearing'), pitch: q('pitch'),
        width: Math.max(1, q('w') | 0), height: Math.max(1, q('h') | 0),
      };
      map.render(options, (err, buffer) => {
        if (err) return fail(500, String(err.message || err));
        res.writeHead(200, { 'Content-Type': 'application/octet-stream' });
        const rgba = unpremultiply(buffer);
        res.end(rgba);
        // Debug: with a file named `dump` beside this script, the last picture lands in last.rgba/.json.
        if (Date.now() - lastDump > 3000 && require('fs').existsSync(__dirname + '/dump')) {
          lastDump = Date.now();
          require('fs').writeFileSync(__dirname + '/last.rgba', rgba);
          require('fs').writeFileSync(__dirname + '/last.json', JSON.stringify(options));
        }
      });
    } else if (url.pathname === '/close') {
      close(id);
      res.writeHead(200); res.end('ok');
    } else {
      fail(404, 'no route');
    }
  } catch (e) {
    fail(500, String(e.message || e));
  }
}).listen(port, '127.0.0.1', () => console.log(`[maprender] listening on 127.0.0.1:${port}`));

if (parent > 0) {
  setInterval(() => {
    try { process.kill(parent, 0); } catch { process.exit(0); }
  }, 2000);
}
