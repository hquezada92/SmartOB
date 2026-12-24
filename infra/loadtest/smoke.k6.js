import http from 'k6/http';
import { check, sleep } from 'k6';

export const options = {
  vus: 5,
  duration: '20s',
  thresholds: {
    http_req_failed: ['rate==0'],
    http_req_duration: ['p(95)<500'],
  },
};

const BASE_URL = __ENV.BASE_URL || 'http://localhost:5150';
const EMAIL = __ENV.SMARTOB_EMAIL || 'tech@demo.smartob.local';
const PASSWORD = __ENV.SMARTOB_PASSWORD || 'SmartOB!Dev123';

export function setup() {
  const loginRes = http.post(
    `${BASE_URL}/api/v1/auth/login`,
    JSON.stringify({ email: EMAIL, password: PASSWORD }),
    { headers: { 'Content-Type': 'application/json' } }
  );
  check(loginRes, { 'login 200': (r) => r.status === 200 });
  return { token: loginRes.json('accessToken') };
}

export default function (data) {
  const health = http.get(`${BASE_URL}/health`);
  check(health, { 'health 200': (r) => r.status === 200 });

  const ready = http.get(`${BASE_URL}/ready`);
  check(ready, { 'ready 200': (r) => r.status === 200 });

  const headers = { Authorization: `Bearer ${data.token}` };
  const orders = http.get(`${BASE_URL}/api/v1/orders?page=1&pageSize=10`, { headers });
  check(orders, { 'orders 200': (r) => r.status === 200 });

  const stores = http.get(`${BASE_URL}/api/v1/stores?page=1&pageSize=10`, { headers });
  check(stores, { 'stores 200': (r) => r.status === 200 });

  sleep(0.5);
}
