// Run after a Release build of DbMigrator. Never connect to a database.
import { spawnSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { resolve } from 'node:path';
import { strictEqual } from 'node:assert';

const dll = resolve('src/ShikshaMitra.DbMigrator/bin/Release/net10.0/ShikshaMitra.DbMigrator.dll');
const secret = 'OpenIddict__Applications__ShikshaMitra_NextJs__ClientSecret';
const profile = 'ShikshaMitra__Seeders__Profile';
const password = 'ShikshaMitra__HostAdmin__Password';
const environment = {
  ...process.env,
  DOTNET_ENVIRONMENT: 'Production',
  ConnectionStrings__Default: 'Host=127.0.0.1;Port=1;Database=unreachable',
  ShikshaMitra__Seeders__Enabled: 'true',
  ShikshaMitra__HostAdmin__Email: 'firsthost@example.test',
  [password]: randomUUID(),
  [profile]: 'Minimal',
  [secret]: randomUUID(),
};

function verify(name, overrides, status) {
  const result = spawnSync('dotnet', [dll, '--check-bootstrap-configuration'], {
    env: { ...environment, ...overrides },
    encoding: 'utf8',
    timeout: 15000,
  });
  if (result.error) throw result.error;
  strictEqual(result.status, status, name);
  const output = result.stdout + result.stderr;
  for (const key of [password, secret]) strictEqual(output.includes(environment[key]), false, name);
}

verify('host-only bootstrap', {}, 0);
verify('bootstrap password absent', { [password]: '' }, 1);
verify('invalid profile', { [profile]: 'FllDemo' }, 1);
verify('production demo profile', { [profile]: 'FullDemo' }, 1);
verify('bundled secret', { [secret]: undefined }, 1);
verify('schema only', { ShikshaMitra__Seeders__Enabled: 'false', [profile]: 'FullDemo', [secret]: undefined }, 0);

console.log('All six bootstrap configuration checks passed.');
