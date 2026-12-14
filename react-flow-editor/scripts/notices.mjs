import { readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

// Include complete upstream license texts for every installed production package.
const lock = JSON.parse(readFileSync('package-lock.json', 'utf8'));
const notices = ['Third-party notices for Workflow Core visual editor\n'];
for (const [path, entry] of Object.entries(lock.packages)) {
  if (!path || entry.dev || entry.devOptional || !path.includes('node_modules/')) continue;
  const files = readdirSync(path);
  const file = files.find(name => /^(license|licence|copying)(\.(md|txt|markdown))?$/i.test(name));
  if (!file) throw new Error(`License text not found for ${path}.`);
  notices.push(`\n${path} ${entry.version ?? ''}\n${'='.repeat(72)}\n${readFileSync(join(path, file), 'utf8').trim()}\n`);
}
writeFileSync('dist/THIRD-PARTY-NOTICES.txt', notices.join(''), 'utf8');
