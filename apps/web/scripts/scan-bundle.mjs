// plan-05 acceptance 15: the built bundle must not carry provider key names or values. Run after `pnpm build`.
// Key values are read from the repository .env when present and are never printed, only reported as found.
import { readFileSync, readdirSync, statSync, existsSync } from 'node:fs';
import { join, resolve } from 'node:path';

const dist = resolve(import.meta.dirname, '..', 'dist');
const envFile = resolve(import.meta.dirname, '..', '..', '..', '.env');
const SECRET_KEYS = ['Alpaca__KeyId', 'Alpaca__SecretKey', 'Apinoktam__ApiKey'];
// Header names are upper case (APCA-API-KEY-ID); a case-blind search would match words like "wrapCallback".
const FORBIDDEN_TEXT = [/APCA/, /x-api-key/i];
const MIN_SECRET_LENGTH = 8;

function secretValues() {
  if (!existsSync(envFile)) return [];
  return readFileSync(envFile, 'utf8')
    .split(/\r?\n/)
    .map((line) => line.match(/^\s*([\w.]+)\s*=\s*(.*)\s*$/))
    .filter((match) => match && SECRET_KEYS.includes(match[1]))
    .map((match) => match[2].replace(/^["']|["']$/g, ''))
    .filter((value) => value.length >= MIN_SECRET_LENGTH && value !== 'changeme');
}

function files(directory) {
  return readdirSync(directory).flatMap((name) => {
    const path = join(directory, name);
    return statSync(path).isDirectory() ? files(path) : [path];
  });
}

if (!existsSync(dist)) {
  console.error('dist/ not found: run `pnpm build` first.');
  process.exit(2);
}

const secrets = secretValues();
const findings = [];
for (const file of files(dist)) {
  const text = readFileSync(file, 'latin1');
  for (const pattern of FORBIDDEN_TEXT) if (pattern.test(text)) findings.push(`${file}: ${String(pattern)}`);
  if (secrets.some((secret) => text.includes(secret)))
    findings.push(`${file}: a provider key value from .env`);
}

if (findings.length > 0) {
  console.error(`Bundle scan failed:\n${findings.join('\n')}`);
  process.exit(1);
}
console.log(
  `Bundle scan clean: ${String(files(dist).length)} files, ${String(secrets.length)} key value(s) checked.`,
);
