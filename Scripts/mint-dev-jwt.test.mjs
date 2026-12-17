import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createHmac } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { decode, mint } from './mint-dev-jwt.mjs';

const script = fileURLToPath(new URL('./mint-dev-jwt.mjs', import.meta.url));
const roleClaim = 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role';

test('mint signs with the key and sets a 24 h expiry', () => {
    const token = mint('fake-key', 24, 1000);
    const { header, payload } = decode(token);
    assert.deepEqual(header, { alg: 'HS256', typ: 'JWT' });
    assert.equal(payload.exp, 1000 + 86400);
    assert.equal(payload.iss, 'uksf-issuer');
    assert.equal(payload.aud, 'uksf-audience');
    assert.deepEqual(payload[roleClaim], ['ADMIN', 'COMMAND', 'SERVERS', 'NCO']);
    const [h, p, s] = token.split('.');
    assert.equal(s, createHmac('sha256', 'fake-key').update(`${h}.${p}`).digest('base64url'));
});

test('cli prints token to stdout, never the key, and refuses a non-Development file', () => {
    const dir = mkdtempSync(join(tmpdir(), 'mint-dev-jwt-'));
    try {
        const dev = join(dir, 'appsettings.Development.json');
        const prod = join(dir, 'appsettings.json');
        writeFileSync(dev, JSON.stringify({ appSettings: { secrets: { tokenKey: 'super-secret-fake-key' } } }));
        writeFileSync(prod, JSON.stringify({ appSettings: { secrets: { tokenKey: 'super-secret-fake-key' } } }));

        const ok = spawnSync('node', [script, '--settings', dev], { encoding: 'utf8' });
        assert.equal(ok.status, 0);
        assert.equal(ok.stdout.trim().split('.').length, 3);
        assert.ok(!ok.stdout.includes('super-secret-fake-key') && !ok.stderr.includes('super-secret-fake-key'));
        assert.match(ok.stderr, /^token expires \d{4}-\d{2}-\d{2}T/);

        const refused = spawnSync('node', [script, '--settings', prod], { encoding: 'utf8' });
        assert.equal(refused.status, 1);
        assert.match(refused.stderr, /only appsettings\.Development\.json is allowed/);
    } finally {
        rmSync(dir, { recursive: true, force: true });
    }
});

test('--check reports an expired token with exit code 2', () => {
    const dir = mkdtempSync(join(tmpdir(), 'mint-dev-jwt-'));
    try {
        const file = join(dir, 'old.txt');
        writeFileSync(file, mint('k', 1, 1000));
        const result = spawnSync('node', [script, '--check', file], { encoding: 'utf8' });
        assert.equal(result.status, 2);
        const report = JSON.parse(result.stdout);
        assert.equal(report.expired, true);
        assert.equal(report.expiresAt, '1970-01-01T01:16:40.000Z');
    } finally {
        rmSync(dir, { recursive: true, force: true });
    }
});
