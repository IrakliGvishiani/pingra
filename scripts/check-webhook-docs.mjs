// Runs the Node example of docs/webhooks.md with the vectors that the .NET tests use. Exits with 1 when anything is wrong.
import { readFileSync } from 'node:fs';

const read = (path) => readFileSync(new URL(`../${path}`, import.meta.url), 'utf8').replace(/\r\n/g, '\n');
const blocks = read('docs/webhooks.md').split('```js\n').slice(1);
if (blocks.length !== 1) throw new Error(`Expected one example in docs/webhooks.md, found ${blocks.length}.`);
const { isValid } = await import(`data:text/javascript,${encodeURIComponent(blocks[0].split('```')[0])}`);
const vectors = JSON.parse(read('tests/shared/webhook-signatures.json'));

let failed = 0;
let count = 0;
const expect = (name, expected, secret, signature, body, now) => {
  count++;
  if (isValid(secret, signature, Buffer.from(body, 'utf8'), now) !== expected) {
    failed++;
    console.error(`FAILED: ${name} should be ${expected ? 'accepted' : 'refused'}`);
  }
};

for (const v of vectors) expect(v.name, true, v.secret, v.signature, v.body, v.timestamp);
const [first] = vectors;
const check = (name, expected, { secret = first.secret, signature = first.signature, body = first.body, now = first.timestamp }) =>
  expect(name, expected, secret, signature, body, now);
check('another secret', false, { secret: `${first.secret}x` });
check('another body', false, { body: `${first.body} ` });
check('another time', false, { signature: first.signature.replace('t=', 't=1') });
check('five minutes later', true, { now: first.timestamp + 300 });
check('five minutes earlier', true, { now: first.timestamp - 300 });
check('too late', false, { now: first.timestamp + 301 });
check('too early', false, { now: first.timestamp - 301 });
for (const signature of ['', 't=1', 'v1=aa', 't=,v1=', `t=${first.timestamp},v1=`, first.signature.slice(0, -1)]) {
  check(`the header "${signature}"`, false, { signature });
}

console.log(`webhook docs: ${count} cases, ${failed} failed`);
process.exit(failed === 0 && vectors.length > 0 ? 0 : 1);
