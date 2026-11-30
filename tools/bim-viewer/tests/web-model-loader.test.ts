import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { cloudModelFromLocation, cloudModelId, downloadCloudModel, validateCloudDescriptor, validateCloudGrant } from '../src/web-model-loader.ts';
import { BV_MAX_FILE_BYTES } from '../src/shared/bv/contracts.ts';

const id = '12345678-1234-1234-1234-123456789abc';
const descriptor = { kind: 'bvzip', fileName: '建筑 A1.zip', size: 4, downloadUrl: `/api/models/${id}/content`, sha256: createHash('sha256').update(Uint8Array.of(80, 75, 3, 4)).digest('hex') };
const signal = () => new AbortController().signal;
const metadata = () => Response.json(descriptor);
const storageOrigin = 'https://project.supabase.co';
const storageUrl = `${storageOrigin}/storage/v1/object/sign/bim-models/${id}/bv/${id}.zip?token=test-signature`;
const grant = () => Response.json({ url: storageUrl, expiresIn: 60 });
const beforeBytes = (input: string): Response | undefined => input.endsWith('/viewer') ? metadata() : input.endsWith('/content') ? grant() : undefined;

test('private library downloads bind the Storage-compatible key to this model, checksum and UTF-8 filename', async () => {
  const libraryId = '91c74058-66e5-8a12-b302-2c6270cdf134';
  const fileName = '设备 模型.obj', bytes = Buffer.from('v 0 0 0');
  const sha256 = createHash('sha256').update(bytes).digest('hex');
  const key = [libraryId, sha256, Buffer.from(fileName).toString('base64url')].join('.');
  const url = storageOrigin + '/storage/v1/object/sign/bim-models/' + id + '/library/' + key + '?token=sample';
  const body = { kind: 'geometry', fileName, size: bytes.length, sha256, downloadUrl: '/api/library/' + libraryId + '/content' };
  const binding = { id: libraryId, sha256, fileName };
  assert.equal(validateCloudGrant({ url, expiresIn: 60 }, storageOrigin, binding), url);
  assert.throws(() => validateCloudGrant({ url: url.replace(key, key.replaceAll('.', '~')), expiresIn: 60 }, storageOrigin, binding));
  assert.throws(() => validateCloudGrant({ url, expiresIn: 60 }, storageOrigin, { ...binding, fileName: 'other.obj' }));
  const file = await downloadCloudModel(libraryId, { signal: signal(), storageOrigin, fetch: async input => {
    if (input === '/api/library/' + libraryId + '/viewer') return Response.json(body);
    if (input === body.downloadUrl) return Response.json({ url, expiresIn: 60 });
    assert.equal(input, url);
    return new Response(bytes);
  } });
  assert.equal(file.name, fileName);
  assert.equal(await file.text(), bytes.toString());
});

test('IFC cloud contract keeps fixed download origin, kind/extension, size and checksum validation', async () => {
  const bytes = new TextEncoder().encode('ISO-10303-21;');
  const ifc = { ...descriptor, kind: 'ifc', fileName: 'sample.ifc', size: bytes.length, sha256: createHash('sha256').update(bytes).digest('hex') };
  const url = storageUrl.replace('/bv/', '/ifc/').replace('.zip?', '.ifc?');
  assert.equal(validateCloudDescriptor(ifc, id).kind, 'ifc');
  assert.throws(() => validateCloudDescriptor({ ...ifc, fileName: 'sample.zip' }, id));
  assert.throws(() => validateCloudDescriptor({ ...ifc, kind: 'bvzip' }, id));
  const file = await downloadCloudModel(id, { signal: signal(), storageOrigin, fetch: async input => input.endsWith('/viewer') ? Response.json(ifc) : input.endsWith('/content') ? Response.json({url,expiresIn:60}) : new Response(bytes) });
  assert.equal(file.name, 'sample.ifc'); assert.equal(file.type, 'application/x-step');
  assert.equal(await file.text(), 'ISO-10303-21;');
});

