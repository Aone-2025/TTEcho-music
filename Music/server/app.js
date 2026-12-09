#!/usr/bin/env node

process.on('unhandledRejection', (e) => { try { console.log('[unhandledRejection]', e && e.stack ? e.stack : e); } catch (_) {} });
process.on('uncaughtException', (e) => { try { console.log('[uncaughtException]', e && e.stack ? e.stack : e); } catch (_) {} });

async function start() {
  require('./util/runtime').applyCliOverrides();
  await require('./server').startService();
}

start().catch(console.error);
