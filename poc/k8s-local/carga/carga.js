// Carga contra el gateway, con k6 (CAMBIOS-GATEWAY-18, tarea 3). Lo corre medir.ps1 dentro del clúster local.
// Mide el gateway, no FCC: atrás está echo, que contesta enseguida. Cada llamada va también directo a echo, para comparar.
import http from 'k6/http';
import crypto from 'k6/crypto';
import { Counter, Trend } from 'k6/metrics';

const RUTA = __ENV.RUTA || 'meta';                 // meta | proveedor | v1
const PESO = Number(__ENV.PESO || 1024);           // bytes del cuerpo
const RITMO = Number(__ENV.RITMO || 100);          // avisos por segundo al gateway
const A_LA_VEZ = Number(__ENV.A_LA_VEZ || 0);      // si es mayor que 0, ese número de envíos simultáneos, sin ritmo fijo
const DURA = __ENV.DURA || '20s';
const DIRECTO = Math.min(RITMO, 100);              // la muestra directa a echo, para no cargarlo de más

const GATEWAY = 'http://gateway-entrada:8080';
const ECHO = 'http://fcc-api:8080';
const CAMINO = { meta: '/webhooks/meta', proveedor: '/webhooks/proveedor/prov-' + '0'.repeat(32), v1: '/v1/prueba' }[RUTA];

const bien = new Counter('bien');                  // 200 con la respuesta de echo a esta misma llamada
const sinEntregar = new Counter('sin_entregar');   // 200 que no pasó por echo: nunca debe haber
const fallo = new Counter('fallo');
const demora = { gateway: new Trend('demora_gateway', true), directo: new Trend('demora_directo', true), normales: new Trend('demora_normales', true) };
const normalBien = new Counter('normal_bien'), normalFallo = new Counter('normal_fallo');

const conRitmo = (rate, exec) => ({
  executor: 'constant-arrival-rate', rate, timeUnit: '1s', duration: DURA, exec,
  preAllocatedVUs: Math.max(100, rate), maxVUs: Math.max(100, rate * 2), gracefulStop: '10s',
});
export const options = {
  scenarios: A_LA_VEZ > 0
    ? { gateway: { executor: 'constant-vus', vus: A_LA_VEZ, duration: DURA, exec: 'gateway', gracefulStop: '30s' }, normales: conRitmo(50, 'normales') }
    : { gateway: conRitmo(RITMO, 'gateway'), directo: conRitmo(DIRECTO, 'directo') },
  summaryTrendStats: ['med', 'p(95)', 'p(99)', 'max', 'count'],
  thresholds: {},
};

const relleno = 'x'.repeat(Math.max(0, PESO - 400));
const rellenoNormal = 'x'.repeat(600);
function llamada(relleno_ = relleno) {
  const id = `wamid.${__VU}-${__ITER}-${Date.now()}`;
  const cuerpo = `{"object":"whatsapp_business_account","entry":[{"id":"1","changes":[{"field":"messages","value":{"metadata":{"phone_number_id":"110000000000001"},"messages":[{"id":"${id}","type":"text","text":{"body":"${relleno_}"}}]}}]}]}`;
  const headers = { 'Content-Type': 'application/json' };
  if (RUTA === 'meta') headers['X-Hub-Signature-256'] = 'sha256=' + crypto.hmac('sha256', __ENV.META_APP_SECRET, cuerpo, 'hex');
  return { cuerpo, headers };
}

export function directo() {
  const { cuerpo, headers } = llamada();
  const r = http.post(ECHO + CAMINO, cuerpo, { headers, timeout: '30s' });
  if (r.status === 200) demora.directo.add(r.timings.duration);
}

// Avisos de 1 KB mientras llegan los grandes: ¿siguen pasando?
export function normales() {
  const { cuerpo, headers } = llamada(rellenoNormal);
  const r = http.post(GATEWAY + CAMINO, cuerpo, { headers, timeout: '30s' });
  demora.normales.add(r.timings.duration);
  (r.status === 200 ? normalBien : normalFallo).add(1);
  if (r.status !== 200) console.log(`@N ${r.status} ${r.error_code || ''} ${r.error}`);
}

export function gateway() {
  const { cuerpo, headers } = llamada();
  const t = Date.now();
  const r = http.post(GATEWAY + CAMINO, cuerpo, { headers, timeout: '30s' });
  demora.gateway.add(r.timings.duration);
  if (r.status !== 200) {
    fallo.add(1);
    console.log(`@F ${t} ${r.status} ${Math.round(r.timings.duration)} ${r.error_code || ''}`);
    return;
  }
  // echo devuelve el largo que recibió y la traza que le puso el gateway a esta llamada: así se sabe que llegó esta, y completa.
  const j = r.json();
  const traza = r.headers['X-Correlation-Id'];
  if (j.stored === true && j.bodyLength === cuerpo.length && traza && String(j.traceparent).includes(traza)) bien.add(1);
  else { sinEntregar.add(1); console.log(`@S ${t} ${r.body.slice(0, 200)}`); }
  if (r.timings.duration > 100) console.log(`@L ${t} 200 ${Math.round(r.timings.duration)}`);
}

export function handleSummary(d) {
  const v = (n, k) => (d.metrics[n] ? d.metrics[n].values[k] : null);
  const t = (n) => (d.metrics[n] ? { p50: v(n, 'med'), p95: v(n, 'p(95)'), p99: v(n, 'p(99)'), max: v(n, 'max'), n: v(n, 'count') } : null);
  return { stdout: '\n@R ' + JSON.stringify({
    ruta: RUTA, peso: PESO, ritmo: RITMO, aLaVez: A_LA_VEZ, dura: DURA,
    bien: v('bien', 'count') || 0, fallo: v('fallo', 'count') || 0, sinEntregar: v('sin_entregar', 'count') || 0,
    // Las que k6 no alcanzó a mandar porque las anteriores no terminaban: el gateway ya no daba abasto.
    sinMandar: v('dropped_iterations', 'count') || 0,
    normalBien: v('normal_bien', 'count') || 0, normalFallo: v('normal_fallo', 'count') || 0, normales: t('demora_normales'),
    gateway: t('demora_gateway'), directo: t('demora_directo'),
  }) + '\n' };
}
