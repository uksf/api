import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { readdirSync } from 'node:fs';
import { content, formatted, hook, numbered, separateCommand, withRepo } from './pre-commit-hook.fixture.mjs';

function peakConcurrency(log) {
    let active = 0;
    return Math.max(...log.map(line => (active += line.startsWith('start') ? 1 : -1)));
}

test('a file that fails once is retried after the parallel pass and the commit lands with its real content', () => {
    withRepo(['Alpha', 'Flaky', 'Zulu'], ({ commit, subject, committed, jbLog, temp }) => {
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(subject(), 'change');
        assert.equal(committed('Alpha'), formatted('Alpha'));
        assert.equal(committed('Flaky'), formatted('Flaky'));
        assert.deepEqual(jbLog().slice(-2), ['start Flaky', 'end Flaky']);
        assert.equal(jbLog().length, 8);
        assert.match(output, /stub reason Flaky attempt 1\njb exit code: 3/);
        assert.deepEqual(readdirSync(temp), []);
    });
});

test('a file that fails twice aborts the commit, prints the jb error, and keeps its content', () => {
    withRepo(['Alpha', 'Broken'], ({ commit, subject, workingCopy, jbLog, temp }) => {
        const { status, output } = commit();
        assert.equal(status, 1, output);
        assert.equal(subject(), 'base');
        assert.match(output, /Failed to format: Broken\.cs\n--- jb output for Broken\.cs ---\nstub reason Broken attempt 2\njb exit code: 3/);
        assert.equal(jbLog().filter(line => line === 'start Broken').length, 2);
        assert.equal(workingCopy('Broken'), content('Broken'));
        assert.deepEqual(readdirSync(temp), []);
    });
});

