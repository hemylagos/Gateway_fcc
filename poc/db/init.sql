-- Prueba de concepto del gateway FCC: esquema edge (SPEC-008 §5) y datos de ejemplo.
-- Solo desarrollo: los secretos van en edge.dev_secret; en producción viven en AWS Secrets Manager.
-- Este archivo NO tiene secretos escritos: los recibe como variables de psql
-- desde db/init.sh, que a su vez los toma del archivo .env (que no se sube a git).

create schema edge;

create table edge.config_version (
  id      boolean primary key default true check (id),
  version bigint not null
);
insert into edge.config_version values (true, 0);

create table edge.tenant_edge (
  tenant_id  uuid primary key,
  name       text not null,
  plan_code  text not null,
  status     text not null default 'active' check (status in ('active','suspended')),
  updated_at timestamptz not null default now()
);

create table edge.cluster (
  cluster_id   text primary key,
  destinations jsonb not null,             -- {"d1": "http://echo:8080"}
  activity_timeout_ms int not null default 5000,  -- más largo para conexiones persistentes (SignalR)
  updated_at   timestamptz not null default now()
);

create table edge.route (
  route_id      text primary key,
  cluster_id    text not null references edge.cluster,
  match_path    text not null,
  match_methods text[],
  auth_mode     text not null check (auth_mode in ('meta_signature','api_key','jwt','jwt_or_api_key','connection','none')),
  route_family  text not null,
  order_num     int  not null default 0,
  enabled       boolean not null default true,
  updated_at    timestamptz not null default now()
);

create table edge.channel_binding (
  channel     text not null check (channel in ('whatsapp','messenger','instagram')),
  -- account: WABA, página o cuenta de IG. phone_number: phone_number_id de WhatsApp.
  -- WhatsApp se resuelve por número; el WABA solo se usa en eventos que no traen número.
  id_type     text not null default 'account' check (id_type in ('account','phone_number')),
  external_id text not null,
  tenant_id   uuid not null references edge.tenant_edge,
  active      boolean not null default true,
  primary key (channel, id_type, external_id)
);

create table edge.api_key (
  key_hash      text primary key,           -- SHA-256 hex de la clave
  tenant_id     uuid not null references edge.tenant_edge,
  credential_id text not null,
  active        boolean not null default true
);

create table edge.inbound_connection (
  connection_id text primary key,
  tenant_id     uuid not null references edge.tenant_edge,
  strategy      text not null check (strategy in ('api_key','hmac')),
  settings      jsonb not null default '{}',
  secret_refs   text[] not null default '{}',
  key_hashes    text[] not null default '{}',
  active        boolean not null default true,
  updated_at    timestamptz not null default now()
);

create table edge.plan_limit (
  plan_code      text not null,
  route_family   text not null,
  permits        int  not null,
  window_seconds int  not null,
  capture_body   boolean not null default false,
  primary key (plan_code, route_family)
);

create table edge.dev_secret (
  secret_ref text primary key,
  value      text not null
);

-- Cualquier cambio en edge sube la versión y avisa a todas las réplicas (SPEC-008 RF-01).
create function edge.bump_version() returns trigger language plpgsql as $$
declare v bigint;
begin
  update edge.config_version set version = version + 1 returning version into v;
  perform pg_notify('edge_config_changed', v::text);
  return null;
end $$;

