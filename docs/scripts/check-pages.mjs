// Checks every page under content/docs is linked from its section's overview page: the index.mdx
// of the folder it sits in (a folder's own index.mdx must be linked from the folder above it).
// The front page, content/docs/index.mdx, is the overview for the pages at the top level.
// Reads the MDX, so it needs no build. Exits 1 and lists the pages nobody links to.

import { readdir, readFile } from 'node:fs/promises';
import { dirname, join, relative, resolve, sep } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

async function* mdxFiles(dir) {
  for (const entry of await readdir(dir, { withFileTypes: true })) {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) yield* mdxFiles(path);
    else if (entry.name.endsWith('.mdx')) yield path;
  }
}

// The address a page is served at, such as /moderation/notes; the front page is /.
function addressOf(root, file) {
  const parts = relative(root, file).split(sep).join('/').replace(/\.mdx$/, '').split('/');
  if (parts.at(-1) === 'index') parts.pop();
  return '/' + parts.join('/');
}

// Every address the text links to: Markdown links, and href="..." on Card and other tags.
function linksIn(text) {
  const found = new Set();
  for (const match of text.matchAll(/\]\(\s*<?(\/[^)\s>]*)|href="(\/[^"]*)"/g)) {
    const raw = match[1] ?? match[2];
    const path = raw.split('#', 1)[0].split('?', 1)[0].replace(/\/+$/, '');
    found.add(path === '' ? '/' : path);
  }
  return found;
}

// Returns one line per page that its section's overview page does not link to.
export async function findUnlinked(root) {
  root = resolve(root);
  const files = [];
  for await (const file of mdxFiles(root)) files.push(file);

  const missing = [];
  for (const file of files) {
    const isIndex = file.endsWith(`${sep}index.mdx`);
    if (isIndex && dirname(file) === root) continue; // the front page

    const sectionDir = isIndex ? dirname(dirname(file)) : dirname(file);
    const overview = join(sectionDir, 'index.mdx');
    const label = relative(root, file).split(sep).join('/');
    const overviewLabel = relative(root, overview).split(sep).join('/');

    let text;
    try {
      text = await readFile(overview, 'utf8');
    } catch {
      missing.push(`${label}: its section has no ${overviewLabel}`);
      continue;
    }
    if (!linksIn(text).has(addressOf(root, file))) {
      missing.push(`${label}: not linked from ${overviewLabel}`);
    }
  }
  return missing.sort();
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const root = fileURLToPath(new URL('../content/docs', import.meta.url));
  const missing = await findUnlinked(root);
  if (missing.length > 0) {
    console.error(`${missing.length} page(s) not linked from their section's overview:`);
    for (const line of missing) console.error(`  ${line}`);
    process.exit(1);
  }
  console.log("Every page is linked from its section's overview.");
}
