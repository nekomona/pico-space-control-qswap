// Check the exact Git index. Never print matching values, including in CI.
import { execFileSync } from 'node:child_process';

const git = (...args) => execFileSync('git', args, { maxBuffer: 16 * 1024 * 1024 });
const entries = git('ls-files','--stage','-z').toString().split('\0').filter(Boolean);
if (!entries.length) throw new Error('Stage the release files first');
const blocked = /(^|\/)(\.inputlab|\.local|\.env[^/]*|firmware|analysis|probe|gatecheck|bin|obj|out|dist|logs?|\.dotnet|node_modules)(\/|$)/i;
const checks = [
  ['private key', /-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY-----/],
  ['embedded password', /(?:-storepass|-keypass)\s+(?!-)|--ks-pass\s+pass:|(?:password|token|secret|api[_-]?key)\s*[:=]\s*["'][^"'\r\n]{5,}["']/i],
  ['machine path', /[A-Za-z]:[\\/]+Users[\\/]+|\/(?:home|Users)\/[^/\s]+\/|S-1-5-21-\d+-/i],
  ['device identifier', /\bPB\d{4}[A-Z0-9]{8,}\b|\b(?:[0-9a-f]{2}:){5}[0-9a-f]{2}\b/i],
  ['private address', /\b(?:192\.168|10\.\d{1,3}|172\.(?:1[6-9]|2\d|3[01]))\.\d{1,3}\.\d{1,3}\b/],
  ['credential URL', /https?:\/\/[^\s/]+:[^\s/]+@/i],
  ['possible key or token', /\b(?:[a-f0-9]{64,}|[A-Za-z0-9+/]{100,}={0,2})\b/i]
];
for (const entry of entries) {
  const [,mode,id,stage,path] = /^(\d+) ([0-9a-f]+) (\d)\t(.+)$/s.exec(entry);
  const fail = reason => { console.error(JSON.stringify(path), reason); process.exitCode = 1; };
  if (!['100644','100755'].includes(mode) || stage !== '0' || blocked.test(path) ||
      !/(?:^LICENSE$|(?:^|\/)\.git(?:ignore|attributes)$|\.(?:md|cs|csproj|xaml|c|java|mjs|xml|sh|ps1|yml))$/i.test(path)) {
    fail('Unexpected release path or mode');
    continue;
  }
  const data = git('cat-file','blob',id);
  if (data.includes(0) || data.length > 512 * 1024) fail('Unexpected binary or large file');
  const content = data.toString('utf8');
  if (path.endsWith('.sh') && content.includes('\r')) fail('Android script requires LF');
  for (const [name,pattern] of checks) if (pattern.test(content)) fail(name);
}
if (!process.exitCode) console.log('Release checks passed for ' + entries.length + ' staged files.');
