import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cpSync, linkSync, readFileSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { content, formatted, hook, restoreCommands, withRepo } from './pre-commit-hook.fixture.mjs';

const skip = process.platform === 'win32';
const newer = 'class Newer { }\n';

test('a save right after the last check of the working file survives', () => {
    withRepo(['Alpha'], ({ saveAfterEachCheck, run, workingCopy, staged }) => {
        saveAfterEachCheck('Alpha', newer);
        const result = run('bash', [hook]);
        assert.equal(result.status, 0, result.stdout + result.stderr);
        assert.equal(workingCopy('Alpha'), newer);
        assert.equal(staged('Alpha'), formatted('Alpha'));
    });
});

test('a file outside the repository survives when a symbolic link replaces its directory', { skip }, () => {
    withRepo(['src/Alpha'], ({ repo, outside, commit, committed }) => {
        cpSync(join(repo, 'src'), outside, { recursive: true });
        rmSync(join(repo, 'src'), { recursive: true });
        symlinkSync(outside, join(repo, 'src'));
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(readFileSync(join(outside, 'Alpha.cs'), 'utf8'), content('src/Alpha'));
        assert.equal(committed('src/Alpha'), formatted('src/Alpha'));
    });
});

test('another hard link to a staged file keeps its content', () => {
    withRepo(['Alpha'], ({ repo, outside, commit, committed }) => {
        writeFileSync(outside, content('Alpha'));
        rmSync(join(repo, 'Alpha.cs'));
        linkSync(outside, join(repo, 'Alpha.cs'));
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(readFileSync(outside, 'utf8'), content('Alpha'));
        assert.equal(committed('Alpha'), formatted('Alpha'));
    });
});

test('each printed restore command updates one working file', () => {
    withRepo(['Alpha', 'Edited'], ({ git, run, write, commit, workingCopy }) => {
        write('Edited', newer);
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(workingCopy('Alpha'), content('Alpha'));
        const [restoreAlpha, ...others] = restoreCommands(output);
        assert.equal(others.length, 1);
        assert.equal(run('bash', ['-c', restoreAlpha]).status, 0);
        assert.equal(workingCopy('Alpha'), formatted('Alpha'));
        assert.equal(git('status', '--porcelain'), ' M Edited.cs\n');
    });
});

test('a working file that already has the formatted content is not named', () => {
    withRepo(['Alpha'], ({ git, write, commit }) => {
        write('Alpha', formatted('Alpha'));
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.doesNotMatch(output, /git restore/);
        assert.equal(git('status', '--porcelain'), '');
    });
});

const forms = [['git commit', () => []], ['git commit -a', () => ['-a']], ['git commit with a path', name => ['--', `${name}.cs`]]];

for (const [form, args] of forms) {
    for (const name of ['Alpha', '*', '[ab]', ':(exclude)Alpha', "it's $(printf EXPANDED)", 'two\nlines']) {
        test(`the restore command for ${JSON.stringify(name)} after ${form} touches no other file`, { skip }, () => {
            withRepo([name, 'a', 'src/a'], ({ repo, git, run, write, staged, workingCopy }) => {
                git('commit', '-q', '--no-verify', '-m', 'add');
                write(name, newer);
                git('--literal-pathspecs', 'add', '--', `${name}.cs`);
                const { status, stderr } = run('git', ['--literal-pathspecs', 'commit', '-q', '-m', 'change', ...args(name)]);
                assert.equal(status, 0, stderr);
                write('a', 'staged edit');
                write('src/a', 'staged edit');
                git('add', 'a.cs', 'src/a.cs');
                write('a', 'unstaged edit');
                write('src/a', 'unstaged edit');
                const [restore, ...others] = restoreCommands(stderr);
                assert.deepEqual(others, []);
                const restored = run('bash', ['-c', `cd ${JSON.stringify(join(repo, 'src'))}\n${restore}`]);
                assert.equal(restored.status, 0, restored.stderr);
                assert.equal(workingCopy(name), `${newer}// formatted\n`);
                for (const other of ['a', 'src/a']) {
                    assert.equal(staged(other), 'staged edit');
                    assert.equal(workingCopy(other), 'unstaged edit');
                }
            });
        });
    }
}
