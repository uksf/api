import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cpSync, linkSync, readFileSync, readdirSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { applyCommand, content, formatted, hook, separateCommand, withRepo } from './pre-commit-hook.fixture.mjs';

const skip = process.platform === 'win32';
const oversized = { UKSF_FORMAT_MAX_FILES: '1' };
const resultOf = output => applyCommand(output).trim().split(' ').at(-1);

test('the printed command does not write through a symbolic link that replaces a directory', { skip }, () => {
    withRepo(['src/Alpha', 'Beta'], ({ repo, outside, git, run, commit, workingCopy }) => {
        cpSync(join(repo, 'src'), outside, { recursive: true });
        rmSync(join(repo, 'src'), { recursive: true });
        symlinkSync(outside, join(repo, 'src'));
        const { status, output } = commit(oversized);
        assert.equal(status, 0, output);
        const separate = run('bash', ['-c', separateCommand(output)]);
        assert.equal(separate.status, 0, separate.stderr);
        const result = resultOf(separate.stdout);
        assert.equal(git('show', `${result}:src/Alpha.cs`), formatted('src/Alpha'));
        assert.equal(git('show', `${result}:Beta.cs`), formatted('Beta'));

        assert.notEqual(run('bash', ['-c', applyCommand(separate.stdout)]).status, 0);
        assert.equal(readFileSync(join(outside, 'Alpha.cs'), 'utf8'), content('src/Alpha'));

        rmSync(join(repo, 'src'));
        git('restore', '--', 'src');
        assert.equal(run('bash', ['-c', applyCommand(separate.stdout)]).status, 0);
        assert.equal(workingCopy('src/Alpha'), formatted('src/Alpha'));
        assert.equal(workingCopy('Beta'), formatted('Beta'));
        assert.equal(readFileSync(join(outside, 'Alpha.cs'), 'utf8'), content('src/Alpha'));
    });
});

test('the printed command does not write through a hard link', () => {
    withRepo(['Alpha', 'Beta'], ({ repo, outside, commit, formatSeparately, workingCopy }) => {
        writeFileSync(outside, content('Alpha'));
        rmSync(join(repo, 'Alpha.cs'));
        linkSync(outside, join(repo, 'Alpha.cs'));
        const { status, output } = commit(oversized);
        assert.equal(status, 0, output);
        formatSeparately(output);
        assert.equal(readFileSync(outside, 'utf8'), content('Alpha'));
        assert.equal(workingCopy('Alpha'), formatted('Alpha'));
        assert.equal(workingCopy('Beta'), formatted('Beta'));
    });
});

test('the printed command keeps staged and unstaged edits, and the result does not replace them', () => {
    withRepo(['Alpha', 'Beta'], ({ git, run, write, commit, staged, workingCopy, temp }) => {
        const { output } = commit(oversized);
        write('Alpha', 'staged edit');
        git('add', 'Alpha.cs');
        write('Beta', 'unstaged edit');
        const before = [git('status', '--porcelain=v2'), git('rev-parse', 'HEAD')];
        const separate = run('bash', ['-c', separateCommand(output)]);
        assert.equal(separate.status, 0, separate.stderr);
        assert.deepEqual([git('status', '--porcelain=v2'), git('rev-parse', 'HEAD')], before);
        assert.equal(git('show', `${resultOf(separate.stdout)}:Alpha.cs`), formatted('Alpha'));
        assert.notEqual(run('bash', ['-c', applyCommand(separate.stdout)]).status, 0);
        assert.equal(staged('Alpha'), 'staged edit');
        assert.equal(workingCopy('Beta'), 'unstaged edit');
        assert.deepEqual(readdirSync(temp), []);
    });
});

test('the printed command retries a failed file, prints the jb error, and still formats the others', () => {
    withRepo(['Alpha', 'Broken', 'Flaky'], ({ git, run, commit }) => {
        const { output } = commit(oversized);
        const separate = run('bash', ['-c', separateCommand(output)]);
        assert.equal(separate.status, 1, separate.stdout);
        assert.match(separate.stdout, /jb output for Broken\.cs ---\nstub reason Broken attempt 2\njb exit code: 3/);
        assert.match(separate.stderr, /1 files failed to format and stay as they were/);
        const result = resultOf(separate.stdout);
        assert.equal(git('diff', '--name-only', 'HEAD', result), 'Alpha.cs\nFlaky.cs\n');
        assert.equal(git('show', `${result}:Flaky.cs`), formatted('Flaky'));
    });
});

test('--since reports an unknown commit and creates nothing', () => {
    withRepo(['Alpha'], ({ run, jbCalls }) => {
        const result = run('bash', [hook, '--since', 'missing']);
        assert.equal(result.status, 1, result.stdout);
        assert.match(result.stderr, /could not find the commits to compare/);
        assert.deepEqual(jbCalls(), []);
        assert.notEqual(run('bash', [hook, '--since']).status, 0);
    });
});
