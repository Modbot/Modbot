import assert from 'node:assert/strict';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { findUnlinked } from './check-pages.mjs';

async function makeDocs(files) {
  const root = await mkdtemp(join(tmpdir(), 'check-pages-'));
  for (const [name, text] of Object.entries(files)) {
    const path = join(root, name);
    await mkdir(join(path, '..'), { recursive: true });
    await writeFile(path, text);
  }
  return root;
}

test('reports only the page its folder index does not link to', async () => {
  const root = await makeDocs({
    'index.mdx': 'Front page. [Notes](/notes)\n',
    'notes/index.mdx': 'Notes.\n- [Linked](/notes/linked)\n<Card title="Card" href="/notes/card" />\n',
    'notes/linked.mdx': 'A linked page.\n',
    'notes/card.mdx': 'A page linked by a card.\n',
    'notes/unlinked.mdx': 'Nobody links here.\n',
  });
  try {
    assert.deepEqual(await findUnlinked(root), ['notes/unlinked.mdx: not linked from notes/index.mdx']);
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

test('a folder index must be linked from the folder above', async () => {
  const root = await makeDocs({
    'index.mdx': 'Front page with no links.\n',
    'notes/index.mdx': 'Notes.\n',
  });
  try {
    assert.deepEqual(await findUnlinked(root), ['notes/index.mdx: not linked from index.mdx']);
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

test('a page in a folder with no index.mdx is reported', async () => {
  const root = await makeDocs({
    'index.mdx': 'Front page.\n',
    'lonely/page.mdx': 'No overview here.\n',
  });
  try {
    assert.deepEqual(await findUnlinked(root), ['lonely/page.mdx: its section has no lonely/index.mdx']);
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});