test('a staged set above the default limit is committed without running jb, and the printed command formats it', () => {
    withRepo(numbered(101), ({ formatSeparately, commit, subject, committed, workingCopy, jbLog }) => {
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(subject(), 'change');
        assert.equal(committed('File0'), content('File0'));
        assert.deepEqual(jbLog(), []);
        assert.match(output, /Skipped formatting: 101 C# files are staged and the limit is 100 \(UKSF_FORMAT_MAX_FILES\)/);

        formatSeparately(output);
        assert.equal(workingCopy('File0'), formatted('File0'));
        assert.equal(workingCopy('File100'), formatted('File100'));
    });
});

test('a file that jb damages on a failed attempt is retried from its staged content', () => {
    withRepo(['Alpha', 'Flaky'], ({ commit, committed, workingCopy }) => {
        const { status, output } = commit({ JB_WRITE_ON_ATTEMPT: '1', JB_WRITE: 'damaged' });
        assert.equal(status, 0, output);
        assert.equal(committed('Flaky'), formatted('Flaky'));
        assert.equal(workingCopy('Flaky'), formatted('Flaky'));
    });
});

test('a failed commit changes neither the index nor the working tree', () => {
    withRepo(['Alpha', 'Broken'], ({ commit, subject, staged, workingCopy }) => {
        const { status, output } = commit({ JB_WRITE_ON_ATTEMPT: '2', JB_WRITE: 'damaged' });
        assert.equal(status, 1, output);
        assert.equal(subject(), 'base');
        for (const name of ['Alpha', 'Broken']) {
            assert.equal(staged(name), content(name));
            assert.equal(workingCopy(name), content(name));
        }
    });
});

const isRunning = pid => spawnSync('ps', ['-o', 'stat=', '-p', String(pid)], { encoding: 'utf8' }).stdout.trim().replace(/^Z.*/, '') !== '';

for (const [phase, attempt, ignoresTerm] of [
    ['the parallel pass', 1, ''],
    ['the retry', 2, ''],
    ['the parallel pass while jb ignores the signal', 1, '1']
]) {
    test(`a hook that is stopped during ${phase} stops every formatter process and changes no file`, { skip: process.platform === 'win32' }, () => {
        withRepo(['Alpha', 'Interrupt'], ({ commit, subject, staged, workingCopy, formatters, aFormatterFinished, temp }) => {
            const { status, output } = commit({ JB_INTERRUPT_ATTEMPT: String(attempt), JB_IGNORE_TERM: ignoresTerm });
            assert.equal(status, 1, output);
            assert.equal(subject(), 'base');
            assert.equal(formatters().length, 2);
            assert.deepEqual(formatters().filter(isRunning), []);
            assert.equal(aFormatterFinished(), false);
            assert.deepEqual(readdirSync(temp), []);
            for (const name of ['Alpha', 'Interrupt']) {
                assert.equal(staged(name), content(name));
                assert.equal(workingCopy(name), content(name));
            }
        });
    });
}

test('a formatting worker that dies aborts the commit and changes no file', () => {
    withRepo(['Alpha', 'Orphan'], ({ commit, subject, staged, workingCopy, temp }) => {
        const { status, output } = commit({ JB_WRITE_ON_ATTEMPT: '1', JB_WRITE: 'damaged' });
        assert.equal(status, 1, output);
        assert.equal(subject(), 'base');
        assert.equal(staged('Orphan'), content('Orphan'));
        assert.equal(workingCopy('Orphan'), content('Orphan'));
        assert.match(output, /Failed to format: Orphan\.cs/);
        assert.deepEqual(readdirSync(temp), []);
    });
});

for (const [prerequisite, remove, message] of [
    ['jb', 'removeJb', /jb\) command not found/],
    ['the settings file', 'removeSettings', /Could not find \.DotSettings file/]
]) {
    test(`a staged set above the limit is committed without ${prerequisite}`, () => {
        withRepo(numbered(3), repo => {
            repo[remove]();
            const { status, output } = repo.commit({ UKSF_FORMAT_MAX_FILES: '2' });
            assert.equal(status, 0, output);
            assert.equal(repo.subject(), 'change');
            assert.deepEqual(repo.jbLog(), []);
            assert.match(output, /Skipped formatting: 3 C# files are staged and the limit is 2/);
            assert.ok(separateCommand(output), output);
        });
    });

    test(`a staged set at the limit is refused without ${prerequisite}`, () => {
        withRepo(numbered(2), repo => {
            repo[remove]();
            const { status, output } = repo.commit({ UKSF_FORMAT_MAX_FILES: '2' });
            assert.equal(status, 1, output);
            assert.equal(repo.subject(), 'base');
            assert.match(output, message);
        });
    });
}

test('UKSF_FORMAT_MAX_FILES sets the largest set that the hook formats', () => {
    withRepo(numbered(3), ({ commit, committed }) => {
        const { status, output } = commit({ UKSF_FORMAT_MAX_FILES: '3' });
        assert.equal(status, 0, output);
        assert.equal(committed('File2'), formatted('File2'));
    });
    withRepo(numbered(3), ({ commit, jbLog }) => {
        const { status, output } = commit({ UKSF_FORMAT_MAX_FILES: '2' });
        assert.equal(status, 0, output);
        assert.deepEqual(jbLog(), []);
    });
});

test('at most four jb processes run at the same time unless UKSF_FORMAT_JOBS changes it', () => {
    withRepo(numbered(9), ({ commit, jbLog }) => {
        const { status, output } = commit({ JB_WAIT_FOR_STARTS: '4' });
        assert.equal(status, 0, output);
        assert.equal(peakConcurrency(jbLog()), 4);
    });
    withRepo(numbered(3), ({ commit, jbLog }) => {
        const { status, output } = commit({ UKSF_FORMAT_JOBS: '1' });
        assert.equal(status, 0, output);
        assert.equal(peakConcurrency(jbLog()), 1);
    });
});

for (const variable of ['UKSF_FORMAT_JOBS', 'UKSF_FORMAT_MAX_FILES']) {
    for (const value of ['0', '-1', 'many', '100000', '18446744073709551616']) {
        test(`${variable}=${value} aborts the commit and names the variable`, () => {
            withRepo(['Alpha'], ({ commit, subject, jbLog }) => {
                const { status, output } = commit({ [variable]: value });
                assert.equal(status, 1, output);
                assert.match(output, new RegExp(`${variable} must be a whole number from 1 to 99999, but it is '${value}'`));
                assert.equal(subject(), 'base');
                assert.deepEqual(jbLog(), []);
            });
        });
    }
}

test('--help prints the usage and changes nothing', () => {
    withRepo(['Alpha'], ({ git, run, jbLog, temp }) => {
        const before = git('status', '--porcelain=v2');
        for (const flag of ['--help', '-h']) {
            const result = run('bash', [hook, flag]);
            assert.equal(result.status, 0, result.stderr);
            assert.match(result.stdout, /^Usage: pre-commit/);
            assert.match(result.stdout, /UKSF_FORMAT_JOBS[^]*Default: 4/);
            assert.match(result.stdout, /UKSF_FORMAT_MAX_FILES[^]*Default: 100/);
        }
        assert.equal(git('status', '--porcelain=v2'), before);
        assert.deepEqual(jbLog(), []);
        assert.deepEqual(readdirSync(temp), []);
    });
});

test('an unknown argument is refused', () => {
    withRepo(['Alpha'], ({ run, jbLog }) => {
        const result = run('bash', [hook, '--bogus']);
        assert.equal(result.status, 2);
        assert.match(result.stderr, /unknown argument '--bogus'/);
        assert.deepEqual(jbLog(), []);
    });
});