test('cloud entry is explicit site-only model ID; desktop/local pages and arbitrary URL input cannot opt in', () => {
  const site = { protocol: 'https:', pathname: '/bim-viewer/index.html', hash: `#modelId=${id}` };
  assert.equal(cloudModelFromLocation(site, false), id);
  assert.equal(cloudModelFromLocation(site, true), null);
  assert.equal(cloudModelFromLocation({ ...site, pathname: '/index.html' }, false), null);
  assert.equal(cloudModelFromLocation({ ...site, protocol: 'app:' }, false), null);
  assert.throws(() => cloudModelFromLocation({ ...site, hash: `#modelId=${id}&url=https://example.test/file.zip` }, false), /模型链接无效/);
  assert.throws(() => cloudModelFromLocation({ ...site, hash: `#modelId=${id}&modelId=${id}` }, false), /模型链接无效/);
  for (const value of ['../other', `${id}/content`, 'https://example.test/a.zip', '']) assert.throws(() => cloudModelId(value));
});

test('authenticated metadata and grant precede a credential-free full Storage download', async () => {
  const calls: { input: string; init: RequestInit }[] = [];
  const progress: number[] = [];
  const requestSignal = signal();
  const file = await downloadCloudModel(id, { signal: requestSignal, storageOrigin, onProgress: bytes => progress.push(bytes), fetch: async (input, init) => {
    calls.push({ input, init });
    return beforeBytes(input) ?? new Response(Uint8Array.of(80, 75, 3, 4), { headers: { 'Content-Length': '4' } });
  } });
  assert.equal(file.name, descriptor.fileName); assert.equal(file.type, 'application/zip'); assert.equal(file.size, 4);
  assert.deepEqual([...new Uint8Array(await file.arrayBuffer())], [80, 75, 3, 4]);
  assert.deepEqual(calls.map(call => call.input), [`/api/models/${id}/viewer`, `/api/models/${id}/content`, storageUrl]);
  assert.deepEqual(calls.map(call => call.init.credentials), ['same-origin', 'same-origin', 'omit']);
  for (const call of calls) { assert.equal(call.init.redirect, 'error'); assert.equal(call.init.referrerPolicy, 'no-referrer'); assert.equal(call.init.cache, 'no-store'); assert.equal(call.init.signal, requestSignal); assert.equal(call.init.headers, undefined); }
  assert.deepEqual(progress, [0, 4]);
});

test('descriptor rejects cross-origin, alternate-path, invalid name/type and oversized download contracts before content fetch', () => {
  const invalid = [
    { downloadUrl: 'https://example.test/a.zip' }, { downloadUrl: `//example.test/api/models/${id}/content` },
    { downloadUrl: `/api/models/${id}/content?token=secret` }, { downloadUrl: `/api/models/${id}/../content` },
    { fileName: '../a.zip' }, { fileName: 'a\n.zip' }, { fileName: 'a.rvt' },
    { kind: 'rvt' }, { size: 0 }, { size: 1.5 }, { size: BV_MAX_FILE_BYTES + 1 }, { sha256: 'invalid' },
  ];
  for (const change of invalid) assert.throws(() => validateCloudDescriptor({ ...descriptor, ...change }, id));
});

test('missing authentication/ownership and server errors remain visible without attempting content download', async () => {
  for (const status of [401, 403, 404, 500]) {
    let requests = 0;
    await assert.rejects(downloadCloudModel(id, { signal: signal(), storageOrigin, fetch: async () => { requests++; return new Response('', { status }); } }), status === 401 ? /登录已失效/ : status === 500 ? /HTTP 500/ : /没有查看权限/);
    assert.equal(requests, 1);
  }
});

test('invalid metadata JSON and content denial are not accepted as model bytes', async () => {
  await assert.rejects(downloadCloudModel(id, { signal: signal(), storageOrigin, fetch: async () => new Response('<html>login</html>') }), /下载信息无效/);
  await assert.rejects(downloadCloudModel(id, { signal: signal(), storageOrigin, fetch: async input => input.endsWith('/viewer') ? metadata() : new Response('', { status: 401 }) }), /登录已失效/);
});

test('declared mismatch, actual short stream and actual overflow are rejected', async () => {
  for (const content of [
    () => new Response(Uint8Array.of(1, 2, 3, 4), { headers: { 'Content-Length': '3' } }),
    () => new Response(Uint8Array.of(1, 2, 3)),
    () => new Response(Uint8Array.of(1, 2, 3, 4, 5)),
  ]) await assert.rejects(downloadCloudModel(id, { signal: signal(), storageOrigin, fetch: async input => beforeBytes(input) ?? content() }), /大小|不完整|超过/);
});

