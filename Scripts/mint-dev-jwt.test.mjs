import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createHmac } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { chmodSync, copyFileSync, mkdirSync, mkdtempSync, readFileSync, rmSync, statSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { decode, mint } from './mint-dev-jwt.mjs';

const script = fileURLToPath(new URL('./mint-dev-jwt.mjs', import.meta.url));
const roleClaim = 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role';
const nameIdentifierClaim = 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier';
const sidClaim = 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/sid';
const fakeKey = 'super-secret-fake-key';
const settingsJson = JSON.stringify({ appSettings: { secrets: { tokenKey: fakeKey } } });

function withRepo(body) {
    const root = mkdtempSync(join(tmpdir(), 'mint-dev-jwt-'));
    try {
        mkdirSync(join(root, 'Scripts'));
        mkdirSync(join(root, 'UKSF.Api'));
        copyFileSync(script, join(root, 'Scripts', 'mint-dev-jwt.mjs'));
        const run = (...args) => spawnSync('node', [join(root, 'Scripts', 'mint-dev-jwt.mjs'), ...args], { encoding: 'utf8', cwd: root });
        body({ root, dev: join(root, 'UKSF.Api', 'appsettings.Development.json'), run });
    } finally {
        rmSync(root, { recursive: true, force: true });
    }
}

const assertNoLeak = (result, secret) => assert.ok(!result.stdout.includes(secret) && !result.stderr.includes(secret));

test('mint signs with the key and carries the claims of an admin login', () => {
    const token = mint('fake-key', 24, 1000);
    const { header, payload } = decode(token);
    assert.deepEqual(header, { alg: 'HS256', typ: 'JWT' });
    assert.equal(payload.exp, 1000 + 86400);
    assert.equal(payload.iss, 'uksf-issuer');
    assert.equal(payload.aud, 'uksf-audience');
    assert.deepEqual(payload[roleClaim], ['MEMBER', 'ADMIN', 'COMMAND', 'NCO', 'RECRUITER', 'RECRUITER_LEAD', 'PERSONNEL', 'SERVERS']);
    assert.equal(payload[sidClaim], '59e38f10594c603b78aa9dbd');
    assert.equal(payload[nameIdentifierClaim], '59e38f10594c603b78aa9dbd');
    const [h, p, s] = token.split('.');
    assert.equal(s, createHmac('sha256', 'fake-key').update(`${h}.${p}`).digest('base64url'));
});

test('cli prints a token from the checkout settings and never the key', () => {
    withRepo(({ dev, run }) => {
        writeFileSync(dev, settingsJson);
        const ok = run();
        assert.equal(ok.status, 0);
        assert.equal(ok.stdout.trim().split('.').length, 3);
        assertNoLeak(ok, fakeKey);
        assert.match(ok.stderr, /^token expires \d{4}-\d{2}-\d{2}T/);
    });
});

test('cli refuses settings that are not this checkout appsettings.Development.json', () => {
    withRepo(({ root, dev, run }) => {
        const prod = join(root, 'UKSF.Api', 'appsettings.json');
        writeFileSync(prod, settingsJson);
        const outside = mkdtempSync(join(tmpdir(), 'mint-dev-jwt-outside-'));
        try {
            const copied = join(outside, 'appsettings.Development.json');
            writeFileSync(copied, settingsJson);
            for (const settings of [prod, copied]) {
                const refused = run('--settings', settings);
                assert.equal(refused.status, 1, settings);
                assert.match(refused.stderr, /^Refusing to read .* only .*UKSF\.Api[\\/]appsettings\.Development\.json is allowed\./);
                assert.equal(refused.stdout, '');
            }
            symlinkSync(prod, dev);
            const linked = run();
            assert.equal(linked.status, 1);
            assert.match(linked.stderr, /^Refusing to read /);
            assert.equal(linked.stdout, '');
        } finally {
            rmSync(outside, { recursive: true, force: true });
        }
    });
});

test('cli reports unreadable or invalid settings by path only', () => {
    withRepo(({ dev, run }) => {
        const content = '{"appSettings":{"secrets":{"tokenKey":"leaky-key-value" broken';
        writeFileSync(dev, content);
        const invalid = run();
        assert.equal(invalid.status, 1);
        assert.match(invalid.stderr, /^Cannot read .*appsettings\.Development\.json as JSON\.\n$/);
        assertNoLeak(invalid, 'leaky-key-value');

        rmSync(dev);
        mkdirSync(dev);
        const directory = run();
        assert.equal(directory.status, 1);
        assert.match(directory.stderr, /^Cannot read .*appsettings\.Development\.json as JSON\.\n$/);
    });
});

test('--out creates a 0600 file, refuses an existing file, and --force replaces it as 0600', { skip: process.platform === 'win32' }, () => {
    withRepo(({ root, dev, run }) => {
        writeFileSync(dev, settingsJson);
        const out = join(root, 'token.txt');
        const created = run('--out', out);
        assert.equal(created.status, 0);
        assert.equal(created.stdout, '');
        assert.equal(readFileSync(out, 'utf8').split('.').length, 3);
        assert.equal(statSync(out).mode & 0o777, 0o600);

        writeFileSync(out, 'keep me');
        chmodSync(out, 0o644);
        const refused = run('--out', out);
        assert.equal(refused.status, 1);
        assert.match(refused.stderr, /already exists\. Add --force to replace it\./);
        assert.equal(readFileSync(out, 'utf8'), 'keep me');

        const forced = run('--out', out, '--force');
        assert.equal(forced.status, 0);
        assert.equal(readFileSync(out, 'utf8').split('.').length, 3);
        assert.equal(statSync(out).mode & 0o777, 0o600);
    });
});

test('an option without a value fails before the settings are read', () => {
    withRepo(({ run }) => {
        for (const args of [['--check'], ['--out'], ['--hours'], ['--settings'], ['--check', '--out', 'x'], ['--out', '--force'], ['--out', '']]) {
            const result = run(...args);
            assert.equal(result.status, 1, args.join(' '));
            assert.match(result.stderr, /^--\w+ needs a value\. Run with --help for usage\.\n$/, args.join(' '));
            assert.equal(result.stdout, '');
        }
    });
});

test('--check reports an expired token with exit code 2', () => {
    withRepo(({ root, run }) => {
        const file = join(root, 'old.txt');
        writeFileSync(file, mint('k', 1, 1000));
        const result = run('--check', file);
        assert.equal(result.status, 2);
        const report = JSON.parse(result.stdout);
        assert.equal(report.expired, true);
        assert.equal(report.expiresAt, '1970-01-01T01:16:40.000Z');
    });
});

test('--check rejects a missing or malformed token without quoting it', () => {
    withRepo(({ root, run }) => {
        const file = join(root, 'bad.txt');
        writeFileSync(file, 'secret-looking-garbage.more');
        for (const source of [file, join(root, 'missing.txt')]) {
            const result = run('--check', source);
            assert.equal(result.status, 1, source);
            assert.equal(result.stderr, `Cannot read a JWT from ${source}.\n`);
            assertNoLeak(result, 'secret-looking-garbage');
        }
    });
});
