#!/usr/bin/env node
import { createHmac } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync, realpathSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const usage = `Mint a local admin JWT for the UKSF API (http://127.0.0.1:5500).

Usage:
  node Scripts/mint-dev-jwt.mjs [--out <file> [--force]] [--hours <n>] [--settings <file>]
  node Scripts/mint-dev-jwt.mjs --check <token-file | ->

Default: print the token to stdout and its expiry to stderr. Send it as "Authorization: Bearer <token>".
--out <file>      write the token to a new file <file> with mode 0600 instead of stdout
--force           with --out, replace an existing <file>
--hours <n>       lifetime in hours (default 24)
--settings <file> the UKSF.Api/appsettings.Development.json of this checkout or the main checkout (default: this checkout's, else the main checkout's)
--check <file>    print the claims, expiry, and whether the token has expired. "-" reads stdin.

The token carries the claims of a normal admin login: MEMBER, ADMIN, COMMAND, NCO, RECRUITER, RECRUITER_LEAD, PERSONNEL, SERVERS.
An expired token gets 401 with JSON {"statusCode":401,"message":"...Lifetime validation failed. The token is expired..."}.
A valid token without the needed role gets 403. A 401 with no expiry message means a wrong key: remint after the API restarts with this settings file.`;

const claim = {
    email: 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress',
    sid: 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/sid',
    nameIdentifier: 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier',
    role: 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role'
};
const adminAccountId = '59e38f10594c603b78aa9dbd';
const adminRoles = ['MEMBER', 'ADMIN', 'COMMAND', 'NCO', 'RECRUITER', 'RECRUITER_LEAD', 'PERSONNEL', 'SERVERS'];
const settingsRelative = join('UKSF.Api', 'appsettings.Development.json');
const valueOptions = ['--out', '--hours', '--settings', '--check'];

const b64 = (value) => Buffer.from(JSON.stringify(value)).toString('base64url');
const fail = (message) => {
    console.error(message);
    process.exit(1);
};

export function mint(tokenKey, hours = 24, now = Math.floor(Date.now() / 1000)) {
    const payload = {
        [claim.email]: 'contact.tim.here@gmail.com',
        [claim.sid]: adminAccountId,
        [claim.nameIdentifier]: adminAccountId,
        [claim.role]: adminRoles,
        iss: 'uksf-issuer',
        aud: 'uksf-audience',
        nbf: now,
        iat: now,
        exp: now + Math.round(hours * 3600)
    };
    const data = `${b64({ alg: 'HS256', typ: 'JWT' })}.${b64(payload)}`;
    return `${data}.${createHmac('sha256', tokenKey).update(data).digest('base64url')}`;
}

export function decode(token) {
    const [header, payload] = token.trim().split('.');
    const parse = (part) => JSON.parse(Buffer.from(part, 'base64url').toString('utf8'));
    return { header: parse(header), payload: parse(payload) };
}

function mainCheckout(repoRoot) {
    try {
        const listing = execFileSync('git', ['-C', repoRoot, 'worktree', 'list', '--porcelain'], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] });
        return listing.split('\n')[0].replace(/^worktree /, '');
    } catch {
        return repoRoot;
    }
}

const samePath = (a, b) => (process.platform === 'win32' ? a.toLowerCase() === b.toLowerCase() : a === b);

function findSettings(explicit) {
    const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
    const allowed = [...new Set([repoRoot, mainCheckout(repoRoot)])]
        .filter((root) => existsSync(root))
        .map((root) => join(realpathSync(root), settingsRelative));
    const candidates = explicit ? [resolve(explicit)] : allowed;
    const found = candidates.find((candidate) => existsSync(candidate));
    if (!found) fail(`No appsettings.Development.json found. Looked in: ${candidates.join(', ')}`);
    const real = realpathSync(found);
    if (!allowed.some((path) => samePath(path, real))) fail(`Refusing to read ${found}: only ${allowed.join(' or ')} is allowed.`);
    return real;
}

function readTokenKey(file) {
    let settings;
    try {
        settings = JSON.parse(readFileSync(file, 'utf8'));
    } catch {
        fail(`Cannot read ${file} as JSON.`);
    }
    const tokenKey = settings?.appSettings?.secrets?.tokenKey;
    if (typeof tokenKey !== 'string' || tokenKey.length === 0) fail(`appSettings.secrets.tokenKey is missing in ${file}`);
    return tokenKey;
}

function describe(token) {
    const { header, payload } = decode(token);
    const expiresAt = new Date(payload.exp * 1000);
    const secondsLeft = payload.exp - Math.floor(Date.now() / 1000);
    return { header, payload, expiresAt: expiresAt.toISOString(), expired: secondsLeft <= 0, secondsLeft };
}

function check(source) {
    let info;
    try {
        info = describe(readFileSync(source === '-' ? 0 : source, 'utf8'));
    } catch {
        fail(`Cannot read a JWT from ${source === '-' ? 'stdin' : source}.`);
    }
    console.log(JSON.stringify(info, null, 2));
    process.exit(info.expired ? 2 : 0);
}

function writeToken(out, token, force) {
    if (force) rmSync(out, { force: true });
    try {
        writeFileSync(out, token, { flag: 'wx', mode: 0o600 });
    } catch (error) {
        fail(error.code === 'EEXIST' ? `${out} already exists. Add --force to replace it.` : `Cannot write ${out} (${error.code}).`);
    }
}

function main(argv) {
    if (argv.includes('--help') || argv.includes('-h')) return console.log(usage);
    const option = (name) => {
        const index = argv.indexOf(name);
        if (index === -1) return undefined;
        const value = argv[index + 1];
        if (value === undefined || value === '' || valueOptions.includes(value) || value === '--force') fail(`${name} needs a value. Run with --help for usage.`);
        return value;
    };

    const checkSource = option('--check');
    if (checkSource !== undefined) return check(checkSource);

    const out = option('--out');
    if (out && process.platform === 'win32') fail('--out cannot make an owner-only file on Windows. Omit --out to print the token.');
    const hours = Number(option('--hours') ?? 24);
    if (!(hours > 0)) fail('--hours must be a positive number');
    const token = mint(readTokenKey(findSettings(option('--settings'))), hours);
    if (out) writeToken(out, token, argv.includes('--force'));
    else console.log(token);
    console.error(`token expires ${describe(token).expiresAt} (${hours} h)${out ? `, written to ${out}` : ''}`);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) main(process.argv.slice(2));
