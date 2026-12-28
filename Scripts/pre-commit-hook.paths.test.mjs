import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync } from 'node:fs';
import { content, formatted, numbered, withRepo } from './pre-commit-hook.fixture.mjs';

const call = (name, settings = './Test.sln.DotSettings') => verbosity => ['CleanupCode', `${name}.cs`, `--settings=${settings}`, `--verbosity=${verbosity}`];
const accented = count => numbered(count).map(name => `Café ${name}`);

test('a spaced filename that fails once is retried and committed under its exact path', () => {
    withRepo(['My Flaky'], ({ git, commit, committed, jbCalls }) => {
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.match(output, /Found 1 C# files to format/);
        assert.deepEqual(jbCalls(), [call('My Flaky')('ERROR'), call('My Flaky')('INFO')]);
        assert.equal(git('show', '--format=', '--name-only', '-z', 'HEAD'), 'My Flaky.cs\0');
        assert.equal(committed('My Flaky'), formatted('My Flaky'));
    });
});

test('a spaced filename that fails twice aborts the commit with its jb error', () => {
    withRepo(['My Broken'], ({ commit, subject, workingCopy, jbCalls, temp }) => {
        const { status, output } = commit();
        assert.equal(status, 1, output);
        assert.equal(subject(), 'base');
        assert.deepEqual(jbCalls(), [call('My Broken')('ERROR'), call('My Broken')('INFO')]);
        assert.match(output, /--- jb output for My Broken\.cs ---\nstub reason My Broken attempt 2\njb exit code: 3/);
        assert.equal(workingCopy('My Broken'), content('My Broken'));
        assert.deepEqual(readdirSync(temp), []);
    });
});

test('51 spaced filenames are formatted under the default limit', () => {
    const names = numbered(51).map(name => `My ${name}`);
    withRepo(names, ({ commit, committed, jbCalls }) => {
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.deepEqual(jbCalls().map(([, path]) => path).sort(), names.map(name => `${name}.cs`).sort());
        names.forEach(name => assert.equal(committed(name), formatted(name)));
    });
});

test('101 non-ASCII filenames are skipped above the limit, and the printed command formats them', () => {
    const names = accented(101);
    withRepo(names, ({ formatSeparately, commit, committed, workingCopy, jbCalls }) => {
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.match(output, /Skipped formatting: 101 C# files are staged/);
        assert.deepEqual(jbCalls(), []);
        names.forEach(name => assert.equal(committed(name), content(name)));

        formatSeparately(output);
        names.forEach(name => assert.equal(workingCopy(name), formatted(name)));
    });
});

for (const name of ['Café', '*', '[ab]', 'say "hi"', 'back\\slash', '$(printf EXPANDED)', 'two\nlines', '-dash', ':(top)x']) {
    test(`the filename ${JSON.stringify(name)} is formatted and committed literally`, { skip: process.platform === 'win32' }, () => {
        withRepo([name], ({ git, write, commit, committed, jbCalls }) => {
            write('a', 'unstaged bystander');
            git('reset', '-q');
            git('--literal-pathspecs', 'add', '--', `${name}.cs`);
            const { status, output } = commit();
            assert.equal(status, 0, output);
            assert.deepEqual(jbCalls(), [call(name.startsWith('-') ? `./${name}` : name)('ERROR')]);
            assert.equal(committed(name), formatted(name));
            assert.equal(git('show', '--format=', '--name-only', '-z', 'HEAD'), `${name}.cs\0`);
        });
    });
}

test('a spaced filename does not format or stage another file that matches part of its name', () => {
    withRepo(['Part.cs Whole'], ({ git, write, commit, workingCopy }) => {
        write('Part', 'unstaged bystander');
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(git('status', '--porcelain'), ' M "Part.cs Whole.cs"\n?? Part.cs\n');
        assert.equal(workingCopy('Part'), 'unstaged bystander');
    });
});

test('build output is not formatted by the hook or by the printed command', { skip: process.platform === 'win32' }, () => {
    withRepo(['File0', 'File1'], ({ formatSeparately, git, run, commit, jbCalls }) => {
        assert.equal(run('bash', ['-c', 'mkdir -p src/bin src/obj && echo x | tee src/bin/A.cs src/obj/B.cs']).status, 0);
        git('add', '.');
        const { status, output } = commit({ UKSF_FORMAT_MAX_FILES: '1' });
        assert.equal(status, 0, output);
        assert.match(output, /Skipped formatting: 2 C# files are staged/);
        formatSeparately(output);
        assert.deepEqual(jbCalls().map(([, path]) => path).sort(), ['File0.cs', 'File1.cs']);
    });
});

for (const prefix of ['$(printf EXPANDED)', '`printf EXPANDED`', 'say "hi"', 'My Solution']) {
    test(`the settings name ${prefix}.sln.DotSettings reaches jb literally`, { skip: process.platform === 'win32' }, () => {
        const settings = `${prefix}.sln.DotSettings`;
        withRepo(['File0'], ({ commit, jbCalls }) => {
            const { status, output } = commit();
            assert.equal(status, 0, output);
            assert.deepEqual(jbCalls(), [call('File0', `./${settings}`)('ERROR')]);
        }, settings);
        withRepo(numbered(2), ({ formatSeparately, commit, jbCalls }) => {
            const { status, output } = commit({ UKSF_FORMAT_MAX_FILES: '1' });
            assert.equal(status, 0, output);
            formatSeparately(output);
            assert.deepEqual(jbCalls().map(([, , argument]) => argument), [`--settings=./${settings}`, `--settings=./${settings}`]);
        }, settings);
    });
}
