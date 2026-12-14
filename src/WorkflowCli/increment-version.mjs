import { randomUUID } from 'node:crypto';
import { open, readFile, rename, rm, stat, writeFile } from 'node:fs/promises';
import { basename, dirname, join } from 'node:path';

// Reserve versions in the project file so a later pack cannot reuse an earlier one.
async function incrementVersion(projectPath, version, packageVersion) {
  const lockPath = `${projectPath}.version.lock`;
  const lock = await open(lockPath, 'wx');
  const temporaryPath = join(dirname(projectPath), `.${basename(projectPath)}.${randomUUID()}.tmp`);
  try {
    const contents = await readFile(projectPath, 'utf8');
    const matches = [...contents.matchAll(/<Version>(\d+)\.(\d+)\.(\d+)<\/Version>/g)];
    if (matches.length !== 1) throw new Error('Expected exactly one numeric major.minor.patch Version in the project file.');
    const [tag, major, minor, patch] = matches[0];
    const current = `${major}.${minor}.${patch}`;
    if (version !== current || packageVersion !== current) {
      throw new Error('Version or PackageVersion differs from the project file. Set AutoIncrementPackageVersion=false to pack an explicitly supplied version.');
    }
    const next = `${major}.${minor}.${BigInt(patch) + 1n}`;
    await writeFile(temporaryPath, contents.replace(tag, `<Version>${next}</Version>`), { mode: (await stat(projectPath)).mode });
    await rename(temporaryPath, projectPath);
    return next;
  } finally {
    await rm(temporaryPath, { force: true });
    await lock.close();
    await rm(lockPath);
  }
}

try {
  const [projectPath, version, packageVersion] = process.argv.slice(2);
  if (!projectPath || !version || !packageVersion) throw new Error('Project path, Version and PackageVersion are required.');
  console.log(await incrementVersion(projectPath, version, packageVersion));
} catch (error) {
  console.error(`Cannot increment the workflow package version: ${error.message}`);
  process.exitCode = 1;
}
