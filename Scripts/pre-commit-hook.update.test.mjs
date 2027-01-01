import { test } from 'node:test';
import assert from 'node:assert/strict';
import { content, formatted, restoreCommands, withRepo } from './pre-commit-hook.fixture.mjs';

const edited = 'private unstaged edit\n';

for (const [form, args] of [['git commit', []], ['git commit -a', ['-a']]]) {
    test(`${form} updates a file without unstaged edits and leaves git status clean`, () => {
        withRepo(['Alpha', 'src/Flaky'], ({ git, run, committed, workingCopy }) => {
            const { status, stderr } = run('git', ['commit', '-q', '-m', 'change', ...args]);
            assert.equal(status, 0, stderr);
            for (const name of ['Alpha', 'src/Flaky']) {
                assert.equal(committed(name), formatted(name));
                assert.equal(workingCopy(name), formatted(name));
            }
            assert.equal(git('status', '--porcelain'), '');
            assert.deepEqual(restoreCommands(stderr), []);
        });
    });
}

test('git commit with a path updates the file, and the printed command makes git status clean', () => {
    withRepo(['Alpha', 'Beta'], ({ git, run, workingCopy }) => {
        const { status, stderr } = run('git', ['commit', '-q', '-m', 'change', '--', 'Alpha.cs', 'Beta.cs']);
        assert.equal(status, 0, stderr);
        assert.equal(workingCopy('Alpha'), formatted('Alpha'));
        assert.equal(restoreCommands(stderr).length, 2);
        assert.equal(run('bash', ['-c', restoreCommands(stderr).join('\n')]).status, 0);
        assert.equal(git('status', '--porcelain'), '');
        assert.equal(workingCopy('Alpha'), formatted('Alpha'));
    });
});

test('a file with unstaged edits is untouched, and its restore command is printed', () => {
    withRepo(['Clean', 'Edited'], ({ git, run, write, commit, committed, workingCopy }) => {
        write('Edited', edited);
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(committed('Edited'), formatted('Edited'));
        assert.equal(workingCopy('Edited'), edited);
        assert.equal(workingCopy('Clean'), formatted('Clean'));
        assert.equal(git('status', '--porcelain'), ' M Edited.cs\n');
        const [restore, ...others] = restoreCommands(output);
        assert.deepEqual(others, []);
        assert.equal(run('bash', ['-c', restore]).status, 0);
        assert.equal(workingCopy('Edited'), formatted('Edited'));
        assert.equal(git('status', '--porcelain'), '');
    });
});

test('a formatter that fails twice changes no working file and no index entry', () => {
    withRepo(['Alpha', 'Broken', 'Edited'], ({ git, write, commit, subject, workingCopy }) => {
        write('Edited', edited);
        const before = [git('ls-files', '--stage'), git('status', '--porcelain=v2')];
        const { status, output } = commit();
        assert.equal(status, 1, output);
        assert.equal(subject(), 'base');
        assert.deepEqual([git('ls-files', '--stage'), git('status', '--porcelain=v2')], before);
        assert.equal(workingCopy('Alpha'), content('Alpha'));
        assert.equal(workingCopy('Broken'), content('Broken'));
        assert.equal(workingCopy('Edited'), edited);
    });
});

test('a commit that a later hook blocks keeps the formatted content staged and in the clean working files', () => {
    withRepo(['Clean', 'Edited'], ({ git, write, commit, subject, staged, committed, workingCopy, addHook, removeHook }) => {
        write('Edited', edited);
        addHook('commit-msg', '#!/bin/sh\necho blocked later >&2\nexit 1\n');
        const { status, output } = commit();
        assert.equal(status, 1, output);
        assert.match(output, /blocked later/);
        assert.equal(subject(), 'base');
        assert.equal(staged('Clean'), formatted('Clean'));
        assert.equal(workingCopy('Clean'), formatted('Clean'));
        assert.equal(staged('Edited'), formatted('Edited'));
        assert.equal(workingCopy('Edited'), edited);
        assert.equal(git('status', '--porcelain'), 'A  Clean.cs\nAM Edited.cs\n');

        removeHook('commit-msg');
        git('commit', '-q', '--no-verify', '-m', 'again');
        assert.equal(committed('Clean'), formatted('Clean'));
        assert.equal(git('status', '--porcelain'), ' M Edited.cs\n');
    });
});