test('abort before download performs no network request', async () => {
  const controller = new AbortController(); controller.abort(); let called = false;
  await assert.rejects(downloadCloudModel(id, { signal: controller.signal, storageOrigin, fetch: async () => { called = true; return metadata(); } }), { name: 'AbortError' });
  assert.equal(called, false);
});

test('same-length content replacement fails SHA-256 before a File reaches the model parser', async () => {
  await assert.rejects(downloadCloudModel(id, { signal: signal(), storageOrigin, fetch: async input => beforeBytes(input) ?? new Response(Uint8Array.of(80, 75, 3, 5)) }), /模型文件校验失败/);
});

test('abort during streaming cancels the reader and never returns a partial File', async () => {
  const controller = new AbortController(); let cancelled = false;
  const body = new ReadableStream<Uint8Array>({ start(stream) { stream.enqueue(Uint8Array.of(1)); }, cancel() { cancelled = true; } });
  await assert.rejects(downloadCloudModel(id, { signal: controller.signal, storageOrigin, onProgress(received) { if (received) controller.abort(); },
    fetch: async input => beforeBytes(input) ?? new Response(body),
  }), { name: 'AbortError' });
  assert.equal(cancelled, true);
});

test('grant rejects unconfigured origins, alternate objects, redirects, credentials, fragments and extra tokens', () => {
  for (const url of [
    storageUrl.replace(storageOrigin, 'https://other.supabase.co'), storageUrl.replace('/sign/', '/public/'),
    storageUrl.replace('/bim-models/', '/other-bucket/'), storageUrl.replace('/bv/', '/rvt/'),
    storageUrl.replace('.zip?', '.rvt?'), storageUrl.replace('/bv/', '/%62v/'),
    storageUrl.replace('https://', 'https://user:pass@'), `${storageUrl}#fragment`,
    `${storageUrl}&token=second`, `${storageUrl}&download=true`, storageUrl.replace('test-signature', ''),
  ]) assert.throws(() => validateCloudGrant({ url, expiresIn: 60 }, storageOrigin), /授权无效/);
  for (const expiresIn of [undefined, 0, 61, '60']) assert.throws(() => validateCloudGrant({ url: storageUrl, expiresIn }, storageOrigin));
  for (const origin of ['', `${storageOrigin}/`, 'http://project.supabase.co', 'file:///tmp', 'https://user:pass@project.supabase.co']) assert.throws(() => validateCloudGrant({ url: storageUrl, expiresIn: 60 }, origin));
  const loopback = 'http://127.0.0.1:4321';
  assert.equal(validateCloudGrant({ url: storageUrl.replace(storageOrigin, loopback), expiresIn: 60 }, loopback), storageUrl.replace(storageOrigin, loopback));
});

test('invalid grant or denied Storage stops before parsing without leaking the signed URL in an error', async () => {
  let requests = 0;
  await assert.rejects(downloadCloudModel(id, { signal: signal(), storageOrigin, fetch: async input => {
    requests++; return input.endsWith('/viewer') ? metadata() : Response.json({ url: 'https://evil.test/model.zip', expiresIn: 60 });
  } }), /授权无效/);
  assert.equal(requests, 2);
  await assert.rejects(downloadCloudModel(id, { signal: signal(), storageOrigin, fetch: async input => beforeBytes(input) ?? new Response('', { status: 403 }) }), /没有查看权限/);
  await assert.rejects(downloadCloudModel(id, { signal: signal(), storageOrigin, fetch: async input => input.endsWith('/viewer') ? metadata() : new Response('<html>login</html>') }), /授权无效/);
});

test('abort after grant never opens a Storage request', async () => {
  const controller = new AbortController(); let requests = 0;
  await assert.rejects(downloadCloudModel(id, { signal: controller.signal, storageOrigin, fetch: async input => {
    requests++; if (input.endsWith('/viewer')) return metadata(); controller.abort(); return grant();
  } }), { name: 'AbortError' });
  assert.equal(requests, 2);
});
