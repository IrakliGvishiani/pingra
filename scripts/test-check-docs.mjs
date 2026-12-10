// Tests of scripts/check-docs.mjs. Each case copies the documentation and the EF Core model snapshot into a throwaway directory,
// changes one thing, and runs the real check there with --root.
// Usage: node scripts/test-check-docs.mjs [work-dir]   (default: a new temporary directory; removed at the end)
import { spawnSync } from 'node:child_process';
import { cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const repo = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const script = join(repo, 'scripts', 'check-docs.mjs');
const snapshot = 'src/Pingra.Infrastructure/Persistence/Migrations/PingraDbContextModelSnapshot.cs';
const dataModel = 'docs/architecture/data-model.md';
const work = process.argv[2] ? resolve(process.argv[2]) : mkdtempSync(join(tmpdir(), 'check-docs-'));
let failed = false;

function fixture(change) {
  const root = join(work, 'check-docs-fixture');
  rmSync(root, { recursive: true, force: true });
  mkdirSync(root, { recursive: true });
  cpSync(join(repo, 'README.md'), join(root, 'README.md'));
  cpSync(join(repo, 'docs'), join(root, 'docs'), { recursive: true });
  cpSync(join(repo, '.github'), join(root, '.github'), { recursive: true }); // README links to the workflows
  cpSync(join(repo, snapshot), join(root, snapshot), { recursive: true });
  change?.({
    edit: (path, f) => writeFileSync(join(root, path), f(readFileSync(join(root, path), 'utf8'))),
    remove: (path) => rmSync(join(root, path)),
  });
  return root;
}

function expect(what, code, mentions, change) {
  let root;
  try {
    root = fixture(change);
  } catch (error) {
    console.log(`FAILED: ${what} (the fixture could not be prepared: ${error.message})`);
    failed = true;
    return;
  }

  const run = spawnSync(process.execPath, [script, '--root', root], { encoding: 'utf8' });
  const output = `${run.stdout}${run.stderr}`;
  const ok = run.status === code && mentions.every((m) => output.includes(m));
  console.log(ok ? `ok  ${what}` : `FAILED: ${what} (exit ${run.status}, expected ${code}; output:\n${output})`);
  failed ||= !ok;
}

expect('the documentation as it is passes', 0, ['docs: OK']);

expect('a table of the snapshot that no diagram shows fails', 1, ['audit_trail'], ({ edit }) =>
  edit(snapshot, (s) => s.replace('b.ToTable("audit_log"', 'b.ToTable("audit_trail"')));

expect('a table named only in the text, not drawn in a diagram, fails', 1, ['schema_info'], ({ edit }) =>
  edit(dataModel, (s) => s.replace(/^ *schema_info \{[\s\S]*?^ *\}\n/m, '')));

expect('a diagram that shows a table the snapshot does not have fails', 1, ['ghost_table'], ({ edit }) =>
  edit(dataModel, (s) => s.replace('erDiagram\n', 'erDiagram\n    ghost_table {\n        uuid id PK\n    }\n')));

expect('a missing data model fails', 1, [`${dataModel} is missing`], ({ remove }) => remove(dataModel));

expect('a missing model snapshot fails', 1, ['model snapshot'], ({ remove }) => remove(snapshot));

expect('a broken relative link fails', 1, ['broken link to nowhere.md'], ({ edit }) =>
  edit('README.md', (s) => `${s}\n[gone](nowhere.md)\n`));

rmSync(join(work, 'check-docs-fixture'), { recursive: true, force: true });
if (!process.argv[2] && existsSync(work)) {
  rmSync(work, { recursive: true, force: true });
}

console.log(failed ? 'check-docs tests: FAILED' : 'check-docs tests: OK');
process.exit(failed ? 1 : 0);
