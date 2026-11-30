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
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const appDir = join(dirname(fileURLToPath(import.meta.url)), '..');
const vitestBin = join(appDir, 'node_modules', 'vitest', 'vitest.mjs');

const flag = '--no-experimental-webstorage';
const nodeOptions = [process.env.NODE_OPTIONS, flag].filter(Boolean).join(' ');

const result = spawnSync(
  process.execPath,
  [vitestBin, 'run', ...process.argv.slice(2).filter((arg) => arg !== '--')],
  {
    cwd: appDir,
    stdio: 'inherit',
    env: { ...process.env, NODE_OPTIONS: nodeOptions },
  },
);

if (result.error) throw result.error;
process.exit(result.status ?? 1);
