// Load test for the search API. Start it with run.ps1 (it also collects data.json).
// THREADS users work at the same time: do something, wait 0.5-1.5 s, do the next thing.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend, Counter } from 'k6/metrics';

const API = __ENV.API || 'http://host.docker.internal:5080';
const USERS = __ENV.USERS || 'normal';                 // normal = 50 mixed users, heavy = the two admins
const THREADS = Number(__ENV.THREADS || 20);
const MINUTES = Number(__ENV.MINUTES || 2);
const WARM_UP_SECONDS = 30;                            // same work, not counted

const data = JSON.parse(open('./data.json').replace(/^\uFEFF/, ''));

// Words that really occur in the generated documents, plus 25 real supplier names.
const words = ['joiners', 'office', 'replenishment', 'maintenance', 'project', 'audit', 'training', 'client', 'safety',
  'capacity', 'warehouse', 'upgrade', 'shutdown', 'product', 'offsite', 'installation', 'consulting', 'repair',
  'technician', 'calibration', 'electricity', 'water', 'internet', 'cleaning', 'security', 'courier', 'rent', 'waste', 'canteen']
  .concat(data.suppliers.map(s => s.name));

const typesOf = { requester: [1], buyer: [1, 2, 5], receiver: [3], apclerk: [4], approver: [1, 2, 3, 4, 5], admin: [1, 2, 3, 4, 5] };

const actions = [
  { name: 'Open my list', share: 35, run: u => search(u, { docTypeIds: [any(typesOf[u.role])] }) },
  { name: 'Search a word', share: 35, run: u => search(u, { text: any(words) }) },
  { name: 'Word + filters', share: 15, run: u => search(u, Object.assign({ text: any(words), docTypeIds: [any(typesOf[u.role])] },
      Math.random() < 0.5 ? { statusIds: [3, 5, 7] } : { createdFrom: '2026-01-01', createdTo: '2026-06-30' })) },
  { name: 'Exact code', share: 5, run: u => search(u, { text: any(data.documents).code }) },
  { name: 'Open a document', share: 10, run: u => http.get(`${API}/api/documents/${any(data.documents).id}/access`,
      Object.assign(withToken(u), { responseCallback: http.expectedStatuses(200, 403) })) },
];

const all = new Trend('t_all', true);
const times = actions.map((_, i) => new Trend(`t_${i}`, true));
const failed = new Counter('failed_requests');
const visible = new Trend('visible_documents');

const scenario = (duration, startTime, counted) =>
  ({ executor: 'constant-vus', vus: THREADS, duration, startTime, gracefulStop: '10s', env: { COUNTED: counted } });

export const options = {
  scenarios: {
    warmup: scenario(`${WARM_UP_SECONDS}s`, '0s', 'no'),
    measured: scenario(`${MINUTES}m`, `${WARM_UP_SECONDS}s`, 'yes'),
  },
  setupTimeout: '5m',
  summaryTrendStats: ['count', 'avg', 'med', 'p(95)', 'p(99)', 'max'],
};

export function setup() {
  const users = data.users.filter(u => (u.role === 'admin') === (USERS === 'heavy'));
  return users.map(u => {
    const login = http.post(`${API}/dev/login`, JSON.stringify({ email: u.email }), json());
    if (login.status !== 200) throw new Error(`${u.email} could not log in: HTTP ${login.status}. Is the API running?`);
    const user = { role: u.role, token: login.json('token') };
    const first = search(user, { pageSize: 1 });
    if (first.status !== 200) throw new Error(`First search failed: HTTP ${first.status}`);
    visible.add(first.json('total'));
    return user;
  });
}

export default function (users) {
  const action = pick();
  const answer = actions[action].run(any(users));
  const ok = check(answer, { 'answered correctly': r => r.status === 200 || (r.status === 403 && action === 4) });

  if (__ENV.COUNTED === 'yes') {
    if (ok) {
      all.add(answer.timings.duration);
      times[action].add(answer.timings.duration);
    } else failed.add(1);
  }
  sleep(0.5 + Math.random());
}

function pick() {
  let r = Math.random() * 100;
  for (let i = 0; i < actions.length; i++) if ((r -= actions[i].share) < 0) return i;
  return 0;
}

const any = list => list[Math.floor(Math.random() * list.length)];
const json = () => ({ headers: { 'Content-Type': 'application/json' } });
const withToken = u => ({ headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${u.token}` } });
const search = (u, body) => http.post(`${API}/api/search`, JSON.stringify(body), withToken(u));

export function handleSummary(result) {
  const value = (name, stat) => (result.metrics[name] ? result.metrics[name].values[stat] || 0 : 0);
  const thousands = n => String(Math.round(n)).replace(/\B(?=(\d{3})+$)/g, ',');
  const ms = n => `${n < 10 ? n.toFixed(1) : Math.round(n)} ms`.padStart(10);
  const row = (label, m) => label.padEnd(18) + String(value(m, 'count')).padStart(9) +
    ['med', 'p(95)', 'p(99)', 'max'].map(s => ms(value(m, s))).join('');

  const count = value('t_all', 'count');
  const text = [
    '',
    `Load test: ${USERS} users, ${THREADS} at the same time, ${MINUTES} min (after ${WARM_UP_SECONDS} s warm-up)`,
    `Users: ${value('visible_documents', 'count')}, documents each may see: median ${thousands(value('visible_documents', 'med'))}, most ${thousands(value('visible_documents', 'max'))}`,
    '',
    'Action'.padEnd(18) + 'requests'.padStart(9) + ['median', '95%', '99%', 'slowest'].map(h => h.padStart(10)).join(''),
    '-'.repeat(67),
    ...actions.map((a, i) => row(a.name, `t_${i}`)),
    '-'.repeat(67),
    row('All', 't_all'),
    '',
    `Requests per second: ${(count / (MINUTES * 60)).toFixed(1)}    Failed: ${value('failed_requests', 'count')}`,
    '',
  ].join('\n');

  return { stdout: text, [`./results/latest-${USERS}.txt`]: text };
}
