import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync } from 'node:fs';
import { content, formatted, hook, restoreCommands, withRepo } from './pre-commit-hook.fixture.mjs';

const newer = 'class Newer { }\n';

for (const mode of ['GIT_LITERAL_PATHSPECS', 'GIT_NOGLOB_PATHSPECS', 'GIT_GLOB_PATHSPECS', 'GIT_ICASE_PATHSPECS']) {
    const env = { [mode]: '1' };

    test(`${mode} does not stop the retry of a nested file`, () => {
        withRepo(['src/deep/Flaky'], ({ commit, committed, jbCalls }) => {
            const { status, output } = commit(env);
            assert.equal(status, 0, output);
            assert.deepEqual(jbCalls().map(([, path]) => path), ['src/deep/Flaky.cs', 'src/deep/Flaky.cs']);
            assert.equal(committed('src/deep/Flaky'), formatted('src/deep/Flaky'));
        });
    });

    test(`${mode} does not stop the jb error of a nested file`, () => {
        withRepo(['src/deep/Broken'], ({ commit, subject, jbCalls }) => {
            const { status, output } = commit(env);
            assert.equal(status, 1, output);
            assert.equal(subject(), 'base');
            assert.equal(jbCalls().length, 2);
            assert.match(output, /jb output for src\/deep\/Broken\.cs ---\nstub reason Broken attempt 2/);
        });
    });

    test(`${mode} does not stop the large-set message or the printed command`, () => {
        withRepo(['src/deep/A', 'src/deep/B'], ({ formatSeparately, commit, workingCopy, jbCalls }) => {
            const { status, output } = commit({ ...env, UKSF_FORMAT_MAX_FILES: '1' });
            assert.equal(status, 0, output);
            assert.deepEqual(jbCalls(), []);
            assert.match(output, /Skipped formatting: 2 C# files are staged/);
            formatSeparately(output, env);
            assert.equal(workingCopy('src/deep/A'), formatted('src/deep/A'));
            assert.equal(workingCopy('src/deep/B'), formatted('src/deep/B'));
        });
    });
}

for (const name of ['Alpha', 'My Alpha', 'Flaky', 'My Flaky']) {
    test(`a partially staged ${name}.cs commits only the formatted staged content`, () => {
        withRepo([name, 'Zulu'], ({ write, commit, committed, workingCopy }) => {
            const edited = `${content(name)}private unstaged edit\n`;
            write(name, edited);
            const { status, output } = commit();
            assert.equal(status, 0, output);
            assert.equal(committed(name), formatted(name));
            assert.equal(workingCopy(name), edited);
            assert.equal(restoreCommands(output).length, 2, output);
            assert.equal(workingCopy('Zulu'), content('Zulu'));
        });
    });
}

test('unstaged edits in a file that is not staged do not stop the commit', () => {
    withRepo(['Alpha'], ({ git, write, commit }) => {
        assert.equal(commit().status, 0);
        write('Alpha', newer);
        write('Beta', content('Beta'));
        git('add', 'Beta.cs');
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(git('status', '--porcelain'), ' M Alpha.cs\n M Beta.cs\n');
    });
});

for (const [when, names, attempt] of [
    ['during the successful first attempt', ['Alpha', 'Alpha'], 1],
    ['during the successful first attempt of a spaced name', ['My Alpha', 'My Alpha'], 1],
    ['during the successful retry', ['Flaky', 'Flaky'], 2],
    ['after the first attempt', ['Alpha', 'Saver'], 1],
    ['after the first attempt of a spaced name', ['My Alpha', 'Saver'], 1],
    ['after the retry', ['A Flaky', 'Z Flaky'], 2]
]) {
    test(`a save ${when} stays unstaged, and the commit gets the formatted content`, () => {
        const [name, saver] = names;
        withRepo([...new Set(names)], ({ git, commit, committed, workingCopy }) => {
            const { status, output } = commit({ JB_SAVER: saver, JB_SAVER_ATTEMPT: String(attempt), JB_SAVE_TO: `${name}.cs`, JB_SAVE: newer });
            assert.equal(status, 0, output);
            assert.equal(committed(name), formatted(name));
            assert.equal(workingCopy(name), newer);
            assert.ok(git('diff', '--name-only').split('\n').includes(`${name}.cs`));
        });
    });
}

test('the commit and git restore keep the file mode', { skip: process.platform === 'win32' }, () => {
    withRepo(['Alpha', 'Tool'], ({ git, run, commit }) => {
        run('chmod', ['+x', 'Tool.cs']);
        git('add', '.');
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.match(git('ls-tree', 'HEAD'), /100644 blob \w+\tAlpha\.cs\n[^]*100755 blob \w+\tTool\.cs/);
        git('restore', '--', '.');
        assert.equal(git('diff-files', '--name-only'), '');
    });
});

test('CRLF line endings are normalised in the commit', () => {
    withRepo(['Alpha'], ({ git, run, write, commit, committed }) => {
        run('bash', ['-c', 'echo "*.cs text eol=lf" > .gitattributes']);
        write('Alpha', 'class Alpha { }\r\n');
        git('add', '.');
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(committed('Alpha'), formatted('Alpha'));
    });
});

test('a staged file that is missing from the working tree stays missing, and its staged content is formatted', () => {
    withRepo(['Alpha', 'Gone'], ({ git, commit, committed, remove }) => {
        remove('Gone');
        const { status, output } = commit();
        assert.equal(status, 0, output);
        assert.equal(committed('Alpha'), formatted('Alpha'));
        assert.equal(committed('Gone'), formatted('Gone'));
        assert.equal(git('status', '--porcelain'), ' M Alpha.cs\n D Gone.cs\n');
    });
});

for (const [command, message, calls] of [
    ['diff --cached', /could not list the staged files/, 0],
    ['checkout-index -a', /could not copy the staged files/, 0],
    ['checkout-index -f', /could not copy the staged content/, 0],
    ['hash-object -w', /could not store the formatted content/, 2],
    ['update-index -z', /could not store the formatted files/, 1],
    ['write-tree', /could not read the staged files/, 0],
    ['read-tree -i', /could not stage the formatted files/, 1]
]) {
    test(`a failing git ${command} aborts the commit with the git error`, () => {
        withRepo(['Alpha'], ({ failGit, run, jbCalls }) => {
            failGit(command);
            const result = run('bash', [hook]);
            const output = result.stdout + result.stderr;
            assert.equal(result.status, 1, output);
            assert.match(output, message);
            assert.match(output, /stub git failure/);
            assert.equal(jbCalls().length, calls);
            assert.doesNotMatch(output, /Re-staged|completed successfully/);
        });
    });
}
