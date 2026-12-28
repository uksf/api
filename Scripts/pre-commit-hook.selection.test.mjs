import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readlinkSync, symlinkSync, unlinkSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { content, formatted, withRepo } from './pre-commit-hook.fixture.mjs';

const skip = process.platform === 'win32';
const secret = 'private text outside the repository\n';
const linkEntry = /^120000 /;

function withStagedLink(kind, body) {
    withRepo(['Alpha', 'Beta'], context => {
        const { git, repo, outside, run } = context;
        const link = join(repo, 'Link.cs');
        writeFileSync(outside, secret);
        if (kind === 'modified') {
            symlinkSync('Alpha.cs', link);
            git('add', 'Link.cs');
            assert.equal(run('git', ['commit', '--no-verify', '-qm', 'link', '--', 'Link.cs']).status, 0);
            unlinkSync(link);
        }
        symlinkSync(outside, link);
        git('add', 'Link.cs');
        body({ ...context, link });
        assert.equal(readFileSync(outside, 'utf8'), secret);
        assert.equal(readlinkSync(link), outside);
        assert.match(git('ls-tree', 'HEAD', 'Link.cs'), linkEntry);
        assert.equal(git('show', 'HEAD:Link.cs'), outside);
    });
}

for (const kind of ['added', 'modified']) {
    test(`an ${kind} symbolic link is committed as it is, and jb does not get its path`, { skip }, () => {
        withStagedLink(kind, ({ commit, committed, jbCalls }) => {
            const { status, output } = commit();
            assert.equal(status, 0, output);
            assert.deepEqual(jbCalls().map(([, path]) => path).sort(), ['Alpha.cs', 'Beta.cs']);
            assert.equal(committed('Alpha'), formatted('Alpha'));
        });
    });

    test(`the printed command does not follow an ${kind} symbolic link`, { skip }, () => {
        withStagedLink(kind, ({ formatSeparately, commit, jbCalls, workingCopy }) => {
            const { status, output } = commit({ UKSF_FORMAT_MAX_FILES: '1' });
            assert.equal(status, 0, output);
            assert.match(output, /Skipped formatting: 2 C# files are staged/);
            formatSeparately(output);
            assert.deepEqual(jbCalls().map(([, path]) => path).sort(), ['Alpha.cs', 'Beta.cs']);
            assert.equal(workingCopy('Beta'), formatted('Beta'));
        });
    });
}

test('the printed command passes a leading dash and spaces to jb as a path', () => {
    withRepo(['-dash', 'My File'], ({ formatSeparately, commit, jbCalls }) => {
        const { status, output } = commit({ UKSF_FORMAT_MAX_FILES: '1' });
        assert.equal(status, 0, output);
        formatSeparately(output);
        assert.deepEqual(jbCalls().map(([, path]) => path).sort(), ['./-dash.cs', 'My File.cs']);
    });
});

test('the printed command works after an initial commit', () => {
    withRepo(['Alpha', 'Beta'], ({ formatSeparately, git, commit, workingCopy }) => {
        git('update-ref', '-d', 'HEAD');
        const { status, output } = commit({ UKSF_FORMAT_MAX_FILES: '1' });
        assert.equal(status, 0, output);
        formatSeparately(output);
        assert.equal(workingCopy('Alpha'), formatted('Alpha'));
        assert.equal(workingCopy('Beta'), formatted('Beta'));
    });
});

test('the printed command formats only the files that an amend changed', () => {
    withRepo(['Old'], ({ formatSeparately, git, run, write, jbCalls }) => {
        assert.equal(run('git', ['commit', '--no-verify', '-qm', 'old']).status, 0);
        ['Alpha', 'Beta'].forEach(name => write(name, content(name)));
        git('add', '.');
        const amend = run('git', ['commit', '--amend', '--no-edit'], { UKSF_FORMAT_MAX_FILES: '1' });
        const output = amend.stdout + amend.stderr;
        assert.equal(amend.status, 0, output);
        formatSeparately(output);
        assert.deepEqual(jbCalls().map(([, path]) => path).sort(), ['Alpha.cs', 'Beta.cs']);
    });
});
