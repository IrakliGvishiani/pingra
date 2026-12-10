// Checks the documentation (C4, C5). Exit 1 with a line per problem.
//   - Every relative link in README.md and docs/**/*.md points to a file that exists.
//   - docs/adr/README.md lists every ADR, with a link and the status that the ADR itself states.
//   - Every view of docs/architecture/workspace.dsl is rendered in docs/architecture/README.md as a Mermaid diagram, marked with
//     <!-- view: key --> right before its ```mermaid block.
//   - docs/architecture/data-model.md draws every table of the EF Core model snapshot as an entity of an erDiagram, and no table
//     that the snapshot does not have.
// Usage: node scripts/check-docs.mjs [--root <dir>]   (paths are relative to the repository, or to <dir>; the tests use it)
import { existsSync, readFileSync, readdirSync, statSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const rootArgument = process.argv.indexOf('--root');
const root = rootArgument > 0 && process.argv[rootArgument + 1]
  ? resolve(process.argv[rootArgument + 1])
  : resolve(dirname(fileURLToPath(import.meta.url)), '..');
const problems = [];
const problem = (message) => problems.push(message);
const read = (path) => readFileSync(join(root, path), 'utf8');

function markdownFiles(dir) {
  return readdirSync(join(root, dir)).flatMap((name) => {
    const path = join(dir, name);
    return statSync(join(root, path)).isDirectory() ? markdownFiles(path) : name.endsWith('.md') ? [path] : [];
  });
}

// 1. Relative links. Code blocks are skipped: they contain brackets that are not links.
const files = ['README.md', ...markdownFiles('docs')];
for (const file of files) {
  const text = read(file).replace(/```[\s\S]*?```/g, '');
  for (const [, target] of text.matchAll(/\]\(([^)\s]+)(?:\s+"[^"]*")?\)/g)) {
    if (/^(https?:|mailto:|#)/.test(target)) {
      continue;
    }

    const path = decodeURIComponent(target.split('#')[0]);
    if (!existsSync(resolve(root, dirname(file), path))) {
      problem(`${file}: broken link to ${target}`);
    }
  }
}

// 2. The ADR index.
const adrs = readdirSync(join(root, 'docs/adr')).filter((name) => /^\d{4}-.*\.md$/.test(name)).sort();
if (!existsSync(join(root, 'docs/adr/README.md'))) {
  problem('docs/adr/README.md is missing');
} else {
  const index = read('docs/adr/README.md').split('\n');
  for (const adr of adrs) {
    const status = /^- Status: *(\w+)/m.exec(read(`docs/adr/${adr}`))?.[1];
    if (!status) {
      problem(`docs/adr/${adr}: no "- Status:" line`);
      continue;
    }

    const line = index.find((l) => l.includes(`(${adr})`));
    if (!line) {
      problem(`docs/adr/README.md does not list ${adr}`);
    } else if (!line.includes(status)) {
      problem(`docs/adr/README.md: ${adr} is "${status}" in the ADR, not in the index`);
    }
  }
}

// 3. Every view of the C4 model has a Mermaid rendering.
const dsl = 'docs/architecture/workspace.dsl';
if (!existsSync(join(root, dsl))) {
  problem(`${dsl} is missing`);
} else {
  const views = [...read(dsl).matchAll(/^\s*(?:systemContext|container|component)\s+[\w.]+\s+"([\w-]+)"/gm)].map((m) => m[1]);
  if (views.length < 3) {
    problem(`${dsl}: expected a system context, a container and a component view, found ${views.length}`);
  }

  const rendered = existsSync(join(root, 'docs/architecture/README.md')) ? read('docs/architecture/README.md') : '';
  for (const view of views) {
    if (!new RegExp(`<!-- view: ${view} -->\\s*\\n\`\`\`mermaid\\n`).test(rendered)) {
      problem(`docs/architecture/README.md has no Mermaid diagram for the view "${view}"`);
    }
  }
}

// 4. The data model shows every table of the EF Core model snapshot, and only those. A table counts when it is drawn as an entity
//    ("name {") inside a ```mermaid erDiagram block; a mention in the text does not.
const migrations = 'src/Pingra.Infrastructure/Persistence/Migrations';
const dataModel = 'docs/architecture/data-model.md';
const snapshots = existsSync(join(root, migrations))
  ? readdirSync(join(root, migrations)).filter((name) => name.endsWith('ModelSnapshot.cs'))
  : [];
if (snapshots.length !== 1) {
  problem(`${migrations}: expected one EF Core model snapshot (*ModelSnapshot.cs), found ${snapshots.length}`);
} else if (!existsSync(join(root, dataModel))) {
  problem(`${dataModel} is missing`);
} else {
  const tables = new Set(
    [...read(`${migrations}/${snapshots[0]}`).matchAll(/\bb\.ToTable\("([a-z0-9_]+)"/g)].map((m) => m[1]),
  );
  const diagrams = [...read(dataModel).matchAll(/```mermaid\n\s*erDiagram\n([\s\S]*?)```/g)].map((m) => m[1]);
  const drawn = new Set(diagrams.flatMap((d) => [...d.matchAll(/^\s*([a-z0-9_]+)\s*\{/gm)].map((m) => m[1])));
  if (tables.size === 0) {
    problem(`${migrations}/${snapshots[0]}: no tables found in the model snapshot`);
  }

  for (const table of [...tables].sort()) {
    if (!drawn.has(table)) {
      problem(`${dataModel} does not draw the table ${table} of the model snapshot`);
    }
  }

  for (const entity of [...drawn].sort()) {
    if (!tables.has(entity)) {
      problem(`${dataModel} draws ${entity}, which is not a table of the model snapshot`);
    }
  }
}

for (const message of problems) {
  console.log(`FAILED: ${message}`);
}

console.log(problems.length === 0 ? `docs: OK (${files.length} files, ${adrs.length} ADRs)` : `docs: ${problems.length} problems`);
process.exit(problems.length === 0 ? 0 : 1);
