#!/usr/bin/env node
/**
 * Zero-LLM 60s observer for the Regram pipeline.
 * Polls GitHub PRs and agent-ready/waiting issues via `gh` and writes atomic
 * JSON events into `.pipeline/inbox/pending/` only when state changes.
 *
 * Usage:
 *   node .pipeline/supervisor.mjs --once
 *   node .pipeline/supervisor.mjs [--interval 60]
 */
import { execFileSync } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, '..');
const inboxPending = path.join(__dirname, 'inbox', 'pending');
const locksDir = path.join(__dirname, 'locks');
const stateFile = path.join(locksDir, 'supervisor-state.json');

fs.mkdirSync(inboxPending, { recursive: true });
fs.mkdirSync(locksDir, { recursive: true });

const args = process.argv.slice(2);
const once = args.includes('--once');
const intervalIdx = args.indexOf('--interval');
const intervalSec = intervalIdx >= 0 && args[intervalIdx + 1] ? Number(args[intervalIdx + 1]) : 60;

function resolveOriginRepo() {
  try {
    const url = execFileSync('git', ['remote', 'get-url', 'origin'], {
      cwd: repoRoot,
      encoding: 'utf8',
      stdio: ['ignore', 'pipe', 'pipe'],
    }).trim();
    const match = url.match(/github\.com[:/]([^/]+\/[^/.]+)(?:\.git)?$/i);
    if (match) return match[1];
  } catch {
    // Fallback to gh default if origin is non-GitHub
  }
  return null;
}

const targetRepo = resolveOriginRepo();

function runGh(ghArgs) {
  const fullArgs = targetRepo ? [...ghArgs, '--repo', targetRepo] : ghArgs;
  const out = execFileSync('gh', fullArgs, {
    cwd: repoRoot,
    encoding: 'utf8',
    stdio: ['ignore', 'pipe', 'pipe'],
  });
  return JSON.parse(out || '[]');
}

function writeAtomic(dir, filename, payload) {
  const tmp = path.join(dir, `.${filename}.${process.pid}.${Date.now()}.tmp`);
  const dst = path.join(dir, filename);
  fs.writeFileSync(tmp, JSON.stringify(payload, null, 2) + '\n', 'utf8');
  fs.renameSync(tmp, dst);
}

function loadPrevHash() {
  try {
    const raw = JSON.parse(fs.readFileSync(stateFile, 'utf8'));
    return raw.lastHash || '';
  } catch {
    return '';
  }
}

function saveHash(hash, snapshot) {
  writeAtomic(locksDir, 'supervisor-state.json', {
    lastHash: hash,
    checkedAt: new Date().toISOString(),
    prCount: snapshot.prs.length,
    readyIssueCount: snapshot.readyIssues.length,
    waitingIssueCount: snapshot.waitingIssues.length,
  });
}

function tick() {
  try {
    const prs = runGh([
      'pr', 'list', '--state', 'open',
      '--json', 'number,title,headRefName,isDraft,reviewDecision,statusCheckRollup,updatedAt',
    ]);
    const readyIssues = runGh([
      'issue', 'list', '--state', 'open', '--label', 'agent-ready',
      '--json', 'number,title,labels,updatedAt',
    ]);
    const waitingIssues = runGh([
      'issue', 'list', '--state', 'open', '--label', 'waiting:owner',
      '--json', 'number,title,labels,updatedAt',
    ]);

    const snapshot = { prs, readyIssues, waitingIssues };
    const hash = crypto.createHash('sha256').update(JSON.stringify(snapshot)).digest('hex');
    const prevHash = loadPrevHash();

    if (hash !== prevHash) {
      const hasContent = prs.length > 0 || readyIssues.length > 0 || waitingIssues.length > 0;
      if (hasContent || prevHash !== '') {
        const ts = new Date().toISOString().replace(/[:.]/g, '-');
        writeAtomic(inboxPending, `${ts}-github-sync.json`, {
          type: 'github_sync',
          observedAt: new Date().toISOString(),
          ...snapshot,
        });
      }
      saveHash(hash, snapshot);
    } else {
      saveHash(hash, snapshot);
    }
  } catch (err) {
    const ts = new Date().toISOString().replace(/[:.]/g, '-');
    writeAtomic(inboxPending, `${ts}-supervisor-error.json`, {
      type: 'supervisor_error',
      observedAt: new Date().toISOString(),
      message: String(err?.message || err),
    });
  }
}

tick();
if (!once) {
  setInterval(tick, Math.max(15, intervalSec) * 1000);
}
