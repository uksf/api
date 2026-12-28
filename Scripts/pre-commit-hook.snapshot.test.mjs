import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { content, formatted, withRepo } from './pre-commit-hook.fixture.mjs';

const skip = process.platform === 'win32';
const newer = 'class Newer { }\n';
const oneAtATime = { UKSF_FORMAT_JOBS: '1' };
const changed = /files that you staged while the hook ran are kept/;

for (const [when, trigger, name] of [
    ['before its first attempt', 'Alpha', 'Beta'],
    ['between its attempts', 'Flaky', 'Flaky']
]) {
    test(`a symbolic link that is staged over a file ${when} is not followed or replaced`, { skip }, () => {
        withRepo([...new Set([trigger, name])], ({ git, outside, commit, subject, jbCalls, temp }) => {
            writeFileSync(outside, 'private');
            const { status, output } = commit({ ...oneAtATime, JB_RUN_IN: trigger, JB_RUN: `ln -sfn '${outside}' ${name}.cs && git add ${name}.cs` });
            assert.equal(status, 1, output);
            assert.match(output, changed);
            assert.equal(jbCalls().length, 2);
            assert.equal(subject(), 'base');
            assert.equal(readFileSync(outside, 'utf8'), 'private');
            assert.match(git('ls-files', '--stage', `${name}.cs`), /^120000 /);
            assert.equal(git('show', `:${name}.cs`), outside);
            assert.deepEqual(readdirSync(temp), []);
        });
    });
}

for (const [when, trigger] of [['after its formatter finished', 'Zulu'], ['while its formatter runs', 'Alpha']]) {
    test(`content that is staged for a file ${when} survives and stops the commit`, () => {
        withRepo(['Alpha', 'Zulu'], ({ write, commit, subject, staged }) => {
            write('Newer', newer);
            const { status, output } = commit({ ...oneAtATime, JB_RUN_IN: trigger, JB_RUN: 'mv Newer.cs Alpha.cs && git add Alpha.cs' });
            assert.equal(status, 1, output);
            assert.match(output, changed);
            assert.equal(subject(), 'base');
            assert.equal(staged('Alpha'), newer);
            assert.equal(staged('Zulu'), content('Zulu'));
        });
    });
}

test('a file that is unstaged while the hook runs stays unstaged and stops the commit', () => {
    withRepo(['Alpha', 'Zulu'], ({ git, commit, subject }) => {
        const { status, output } = commit({ ...oneAtATime, JB_RUN_IN: 'Zulu', JB_RUN: 'git rm -q --cached Alpha.cs' });
        assert.equal(status, 1, output);
        assert.match(output, changed);
        assert.equal(subject(), 'base');
        assert.equal(git('ls-files', 'Alpha.cs'), '');
    });
});

test('another file that is staged while the hook runs stays staged as it is', () => {
    withRepo(['Alpha'], ({ write, commit, committed }) => {
        write('Newer', newer);
        const { status, output } = commit({ JB_RUN_IN: 'Alpha', JB_RUN: 'git add Newer.cs' });
        assert.equal(status, 0, output);
        assert.equal(committed('Alpha'), formatted('Alpha'));
        assert.equal(committed('Newer'), newer);
    });
});

test('a file that is only marked with git add -N stays marked', () => {
    withRepo(['Alpha'], ({ git, write, commit, committed }) => {
        write('Later', newer);
        git('add', '-N', 'Later.cs');
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(committed('Alpha'), formatted('Alpha'));
        assert.match(git('status', '--porcelain'), /^ A Later\.cs$/m);
    });
});
