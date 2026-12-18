#!/usr/bin/env node
import { createHmac } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync, realpathSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';

const usage = `Mint a local admin JWT for the UKSF API (http://127.0.0.1:5500).

Usage:
  node Scripts/mint-dev-jwt.mjs [--hours <n>] [--settings <file>]
  node Scripts/mint-dev-jwt.mjs --check <token-file | ->

Print the token to stdout and its expiry to stderr. Send it as "Authorization: Bearer <token>".
--hours <n>       lifetime in whole hours, 1 to 720 (default 24)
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
    if (!found) fail(`No usable appsettings.Development.json. Allowed: ${allowed.join(' or ')}`);
    const real = realpathSync(found);
    if (!allowed.some((path) => samePath(path, real))) fail(`Refusing --settings: only ${allowed.join(' or ')} is allowed.`);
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
        fail('Cannot read a JWT from the --check source.');
    }
    console.log(JSON.stringify(info, null, 2));
    process.exit(info.expired ? 2 : 0);
}

function parse(argv) {
    const options = { hours: { type: 'string' }, settings: { type: 'string' }, check: { type: 'string' }, help: { type: 'boolean', short: 'h' } };
    try {
        const { values, tokens } = parseArgs({ args: argv, options, strict: true, allowPositionals: false, tokens: true });
        const names = tokens.filter((token) => token.kind === 'option').map((token) => token.name);
        const valid = new Set(names).size === names.length
            && ['hours', 'settings', 'check'].every((name) => values[name] !== '')
            && !(values.check !== undefined && (values.hours !== undefined || values.settings !== undefined))
            && !(values.help && names.length > 1);
        if (valid) return values;
    } catch {}
    fail('Invalid arguments. Run with --help for usage.');
}

function main(argv) {
    const values = parse(argv);
    if (values.help) return console.log(usage);
    if (values.check !== undefined) return check(values.check);

    const hours = Number(values.hours ?? 24);
    if (!(/^\d+$/.test(values.hours ?? '24') && hours >= 1 && hours <= 720)) fail('--hours must be a whole number from 1 to 720');
    const token = mint(readTokenKey(findSettings(values.settings)), hours);
    console.log(token);
    console.error(`token expires ${describe(token).expiresAt} (${hours} h)`);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) main(process.argv.slice(2));
