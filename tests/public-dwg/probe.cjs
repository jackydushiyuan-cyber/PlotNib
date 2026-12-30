'use strict';
const assert = require('node:assert/strict');
const vm = require('node:vm');
const {gunzipSync} = require('node:zlib');

async function run() {
  const packet = require('node:fs').readFileSync(0);
  const end = packet.indexOf(10);
  const {assets, geometry, name, sha, expect} = JSON.parse(packet.toString('utf8', 0, end));
  const bytes = Uint8Array.from(packet.subarray(end + 1)).buffer;
  const [source, wasm] = assets.split('.').map(s => gunzipSync(Buffer.from(s, 'base64')));
  const messages = [];
  const worker = {
    location: {href: 'file:///worker.js'}, console: {log(){}, warn(){}, error(){}},
    crypto: require('node:crypto').webcrypto, TextDecoder, TextEncoder, performance, setTimeout, clearTimeout,
    postMessage: m => messages.push(structuredClone(m))
  };
  worker.self = worker;
  vm.runInNewContext(source.toString(), worker, {
    filename: 'worker.js', contextCodeGeneration: {strings: false, wasm: true}
  });
  await worker.onmessage({data: {binary: new Uint8Array(wasm), bytes, progress: true}});

  const terminal = messages.pop();
  const stages = messages.map(m => m.progress).filter((stage, i, all) => !i || stage !== all[i-1]);
  const order = ['init', 'read', 'convert', 'preflight', 'project', 'send'];
  assert.deepEqual(stages, order.slice(0, order.indexOf(expect.stage || 'send') + 1));
  if (expect.code) {
    assert.ok(!terminal.context && typeof terminal.error === 'string');
    assert.equal(terminal.code, expect.code);
    for (const token of expect.contains) assert.ok(terminal.error.includes(token), `missing ${token}`);
    return {stage: stages.at(-1), code: terminal.code, error: terminal.error};
  }

  const c = terminal.context;
  assert.ok(c && !terminal.error, terminal.error || 'no context');
  const boundedRows = vm.runInNewContext(geometry +
    '\nvalidateContext(input).rows.filter(row => valid(bounds(row).box)).length',
    {input: {...c, name, sha}}, {
      filename: 'geometry.js', timeout: 8000, contextCodeGeneration: {strings: false, wasm: false}
    });
  const summary = {
    rows: c.rows.length, boundedRows, empty: c.rows.filter(r => !r.parts.length).length,
    partial: c.rows.filter(r => r.partial).length, unknown: c.unknown, incomplete: c.incomplete,
    native: c.native, issue: c.issue
  };
  assert.deepEqual(summary, expect);
  return summary;
}

run().then(summary => console.log(JSON.stringify(summary))).catch(err => {
  console.error(err.message);
  process.exitCode = 1;
});
