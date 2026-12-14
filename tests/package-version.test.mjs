import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { test } from 'node:test';

const script = resolve('src', 'WorkflowCli', 'increment-version.mjs');

// Each fixture isolates version reservations from the real project file.
async function withProject(contents, run) {
  const directory = await mkdtemp(join(tmpdir(), 'workflow-version-test-'));
  const project = join(directory, 'project.csproj');
  try {
    await writeFile(project, contents);
    await run(project);
  } finally {
    await rm(directory, { recursive: true, force: true });
  }
}

test('successive reservations increment and persist the patch', async () => {
  await withProject('<Project>\r\n<Version>0.1.2</Version>\r\n</Project>', async project => {
    assert.equal(execFileSync(process.execPath, [script, project, '0.1.2', '0.1.2'], { encoding: 'utf8' }).trim(), '0.1.3');
    assert.equal(execFileSync(process.execPath, [script, project, '0.1.3', '0.1.3'], { encoding: 'utf8' }).trim(), '0.1.4');
    assert.equal(await readFile(project, 'utf8'), '<Project>\r\n<Version>0.1.4</Version>\r\n</Project>');
  });
});

test('rejects invalid or overridden versions without changing the project', async () => {
  for (const [contents, version] of [
    ['<Project><Version>0.1.2-beta</Version></Project>', '0.1.2-beta'],
    ['<Project><Version>0.1.2</Version></Project>', '1.0.0'],
  ]) {
    await withProject(contents, async project => {
      const result = spawnSync(process.execPath, [script, project, version, version], { encoding: 'utf8' });
      assert.notEqual(result.status, 0);
      assert.match(result.stderr, /Cannot increment the workflow package version/);
      assert.equal(await readFile(project, 'utf8'), contents);
    });
  }
});

test('rejects concurrent reservations without changing the project', async () => {
  const contents = '<Project><Version>0.1.2</Version></Project>';
  await withProject(contents, async project => {
    await writeFile(`${project}.version.lock`, '');
    const result = spawnSync(process.execPath, [script, project, '0.1.2', '0.1.2'], { encoding: 'utf8' });
    assert.notEqual(result.status, 0);
    assert.equal(await readFile(project, 'utf8'), contents);
  });
});