do $$
declare t text;
begin
  foreach t in array array['tenant_edge','cluster','route','channel_binding','api_key',
                           'inbound_connection','plan_limit','dev_secret'] loop
    execute format('create trigger %I after insert or update or delete on edge.%I
                    for each statement execute function edge.bump_version()', t || '_bump', t);
  end loop;
end $$;

-- Rol de solo lectura del gateway: acceso transversal SOLO al esquema edge (ADR-021 D5).
create role fcc_gateway_ro login password :'gateway_db_password';
grant usage on schema edge to fcc_gateway_ro;
grant select on all tables in schema edge to fcc_gateway_ro;

-- ---------------------------------------------------------------------------
-- Datos de ejemplo
-- ---------------------------------------------------------------------------
begin;

insert into edge.plan_limit values
  ('esencial',    'api',            5,    60, false),
  ('esencial',    'meta_webhook',   3,    60, false),
  ('esencial',    'client_webhook', 100,  60, false),
  ('profesional', 'api',            100,  60, true),
  ('profesional', 'meta_webhook',   1000, 60, true),
  ('profesional', 'client_webhook', 1000, 60, true);

insert into edge.cluster (cluster_id, destinations) values
  ('ingest', '{"d1": "http://echo:8080"}'),
  ('api',    '{"d1": "http://echo:8080"}');

-- Rutas estáticas por familia de tráfico: un cliente nuevo NO agrega rutas (ADR-021 D9).
insert into edge.route (route_id, cluster_id, match_path, match_methods, auth_mode, route_family) values
  ('meta-webhook', 'ingest', '/webhooks/meta',          '{POST}', 'meta_signature', 'meta_webhook'),
  ('client-hooks', 'ingest', '/hooks/{connectionId}',   '{POST}', 'connection',     'client_webhook'),
  ('api-v1',       'api',    '/v1/{**rest}',            null,     'jwt_or_api_key', 'api');

insert into edge.tenant_edge (tenant_id, name, plan_code) values
  ('11111111-1111-1111-1111-111111111111', 'Farmacia Demo A', 'profesional'),
  ('22222222-2222-2222-2222-222222222222', 'Tienda Demo B',   'esencial');

insert into edge.channel_binding (channel, id_type, external_id, tenant_id) values
  -- WABA de cada cliente (eventos sin número) y su número de WhatsApp (mensajes).
  ('whatsapp', 'account',      '100000000000001', '11111111-1111-1111-1111-111111111111'),
  ('whatsapp', 'phone_number', '110000000000001', '11111111-1111-1111-1111-111111111111'),
  ('whatsapp', 'account',      '200000000000002', '22222222-2222-2222-2222-222222222222'),
  ('whatsapp', 'phone_number', '220000000000002', '22222222-2222-2222-2222-222222222222');

insert into edge.api_key values
  (encode(sha256(convert_to(:'demo_key_a', 'UTF8')), 'hex'), '11111111-1111-1111-1111-111111111111', 'cred-a', true),
  (encode(sha256(convert_to(:'demo_key_b', 'UTF8')), 'hex'), '22222222-2222-2222-2222-222222222222', 'cred-b', true);

insert into edge.dev_secret values
  ('dev/shopify-a',  :'shopify_secret_a'),
  ('dev/generic-b',  :'generic_secret_b');

insert into edge.inbound_connection (connection_id, tenant_id, strategy, settings, secret_refs, key_hashes) values
  -- Estilo Shopify: HMAC-SHA256 del cuerpo, en base64.
  ('conn_shopify_a', '11111111-1111-1111-1111-111111111111', 'hmac',
   '{"header":"X-Shopify-Hmac-Sha256","algorithm":"sha256","encoding":"base64"}', '{dev/shopify-a}', '{}'),
  -- Genérico: hex con prefijo sha256= y marca de tiempo firmada.
  ('conn_generic_b', '22222222-2222-2222-2222-222222222222', 'hmac',
   '{"header":"X-Signature","algorithm":"sha256","encoding":"hex","prefix":"sha256=","timestampHeader":"X-Timestamp","toleranceSeconds":300}',
   '{dev/generic-b}', '{}'),
  -- API key con dos claves activas (rotación sin corte).
  ('conn_apikey_a', '11111111-1111-1111-1111-111111111111', 'api_key',
   '{"header":"X-Api-Key"}', '{}',
   array[encode(sha256(convert_to(:'hook_key_1', 'UTF8')), 'hex'), encode(sha256(convert_to(:'hook_key_2', 'UTF8')), 'hex')]);

commit;
