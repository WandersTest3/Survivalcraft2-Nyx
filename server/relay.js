const net = require('net');
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');

const PORT = parseInt(process.env.NYX_PORT || '25570', 10);
const DATA = process.env.NYX_DATA || path.join(__dirname, 'accounts.json');
const MAX_ACCOUNTS = parseInt(process.env.NYX_MAX_ACCOUNTS || '500', 10);
const MAX_HOSTS = parseInt(process.env.NYX_MAX_HOSTS || '30', 10);
const MAX_PIPES_PER_HOST = parseInt(process.env.NYX_MAX_PIPES || '8', 10);
const NAME_RE = /^[A-Za-z0-9_]{3,16}$/;
const HASH_RE = /^[0-9a-f]{64}$/;
const LINE_MAX = 256;
const ACCEPT_TIMEOUT_MS = 10000;
const HELLO_TIMEOUT_MS = 8000;
const PING_MS = 10000;

let accounts = {};
try { accounts = JSON.parse(fs.readFileSync(DATA, 'utf8')); } catch (e) { accounts = {}; }

function saveAccounts() {
  const tmp = DATA + '.tmp';
  fs.writeFileSync(tmp, JSON.stringify(accounts));
  fs.renameSync(tmp, DATA);
}

function verifier(hash, salt) {
  return crypto.scryptSync(Buffer.from(hash, 'hex'), Buffer.from(salt, 'hex'), 32).toString('hex');
}

const hosts = new Map();
const pending = new Map();
const failures = new Map();

function tooManyFailures(ip) {
  const f = failures.get(ip);
  return f && f.count >= 8 && Date.now() - f.last < 10 * 60 * 1000;
}
function noteFailure(ip) {
  const f = failures.get(ip) || { count: 0, last: 0 };
  if (Date.now() - f.last > 10 * 60 * 1000) f.count = 0;
  f.count++;
  f.last = Date.now();
  failures.set(ip, f);
}

function reply(sock, text) {
  try { sock.write(text + '\n'); } catch (e) {}
}

function fail(sock, text) {
  try { sock.end(text + '\n'); } catch (e) { sock.destroy(); }
}

function readLine(sock, cb) {
  let buf = Buffer.alloc(0);
  const timer = setTimeout(() => { sock.destroy(); }, HELLO_TIMEOUT_MS);
  const onData = (chunk) => {
    buf = Buffer.concat([buf, chunk]);
    const i = buf.indexOf(10);
    if (i >= 0) {
      sock.removeListener('data', onData);
      sock.pause();
      clearTimeout(timer);
      const line = buf.slice(0, i).toString('utf8').replace(/\r$/, '');
      const rest = buf.slice(i + 1);
      cb(line, rest);
    } else if (buf.length > LINE_MAX) {
      sock.destroy();
    }
  };
  sock.on('data', onData);
  sock.once('close', () => clearTimeout(timer));
  sock.resume();
}

function handleHost(sock, name, hash, ip) {
  if (!NAME_RE.test(name) || !HASH_RE.test(hash)) return fail(sock, 'ERR dados inválidos');
  if (tooManyFailures(ip)) return fail(sock, 'ERR muitas tentativas, espere alguns minutos');
  const key = name.toLowerCase();
  let acc = accounts[key];
  if (!acc) {
    if (Object.keys(accounts).length >= MAX_ACCOUNTS) return fail(sock, 'ERR servidor cheio de contas');
    const salt = crypto.randomBytes(16).toString('hex');
    acc = accounts[key] = { name, salt, verifier: verifier(hash, salt), created: Date.now() };
    saveAccounts();
    console.log('conta criada: ' + name);
  } else {
    const a = Buffer.from(acc.verifier, 'hex');
    const b = Buffer.from(verifier(hash, acc.salt), 'hex');
    if (!crypto.timingSafeEqual(a, b)) {
      noteFailure(ip);
      return fail(sock, 'ERR senha incorreta (esse nome já pertence a outra pessoa)');
    }
  }
  const old = hosts.get(key);
  if (old) old.sock.destroy();
  if (!old && hosts.size >= MAX_HOSTS) return fail(sock, 'ERR servidor cheio de mundos abertos');
  const host = { sock, name: acc.name, pipes: 0 };
  hosts.set(key, host);
  sock.setNoDelay(true);
  sock.setKeepAlive(true, 15000);
  reply(sock, 'OK ' + acc.name);
  console.log('host online: ' + acc.name);
  const ping = setInterval(() => reply(sock, 'PING'), PING_MS);
  sock.on('data', () => {});
  sock.resume();
  sock.on('error', () => {});
  sock.on('close', () => {
    clearInterval(ping);
    if (hosts.get(key) === host) hosts.delete(key);
    console.log('host offline: ' + acc.name);
  });
}

function handleJoin(sock, name, ip) {
  const host = hosts.get(String(name).toLowerCase());
  if (!NAME_RE.test(name)) return fail(sock, 'ERR nome inválido');
  if (!host) return fail(sock, accounts[name.toLowerCase()] ? 'ERR o dono do mundo não está online agora' : 'ERR nome não encontrado');
  if (host.pipes >= MAX_PIPES_PER_HOST) return fail(sock, 'ERR o mundo está cheio');
  const id = crypto.randomBytes(8).toString('hex');
  host.pipes++;
  const timer = setTimeout(() => {
    if (pending.delete(id)) {
      host.pipes--;
      fail(sock, 'ERR o host não respondeu');
    }
  }, ACCEPT_TIMEOUT_MS);
  pending.set(id, { sock, host, timer });
  sock.setNoDelay(true);
  sock.on('error', () => {});
  sock.on('close', () => {
    if (pending.delete(id)) { clearTimeout(timer); host.pipes--; }
  });
  reply(host.sock, 'CONN ' + id);
}

function handleAccept(sock, id, rest) {
  const p = pending.get(id);
  if (!p) return fail(sock, 'ERR desconhecido');
  pending.delete(id);
  clearTimeout(p.timer);
  const client = p.sock;
  const host = p.host;
  sock.setNoDelay(true);
  sock.setKeepAlive(true, 15000);
  client.setKeepAlive(true, 15000);
  let closed = false;
  const done = () => {
    if (closed) return;
    closed = true;
    host.pipes--;
    client.destroy();
    sock.destroy();
  };
  client.on('close', done);
  sock.on('close', done);
  client.on('error', () => {});
  sock.on('error', () => {});
  reply(client, 'OK');
  if (rest && rest.length) client.write(rest);
  client.pipe(sock);
  sock.pipe(client);
  client.resume();
  sock.resume();
}

const server = net.createServer((sock) => {
  const ip = sock.remoteAddress || '?';
  sock.on('error', () => {});
  readLine(sock, (line, rest) => {
    const parts = line.split(' ');
    const cmd = parts[0];
    if (cmd === 'HOST' && parts.length === 3) handleHost(sock, parts[1], parts[2], ip);
    else if (cmd === 'JOIN' && parts.length === 2) handleJoin(sock, parts[1], ip);
    else if (cmd === 'ACCEPT' && parts.length === 2) handleAccept(sock, parts[1], rest);
    else if (cmd === 'CHECK' && parts.length === 1) fail(sock, 'OK nyx-relay 1');
    else fail(sock, 'ERR comando inválido');
  });
});

server.listen(PORT, '0.0.0.0', () => console.log('nyx-relay na porta ' + PORT));
