import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { chmodSync, copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { delimiter, dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

export const hook = fileURLToPath(new URL('./git-hooks/pre-commit', import.meta.url));

const jbStub = `#!/bin/bash
file="$2"
name=$(basename "$file" .cs)
wait_until() {
    local checks=0
    until "$@" || [ "$checks" -ge 100 ]; do
        sleep 0.1
        checks=$((checks + 1))
    done
}
enough_started() { [ "$(grep -c '^start' "$JB_STATE/log")" -ge "\${JB_WAIT_FOR_STARTS:-0}" ]; }
first_worker_ended() { [ -s "$JB_STATE/worker" ] && ! kill -0 "$(cat "$JB_STATE/worker")" 2>/dev/null; }

printf '%s\\0' "$@" '' >> "$JB_STATE/arguments"
echo "start $name" >> "$JB_STATE/log"
wait_until enough_started
attempt=$(($(cat "$JB_STATE/attempts-$name" 2>/dev/null || echo 0) + 1))
echo "$attempt" > "$JB_STATE/attempts-$name"
echo "end $name" >> "$JB_STATE/log"
case "$name" in
    *Flaky|Orphan|Interrupt) failures=1 ;;
    *Broken) failures=99 ;;
    *) failures=0 ;;
esac
if [ "$name" = "$JB_SAVER" ] && [ "$attempt" = "\${JB_SAVER_ATTEMPT:-1}" ]; then
    if [ "$attempt" = 1 ] && [ "$name.cs" != "$JB_SAVE_TO" ]; then wait_until first_worker_ended; fi
    printf '%s' "$JB_SAVE" > "$JB_REPO/$JB_SAVE_TO"
fi
if [ "$name" = "$JB_RUN_IN" ] && [ "$attempt" = 1 ]; then (cd "$JB_REPO" && bash -c "$JB_RUN") || exit 9; fi
if [ "$name" = Interrupt ] && [ "$attempt" = "$JB_INTERRUPT_ATTEMPT" ]; then
    if [ -n "$JB_IGNORE_TERM" ]; then trap '' TERM; fi
    { sleep 20; echo finished > "$JB_STATE/finished"; } &
    echo "$$ $!" > "$JB_STATE/formatters"
    kill -TERM "$(ps -o ppid= -p "$PPID" | tr -d ' ')"
    wait
fi
if [ "$attempt" -le "$failures" ]; then
    if [ "$attempt" = "\${JB_WRITE_ON_ATTEMPT:-0}" ]; then printf '%s' "$JB_WRITE" > "$file"; fi
    echo "stub reason $name attempt $attempt" >&2
    if [ "$name" = Orphan ]; then kill -9 "$PPID"; fi
    echo "$PPID" > "$JB_STATE/worker"
    exit 3
fi
echo "// formatted" >> "$file"
echo "$PPID" > "$JB_STATE/worker"
`;

const failingGitStub = failing => `#!/bin/bash
case "$*" in
    "${failing}"*)
        echo "stub git failure" >&2
        exit 1
        ;;
esac
PATH="\${PATH#*:}"
exec git "$@"
`;

const savingGitStub = (target, text) => `#!/bin/bash
PATH="\${PATH#*:}"
git "$@"
result=$?
case "$*" in
    "hash-object -- "*|"diff --name-only"*|"diff-files"*|"--literal-pathspecs diff"*) printf '%s' '${text}' > '${target}' ;;
esac
exit "$result"
`;

export const content = name => `class ${name} { }\n`;
export const formatted = name => `${content(name)}// formatted\n`;
export const numbered = count => Array.from({ length: count }, (_, index) => `File${index}`);

const readdirIfPresent = path => (existsSync(path) ? readdirSync(path) : []);
const readIfPresent = path => (existsSync(path) ? readFileSync(path, 'utf8') : '');

export function withRepo(names, body, settings = 'Test.sln.DotSettings') {
    const root = mkdtempSync(join(tmpdir(), 'pre-commit-hook-'));
    try {
        const [repo, bin, state, hooks, temp] = ['repo', 'bin', 'state', 'hooks', 'temp'].map(name => join(root, name));
        [repo, bin, state, hooks, temp].forEach(path => mkdirSync(path));
        writeFileSync(join(bin, 'jb'), jbStub);
        chmodSync(join(bin, 'jb'), 0o755);
        copyFileSync(hook, join(hooks, 'pre-commit'));
        chmodSync(join(hooks, 'pre-commit'), 0o755);

        const inherited = Object.fromEntries(Object.entries(process.env).filter(([key]) => !/^(GIT_|UKSF_FORMAT_)/.test(key)));
        const withoutRealJb = process.env.PATH.split(delimiter).filter(path => !readdirIfPresent(path).some(name => /^jb(\.|$)/.test(name)));
        const baseEnv = {
            ...inherited,
            PATH: [bin, ...withoutRealJb].join(delimiter),
            TMPDIR: temp,
            JB_STATE: state,
            JB_REPO: repo,
            GIT_CONFIG_GLOBAL: '/dev/null',
            GIT_CONFIG_NOSYSTEM: '1'
        };
        const run = (command, args, env = {}) => spawnSync(command, args, { cwd: repo, encoding: 'utf8', env: { ...baseEnv, ...env } });
        const git = (...args) => {
            const result = run('git', args);
            assert.equal(result.status, 0, `git ${args.join(' ')}: ${result.stderr}`);
            return result.stdout;
        };

        git('init', '-q');
        git('config', 'user.name', 'Test');
        git('config', 'user.email', 'test@example.invalid');
        writeFileSync(join(repo, settings), '');
        git('add', '.');
        git('commit', '-qm', 'base');
        git('config', 'core.hooksPath', hooks);
        names.forEach(name => {
            mkdirSync(dirname(join(repo, `${name}.cs`)), { recursive: true });
            writeFileSync(join(repo, `${name}.cs`), content(name));
        });
        git('add', '.');

        body({
            git,
            run,
            temp,
            repo,
            outside: join(root, 'outside.txt'),
            commit: env => {
                const result = run('git', ['commit', '-m', 'change'], env);
                return { status: result.status, output: result.stdout + result.stderr };
            },
            subject: () => git('log', '-1', '--format=%s').trim(),
            committed: name => git('show', `HEAD:${name}.cs`),
            staged: name => git('show', `:0:${name}.cs`),
            failGit: failing => {
                writeFileSync(join(bin, 'git'), failingGitStub(failing));
                chmodSync(join(bin, 'git'), 0o755);
            },
            saveAfterEachCheck: (name, text) => {
                writeFileSync(join(bin, 'git'), savingGitStub(join(repo, `${name}.cs`), text));
                chmodSync(join(bin, 'git'), 0o755);
            },
            addHook: (name, script) => {
                writeFileSync(join(hooks, name), script);
                chmodSync(join(hooks, name), 0o755);
            },
            removeHook: name => rmSync(join(hooks, name)),
            aFormatterFinished: () => existsSync(join(state, 'finished')),
            formatters: () => readIfPresent(join(state, 'formatters')).split(/\s+/).filter(Boolean).map(Number),
            remove: name => rmSync(join(repo, `${name}.cs`)),
            removeJb: () => rmSync(join(bin, 'jb')),
            removeSettings: () => git('rm', '-q', settings),
            formatSeparately: (output, env) => {
                const separate = run('bash', ['-c', separateCommand(output)], env);
                assert.equal(separate.status, 0, separate.stdout + separate.stderr);
                const applied = run('bash', ['-c', applyCommand(separate.stdout)]);
                assert.equal(applied.status, 0, applied.stderr);
            },
            write: (name, text) => writeFileSync(join(repo, `${name}.cs`), text),
            workingCopy: name => readFileSync(join(repo, `${name}.cs`), 'utf8'),
            jbLog: () => readIfPresent(join(state, 'log')).split('\n').filter(Boolean),
            jbCalls: () => readIfPresent(join(state, 'arguments')).split('\0\0').slice(0, -1).map(call => call.split('\0'))
        });
    } finally {
        rmSync(root, { recursive: true, force: true });
    }
}

export const separateCommand = output => output.split('\n').find(line => line.includes(' --since '));
export const applyCommand = output => output.split('\n').find(line => line.includes(' cherry-pick '));
export const restoreCommands = output => output.split('\n').filter(line => line.includes(' --literal-pathspecs restore '));
