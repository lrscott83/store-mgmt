#!/usr/bin/env node
// Test entry point. Node installs its own `localStorage`/`sessionStorage`
// accessors on globalThis (from 22.4 behind a flag, enabled by default from 26);
// without `--localstorage-file` they resolve to `undefined`, and because they are
// own properties, vitest's jsdom environment never installs jsdom's — so every
// test touching storage calls `undefined.getItem` and ~2.7k tests fail with
// "Cannot read properties of undefined".
//
// `--no-experimental-webstorage` removes those globals so jsdom's real Storage
// wins. It MUST travel through NODE_OPTIONS rather than as a CLI argument:
// vitest runs the suites in child processes, and only an inherited environment
// reaches them. Keeping it here and out of the build is deliberate — the Docker
// image builds on node:22 and must not depend on this flag.
import { spawnSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const appDir = join(dirname(fileURLToPath(import.meta.url)), '..');

function resolveVitestBin() {
  const require = createRequire(join(appDir, 'package.json'));
  try {
    return join(dirname(require.resolve('vitest/package.json')), 'vitest.mjs');
  } catch {
    return join(appDir, 'node_modules', 'vitest', 'vitest.mjs');
  }
}

const vitestBin = resolveVitestBin();
if (!existsSync(vitestBin)) {
  console.error(`[run-vitest] vitest not found at ${vitestBin}. Run pnpm install.`);
  process.exit(1);
}

// Asked of the running Node, not of its version number: only a Node that exposes
// a webstorage accessor resolving to `undefined` needs the flag. Older Node has
// no such global, and passing the option there would make node refuse to start.
const needsWebstorageFlag =
  Object.getOwnPropertyDescriptor(globalThis, 'localStorage') !== undefined &&
  typeof globalThis.localStorage === 'undefined';

const nodeOptions = needsWebstorageFlag
  ? [process.env.NODE_OPTIONS, '--no-experimental-webstorage'].filter(Boolean).join(' ')
  : process.env.NODE_OPTIONS;

const forwarded = process.argv.slice(2);
// pnpm/npm pass the user's arguments after a bare `--`; it is a separator, not a
// vitest argument, so only a leading one is dropped.
if (forwarded[0] === '--') forwarded.shift();

const result = spawnSync(process.execPath, [vitestBin, 'run', ...forwarded], {
  cwd: appDir,
  stdio: 'inherit',
  env: nodeOptions === undefined ? process.env : { ...process.env, NODE_OPTIONS: nodeOptions },
});

if (result.error) {
  console.error(`[run-vitest] could not start the vitest process: ${result.error.message}`);
  process.exit(1);
}

process.exit(result.status ?? 1);
