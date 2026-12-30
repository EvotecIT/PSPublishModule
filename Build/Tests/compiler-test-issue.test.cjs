const { test } = require('node:test');
const assert = require('node:assert/strict');
const { spawnSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const script = path.resolve(__dirname, '../Update-PowerShellCompilerTestIssue.ps1');
const passed = { passed: true, failed: [], missing: [] };
const failing = (...failed) => ({ passed: false, failed: failed.map(name => `PowerForge.Tests.${name}`), missing: [] });

// Records what would be sent to GitHub, including the text of each body file.
const probe = `
$ErrorActionPreference = 'Stop'
$calls = [Collections.Generic.List[object]]::new()
function gh {
    $global:LASTEXITCODE = 0
    if ($args[0] -eq 'api') { return $env:ISSUE_TEST_OPEN }
    $file = [Array]::IndexOf($args, '--body-file')
    $calls.Add(@{ arguments = @($args); body = if ($file -ge 0) { Get-Content -LiteralPath $args[$file + 1] -Raw } })
}
& $env:ISSUE_TEST_SCRIPT -ResultsPath $env:ISSUE_TEST_RESULTS -Name windows-1, linux -Repository o/r -RunUrl https://example.test/run -Commit abc123 -Assignee someone 6>$null
ConvertTo-Json -InputObject @($calls) -Depth 5 -Compress
`;

function update(parts, openIssues = []) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'compiler-test-issue-'));
  try {
    const results = path.join(root, 'results');
    if (Object.keys(parts).length > 0) fs.mkdirSync(results);
    for (const [name, result] of Object.entries(parts)) fs.writeFileSync(path.join(results, `${name}.json`), JSON.stringify(result));
    const run = spawnSync('pwsh', ['-NoProfile', '-NonInteractive', '-EncodedCommand', Buffer.from(probe, 'utf16le').toString('base64')], {
      encoding: 'utf8', timeout: 30_000,
      env: { ...process.env, ISSUE_TEST_SCRIPT: script, ISSUE_TEST_RESULTS: results, ISSUE_TEST_OPEN: JSON.stringify([openIssues]) }
    });
    assert.equal(run.status, 0, run.stdout + run.stderr);
    return JSON.parse(run.stdout);
  } finally { fs.rmSync(root, { recursive: true, force: true }); }
}

test('nightly failures open one issue, report only new failures, and close it on recovery', () => {
  const [created, ...others] = update({ 'windows-1': failing('A.First'), linux: passed });
  assert.deepEqual(created.arguments.slice(0, 2), ['issue', 'create']);
  assert.equal(created.arguments.at(-1), 'someone');
  assert.match(created.body, /^- `A\.First`$/m);
  assert.equal(others.length, 0);

  const open = [{ number: 4, body: 'Unrelated' }, { number: 7, body: created.body }];
  assert.deepEqual(update({ 'windows-1': failing('A.First'), linux: passed }, open).map(call => call.arguments.slice(0, 3)), [['issue', 'edit', '7']]);

  const [comment, edited] = update({ 'windows-1': failing('A.First'), linux: failing('B.Second') }, open);
  assert.match(edited.body, /A\.First[^]*B\.Second/);
  assert.deepEqual(comment.arguments.slice(0, 3), ['issue', 'comment', '7']);
  assert.match(comment.body, /B\.Second/);
  assert.doesNotMatch(comment.body, /A\.First/);

  assert.deepEqual(update({ 'windows-1': passed, linux: passed }, open).map(call => call.arguments.slice(0, 3)), [['issue', 'close', '7']]);
  assert.deepEqual(update({ 'windows-1': passed, linux: passed }), []);
});

test('a new failure is reported when the list is too long to show it', () => {
  const many = Array.from({ length: 250 }, (_, index) => `A.Test${String(index).padStart(3, '0')}`);
  const [created] = update({ 'windows-1': failing(...many), linux: passed });
  assert.match(created.body, /and 50 more/);
  const [comment] = update({ 'windows-1': failing(...many, 'Z.Last'), linux: passed }, [{ number: 7, body: created.body }]);
  assert.deepEqual(comment.arguments.slice(0, 2), ['issue', 'comment']);
  assert.match(comment.body, /Z\.Last/);
  assert.doesNotMatch(comment.body, /A\.Test/);
});

test('a run without any results still opens the issue', () => {
  const [created] = update({});
  assert.match(created.body, /linux stopped before its tests finished[^]*windows-1 stopped before its tests finished/);
});

test('a part that never finished keeps the issue open', () => {
  const [created] = update({ 'windows-1': passed });
  assert.deepEqual(created.arguments.slice(0, 2), ['issue', 'create']);
  assert.match(created.body, /linux stopped before its tests finished/);
});
