#!/usr/bin/env node
import { createHmac } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { basename, dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const usage = `Mint a local admin JWT for the UKSF API (http://127.0.0.1:5500).

Usage:
  node Scripts/mint-dev-jwt.mjs [--out <file>] [--hours <n>] [--settings <file>]
  node Scripts/mint-dev-jwt.mjs --check <token-file | ->

Default: print the token to stdout and its expiry to stderr. Send it as "Authorization: Bearer <token>".
--out <file>      write the token to <file> instead of stdout
--hours <n>       lifetime in hours (default 24)
--settings <file> use another appsettings.Development.json (default: the repo's, else the main checkout's)
--check <file>    print the claims, expiry, and whether the token has expired. "-" reads stdin.

An expired token gets 401 with JSON {"statusCode":401,"message":"...Lifetime validation failed. The token is expired..."}.
A valid token without the needed role gets 403. A 401 with no expiry message means a wrong key: remint after the API restarts with this settings file.`;

const claim = {
    email: 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress',
    sid: 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/sid',
    role: 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role'
};

const b64 = (value) => Buffer.from(JSON.stringify(value)).toString('base64url');
const fail = (message) => {
    console.error(message);
    process.exit(1);
};

export function mint(tokenKey, hours = 24, now = Math.floor(Date.now() / 1000)) {
    const payload = {
        [claim.email]: 'contact.tim.here@gmail.com',
        [claim.sid]: '59e38f10594c603b78aa9dbd',
        [claim.role]: ['ADMIN', 'COMMAND', 'SERVERS', 'NCO'],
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
        const listing = execFileSync('git', ['-C', repoRoot, 'worktree', 'list', '--porcelain'], { encoding: 'utf8' });
        return listing.split('\n')[0].replace(/^worktree /, '');
    } catch {
        return repoRoot;
    }
}

function findSettings(explicit) {
    const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
    const relative = join('UKSF.Api', 'appsettings.Development.json');
    const candidates = explicit ? [resolve(explicit)] : [join(repoRoot, relative), join(mainCheckout(repoRoot), relative)];
    const found = candidates.find((candidate) => existsSync(candidate));
    if (!found) fail(`No appsettings.Development.json found. Looked in: ${candidates.join(', ')}`);
    if (basename(found) !== 'appsettings.Development.json') fail(`Refusing to read ${found}: only appsettings.Development.json is allowed.`);
    return found;
}

function readTokenKey(file) {
    const tokenKey = JSON.parse(readFileSync(file, 'utf8'))?.appSettings?.secrets?.tokenKey;
    if (typeof tokenKey !== 'string' || tokenKey.length === 0) fail(`appSettings.secrets.tokenKey is missing in ${file}`);
    return tokenKey;
}

function describe(token) {
    const { header, payload } = decode(token);
    const expiresAt = new Date(payload.exp * 1000);
    const secondsLeft = payload.exp - Math.floor(Date.now() / 1000);
    return { header, payload, expiresAt: expiresAt.toISOString(), expired: secondsLeft <= 0, secondsLeft };
}

function main(argv) {
    const option = (name) => {
        const index = argv.indexOf(name);
        return index === -1 ? undefined : argv[index + 1];
    };
    if (argv.includes('--help') || argv.includes('-h')) return console.log(usage);

    const checkSource = option('--check');
    if (checkSource !== undefined) {
        const token = checkSource === '-' ? readFileSync(0, 'utf8') : readFileSync(checkSource, 'utf8');
        const info = describe(token);
        console.log(JSON.stringify({ header: info.header, payload: info.payload, expiresAt: info.expiresAt, expired: info.expired, secondsLeft: info.secondsLeft }, null, 2));
        process.exit(info.expired ? 2 : 0);
    }

    const hours = Number(option('--hours') ?? 24);
    if (!(hours > 0)) fail('--hours must be a positive number');
    const token = mint(readTokenKey(findSettings(option('--settings'))), hours);
    const out = option('--out');
    if (out) writeFileSync(out, token);
    else console.log(token);
    console.error(`token expires ${describe(token).expiresAt} (${hours} h)${out ? `, written to ${out}` : ''}`);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) main(process.argv.slice(2));
